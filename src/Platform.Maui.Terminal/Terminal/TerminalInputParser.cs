using System.Globalization;

namespace Platform.Maui.Terminal.Terminal;

/// <summary>
/// Parses raw Virtual Terminal (VT) input streams including SGR 1006/1016 mouse tracking,
/// XTWINOPS geometry reports (CSI 4;h;wt, CSI 6;ch;cwt, CSI 8;r;ct), and keyboard sequences.
/// </summary>
public sealed class TerminalInputParser
{
    private TerminalGeometry _geometry = TerminalGeometry.Default;
    private bool _pixelMouseActive;
    private bool _vtMouseReceived;
    private string _pendingEscape = string.Empty;
    private TerminalMouseButton _pressedButton = TerminalMouseButton.None;
    private DateTime _lastClickTime = DateTime.MinValue;
    private float _lastClickX;
    private float _lastClickY;
    private int _clickStreak;

    public event EventHandler<TerminalPointerEventArgs>? PointerEvent;
    public event EventHandler<TerminalKeyEventArgs>? KeyEvent;
    public event EventHandler<TerminalResizeEventArgs>? ResizeDetected;

    public TerminalGeometry Geometry
    {
        get => _geometry;
        set => _geometry = value;
    }

    public bool PixelMouseActive
    {
        get => _pixelMouseActive;
        set => _pixelMouseActive = value;
    }

    public bool VtMouseReceived => _vtMouseReceived;

    public bool? SixelSupported { get; private set; }

    public void UpdateGeometryAndNotify(TerminalGeometry updated)
    {
        if (updated != _geometry)
        {
            _geometry = updated;
            ResizeDetected?.Invoke(this, new TerminalResizeEventArgs(_geometry));
        }
    }

    public void EmitDirectPointer(TerminalPointerEventArgs e)
    {
        PointerEvent?.Invoke(this, e);
    }

    public void EmitDirectKey(ConsoleKey key, char? ch, bool shift = false, bool alt = false, bool ctrl = false)
    {
        EmitKey(key, ch, shift, alt, ctrl);
    }

    public void Feed(ReadOnlySpan<char> input)
    {
        string? combined = null;
        if (_pendingEscape.Length > 0)
        {
            combined = string.Concat(_pendingEscape, input);
            _pendingEscape = string.Empty;
            input = combined.AsSpan();
        }

        int i = 0;
        while (i < input.Length)
        {
            char c = input[i];
            if (c == '\x1b')
            {
                if (i + 1 >= input.Length)
                {
                    EmitKey(ConsoleKey.Escape, null);
                    i++;
                    continue;
                }

                char next = input[i + 1];
                if (next == '[')
                {
                    int consumed = ParseCsiSequence(input[i..]);
                    if (consumed > 0)
                    {
                        i += consumed;
                        continue;
                    }
                    if (consumed < 0)
                    {
                        // Incomplete CSI sequence split across read buffer boundary
                        if (input.Length - i <= 64)
                            _pendingEscape = input[i..].ToString();
                        break;
                    }
                }
                else if (next is ']' or 'P' or '_')
                {
                    // OSC / DCS / APC control string: skip until BEL (\x07) or ST (\x1b\\)
                    int end = i + 2;
                    while (end < input.Length)
                    {
                        if (input[end] == '\x07')
                        {
                            end++;
                            break;
                        }
                        if (input[end] == '\x1b' && end + 1 < input.Length && input[end + 1] == '\\')
                        {
                            end += 2;
                            break;
                        }
                        end++;
                    }
                    i = end;
                    continue;
                }
                else if (next == 'O' && i + 2 < input.Length)
                {
                    char ss3 = input[i + 2];
                    ConsoleKey? fnKey = ss3 switch
                    {
                        'P' => ConsoleKey.F1,
                        'Q' => ConsoleKey.F2,
                        'R' => ConsoleKey.F3,
                        'S' => ConsoleKey.F4,
                        'A' => ConsoleKey.UpArrow,
                        'B' => ConsoleKey.DownArrow,
                        'C' => ConsoleKey.RightArrow,
                        'D' => ConsoleKey.LeftArrow,
                        'H' => ConsoleKey.Home,
                        'F' => ConsoleKey.End,
                        _ => null
                    };

                    if (fnKey.HasValue)
                    {
                        EmitKey(fnKey.Value, null);
                        i += 3;
                        continue;
                    }
                }

                // Alt+Key combination
                EmitKey(CharToConsoleKey(next), next, alt: true);
                i += 2;
                continue;
            }

            ParseSingleChar(c);
            i++;
        }
    }

