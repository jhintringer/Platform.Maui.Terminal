using System.Runtime.InteropServices;
using System.Text;

namespace Platform.Maui.Terminal.Terminal;

/// <summary>
/// Manages terminal raw mode, ANSI/VT capabilities, SGR 1006/1016 mouse tracking,
/// pixel & cell geometry detection (CSI 14 t / Win32 / POSIX ioctl), and resize monitoring.
/// </summary>
public sealed class TerminalConsoleDriver : IDisposable
{
    private const int STD_INPUT_HANDLE = -10;
    private const int STD_OUTPUT_HANDLE = -11;

    private const uint ENABLE_PROCESSED_INPUT = 0x0001;
    private const uint ENABLE_LINE_INPUT = 0x0002;
    private const uint ENABLE_ECHO_INPUT = 0x0004;
    private const uint ENABLE_WINDOW_INPUT = 0x0008;
    private const uint ENABLE_MOUSE_INPUT = 0x0010;
    private const uint ENABLE_INSERT_MODE = 0x0020;
    private const uint ENABLE_QUICK_EDIT_MODE = 0x0040;
    private const uint ENABLE_EXTENDED_FLAGS = 0x0080;
    private const uint ENABLE_VIRTUAL_TERMINAL_INPUT = 0x0200;

    private const uint ENABLE_PROCESSED_OUTPUT = 0x0001;
    private const uint ENABLE_VIRTUAL_TERMINAL_PROCESSING = 0x0004;
    private const uint DISABLE_NEWLINE_AUTO_RETURN = 0x0008;

    private const ushort KEY_EVENT = 0x0001;
    private const ushort MOUSE_EVENT = 0x0002;
    private const ushort WINDOW_BUFFER_SIZE_EVENT = 0x0004;

    private uint _originalInMode;
    private uint _originalOutMode;
    private bool _consoleModesSaved;
    private bool _useWin32ConsoleInput;
    private uint _previousWin32MouseButtons;
    private bool _initialized;
    private bool _consolePrepared;
    private bool _disposed;

    private readonly Stream _stdout;
    private readonly TerminalInputParser _inputParser;

    public TerminalInputParser InputParser => _inputParser;

    public TerminalGeometry Geometry => _inputParser.Geometry;

    public bool IsInteractiveTerminal { get; private set; }

    public TerminalConsoleDriver(TerminalInputParser? inputParser = null, Stream? stdout = null)
    {
        _inputParser = inputParser ?? new TerminalInputParser();
        _stdout = stdout ?? Console.OpenStandardOutput();
    }

    public void Initialize(int fallbackPixelWidth = 1280, int fallbackPixelHeight = 720)
    {
        if (_initialized)
            return;

        _initialized = true;
        PrepareConsole();

        // Detect initial character grid and pixel bounds
        var initialGeometry = ProbeTerminalGeometry(fallbackPixelWidth, fallbackPixelHeight);
        _inputParser.Geometry = initialGeometry;

        if (IsInteractiveTerminal)
        {
            // Enter alternate screen, hide cursor, enable SGR mouse (1000, 1002, 1003, 1006)
            // and query XTWINOPS pixel dimensions (14t, 16t, 18t)
            WriteRaw(
                "\x1b[?1049h" +
                "\x1b[?25l" +
                "\x1b[2J\x1b[H" +
                "\x1b[?1000h\x1b[?1002h\x1b[?1003h\x1b[?1006h" +
                "\x1b[16t\x1b[14t\x1b[18t");
        }
    }

    private void PrepareConsole()
    {
        if (_consolePrepared)
            return;

        _consolePrepared = true;
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.InputEncoding = Encoding.UTF8;
            IsInteractiveTerminal = !Console.IsOutputRedirected && !Console.IsInputRedirected;
        }
        catch
        {
            IsInteractiveTerminal = false;
        }