    private int ParseCsiSequence(ReadOnlySpan<char> span)
    {
        // span starts with "\x1b["
        int idx = 2;
        if (idx >= span.Length)
            return -1;

        // Find final byte in range 0x40..0x7E
        int finalIdx = idx;
        while (finalIdx < span.Length && (span[finalIdx] < 0x40 || span[finalIdx] > 0x7E))
        {
            // Valid CSI parameter/intermediate bytes are in 0x20..0x3F
            if (span[finalIdx] < 0x20 || span[finalIdx] > 0x7E)
                return finalIdx + 1;
            finalIdx++;
        }

        if (finalIdx >= span.Length)
            return -1; // Incomplete CSI sequence; wait for more bytes

        char finalChar = span[finalIdx];

        // SGR Mouse: \x1b[<b;x;yM or \x1b[<b;x;ym
        if (span[idx] == '<' && finalChar is 'M' or 'm')
        {
            bool isRelease = finalChar == 'm';
            var payload = span.Slice(idx + 1, finalIdx - (idx + 1));
            ParseSgrMouse(payload, isRelease);
            return finalIdx + 1;
        }

        var body = span.Slice(idx, finalIdx - idx);

        // Primary device attributes advertise SIXEL as capability 4.
        if (finalChar == 'c')
        {
            if (body.Length > 1 && body[0] == '?')
            {
                string[] attributes = body[1..].ToString().Split(';');
                if (attributes.All(attribute => int.TryParse(attribute, NumberStyles.None,
                    CultureInfo.InvariantCulture, out _)))
                {
                    SixelSupported = attributes.Skip(1).Contains("4", StringComparer.Ordinal);
                }
            }
            return finalIdx + 1;
        }

        // DECRPM response for SGR 1016 pixel mouse: \x1b[?1016;1$y or \x1b[?1016;2$y
        if (finalChar == 'y' && body.StartsWith("?1016;".AsSpan(), StringComparison.Ordinal))
        {
            if (body.Contains(";1$".AsSpan(), StringComparison.Ordinal) ||
                body.Contains(";2$".AsSpan(), StringComparison.Ordinal))
            {
                _pixelMouseActive = true;
            }
            return finalIdx + 1;
        }

        // XTWINOPS responses: \x1b[4;height;widtht, \x1b[6;cellH;cellWt, \x1b[8;rows;colst
        if (finalChar == 't')
        {
            ParseXtWinOps(body);
            return finalIdx + 1;
        }

        ParseCsiKey(body, finalChar);
        return finalIdx + 1;
    }