        if (OperatingSystem.IsWindows() && IsInteractiveTerminal)
        {
            EnableWindowsVirtualTerminal();
        }
        else if (!OperatingSystem.IsWindows() && IsInteractiveTerminal)
        {
            EnablePosixRawMode();
        }

    }

    /// <summary>
    /// Queries primary device attributes before entering the alternate screen.
    /// A missing response within one second is treated as unsupported.
    /// </summary>
    public bool ProbeSixelSupport()
    {
        PrepareConsole();
        if (!IsInteractiveTerminal)
            return false;

        WriteRaw("\x1b[c");
        using var stdin = Console.OpenStandardInput();
        byte[] buffer = new byte[1024];
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        while (System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds < 1)
        {
            if (OperatingSystem.IsWindows() && _useWin32ConsoleInput)
            {
                PumpWindowsConsoleInput();
            }
            else if (!OperatingSystem.IsWindows())
            {
                var descriptor = new PollDescriptor { FileDescriptor = 0, Events = 1 };
                int result = poll(ref descriptor, 1, 10);
                if (result < 0)
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
                if (result > 0 && (descriptor.ReturnedEvents & 1) != 0)
                    PumpConsoleInput(stdin, buffer);
            }

            if (_inputParser.SixelSupported is bool supported)
                return supported;

            Thread.Sleep(5);
        }

        return false;
    }

    public TerminalGeometry PollResize()
    {
        var current = _inputParser.Geometry;
        var probed = ProbeTerminalGeometry(current.PixelWidth, current.PixelHeight);

        if (probed.Columns != current.Columns ||
            probed.Rows != current.Rows ||
            Math.Abs(probed.PixelWidth - current.PixelWidth) > 2 ||
            Math.Abs(probed.PixelHeight - current.PixelHeight) > 2)
        {
            _inputParser.Geometry = probed;
            if (IsInteractiveTerminal)
            {
                // Request fresh pixel dimensions from terminal emulator
                WriteRaw("\x1b[16t\x1b[14t");
            }
        }

        return _inputParser.Geometry;
    }

    public TerminalGeometry ProbeTerminalGeometry(int fallbackPixelWidth = 1280, int fallbackPixelHeight = 720)
    {
        if (!IsInteractiveTerminal)
        {
            int headlessW = fallbackPixelWidth > 0 ? fallbackPixelWidth : 1280;
            int headlessH = fallbackPixelHeight > 0 ? fallbackPixelHeight : 720;
            int headlessCols = Math.Max(40, headlessW / 10);
            int headlessRows = Math.Max(15, headlessH / 20);
            return new TerminalGeometry(headlessCols, headlessRows, headlessW, headlessH);
        }

        int cols = 120;
        int rows = 40;

        try
        {
            if (Console.WindowWidth > 0 && Console.WindowHeight > 0)
            {
                cols = Console.WindowWidth;
                rows = Console.WindowHeight;
            }
        }
        catch
        {
            // Headless or redirected console fallback
        }

        double currentCellW = _inputParser.Geometry.Columns > 0 ? _inputParser.Geometry.CellWidth : 10.0;
        double currentCellH = _inputParser.Geometry.Rows > 0 ? _inputParser.Geometry.CellHeight : 20.0;
        if (currentCellW <= 1) currentCellW = 10.0;
        if (currentCellH <= 1) currentCellH = 20.0;

        int pxWidth = (int)Math.Round(cols * currentCellW);
        int pxHeight = (int)Math.Round(rows * currentCellH);

        if (OperatingSystem.IsWindows() && IsInteractiveTerminal)
        {
            IntPtr hwnd = GetConsoleWindow();
            if (hwnd != IntPtr.Zero && GetClientRect(hwnd, out RECT rect))
            {
                int clientW = rect.Right - rect.Left;
                int clientH = rect.Bottom - rect.Top;
                if (clientW >= 160 && clientH >= 100)
                {
                    pxWidth = clientW;
                    pxHeight = clientH;
                }
            }
        }
        else if (!OperatingSystem.IsWindows() && IsInteractiveTerminal)
        {
            if (TryGetPosixWindowSize(out int uCols, out int uRows, out int uPxW, out int uPxH))
            {
                if (uCols > 0 && uRows > 0)
                {
                    cols = uCols;
                    rows = uRows;
                }
                if (uPxW >= 160 && uPxH >= 100)
                {
                    pxWidth = uPxW;
                    pxHeight = uPxH;
                }
            }
        }

        if (pxWidth <= 0) pxWidth = fallbackPixelWidth;
        if (pxHeight <= 0) pxHeight = fallbackPixelHeight;

        return new TerminalGeometry(cols, rows, pxWidth, pxHeight);
    }

    public void WriteClipboardOsc52(string text)
    {
        string base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(text ?? string.Empty));
        WriteRaw($"\x1b]52;c;{base64}\x07");
    }

    public string WindowTitle { get; private set; } = string.Empty;

    public void SetWindowTitle(string? title)
    {
        string sanitized = (title ?? string.Empty)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal)
            .Replace("\x07", string.Empty, StringComparison.Ordinal)
            .Replace("\x1b", string.Empty, StringComparison.Ordinal);

        if (string.Equals(WindowTitle, sanitized, StringComparison.Ordinal))
            return;

        WindowTitle = sanitized;

        if (!string.IsNullOrWhiteSpace(sanitized))
        {
            if (IsInteractiveTerminal)
            {
                try
                {
                    Console.Title = sanitized;
                }
                catch
                {
                    // Ignore when Console.Title is unsupported on current host
                }
            }

            WriteRaw($"\x1b]0;{sanitized}\x07");
        }
    }

    public void WriteRaw(string sequence)
    {
        if (string.IsNullOrEmpty(sequence))
            return;

        byte[] bytes = Encoding.UTF8.GetBytes(sequence);
        _stdout.Write(bytes, 0, bytes.Length);
        _stdout.Flush();
    }

    public Stream OutputStream => _stdout;

    /// <summary>
    /// Ensures raw console input mode is active (disabling line buffering and character echo).
    /// Call after subscribing to Console.CancelKeyPress, which can reset console flags on Windows.
    /// </summary>
    public void EnsureRawInputMode()
    {
        if (!IsInteractiveTerminal)
            return;

        if (OperatingSystem.IsWindows())
        {
            ApplyWindowsRawModes();
        }
    }

    /// <summary>
    /// Waits efficiently for console input events without spinning CPU or suffering 15.6ms timer sleep latency.
    /// </summary>
    public void WaitForInput(int timeoutMs = 8)
    {
        if (OperatingSystem.IsWindows() && _useWin32ConsoleInput)
        {
            IntPtr hIn = GetStdHandle(STD_INPUT_HANDLE);
            if (hIn != IntPtr.Zero)
            {
                _ = WaitForSingleObject(hIn, (uint)Math.Max(1, timeoutMs));
                return;
            }
        }

        Thread.Sleep(Math.Clamp(timeoutMs, 1, 8));
    }

    /// <summary>
    /// Reads available console input events without echoing or line buffering and feeds them to <see cref="InputParser"/>.
    /// Returns true if any input events were read.
    /// </summary>
    public bool PumpConsoleInput(Stream? fallbackStdin, byte[] fallbackBuffer)
    {
        if (OperatingSystem.IsWindows() && _useWin32ConsoleInput)
        {
            return PumpWindowsConsoleInput();
        }

        if (fallbackStdin is null)
            return false;

        int bytesRead = fallbackStdin.Read(fallbackBuffer, 0, fallbackBuffer.Length);
        if (bytesRead <= 0)
            return false;

        string chunk = Encoding.UTF8.GetString(fallbackBuffer, 0, bytesRead);
        _inputParser.Feed(chunk.AsSpan());
        return true;
    }

    private bool PumpWindowsConsoleInput()
    {
        IntPtr hIn = GetStdHandle(STD_INPUT_HANDLE);
        if (!GetNumberOfConsoleInputEvents(hIn, out uint numEvents) || numEvents == 0)
            return false;

        uint toRead = Math.Min(numEvents, 128u);
        Span<INPUT_RECORD> records = stackalloc INPUT_RECORD[(int)toRead];
        if (!ReadConsoleInputW(hIn, ref MemoryMarshal.GetReference(records), toRead, out uint eventsRead) || eventsRead == 0)
            return false;

        Span<char> charBuf = stackalloc char[(int)eventsRead * 2];
        int charLen = 0;

        for (int i = 0; i < (int)eventsRead; i++)
        {
            ref readonly var rec = ref records[i];
            switch (rec.EventType)
            {
                case KEY_EVENT:
                {
                    ref readonly var ke = ref rec.Event.KeyEvent;
                    if (ke.bKeyDown == 0)
                        break;

                    int repeat = Math.Max(1, (int)ke.wRepeatCount);
                    if (ke.UnicodeChar != '\0')
                    {
                        for (int r = 0; r < repeat; r++)
                        {
                            if (charLen >= charBuf.Length)
                            {
                                _inputParser.Feed(charBuf[..charLen]);
                                charLen = 0;
                            }
                            charBuf[charLen++] = ke.UnicodeChar;
                        }
                    }
                    else
                    {
                        if (charLen > 0)
                        {
                            _inputParser.Feed(charBuf[..charLen]);
                            charLen = 0;
                        }
                        DispatchWin32VirtualKey(ke);
                    }
                    break;
                }

                case MOUSE_EVENT:
                {
                    if (charLen > 0)
                    {
                        _inputParser.Feed(charBuf[..charLen]);
                        charLen = 0;
                    }

                    // If the terminal is delivering VT SGR mouse sequences via KEY_EVENT, skip duplicate Win32 MOUSE_EVENT
                    if (!_inputParser.VtMouseReceived)
                    {
                        DispatchWin32MouseEvent(rec.Event.MouseEvent);
                    }
                    break;
                }

                case WINDOW_BUFFER_SIZE_EVENT:
                {
                    if (charLen > 0)
                    {
                        _inputParser.Feed(charBuf[..charLen]);
                        charLen = 0;
                    }

                    var resized = ProbeTerminalGeometry(_inputParser.Geometry.PixelWidth, _inputParser.Geometry.PixelHeight);
                    if (resized != _inputParser.Geometry)
                    {
                        _inputParser.UpdateGeometryAndNotify(resized);
                    }
                    break;
                }
            }
        }

        if (charLen > 0)
        {
            _inputParser.Feed(charBuf[..charLen]);
        }

        return true;
    }

    private void DispatchWin32VirtualKey(KEY_EVENT_RECORD ke)
    {
        const uint SHIFT_PRESSED = 0x0010;
        const uint LEFT_ALT_PRESSED = 0x0002;
        const uint RIGHT_ALT_PRESSED = 0x0001;
        const uint LEFT_CTRL_PRESSED = 0x0008;
        const uint RIGHT_CTRL_PRESSED = 0x0004;

        bool shift = (ke.dwControlKeyState & SHIFT_PRESSED) != 0;
        bool alt = (ke.dwControlKeyState & (LEFT_ALT_PRESSED | RIGHT_ALT_PRESSED)) != 0;
        bool ctrl = (ke.dwControlKeyState & (LEFT_CTRL_PRESSED | RIGHT_CTRL_PRESSED)) != 0;

        ConsoleKey? mapped = ke.wVirtualKeyCode switch
        {
            0x08 => ConsoleKey.Backspace,
            0x09 => ConsoleKey.Tab,
            0x0D => ConsoleKey.Enter,
            0x1B => ConsoleKey.Escape,
            0x20 => ConsoleKey.Spacebar,
            0x21 => ConsoleKey.PageUp,
            0x22 => ConsoleKey.PageDown,
            0x23 => ConsoleKey.End,
            0x24 => ConsoleKey.Home,
            0x25 => ConsoleKey.LeftArrow,
            0x26 => ConsoleKey.UpArrow,
            0x27 => ConsoleKey.RightArrow,
            0x28 => ConsoleKey.DownArrow,
            0x2E => ConsoleKey.Delete,
            >= 0x70 and <= 0x7B => (ConsoleKey)((int)ConsoleKey.F1 + (ke.wVirtualKeyCode - 0x70)),
            _ => null
        };

        if (mapped.HasValue)
        {
            _inputParser.EmitDirectKey(mapped.Value, null, shift, alt, ctrl);
        }
    }

    private void DispatchWin32MouseEvent(MOUSE_EVENT_RECORD me)
    {
        const uint MOUSE_MOVED = 0x0001;
        const uint DOUBLE_CLICK = 0x0002;
        const uint MOUSE_WHEELED = 0x0004;
        const uint MOUSE_HWHEELED = 0x0008;

        var geo = _inputParser.Geometry;
        float px = (float)((me.dwMousePosition.X + 0.5) * geo.CellWidth);
        float py = (float)((me.dwMousePosition.Y + 0.5) * geo.CellHeight);

        const uint SHIFT_PRESSED = 0x0010;
        const uint LEFT_ALT_PRESSED = 0x0002;
        const uint RIGHT_ALT_PRESSED = 0x0001;
        const uint LEFT_CTRL_PRESSED = 0x0008;
        const uint RIGHT_CTRL_PRESSED = 0x0004;

        bool shift = (me.dwControlKeyState & SHIFT_PRESSED) != 0;
        bool alt = (me.dwControlKeyState & (LEFT_ALT_PRESSED | RIGHT_ALT_PRESSED)) != 0;
        bool ctrl = (me.dwControlKeyState & (LEFT_CTRL_PRESSED | RIGHT_CTRL_PRESSED)) != 0;

        if ((me.dwEventFlags & MOUSE_WHEELED) != 0)
        {
            short wheelDelta = (short)(me.dwButtonState >> 16);
            var action = wheelDelta > 0 ? TerminalPointerAction.WheelUp : TerminalPointerAction.WheelDown;
            _inputParser.EmitDirectPointer(new TerminalPointerEventArgs
            {
                Action = action,
                Button = TerminalMouseButton.None,
                PixelX = px,
                PixelY = py,
                Shift = shift,
                Alt = alt,
                Ctrl = ctrl,
                WheelDelta = wheelDelta > 0 ? 1f : -1f
            });
            return;
        }

        if ((me.dwEventFlags & MOUSE_HWHEELED) != 0)
        {
            short wheelDelta = (short)(me.dwButtonState >> 16);
            var action = wheelDelta < 0 ? TerminalPointerAction.WheelLeft : TerminalPointerAction.WheelRight;
            _inputParser.EmitDirectPointer(new TerminalPointerEventArgs
            {
                Action = action,
                Button = TerminalMouseButton.None,
                PixelX = px,
                PixelY = py,
                Shift = shift,
                Alt = alt,
                Ctrl = ctrl,
                WheelDelta = wheelDelta < 0 ? 1f : -1f
            });
            return;
        }

        uint buttons = me.dwButtonState & 0x07;
        bool isMove = (me.dwEventFlags & MOUSE_MOVED) != 0;

        if (isMove)
        {
            var btn = (buttons & 1) != 0 ? TerminalMouseButton.Left
                : (buttons & 2) != 0 ? TerminalMouseButton.Right
                : (buttons & 4) != 0 ? TerminalMouseButton.Middle
                : TerminalMouseButton.None;

            _inputParser.EmitDirectPointer(new TerminalPointerEventArgs
            {
                Action = btn != TerminalMouseButton.None ? TerminalPointerAction.Dragged : TerminalPointerAction.Moved,
                Button = btn,
                PixelX = px,
                PixelY = py,
                Shift = shift,
                Alt = alt,
                Ctrl = ctrl
            });
            _previousWin32MouseButtons = buttons;
            return;
        }

        uint changed = buttons ^ _previousWin32MouseButtons;
        _previousWin32MouseButtons = buttons;
        if (changed == 0)
            return;

        bool pressed = (buttons & changed) != 0;
        var activeBtn = (changed & 1) != 0 ? TerminalMouseButton.Left
            : (changed & 2) != 0 ? TerminalMouseButton.Right
            : TerminalMouseButton.Middle;

        _inputParser.EmitDirectPointer(new TerminalPointerEventArgs
        {
            Action = pressed ? TerminalPointerAction.Pressed : TerminalPointerAction.Released,
            Button = activeBtn,
            PixelX = px,
            PixelY = py,
            Shift = shift,
            Alt = alt,
            Ctrl = ctrl,
            ClickCount = (me.dwEventFlags & DOUBLE_CLICK) != 0 ? 2 : 1
        });
    }

    private void EnableWindowsVirtualTerminal()
    {
        try
        {
            IntPtr hIn = GetStdHandle(STD_INPUT_HANDLE);
            IntPtr hOut = GetStdHandle(STD_OUTPUT_HANDLE);

            if (GetConsoleMode(hIn, out _originalInMode) && GetConsoleMode(hOut, out _originalOutMode))
            {
                _consoleModesSaved = true;
                _useWin32ConsoleInput = true;
                ApplyWindowsRawModes();
            }
        }
        catch
        {
            // Ignore when running inside non-standard console handles
        }
    }

    private void ApplyWindowsRawModes()
    {
        try
        {
            IntPtr hIn = GetStdHandle(STD_INPUT_HANDLE);
            IntPtr hOut = GetStdHandle(STD_OUTPUT_HANDLE);

            // CRITICAL: Clear ENABLE_LINE_INPUT (0x0002) and ENABLE_ECHO_INPUT (0x0004)
            // so mouse/keyboard VT sequences are never echoed onto the terminal screen
            // and input reads return immediately without waiting for Enter.
            uint newInMode = (_originalInMode
                              & ~ENABLE_LINE_INPUT
                              & ~ENABLE_ECHO_INPUT
                              & ~ENABLE_PROCESSED_INPUT
                              & ~ENABLE_QUICK_EDIT_MODE
                              & ~ENABLE_INSERT_MODE)
                             | ENABLE_EXTENDED_FLAGS
                             | ENABLE_WINDOW_INPUT
                             | ENABLE_MOUSE_INPUT
                             | ENABLE_VIRTUAL_TERMINAL_INPUT;
            SetConsoleMode(hIn, newInMode);

            uint newOutMode = _originalOutMode
                              | ENABLE_PROCESSED_OUTPUT
                              | ENABLE_VIRTUAL_TERMINAL_PROCESSING
                              | DISABLE_NEWLINE_AUTO_RETURN;
            SetConsoleMode(hOut, newOutMode);
        }
        catch
        {
        }
    }

    private static void EnablePosixRawMode()
    {
        try
        {
            using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "/bin/stty",
                Arguments = "-icanon -echo min 1 time 0",
                UseShellExecute = false,
                RedirectStandardInput = false,
                CreateNoWindow = true
            });
            proc?.WaitForExit(500);
        }
        catch
        {
        }
    }

    private static void RestorePosixRawMode()
    {
        try
        {
            using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "/bin/stty",
                Arguments = "sane",
                UseShellExecute = false,
                RedirectStandardInput = false,
                CreateNoWindow = true
            });
            proc?.WaitForExit(500);
        }
        catch
        {
        }
    }

    private static bool TryGetPosixWindowSize(out int cols, out int rows, out int pxW, out int pxH)
    {
        cols = 0;
        rows = 0;
        pxW = 0;
        pxH = 0;
        try
        {
            ulong request = OperatingSystem.IsMacOS() ? 0x40087468UL : 0x5413UL; // TIOCGWINSZ
            if (ioctl(0, request, out WinSize ws) == 0)
            {
                cols = ws.Col;
                rows = ws.Row;
                pxW = ws.XPixel;
                pxH = ws.YPixel;
                return true;
            }
        }
        catch
        {
        }
        return false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_initialized && IsInteractiveTerminal)
        {
            try
            {
                WriteRaw(
                    "\x1b[?1016l\x1b[?1006l\x1b[?1003l\x1b[?1002l\x1b[?1000l" +
                    "\x1b[?25h" +
                    "\x1b[?1049l");
            }
            catch
            {
            }
        }

        if (_consoleModesSaved && OperatingSystem.IsWindows())
        {
            try
            {
                SetConsoleMode(GetStdHandle(STD_INPUT_HANDLE), _originalInMode);
                SetConsoleMode(GetStdHandle(STD_OUTPUT_HANDLE), _originalOutMode);
            }
            catch
            {
            }
        }
        else if (!OperatingSystem.IsWindows() && _consolePrepared && IsInteractiveTerminal)
        {
            RestorePosixRawMode();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollDescriptor
    {
        public int FileDescriptor;
        public short Events;
        public short ReturnedEvents;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int poll(ref PollDescriptor descriptors, nuint count, int timeout);

    [StructLayout(LayoutKind.Sequential)]
    private struct COORD
    {
        public short X;
        public short Y;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUT_RECORD
    {
        [FieldOffset(0)]
        public ushort EventType;

        [FieldOffset(4)]
        public EVENT_UNION Event;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct EVENT_UNION
    {
        [FieldOffset(0)]
        public KEY_EVENT_RECORD KeyEvent;

        [FieldOffset(0)]
        public MOUSE_EVENT_RECORD MouseEvent;

        [FieldOffset(0)]
        public WINDOW_BUFFER_SIZE_RECORD WindowBufferSizeEvent;
    }

    [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode)]
    private struct KEY_EVENT_RECORD
    {
        [FieldOffset(0)]
        public int bKeyDown;

        [FieldOffset(4)]
        public ushort wRepeatCount;

        [FieldOffset(6)]
        public ushort wVirtualKeyCode;

        [FieldOffset(8)]
        public ushort wVirtualScanCode;

        [FieldOffset(10)]
        public char UnicodeChar;

        [FieldOffset(12)]
        public uint dwControlKeyState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSE_EVENT_RECORD
    {
        public COORD dwMousePosition;
        public uint dwButtonState;
        public uint dwControlKeyState;
        public uint dwEventFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOW_BUFFER_SIZE_RECORD
    {
        public COORD dwSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinSize
    {
        public ushort Row;
        public ushort Col;
        public ushort XPixel;
        public ushort YPixel;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNumberOfConsoleInputEvents(IntPtr hConsoleInput, out uint lpcNumberOfEvents);

    [DllImport("kernel32.dll", EntryPoint = "ReadConsoleInputW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ReadConsoleInputW(
        IntPtr hConsoleInput,
        ref INPUT_RECORD lpBuffer,
        uint nLength,
        out uint lpNumberOfEventsRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("libc", SetLastError = true)]
    private static extern int ioctl(int fd, ulong request, out WinSize ws);
}