    private void ParseSgrMouse(ReadOnlySpan<char> payload, bool isRelease)
    {
        _vtMouseReceived = true;

        int firstSemi = payload.IndexOf(';');
        if (firstSemi <= 0)
            return;

        var rem = payload[(firstSemi + 1)..];
        int secondSemi = rem.IndexOf(';');
        if (secondSemi <= 0)
            return;

        if (!int.TryParse(payload[..firstSemi], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cb) ||
            !int.TryParse(rem[..secondSemi], NumberStyles.Integer, CultureInfo.InvariantCulture, out int rawX) ||
            !int.TryParse(rem[(secondSemi + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int rawY))
        {
            return;
        }

        bool shift = (cb & 4) != 0;
        bool alt = (cb & 8) != 0;
        bool ctrl = (cb & 16) != 0;
        bool isMotion = (cb & 32) != 0;
        bool isWheel = (cb & 64) != 0;

        // Auto-detect SGR 1016 pixel mode if coordinates clearly exceed cell grid
        if (rawX > _geometry.Columns * 2 || rawY > _geometry.Rows * 2)
        {
            _pixelMouseActive = true;
        }

        float px;
        float py;
        if (_pixelMouseActive)
        {
            px = Math.Clamp(rawX - 1, 0, Math.Max(1, _geometry.PixelWidth - 1));
            py = Math.Clamp(rawY - 1, 0, Math.Max(1, _geometry.PixelHeight - 1));
        }
        else
        {
            px = (float)((rawX - 0.5) * _geometry.CellWidth);
            py = (float)((rawY - 0.5) * _geometry.CellHeight);
        }

        if (isWheel)
        {
            int wheelDir = cb & 3;
            TerminalPointerAction wheelAction = wheelDir switch
            {
                0 => TerminalPointerAction.WheelUp,
                1 => TerminalPointerAction.WheelDown,
                2 => TerminalPointerAction.WheelLeft,
                _ => TerminalPointerAction.WheelRight
            };
            float delta = wheelAction is TerminalPointerAction.WheelUp or TerminalPointerAction.WheelLeft ? 1f : -1f;

            PointerEvent?.Invoke(this, new TerminalPointerEventArgs
            {
                Action = wheelAction,
                Button = TerminalMouseButton.None,
                PixelX = px,
                PixelY = py,
                Shift = shift,
                Alt = alt,
                Ctrl = ctrl,
                WheelDelta = delta
            });
            return;
        }

        int btnCode = cb & 3;
        TerminalMouseButton button = btnCode switch
        {
            0 => TerminalMouseButton.Left,
            1 => TerminalMouseButton.Middle,
            2 => TerminalMouseButton.Right,
            _ => TerminalMouseButton.None
        };

        TerminalPointerAction action;
        int clickCount = 1;

        if (isRelease)
        {
            action = TerminalPointerAction.Released;
            button = _pressedButton != TerminalMouseButton.None ? _pressedButton : button;
            _pressedButton = TerminalMouseButton.None;
        }
        else if (isMotion)
        {
            if (button != TerminalMouseButton.None)
            {
                _pressedButton = button;
                action = TerminalPointerAction.Dragged;
            }
            else
            {
                // cb & 3 == 3 in SGR 1006 motion events means no button is held down
                _pressedButton = TerminalMouseButton.None;
                action = TerminalPointerAction.Moved;
            }
        }
        else
        {
            action = TerminalPointerAction.Pressed;
            _pressedButton = button;

            DateTime now = DateTime.UtcNow;
            if ((now - _lastClickTime).TotalMilliseconds <= 420 &&
                Math.Abs(px - _lastClickX) <= 12 &&
                Math.Abs(py - _lastClickY) <= 12)
            {
                _clickStreak++;
            }
            else
            {
                _clickStreak = 1;
            }

            _lastClickTime = now;
            _lastClickX = px;
            _lastClickY = py;
            clickCount = _clickStreak;
        }

        PointerEvent?.Invoke(this, new TerminalPointerEventArgs
        {
            Action = action,
            Button = button,
            PixelX = px,
            PixelY = py,
            Shift = shift,
            Alt = alt,
            Ctrl = ctrl,
            ClickCount = clickCount
        });
    }

    private void ParseXtWinOps(ReadOnlySpan<char> body)
    {
        // Format: 4;height;width or 6;cellH;cellW or 8;rows;cols
        var parts = body.ToString().Split(';');
        if (parts.Length < 3)
            return;

        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int op) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int p1) ||
            !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int p2))
        {
            return;
        }

        if (op == 4 && p1 > 0 && p2 > 0)
        {
            // p1 = height in pixels, p2 = width in pixels
            var updated = _geometry with { PixelWidth = p2, PixelHeight = p1 };
            if (updated != _geometry)
            {
                _geometry = updated;
                ResizeDetected?.Invoke(this, new TerminalResizeEventArgs(_geometry));
            }
        }
        else if (op == 6 && p1 > 0 && p2 > 0)
        {
            // p1 = cell height, p2 = cell width
            var updated = _geometry with
            {
                PixelWidth = Math.Max(1, _geometry.Columns * p2),
                PixelHeight = Math.Max(1, _geometry.Rows * p1)
            };
            if (updated != _geometry)
            {
                _geometry = updated;
                ResizeDetected?.Invoke(this, new TerminalResizeEventArgs(_geometry));
            }
        }
        else if (op == 8 && p1 > 0 && p2 > 0)
        {
            // p1 = rows, p2 = cols
            double cw = _geometry.CellWidth;
            double ch = _geometry.CellHeight;
            var updated = new TerminalGeometry(
                p2,
                p1,
                (int)Math.Round(p2 * cw),
                (int)Math.Round(p1 * ch));
            if (updated != _geometry)
            {
                _geometry = updated;
                ResizeDetected?.Invoke(this, new TerminalResizeEventArgs(_geometry));
            }
        }
    }

    private void ParseCsiKey(ReadOnlySpan<char> body, char finalChar)
    {
        bool shift = false;
        bool alt = false;
        bool ctrl = false;

        int semiIdx = body.IndexOf(';');
        ReadOnlySpan<char> firstParam = semiIdx >= 0 ? body[..semiIdx] : body;
        if (semiIdx >= 0 && int.TryParse(body[(semiIdx + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int mod))
        {
            int m = mod - 1;
            shift = (m & 1) != 0;
            alt = (m & 2) != 0;
            ctrl = (m & 4) != 0;
        }

        switch (finalChar)
        {
            case 'A':
                EmitKey(ConsoleKey.UpArrow, null, shift, alt, ctrl);
                break;
            case 'B':
                EmitKey(ConsoleKey.DownArrow, null, shift, alt, ctrl);
                break;
            case 'C':
                EmitKey(ConsoleKey.RightArrow, null, shift, alt, ctrl);
                break;
            case 'D':
                EmitKey(ConsoleKey.LeftArrow, null, shift, alt, ctrl);
                break;
            case 'H':
                EmitKey(ConsoleKey.Home, null, shift, alt, ctrl);
                break;
            case 'F':
                EmitKey(ConsoleKey.End, null, shift, alt, ctrl);
                break;
            case 'Z':
                EmitKey(ConsoleKey.Tab, null, shift: true, alt, ctrl);
                break;
            case '~':
                if (int.TryParse(firstParam, NumberStyles.Integer, CultureInfo.InvariantCulture, out int code))
                {
                    ConsoleKey? tildeKey = code switch
                    {
                        1 or 7 => ConsoleKey.Home,
                        2 => ConsoleKey.Insert,
                        3 => ConsoleKey.Delete,
                        4 or 8 => ConsoleKey.End,
                        5 => ConsoleKey.PageUp,
                        6 => ConsoleKey.PageDown,
                        15 => ConsoleKey.F5,
                        17 => ConsoleKey.F6,
                        18 => ConsoleKey.F7,
                        19 => ConsoleKey.F8,
                        20 => ConsoleKey.F9,
                        21 => ConsoleKey.F10,
                        23 => ConsoleKey.F11,
                        24 => ConsoleKey.F12,
                        _ => null
                    };
                    if (tildeKey.HasValue)
                        EmitKey(tildeKey.Value, null, shift, alt, ctrl);
                }
                break;
        }
    }

    private void ParseSingleChar(char c)
    {
        switch (c)
        {
            case '\r':
            case '\n':
                EmitKey(ConsoleKey.Enter, '\n');
                break;
            case '\t':
                EmitKey(ConsoleKey.Tab, '\t');
                break;
            case '\x7f':
            case '\b':
                EmitKey(ConsoleKey.Backspace, null);
                break;
            case ' ':
                EmitKey(ConsoleKey.Spacebar, ' ');
                break;
            default:
                if (c < 32)
                {
                    // Control character Ctrl+A (1) .. Ctrl+Z (26)
                    char baseChar = (char)('A' + c - 1);
                    EmitKey(CharToConsoleKey(baseChar), null, ctrl: true);
                }
                else
                {
                    EmitKey(CharToConsoleKey(c), c, shift: char.IsUpper(c));
                }
                break;
        }
    }

    private void EmitKey(ConsoleKey key, char? ch, bool shift = false, bool alt = false, bool ctrl = false)
    {
        KeyEvent?.Invoke(this, new TerminalKeyEventArgs
        {
            Key = key,
            Character = ch,
            Shift = shift,
            Alt = alt,
            Ctrl = ctrl
        });
    }

    private static ConsoleKey CharToConsoleKey(char c)
    {
        char upper = char.ToUpperInvariant(c);
        if (upper is >= 'A' and <= 'Z')
            return (ConsoleKey)upper;
        if (upper is >= '0' and <= '9')
            return (ConsoleKey)upper;
        return ConsoleKey.NoName;
    }
}
