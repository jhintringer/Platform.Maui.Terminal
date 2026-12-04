using System.Collections;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using Platform.Maui.Terminal.Compositor;
using Platform.Maui.Terminal.Terminal;
using SkiaSharp;

namespace Platform.Maui.Terminal.Handlers;

/// <summary>
/// Interactive single-line Entry and multi-line Editor view with full keyboard input,
/// mouse click caret positioning, selection, password masking, and placeholder rendering.
/// </summary>
public sealed class TerminalTextInputView : TerminalView
{
    private string _text = string.Empty;
    private int _cursorPosition;
    private int _selectionLength;
    private float _horizontalScrollOffset;

    public bool IsMultiLine { get; set; }
    public string Placeholder { get; set; } = string.Empty;
    public SKColor TextColor { get; set; } = new(248, 250, 252);
    public SKColor PlaceholderColor { get; set; } = new(148, 163, 184);
    public float FontSize { get; set; } = 14f;
    public bool IsPassword { get; set; }
    public bool IsReadOnly { get; set; }
    public int MaxLength { get; set; } = int.MaxValue;

    public Action<string>? OnTextChanged { get; set; }
    public Action<int>? OnCursorPositionChanged { get; set; }
    public Action<int>? OnSelectionLengthChanged { get; set; }
    public Action? OnCompleted { get; set; }

    public string Text
    {
        get => _text;
        set
        {
            string normalized = value ?? string.Empty;
            if (MaxLength > 0 && normalized.Length > MaxLength)
                normalized = normalized[..MaxLength];

            if (_text != normalized)
            {
                _text = normalized;
                _cursorPosition = Math.Clamp(_cursorPosition, 0, _text.Length);
                Invalidate();
            }
        }
    }

    public int CursorPosition
    {
        get => _cursorPosition;
        set
        {
            int clamped = Math.Clamp(value, 0, _text.Length);
            if (_cursorPosition != clamped)
            {
                _cursorPosition = clamped;
                Invalidate();
            }
        }
    }

    public int SelectionLength
    {
        get => _selectionLength;
        set
        {
            _selectionLength = Math.Clamp(value, 0, Math.Max(0, _text.Length - _cursorPosition));
            Invalidate();
        }
    }

    public TerminalTextInputView()
    {
        IsFocusable = true;
    }

    private string GetDisplayText() =>
        IsPassword && !string.IsNullOrEmpty(_text) ? new string('●', _text.Length) : _text;

    protected override Size MeasureContent(double widthConstraint, double heightConstraint)
    {
        double w = double.IsInfinity(widthConstraint) ? 200 : Math.Min(widthConstraint, 240);
        double h = IsMultiLine ? Math.Max(72, FontSize * 4.5) : Math.Max(36, FontSize * 2.2);
        return new Size(w, h);
    }

    protected override void OnDraw(SKCanvas canvas, SKRect bounds)
    {
        var boxRect = new SKRect(1f, 1f, Math.Max(2f, bounds.Width - 1f), Math.Max(2f, bounds.Height - 1f));
        var bg = BackgroundColor is { Alpha: > 0 } c ? c : new SKColor(30, 41, 59);

        using (var bgPaint = new SKPaint { Color = bg, IsAntialias = true, Style = SKPaintStyle.Fill })
        {
            canvas.DrawRoundRect(boxRect, 6f, 6f, bgPaint);
        }

        using (var borderPaint = new SKPaint
        {
            Color = IsFocused ? new SKColor(56, 189, 248) : (IsHovered ? new SKColor(100, 116, 139) : new SKColor(71, 85, 105)),
            StrokeWidth = IsFocused ? 2f : 1f,
            IsAntialias = true,
            Style = SKPaintStyle.Stroke
        })
        {
            canvas.DrawRoundRect(boxRect, 6f, 6f, borderPaint);
        }

        using var font = new SKFont(SKTypeface.Default, FontSize);
        font.GetFontMetrics(out var metrics);
        float padX = 10f;
        float textAreaWidth = Math.Max(10f, bounds.Width - padX * 2f);
        float baselineY = IsMultiLine
            ? 10f - metrics.Ascent
            : bounds.Height / 2f - (metrics.Ascent + metrics.Descent) / 2f;

        canvas.Save();
        canvas.ClipRect(new SKRect(padX - 2f, 3f, bounds.Width - padX + 2f, bounds.Height - 3f));

        string display = GetDisplayText();
        if (string.IsNullOrEmpty(display) && !string.IsNullOrEmpty(Placeholder))
        {
            using var phPaint = new SKPaint { Color = PlaceholderColor, IsAntialias = true };
            canvas.DrawText(Placeholder, padX, baselineY, SKTextAlign.Left, font, phPaint);
        }

        string beforeCaret = _cursorPosition <= display.Length ? display[.._cursorPosition] : display;
        float caretOffset = font.MeasureText(beforeCaret);

        if (caretOffset - _horizontalScrollOffset > textAreaWidth - 8f)
            _horizontalScrollOffset = caretOffset - (textAreaWidth - 8f);
        else if (caretOffset - _horizontalScrollOffset < 0f)
            _horizontalScrollOffset = Math.Max(0f, caretOffset);

        float drawX = padX - _horizontalScrollOffset;

        if (IsFocused && _selectionLength > 0 && _cursorPosition + _selectionLength <= display.Length)
        {
            float selW = font.MeasureText(display.Substring(_cursorPosition, _selectionLength));
            using var selPaint = new SKPaint { Color = new SKColor(56, 189, 248, 95), IsAntialias = true };
            canvas.DrawRect(new SKRect(drawX + caretOffset, 6f, drawX + caretOffset + selW, bounds.Height - 6f), selPaint);
        }

        if (!string.IsNullOrEmpty(display))
        {
            using var textPaint = new SKPaint
            {
                Color = IsEnabled ? TextColor : TextColor.WithAlpha(128),
                IsAntialias = true
            };
            if (IsMultiLine)
            {
                string[] lines = display.Replace("\r\n", "\n").Split('\n');
                float lineStep = Math.Max(FontSize * 1.38f, (metrics.Descent - metrics.Ascent) + 3f);
                for (int i = 0; i < lines.Length; i++)
                {
                    float lineY = baselineY + i * lineStep;
                    if (lineY - FontSize > bounds.Height)
                        break;
                    canvas.DrawText(lines[i], padX, lineY, SKTextAlign.Left, font, textPaint);
                }
            }
            else
            {
                canvas.DrawText(display, drawX, baselineY, SKTextAlign.Left, font, textPaint);
            }
        }

        if (IsFocused && !IsReadOnly)
        {
            float caretX = drawX + caretOffset;
            using var caretPaint = new SKPaint
            {
                Color = new SKColor(56, 189, 248),
                StrokeWidth = 2f,
                IsAntialias = true
            };
            float topY = IsMultiLine ? 8f : 7f;
            float botY = IsMultiLine ? Math.Min(bounds.Height - 8f, topY + FontSize * 1.4f) : bounds.Height - 7f;
            canvas.DrawLine(caretX, topY, caretX, botY, caretPaint);
        }

        canvas.Restore();
    }

    private int _dragAnchorIndex;

    public override bool OnPointerEvent(TerminalPointerEventArgs e)
    {
        if (!IsEnabled)
            return false;

        if (e.Action is TerminalPointerAction.Pressed or TerminalPointerAction.Dragged && e.Button == TerminalMouseButton.Left)
        {
            using var font = new SKFont(SKTypeface.Default, FontSize);
            string display = GetDisplayText();
            float targetX = e.PixelX - 10f + _horizontalScrollOffset;
            int bestIdx = 0;
            float bestDist = float.MaxValue;

            for (int i = 0; i <= display.Length; i++)
            {
                float w = font.MeasureText(display[..i]);
                float dist = Math.Abs(w - targetX);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestIdx = i;
                }
            }

            if (e.Action == TerminalPointerAction.Pressed)
            {
                _dragAnchorIndex = bestIdx;
                _selectionLength = 0;
                CursorPosition = bestIdx;
                OnCursorPositionChanged?.Invoke(_cursorPosition);
            }
            else
            {
                int start = Math.Min(_dragAnchorIndex, bestIdx);
                int len = Math.Abs(bestIdx - _dragAnchorIndex);
                _cursorPosition = start;
                _selectionLength = len;
                OnCursorPositionChanged?.Invoke(_cursorPosition);
                OnSelectionLengthChanged?.Invoke(_selectionLength);
            }

            Invalidate();
            return true;
        }
        return false;
    }

    public override bool OnKeyEvent(TerminalKeyEventArgs e)
    {
        if (!IsEnabled || IsReadOnly)
            return false;

        switch (e.Key)
        {
            case ConsoleKey.LeftArrow:
                _selectionLength = 0;
                CursorPosition = Math.Max(0, _cursorPosition - 1);
                OnCursorPositionChanged?.Invoke(_cursorPosition);
                return true;

            case ConsoleKey.RightArrow:
                _selectionLength = 0;
                CursorPosition = Math.Min(_text.Length, _cursorPosition + 1);
                OnCursorPositionChanged?.Invoke(_cursorPosition);
                return true;

            case ConsoleKey.Home:
                _selectionLength = 0;
                CursorPosition = 0;
                OnCursorPositionChanged?.Invoke(_cursorPosition);
                return true;

            case ConsoleKey.End:
                _selectionLength = 0;
                CursorPosition = _text.Length;
                OnCursorPositionChanged?.Invoke(_cursorPosition);
                return true;

            case ConsoleKey.Backspace:
                if (_selectionLength > 0)
                {
                    DeleteSelection();
                }
                else if (_cursorPosition > 0 && _text.Length > 0)
                {
                    _text = _text.Remove(_cursorPosition - 1, 1);
                    _cursorPosition--;
                    NotifyTextUpdated();
                }
                return true;

            case ConsoleKey.Delete:
                if (_selectionLength > 0)
                {
                    DeleteSelection();
                }
                else if (_cursorPosition < _text.Length)
                {
                    _text = _text.Remove(_cursorPosition, 1);
                    NotifyTextUpdated();
                }
                return true;

            case ConsoleKey.Enter:
                if (IsMultiLine)
                {
                    InsertString("\n");
                }
                else
                {
                    OnCompleted?.Invoke();
                }
                return true;

            case ConsoleKey.A when e.Ctrl:
                _cursorPosition = 0;
                _selectionLength = _text.Length;
                Invalidate();
                return true;

            case ConsoleKey.U when e.Ctrl:
                _text = string.Empty;
                _cursorPosition = 0;
                _selectionLength = 0;
                NotifyTextUpdated();
                return true;
        }

        if (e.IsTextInput && e.Character is char ch)
        {
            InsertString(ch.ToString());
            return true;
        }

        return false;
    }

    private void DeleteSelection()
    {
        if (_selectionLength <= 0 || _cursorPosition + _selectionLength > _text.Length)
            return;

        _text = _text.Remove(_cursorPosition, _selectionLength);
        _selectionLength = 0;
        NotifyTextUpdated();
    }

    private void InsertString(string input)
    {
        if (_selectionLength > 0)
            DeleteSelection();

        if (_text.Length + input.Length > MaxLength)
            return;

        _text = _text.Insert(_cursorPosition, input);
        _cursorPosition += input.Length;
        NotifyTextUpdated();
    }

    private void NotifyTextUpdated()
    {
        OnTextChanged?.Invoke(_text);
        OnCursorPositionChanged?.Invoke(_cursorPosition);
        Invalidate();
    }
}

public sealed class TerminalEntryHandler : TerminalViewHandler<IEntry, TerminalTextInputView>
{
    public static IPropertyMapper<IEntry, TerminalEntryHandler> Mapper =
        new PropertyMapper<IEntry, TerminalEntryHandler>(BaseTerminalViewMapper)
        {
            [nameof(IEntry.Text)] = MapText,
            [nameof(IEntry.Placeholder)] = MapPlaceholder,
            [nameof(IEntry.TextColor)] = MapTextColor,
            [nameof(IEntry.PlaceholderColor)] = MapPlaceholderColor,
            [nameof(IEntry.Font)] = MapFont,
            [nameof(IEntry.IsPassword)] = MapIsPassword,
            [nameof(IEntry.IsReadOnly)] = MapIsReadOnly,
            [nameof(IEntry.MaxLength)] = MapMaxLength,
            [nameof(IEntry.CursorPosition)] = MapCursorPosition,
            [nameof(IEntry.SelectionLength)] = MapSelectionLength
        };

    public TerminalEntryHandler() : base(Mapper)
    {
    }

    protected override TerminalTextInputView CreatePlatformView() => new() { IsMultiLine = false };

    protected override void ConnectHandler(TerminalTextInputView platformView)
    {
        base.ConnectHandler(platformView);
        platformView.OnTextChanged = text =>
        {
            if (VirtualView is not null && VirtualView.Text != text)
                VirtualView.Text = text;
        };
        platformView.OnCursorPositionChanged = pos =>
        {
            if (VirtualView is not null && VirtualView.CursorPosition != pos)
                VirtualView.CursorPosition = pos;
        };
        platformView.OnCompleted = () => VirtualView?.Completed();
    }

    protected override void DisconnectHandler(TerminalTextInputView platformView)
    {
        platformView.OnTextChanged = null;
        platformView.OnCursorPositionChanged = null;
        platformView.OnCompleted = null;
        base.DisconnectHandler(platformView);
    }

    public static void MapText(TerminalEntryHandler handler, IEntry entry) =>
        handler.PlatformView.Text = entry.Text ?? string.Empty;

    public static void MapPlaceholder(TerminalEntryHandler handler, IEntry entry)
    {
        handler.PlatformView.Placeholder = entry.Placeholder ?? string.Empty;
        handler.PlatformView.Invalidate();
    }

    public static void MapTextColor(TerminalEntryHandler handler, IEntry entry)
    {
        if (entry.TextColor is not null)
            handler.PlatformView.TextColor = TerminalView.ToSKColor(entry.TextColor);
        handler.PlatformView.Invalidate();
    }

    public static void MapPlaceholderColor(TerminalEntryHandler handler, IEntry entry)
    {
        if (entry.PlaceholderColor is not null)
            handler.PlatformView.PlaceholderColor = TerminalView.ToSKColor(entry.PlaceholderColor);
        handler.PlatformView.Invalidate();
    }

    public static void MapFont(TerminalEntryHandler handler, IEntry entry)
    {
        if (entry.Font.Size > 0)
            handler.PlatformView.FontSize = (float)entry.Font.Size;
        handler.PlatformView.InvalidateLayout();
    }

    public static void MapIsPassword(TerminalEntryHandler handler, IEntry entry)
    {
        handler.PlatformView.IsPassword = entry.IsPassword;
        handler.PlatformView.Invalidate();
    }

    public static void MapIsReadOnly(TerminalEntryHandler handler, IEntry entry)
    {
        handler.PlatformView.IsReadOnly = entry.IsReadOnly;
        handler.PlatformView.Invalidate();
    }

    public static void MapMaxLength(TerminalEntryHandler handler, IEntry entry) =>
        handler.PlatformView.MaxLength = entry.MaxLength > 0 ? entry.MaxLength : int.MaxValue;

    public static void MapCursorPosition(TerminalEntryHandler handler, IEntry entry) =>
        handler.PlatformView.CursorPosition = entry.CursorPosition;

    public static void MapSelectionLength(TerminalEntryHandler handler, IEntry entry) =>
        handler.PlatformView.SelectionLength = entry.SelectionLength;
}

public sealed class TerminalEditorHandler : TerminalViewHandler<IEditor, TerminalTextInputView>
{
    public static IPropertyMapper<IEditor, TerminalEditorHandler> Mapper =
        new PropertyMapper<IEditor, TerminalEditorHandler>(BaseTerminalViewMapper)
        {
            [nameof(IEditor.Text)] = MapText,
            [nameof(IEditor.Placeholder)] = MapPlaceholder,
            [nameof(IEditor.TextColor)] = MapTextColor,
            [nameof(IEditor.Font)] = MapFont,
            [nameof(IEditor.IsReadOnly)] = MapIsReadOnly
        };

    public TerminalEditorHandler() : base(Mapper)
    {
    }

    protected override TerminalTextInputView CreatePlatformView() => new() { IsMultiLine = true };

    protected override void ConnectHandler(TerminalTextInputView platformView)
    {
        base.ConnectHandler(platformView);
        platformView.OnTextChanged = text =>
        {
            if (VirtualView is not null && VirtualView.Text != text)
                VirtualView.Text = text;
        };
        platformView.OnCompleted = () => VirtualView?.Completed();
    }

    public static void MapText(TerminalEditorHandler handler, IEditor editor) =>
        handler.PlatformView.Text = editor.Text ?? string.Empty;

    public static void MapPlaceholder(TerminalEditorHandler handler, IEditor editor)
    {
        handler.PlatformView.Placeholder = editor.Placeholder ?? string.Empty;
        handler.PlatformView.Invalidate();
    }

    public static void MapTextColor(TerminalEditorHandler handler, IEditor editor)
    {
        if (editor.TextColor is not null)
            handler.PlatformView.TextColor = TerminalView.ToSKColor(editor.TextColor);
        handler.PlatformView.Invalidate();
    }

    public static void MapFont(TerminalEditorHandler handler, IEditor editor)
    {
        if (editor.Font.Size > 0)
            handler.PlatformView.FontSize = (float)editor.Font.Size;
        handler.PlatformView.InvalidateLayout();
    }

    public static void MapIsReadOnly(TerminalEditorHandler handler, IEditor editor)
    {
        handler.PlatformView.IsReadOnly = editor.IsReadOnly;
        handler.PlatformView.Invalidate();
    }
}

/// <summary>
/// Interactive dropdown overlay for <see cref="TerminalPickerView"/> rendered on top of the compositor.
/// </summary>
internal sealed class TerminalPickerPopupOverlay : TerminalPopupOverlay
{
    private readonly TerminalPickerView _owner;
    private readonly IReadOnlyList<string> _items;
    private int _highlightedIndex;
    private float _scrollOffset;
    private SKRect _menuBounds;
    private const float RowHeight = 32f;

    public TerminalPickerPopupOverlay(TerminalPickerView owner, IReadOnlyList<string> items, int selectedIndex)
    {
        _owner = owner;
        _items = items;
        _highlightedIndex = Math.Clamp(selectedIndex, 0, Math.Max(0, items.Count - 1));
    }

    public override void Render(SKCanvas canvas, int viewportWidth, int viewportHeight)
    {
        using (var backdropPaint = new SKPaint { Color = new SKColor(2, 6, 23, 140) })
        {
            canvas.DrawRect(new SKRect(0, 0, viewportWidth, viewportHeight), backdropPaint);
        }

        var anchor = _owner.ScreenBounds;
        float menuW = Math.Max(180f, anchor.Width);
        float maxMenuH = Math.Min(260f, Math.Max(RowHeight, _items.Count * RowHeight + 8f));

        float left = Math.Clamp(anchor.Left, 8f, Math.Max(8f, viewportWidth - menuW - 8f));
        float top = anchor.Bottom + 4f;
        if (top + maxMenuH > viewportHeight - 8f)
        {
            top = Math.Max(8f, anchor.Top - maxMenuH - 4f);
        }

        _menuBounds = new SKRect(left, top, left + menuW, top + maxMenuH);

        using (var shadowPaint = new SKPaint { Color = new SKColor(0, 0, 0, 120), IsAntialias = true })
        {
            canvas.DrawRoundRect(new SKRect(left + 3, top + 4, left + menuW + 3, top + maxMenuH + 4), 8f, 8f, shadowPaint);
        }

        using (var panelPaint = new SKPaint { Color = new SKColor(15, 23, 42), IsAntialias = true })
        {
            canvas.DrawRoundRect(_menuBounds, 8f, 8f, panelPaint);
        }

        using (var borderPaint = new SKPaint
        {
            Color = new SKColor(99, 102, 241),
            StrokeWidth = 1.5f,
            IsAntialias = true,
            Style = SKPaintStyle.Stroke
        })
        {
            canvas.DrawRoundRect(_menuBounds, 8f, 8f, borderPaint);
        }

        canvas.Save();
        canvas.ClipRect(new SKRect(_menuBounds.Left + 2, _menuBounds.Top + 4, _menuBounds.Right - 2, _menuBounds.Bottom - 4));

        using var font = new SKFont(SKTypeface.Default, 14f);
        for (int i = 0; i < _items.Count; i++)
        {
            float rowTop = _menuBounds.Top + 4f + i * RowHeight - _scrollOffset;
            if (rowTop + RowHeight < _menuBounds.Top || rowTop > _menuBounds.Bottom)
                continue;

            var rowRect = new SKRect(_menuBounds.Left + 4f, rowTop, _menuBounds.Right - 4f, rowTop + RowHeight - 2f);
            bool isSelected = i == _owner.SelectedIndex;
            bool isHighlighted = i == _highlightedIndex;

            if (isHighlighted || isSelected)
            {
                using var hlPaint = new SKPaint
                {
                    Color = isHighlighted ? new SKColor(79, 70, 229) : new SKColor(51, 65, 85),
                    IsAntialias = true
                };
                canvas.DrawRoundRect(rowRect, 5f, 5f, hlPaint);
            }

            using var textPaint = new SKPaint
            {
                Color = isHighlighted || isSelected ? SKColors.White : new SKColor(226, 232, 240),
                IsAntialias = true
            };
            string prefix = isSelected ? "✓ " : "   ";
            canvas.DrawText(prefix + _items[i], rowRect.Left + 8f, rowRect.MidY + 5f, SKTextAlign.Left, font, textPaint);
        }

        canvas.Restore();
    }

    public override bool OnPointerEvent(TerminalPointerEventArgs e)
    {
        if (e.Action is TerminalPointerAction.WheelUp or TerminalPointerAction.WheelDown)
        {
            float maxScroll = Math.Max(0f, _items.Count * RowHeight - (_menuBounds.Height - 8f));
            _scrollOffset = Math.Clamp(_scrollOffset + (e.Action == TerminalPointerAction.WheelDown ? 28f : -28f), 0f, maxScroll);
            Compositor?.Invalidate();
            return true;
        }

        if (_menuBounds.Contains(e.PixelX, e.PixelY))
        {
            int idx = (int)((e.PixelY - (_menuBounds.Top + 4f) + _scrollOffset) / RowHeight);
            if (idx >= 0 && idx < _items.Count)
            {
                _highlightedIndex = idx;
                if (e.Action == TerminalPointerAction.Released || e.Action == TerminalPointerAction.Pressed)
                {
                    if (e.Action == TerminalPointerAction.Released)
                    {
                        _owner.CommitSelection(idx);
                        Dismiss();
                    }
                }
                Compositor?.Invalidate();
                return true;
            }
        }
        else if (e.Action == TerminalPointerAction.Pressed)
        {
            Dismiss();
            return true;
        }

        return true;
    }

    public override bool OnKeyEvent(TerminalKeyEventArgs e)
    {
        switch (e.Key)
        {
            case ConsoleKey.Escape:
                Dismiss();
                return true;

            case ConsoleKey.UpArrow:
                _highlightedIndex = Math.Max(0, _highlightedIndex - 1);
                EnsureHighlightedVisible();
                Compositor?.Invalidate();
                return true;

            case ConsoleKey.DownArrow:
                _highlightedIndex = Math.Min(Math.Max(0, _items.Count - 1), _highlightedIndex + 1);
                EnsureHighlightedVisible();
                Compositor?.Invalidate();
                return true;

            case ConsoleKey.Enter:
            case ConsoleKey.Spacebar:
                if (_highlightedIndex >= 0 && _highlightedIndex < _items.Count)
                    _owner.CommitSelection(_highlightedIndex);
                Dismiss();
                return true;
        }
        return true;
    }

    private void EnsureHighlightedVisible()
    {
        float visibleH = Math.Max(RowHeight, _menuBounds.Height - 8f);
        float top = _highlightedIndex * RowHeight;
        if (top < _scrollOffset)
            _scrollOffset = top;
        else if (top + RowHeight > _scrollOffset + visibleH)
            _scrollOffset = top + RowHeight - visibleH;
    }
}

/// <summary>
/// Interactive Picker view that displays a dropdown button and opens a <see cref="TerminalPickerPopupOverlay"/>.
/// </summary>
public sealed class TerminalPickerView : TerminalView
{
    public string Title { get; set; } = string.Empty;
    public List<string> Items { get; } = [];
    public int SelectedIndex { get; set; } = -1;
    public SKColor TextColor { get; set; } = new(248, 250, 252);
    public float FontSize { get; set; } = 14f;
    public Action<int>? OnSelectedIndexChanged { get; set; }

    public TerminalPickerView()
    {
        IsFocusable = true;
    }

    public void CommitSelection(int index)
    {
        if (index >= -1 && index < Items.Count && SelectedIndex != index)
        {
            SelectedIndex = index;
            OnSelectedIndexChanged?.Invoke(index);
            Invalidate();
        }
    }

    protected override Size MeasureContent(double widthConstraint, double heightConstraint)
    {
        double w = double.IsInfinity(widthConstraint) ? 200 : Math.Min(widthConstraint, 240);
        return new Size(w, 36);
    }

    protected override void OnDraw(SKCanvas canvas, SKRect bounds)
    {
        var rect = new SKRect(1f, 1f, Math.Max(2f, bounds.Width - 1f), Math.Max(2f, bounds.Height - 1f));
        var bg = BackgroundColor is { Alpha: > 0 } c ? c : new SKColor(30, 41, 59);

        using (var fillPaint = new SKPaint { Color = bg, IsAntialias = true })
        {
            canvas.DrawRoundRect(rect, 6f, 6f, fillPaint);
        }

        using (var borderPaint = new SKPaint
        {
            Color = IsHovered || IsFocused ? new SKColor(99, 102, 241) : new SKColor(71, 85, 105),
            StrokeWidth = IsFocused ? 2f : 1f,
            IsAntialias = true,
            Style = SKPaintStyle.Stroke
        })
        {
            canvas.DrawRoundRect(rect, 6f, 6f, borderPaint);
        }

        bool hasSelection = SelectedIndex >= 0 && SelectedIndex < Items.Count;
        string display = hasSelection ? Items[SelectedIndex] : (string.IsNullOrEmpty(Title) ? "Select..." : Title);

        using var font = new SKFont(SKTypeface.Default, FontSize);
        using var textPaint = new SKPaint
        {
            Color = hasSelection ? TextColor : new SKColor(148, 163, 184),
            IsAntialias = true
        };

        font.GetFontMetrics(out var m);
        float baselineY = bounds.Height / 2f - (m.Ascent + m.Descent) / 2f;
        canvas.DrawText(display, 10f, baselineY, SKTextAlign.Left, font, textPaint);

        using var arrowPaint = new SKPaint { Color = new SKColor(165, 180, 252), IsAntialias = true };
        canvas.DrawText("▼", bounds.Width - 18f, baselineY, SKTextAlign.Center, font, arrowPaint);
    }

    private void OpenDropdown()
    {
        if (Items.Count == 0 || Compositor is null)
            return;

        Compositor.PushOverlay(new TerminalPickerPopupOverlay(this, Items, SelectedIndex));
    }

    public override bool OnPointerEvent(TerminalPointerEventArgs e)
    {
        if (!IsEnabled)
            return false;

        if (e.Action == TerminalPointerAction.Pressed && e.Button == TerminalMouseButton.Left)
        {
            OpenDropdown();
            return true;
        }
        return false;
    }

    public override bool OnKeyEvent(TerminalKeyEventArgs e)
    {
        if (!IsEnabled)
            return false;

        if (e.Key is ConsoleKey.Enter or ConsoleKey.Spacebar or ConsoleKey.DownArrow)
        {
            OpenDropdown();
            return true;
        }
        return false;
    }
}

public sealed class TerminalPickerHandler : TerminalViewHandler<IPicker, TerminalPickerView>
{
    public static IPropertyMapper<IPicker, TerminalPickerHandler> Mapper =
        new PropertyMapper<IPicker, TerminalPickerHandler>(BaseTerminalViewMapper)
        {
            [nameof(IPicker.Title)] = MapTitle,
            [nameof(IPicker.SelectedIndex)] = MapSelectedIndex,
            [nameof(IPicker.TextColor)] = MapTextColor,
            [nameof(IPicker.Font)] = MapFont,
            [nameof(Picker.ItemsSource)] = MapItems
        };

    public TerminalPickerHandler() : base(Mapper)
    {
    }

    protected override TerminalPickerView CreatePlatformView() => new();

    protected override void ConnectHandler(TerminalPickerView platformView)
    {
        base.ConnectHandler(platformView);
        platformView.OnSelectedIndexChanged = idx =>
        {
            if (VirtualView is not null && VirtualView.SelectedIndex != idx)
                VirtualView.SelectedIndex = idx;
        };
        SyncItems();
    }

    public static void MapTitle(TerminalPickerHandler handler, IPicker picker)
    {
        handler.PlatformView.Title = picker.Title ?? string.Empty;
        handler.PlatformView.Invalidate();
    }

    public static void MapSelectedIndex(TerminalPickerHandler handler, IPicker picker)
    {
        handler.SyncItems();
        handler.PlatformView.SelectedIndex = picker.SelectedIndex;
        handler.PlatformView.Invalidate();
    }

    public static void MapTextColor(TerminalPickerHandler handler, IPicker picker)
    {
        if (picker.TextColor is not null)
            handler.PlatformView.TextColor = TerminalView.ToSKColor(picker.TextColor);
        handler.PlatformView.Invalidate();
    }

    public static void MapFont(TerminalPickerHandler handler, IPicker picker)
    {
        if (picker.Font.Size > 0)
            handler.PlatformView.FontSize = (float)picker.Font.Size;
        handler.PlatformView.InvalidateLayout();
    }

    public static void MapItems(TerminalPickerHandler handler, IPicker picker) =>
        handler.SyncItems();

    private void SyncItems()
    {
        if (VirtualView is null)
            return;

        PlatformView.Items.Clear();
        int count = VirtualView.GetCount();
        for (int i = 0; i < count; i++)
        {
            PlatformView.Items.Add(VirtualView.GetItem(i) ?? string.Empty);
        }
        PlatformView.SelectedIndex = VirtualView.SelectedIndex;
        PlatformView.Invalidate();
    }
}

/// <summary>
/// ScrollView platform container supporting mouse wheel scrolling, scrollbar thumb/track dragging,
/// direct content drag-to-scroll (panning), keyboard navigation, and viewport clipping.
/// </summary>
public sealed class TerminalScrollPlatformView : TerminalView
{
    private const float ScrollbarHitWidth = 18f;
    private float _scrollX;
    private float _scrollY;
    private Size _contentSize;
    private bool _isDraggingVerticalScrollbar;
    private bool _isDraggingHorizontalScrollbar;
    private bool _isDraggingContent;
    private float _dragStartX;
    private float _dragStartY;
    private float _dragStartScrollX;
    private float _dragStartScrollY;

    public ScrollOrientation Orientation { get; set; } = ScrollOrientation.Vertical;
    public Thickness Padding { get; set; }
    public Action<double, double>? OnScrolled { get; set; }

    public TerminalScrollPlatformView()
    {
        ClipChildrenToBounds = true;
        IsFocusable = true;
    }

    public Size ContentSize => _contentSize;
    public bool CanScrollVertically =>
        Orientation is ScrollOrientation.Vertical or ScrollOrientation.Both &&
        _contentSize.Height > Frame.Height + 1.0;
    public bool CanScrollHorizontally =>
        Orientation is ScrollOrientation.Horizontal or ScrollOrientation.Both &&
        _contentSize.Width > Frame.Width + 1.0;
    public bool CanScroll => CanScrollVertically || CanScrollHorizontally;

    public float ScrollX
    {
        get => _scrollX;
        set
        {
            float max = (float)Math.Max(0, _contentSize.Width - Frame.Width);
            float clamped = Math.Clamp(value, 0f, max);
            if (Math.Abs(_scrollX - clamped) > 0.1f)
            {
                _scrollX = clamped;
                ChildContentOffset = new SKPoint(-_scrollX, -_scrollY);
                OnScrolled?.Invoke(_scrollX, _scrollY);
                Invalidate();
            }
        }
    }

    public float ScrollY
    {
        get => _scrollY;
        set
        {
            float max = (float)Math.Max(0, _contentSize.Height - Frame.Height);
            float clamped = Math.Clamp(value, 0f, max);
            if (Math.Abs(_scrollY - clamped) > 0.1f)
            {
                _scrollY = clamped;
                ChildContentOffset = new SKPoint(-_scrollX, -_scrollY);
                OnScrolled?.Invoke(_scrollX, _scrollY);
                Invalidate();
            }
        }
    }

    public override bool HandlesInput => true;

    public void BeginContentDragFromScreen(float screenX, float screenY)
    {
        _isDraggingVerticalScrollbar = false;
        _isDraggingHorizontalScrollbar = false;
        _isDraggingContent = true;
        _dragStartX = screenX - ScreenBounds.Left;
        _dragStartY = screenY - ScreenBounds.Top;
        _dragStartScrollX = _scrollX;
        _dragStartScrollY = _scrollY;
    }

    protected override Size MeasureContent(double widthConstraint, double heightConstraint)
    {
        if (Children.Count == 0)
            return Size.Zero;

        double childWConstraint = Orientation is ScrollOrientation.Horizontal or ScrollOrientation.Both
            ? double.PositiveInfinity
            : Math.Max(0, widthConstraint - Padding.HorizontalThickness);

        double childHConstraint = Orientation is ScrollOrientation.Vertical or ScrollOrientation.Both
            ? double.PositiveInfinity
            : Math.Max(0, heightConstraint - Padding.VerticalThickness);

        var child = Children[0];
        var measured = child.VirtualView is not null
            ? child.VirtualView.Measure(childWConstraint, childHConstraint)
            : child.Measure(childWConstraint, childHConstraint);

        _contentSize = new Size(
            measured.Width + Padding.HorizontalThickness,
            measured.Height + Padding.VerticalThickness);

        double desiredW = double.IsInfinity(widthConstraint) ? _contentSize.Width : Math.Min(widthConstraint, _contentSize.Width);
        double desiredH = double.IsInfinity(heightConstraint) ? _contentSize.Height : Math.Min(heightConstraint, _contentSize.Height);
        return new Size(desiredW, desiredH);
    }

    protected override void ArrangeContent(Rect contentBounds)
    {
        if (Children.Count == 0)
            return;

        var child = Children[0];
        double childWConstraint = Orientation is ScrollOrientation.Horizontal or ScrollOrientation.Both
            ? double.PositiveInfinity
            : Math.Max(0, contentBounds.Width - Padding.HorizontalThickness);

        double childHConstraint = Orientation is ScrollOrientation.Vertical or ScrollOrientation.Both
            ? double.PositiveInfinity
            : Math.Max(0, contentBounds.Height - Padding.VerticalThickness);

        var measured = child.VirtualView is not null
            ? child.VirtualView.Measure(childWConstraint, childHConstraint)
            : child.Measure(childWConstraint, childHConstraint);

        double finalW = Math.Max(contentBounds.Width - Padding.HorizontalThickness, measured.Width);
        double finalH = Math.Max(contentBounds.Height - Padding.VerticalThickness, measured.Height);
        _contentSize = new Size(finalW + Padding.HorizontalThickness, finalH + Padding.VerticalThickness);

        var childRect = new Rect(Padding.Left, Padding.Top, finalW, finalH);
        ArrangeChild(child, childRect);

        // Re-clamp scroll offsets if viewport grew
        ScrollX = _scrollX;
        ScrollY = _scrollY;
    }

    protected override void OnDrawForeground(SKCanvas canvas, SKRect bounds)
    {
        base.OnDrawForeground(canvas, bounds);

        if (_contentSize.Height > bounds.Height + 2f && bounds.Height > 16f)
        {
            float trackHeight = bounds.Height - 8f;
            float ratio = bounds.Height / (float)_contentSize.Height;
            float thumbHeight = Math.Max(24f, trackHeight * ratio);
            float maxScroll = Math.Max(1f, (float)_contentSize.Height - bounds.Height);
            float thumbTop = 4f + (_scrollY / maxScroll) * Math.Max(0f, trackHeight - thumbHeight);

            using var trackPaint = new SKPaint { Color = new SKColor(15, 23, 42, 150), IsAntialias = true };
            canvas.DrawRoundRect(new SKRect(bounds.Width - 11f, 4f, bounds.Width - 3f, bounds.Height - 4f), 4f, 4f, trackPaint);

            using var thumbPaint = new SKPaint
            {
                Color = _isDraggingVerticalScrollbar
                    ? new SKColor(99, 102, 241)
                    : (_isDraggingContent ? new SKColor(56, 189, 248, 230) : new SKColor(148, 163, 184, 210)),
                IsAntialias = true
            };
            canvas.DrawRoundRect(new SKRect(bounds.Width - 11f, thumbTop, bounds.Width - 3f, thumbTop + thumbHeight), 4f, 4f, thumbPaint);
        }

        if (_contentSize.Width > bounds.Width + 2f && bounds.Width > 16f)
        {
            float trackWidth = bounds.Width - 8f;
            float ratio = bounds.Width / (float)_contentSize.Width;
            float thumbWidth = Math.Max(24f, trackWidth * ratio);
            float maxScroll = Math.Max(1f, (float)_contentSize.Width - bounds.Width);
            float thumbLeft = 4f + (_scrollX / maxScroll) * Math.Max(0f, trackWidth - thumbWidth);

            using var trackPaint = new SKPaint { Color = new SKColor(15, 23, 42, 150), IsAntialias = true };
            canvas.DrawRoundRect(new SKRect(4f, bounds.Height - 11f, bounds.Width - 4f, bounds.Height - 3f), 4f, 4f, trackPaint);

            using var thumbPaint = new SKPaint
            {
                Color = _isDraggingHorizontalScrollbar
                    ? new SKColor(99, 102, 241)
                    : (_isDraggingContent ? new SKColor(56, 189, 248, 230) : new SKColor(148, 163, 184, 210)),
                IsAntialias = true
            };
            canvas.DrawRoundRect(new SKRect(thumbLeft, bounds.Height - 11f, thumbLeft + thumbWidth, bounds.Height - 3f), 4f, 4f, thumbPaint);
        }
    }

    public override TerminalView? HitTest(float screenX, float screenY)
    {
        if (!IsVisible || !ScreenBounds.Contains(screenX, screenY))
            return null;

        // Check if clicking the right vertical scrollbar strip
        if (CanScrollVertically && screenX >= ScreenBounds.Right - ScrollbarHitWidth)
            return this;

        // Check if clicking the bottom horizontal scrollbar strip
        if (CanScrollHorizontally && screenY >= ScreenBounds.Bottom - ScrollbarHitWidth)
            return this;

        return base.HitTest(screenX, screenY);
    }

    public override bool OnPointerEvent(TerminalPointerEventArgs e)
    {
        if (e.Action == TerminalPointerAction.WheelDown)
        {
            if (Orientation == ScrollOrientation.Horizontal && !CanScrollVertically)
                ScrollX += 48f;
            else
                ScrollY += 48f;
            return true;
        }

        if (e.Action == TerminalPointerAction.WheelUp)
        {
            if (Orientation == ScrollOrientation.Horizontal && !CanScrollVertically)
                ScrollX -= 48f;
            else
                ScrollY -= 48f;
            return true;
        }

        if (e.Action == TerminalPointerAction.WheelRight)
        {
            ScrollX += 48f;
            return true;
        }

        if (e.Action == TerminalPointerAction.WheelLeft)
        {
            ScrollX -= 48f;
            return true;
        }

        if (e.Action == TerminalPointerAction.Pressed && e.Button == TerminalMouseButton.Left)
        {
            // 1. Vertical scrollbar strip click/drag
            if (CanScrollVertically && e.PixelX >= Frame.Width - ScrollbarHitWidth)
            {
                _isDraggingVerticalScrollbar = true;
                _isDraggingHorizontalScrollbar = false;
                _isDraggingContent = false;

                float trackHeight = Math.Max(1f, Frame.Height - 8f);
                float ratio = Frame.Height / (float)_contentSize.Height;
                float thumbHeight = Math.Max(24f, trackHeight * ratio);
                float maxScroll = Math.Max(1f, (float)_contentSize.Height - Frame.Height);
                float thumbSpace = Math.Max(1f, trackHeight - thumbHeight);
                float thumbTop = 4f + (_scrollY / maxScroll) * thumbSpace;

                // If user clicked the track outside the thumb, jump the thumb center to the clicked Y
                if (e.PixelY < thumbTop || e.PixelY > thumbTop + thumbHeight)
                {
                    float targetRatio = Math.Clamp((e.PixelY - 4f - thumbHeight / 2f) / thumbSpace, 0f, 1f);
                    ScrollY = targetRatio * maxScroll;
                }

                _dragStartY = e.PixelY;
                _dragStartScrollY = _scrollY;
                Invalidate();
                return true;
            }

            // 2. Horizontal scrollbar strip click/drag
            if (CanScrollHorizontally && e.PixelY >= Frame.Height - ScrollbarHitWidth)
            {
                _isDraggingHorizontalScrollbar = true;
                _isDraggingVerticalScrollbar = false;
                _isDraggingContent = false;

                float trackWidth = Math.Max(1f, Frame.Width - 8f);
                float ratio = Frame.Width / (float)_contentSize.Width;
                float thumbWidth = Math.Max(24f, trackWidth * ratio);
                float maxScroll = Math.Max(1f, (float)_contentSize.Width - Frame.Width);
                float thumbSpace = Math.Max(1f, trackWidth - thumbWidth);
                float thumbLeft = 4f + (_scrollX / maxScroll) * thumbSpace;

                if (e.PixelX < thumbLeft || e.PixelX > thumbLeft + thumbWidth)
                {
                    float targetRatio = Math.Clamp((e.PixelX - 4f - thumbWidth / 2f) / thumbSpace, 0f, 1f);
                    ScrollX = targetRatio * maxScroll;
                }

                _dragStartX = e.PixelX;
                _dragStartScrollX = _scrollX;
                Invalidate();
                return true;
            }

            // 3. Direct content drag-to-scroll (panning)
            if (CanScroll)
            {
                _isDraggingContent = true;
                _isDraggingVerticalScrollbar = false;
                _isDraggingHorizontalScrollbar = false;
                _dragStartX = e.PixelX;
                _dragStartY = e.PixelY;
                _dragStartScrollX = _scrollX;
                _dragStartScrollY = _scrollY;
                Invalidate();
                return true;
            }
        }

        if (e.Action is TerminalPointerAction.Dragged or TerminalPointerAction.Moved)
        {
            if (_isDraggingVerticalScrollbar)
            {
                float trackHeight = Math.Max(1f, Frame.Height - 8f);
                float ratio = Frame.Height / (float)Math.Max(1.0, _contentSize.Height);
                float thumbHeight = Math.Max(24f, trackHeight * ratio);
                float thumbSpace = Math.Max(1f, trackHeight - thumbHeight);
                float maxScroll = Math.Max(0f, (float)_contentSize.Height - Frame.Height);
                float deltaY = e.PixelY - _dragStartY;
                ScrollY = _dragStartScrollY + (deltaY / thumbSpace) * maxScroll;
                return true;
            }

            if (_isDraggingHorizontalScrollbar)
            {
                float trackWidth = Math.Max(1f, Frame.Width - 8f);
                float ratio = Frame.Width / (float)Math.Max(1.0, _contentSize.Width);
                float thumbWidth = Math.Max(24f, trackWidth * ratio);
                float thumbSpace = Math.Max(1f, trackWidth - thumbWidth);
                float maxScroll = Math.Max(0f, (float)_contentSize.Width - Frame.Width);
                float deltaX = e.PixelX - _dragStartX;
                ScrollX = _dragStartScrollX + (deltaX / thumbSpace) * maxScroll;
                return true;
            }

            if (_isDraggingContent && (e.Action == TerminalPointerAction.Dragged || e.Button != TerminalMouseButton.None))
            {
                if (CanScrollVertically)
                {
                    float deltaY = e.PixelY - _dragStartY;
                    ScrollY = _dragStartScrollY - deltaY;
                }
                if (CanScrollHorizontally)
                {
                    float deltaX = e.PixelX - _dragStartX;
                    ScrollX = _dragStartScrollX - deltaX;
                }
                return true;
            }
        }

        if (e.Action == TerminalPointerAction.Released)
        {
            if (_isDraggingVerticalScrollbar || _isDraggingHorizontalScrollbar || _isDraggingContent)
            {
                _isDraggingVerticalScrollbar = false;
                _isDraggingHorizontalScrollbar = false;
                _isDraggingContent = false;
                Invalidate();
                return true;
            }
        }

        return false;
    }

    public override bool OnKeyEvent(TerminalKeyEventArgs e)
    {
        switch (e.Key)
        {
            case ConsoleKey.DownArrow when CanScrollVertically:
                ScrollY += 36f;
                return true;
            case ConsoleKey.UpArrow when CanScrollVertically:
                ScrollY -= 36f;
                return true;
            case ConsoleKey.RightArrow when CanScrollHorizontally:
                ScrollX += 36f;
                return true;
            case ConsoleKey.LeftArrow when CanScrollHorizontally:
                ScrollX -= 36f;
                return true;
            case ConsoleKey.PageDown when CanScrollVertically:
                ScrollY += Math.Max(48f, Frame.Height * 0.8f);
                return true;
            case ConsoleKey.PageUp when CanScrollVertically:
                ScrollY -= Math.Max(48f, Frame.Height * 0.8f);
                return true;
            case ConsoleKey.Home when CanScrollVertically:
                ScrollY = 0f;
                return true;
            case ConsoleKey.End when CanScrollVertically:
                ScrollY = (float)Math.Max(0, _contentSize.Height - Frame.Height);
                return true;
        }
        return false;
    }
}

public sealed class TerminalScrollViewHandler : TerminalViewHandler<IScrollView, TerminalScrollPlatformView>
{
    public static IPropertyMapper<IScrollView, TerminalScrollViewHandler> Mapper =
        new PropertyMapper<IScrollView, TerminalScrollViewHandler>(BaseTerminalViewMapper)
        {
            [nameof(IScrollView.Content)] = MapContent,
            [nameof(IScrollView.Orientation)] = MapOrientation,
            [nameof(IPadding.Padding)] = MapPadding
        };

    public static CommandMapper<IScrollView, TerminalScrollViewHandler> CommandMapper =
        new(ViewCommandMapper)
        {
            [nameof(IScrollView.RequestScrollTo)] = MapRequestScrollTo
        };

    public TerminalScrollViewHandler() : base(Mapper, CommandMapper)
    {
    }

    protected override TerminalScrollPlatformView CreatePlatformView() => new();

    protected override void ConnectHandler(TerminalScrollPlatformView platformView)
    {
        base.ConnectHandler(platformView);
        platformView.OnScrolled = (x, y) =>
        {
            if (VirtualView is not null)
            {
                VirtualView.HorizontalOffset = x;
                VirtualView.VerticalOffset = y;
                if (VirtualView is ScrollView controlsScrollView)
                {
                    controlsScrollView.SetScrolledPosition(x, y);
                }
                VirtualView.ScrollFinished();
            }
        };
    }

    public static void MapContent(TerminalScrollViewHandler handler, IScrollView scrollView)
    {
        if (handler.MauiContext is null)
            return;

        handler.PlatformView.ClearChildren();
        if (scrollView.PresentedContent is IView content)
        {
            var ch = content.ToHandler(handler.MauiContext);
            if (ch.PlatformView is TerminalView tv)
                handler.PlatformView.AddChild(tv);
        }
        handler.PlatformView.InvalidateLayout();
    }

    public static void MapOrientation(TerminalScrollViewHandler handler, IScrollView scrollView)
    {
        handler.PlatformView.Orientation = scrollView.Orientation;
        handler.PlatformView.InvalidateLayout();
    }

    public static void MapPadding(TerminalScrollViewHandler handler, IScrollView scrollView)
    {
        handler.PlatformView.Padding = scrollView.Padding;
        handler.PlatformView.InvalidateLayout();
    }

    public static void MapRequestScrollTo(TerminalScrollViewHandler handler, IScrollView scrollView, object? args)
    {
        if (args is ScrollToRequest request)
        {
            handler.PlatformView.ScrollX = (float)request.HorizontalOffset;
            handler.PlatformView.ScrollY = (float)request.VerticalOffset;
        }
    }
}

/// <summary>
/// Interactive Switch, CheckBox, Slider, Stepper, ProgressBar, and ActivityIndicator views.
/// </summary>
public sealed class TerminalSwitchView : TerminalView
{
    public bool IsOn { get; set; }
    public SKColor OnColor { get; set; } = new(16, 185, 129);
    public SKColor ThumbColor { get; set; } = SKColors.White;
    public Action<bool>? OnToggled { get; set; }

    public TerminalSwitchView() => IsFocusable = true;

    protected override Size MeasureContent(double widthConstraint, double heightConstraint) => new(52, 28);

    protected override void OnDraw(SKCanvas canvas, SKRect bounds)
    {
        float trackW = 46f;
        float trackH = 24f;
        float left = (bounds.Width - trackW) / 2f;
        float top = (bounds.Height - trackH) / 2f;
        var trackRect = new SKRect(left, top, left + trackW, top + trackH);

        using (var trackPaint = new SKPaint
        {
            Color = IsOn ? OnColor : new SKColor(71, 85, 105),
            IsAntialias = true
        })
        {
            canvas.DrawRoundRect(trackRect, trackH / 2f, trackH / 2f, trackPaint);
        }

        float thumbX = IsOn ? trackRect.Right - trackH / 2f : trackRect.Left + trackH / 2f;
        using var thumbPaint = new SKPaint { Color = ThumbColor, IsAntialias = true };
        canvas.DrawCircle(thumbX, trackRect.MidY, (trackH - 6f) / 2f, thumbPaint);
    }

    public override bool OnPointerEvent(TerminalPointerEventArgs e)
    {
        if (IsEnabled && e.Action == TerminalPointerAction.Pressed && e.Button == TerminalMouseButton.Left)
        {
            IsOn = !IsOn;
            OnToggled?.Invoke(IsOn);
            Invalidate();
            return true;
        }
        return false;
    }

    public override bool OnKeyEvent(TerminalKeyEventArgs e)
    {
        if (IsEnabled && e.Key is ConsoleKey.Spacebar or ConsoleKey.Enter)
        {
            IsOn = !IsOn;
            OnToggled?.Invoke(IsOn);
            Invalidate();
            return true;
        }
        return false;
    }
}

public sealed class TerminalSwitchHandler : TerminalViewHandler<ISwitch, TerminalSwitchView>
{
    public static IPropertyMapper<ISwitch, TerminalSwitchHandler> Mapper =
        new PropertyMapper<ISwitch, TerminalSwitchHandler>(BaseTerminalViewMapper)
        {
            [nameof(ISwitch.IsOn)] = (h, v) => { h.PlatformView.IsOn = v.IsOn; h.PlatformView.Invalidate(); },
            [nameof(ISwitch.TrackColor)] = (h, v) =>
            {
                if (v.TrackColor is not null)
                    h.PlatformView.OnColor = TerminalView.ToSKColor(v.TrackColor);
                h.PlatformView.Invalidate();
            },
            [nameof(ISwitch.ThumbColor)] = (h, v) =>
            {
                if (v.ThumbColor is not null)
                    h.PlatformView.ThumbColor = TerminalView.ToSKColor(v.ThumbColor);
                h.PlatformView.Invalidate();
            }
        };

    public TerminalSwitchHandler() : base(Mapper)
    {
    }

    protected override TerminalSwitchView CreatePlatformView() => new();

    protected override void ConnectHandler(TerminalSwitchView platformView)
    {
        base.ConnectHandler(platformView);
        platformView.OnToggled = isOn =>
        {
            if (VirtualView is not null && VirtualView.IsOn != isOn)
                VirtualView.IsOn = isOn;
        };
    }
}

public sealed class TerminalCheckBoxView : TerminalView
{
    public bool IsChecked { get; set; }
    public SKColor CheckColor { get; set; } = new(99, 102, 241);
    public Action<bool>? OnCheckedChanged { get; set; }

    public TerminalCheckBoxView() => IsFocusable = true;

    protected override Size MeasureContent(double widthConstraint, double heightConstraint) => new(28, 28);

    protected override void OnDraw(SKCanvas canvas, SKRect bounds)
    {
        float size = 20f;
        float left = (bounds.Width - size) / 2f;
        float top = (bounds.Height - size) / 2f;
        var box = new SKRect(left, top, left + size, top + size);

        if (IsChecked)
        {
            using var fill = new SKPaint { Color = CheckColor, IsAntialias = true };
            canvas.DrawRoundRect(box, 4f, 4f, fill);

            using var checkPaint = new SKPaint
            {
                Color = SKColors.White,
                StrokeWidth = 2.2f,
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeCap = SKStrokeCap.Round
            };
            canvas.DrawLine(box.Left + 4f, box.MidY, box.MidX - 1f, box.Bottom - 5f, checkPaint);
            canvas.DrawLine(box.MidX - 1f, box.Bottom - 5f, box.Right - 4f, box.Top + 5f, checkPaint);
        }
        else
        {
            using var stroke = new SKPaint
            {
                Color = new SKColor(148, 163, 184),
                StrokeWidth = 2f,
                IsAntialias = true,
                Style = SKPaintStyle.Stroke
            };
            canvas.DrawRoundRect(box, 4f, 4f, stroke);
        }
    }

    public override bool OnPointerEvent(TerminalPointerEventArgs e)
    {
        if (IsEnabled && e.Action == TerminalPointerAction.Pressed && e.Button == TerminalMouseButton.Left)
        {
            IsChecked = !IsChecked;
            OnCheckedChanged?.Invoke(IsChecked);
            Invalidate();
            return true;
        }
        return false;
    }

    public override bool OnKeyEvent(TerminalKeyEventArgs e)
    {
        if (IsEnabled && e.Key is ConsoleKey.Spacebar or ConsoleKey.Enter)
        {
            IsChecked = !IsChecked;
            OnCheckedChanged?.Invoke(IsChecked);
            Invalidate();
            return true;
        }
        return false;
    }
}

public sealed class TerminalCheckBoxHandler : TerminalViewHandler<ICheckBox, TerminalCheckBoxView>
{
    public static IPropertyMapper<ICheckBox, TerminalCheckBoxHandler> Mapper =
        new PropertyMapper<ICheckBox, TerminalCheckBoxHandler>(BaseTerminalViewMapper)
        {
            [nameof(ICheckBox.IsChecked)] = (h, v) => { h.PlatformView.IsChecked = v.IsChecked; h.PlatformView.Invalidate(); },
            [nameof(ICheckBox.Foreground)] = (h, v) =>
            {
                if (v.Foreground is SolidPaint sp && sp.Color is not null)
                    h.PlatformView.CheckColor = TerminalView.ToSKColor(sp.Color);
                h.PlatformView.Invalidate();
            }
        };

    public TerminalCheckBoxHandler() : base(Mapper)
    {
    }

    protected override TerminalCheckBoxView CreatePlatformView() => new();

    protected override void ConnectHandler(TerminalCheckBoxView platformView)
    {
        base.ConnectHandler(platformView);
        platformView.OnCheckedChanged = c =>
        {
            if (VirtualView is not null && VirtualView.IsChecked != c)
                VirtualView.IsChecked = c;
        };
    }
}

public sealed class TerminalRadioButtonView : TerminalView
{
    public bool IsChecked { get; set; }
    public string ContentText { get; set; } = string.Empty;
    public SKColor TextColor { get; set; } = new(226, 232, 240);
    public SKColor AccentColor { get; set; } = new(34, 211, 238);
    public float FontSize { get; set; } = 12f;
    public Action<bool>? OnCheckedChanged { get; set; }

    public TerminalRadioButtonView() => IsFocusable = true;

    protected override Size MeasureContent(double widthConstraint, double heightConstraint)
    {
        using var font = new SKFont(GetCachedTypeface("Segoe UI", false, false), FontSize);
        float textW = string.IsNullOrEmpty(ContentText) ? 0f : font.MeasureText(ContentText) + 8f;
        double w = Math.Min(widthConstraint, 28f + textW);
        return new Size(w, 28);
    }

    protected override void OnDraw(SKCanvas canvas, SKRect bounds)
    {
        float cx = 13f;
        float cy = bounds.Height / 2f;
        float outerR = 8.5f;

        using var ringPaint = new SKPaint
        {
            Color = IsChecked ? AccentColor : new SKColor(148, 163, 184),
            StrokeWidth = 2f,
            IsAntialias = true,
            Style = SKPaintStyle.Stroke
        };
        canvas.DrawCircle(cx, cy, outerR, ringPaint);

        if (IsChecked)
        {
            using var dotPaint = new SKPaint
            {
                Color = AccentColor,
                IsAntialias = true,
                Style = SKPaintStyle.Fill
            };
            canvas.DrawCircle(cx, cy, 4.5f, dotPaint);
        }

        if (!string.IsNullOrEmpty(ContentText))
        {
            using var font = new SKFont(GetCachedTypeface("Segoe UI", false, false), FontSize);
            using var textPaint = new SKPaint
            {
                Color = TextColor,
                IsAntialias = true
            };
            canvas.DrawText(ContentText, 26f, cy + (FontSize * 0.36f), SKTextAlign.Left, font, textPaint);
        }
    }

    public override bool OnPointerEvent(TerminalPointerEventArgs e)
    {
        if (IsEnabled && e.Action == TerminalPointerAction.Pressed && e.Button == TerminalMouseButton.Left)
        {
            if (!IsChecked)
            {
                IsChecked = true;
                OnCheckedChanged?.Invoke(true);
                Invalidate();
            }
            return true;
        }
        return false;
    }

    public override bool OnKeyEvent(TerminalKeyEventArgs e)
    {
        if (IsEnabled && e.Key is ConsoleKey.Spacebar or ConsoleKey.Enter)
        {
            if (!IsChecked)
            {
                IsChecked = true;
                OnCheckedChanged?.Invoke(true);
                Invalidate();
            }
            return true;
        }
        return false;
    }
}

public sealed class TerminalRadioButtonHandler : TerminalViewHandler<IRadioButton, TerminalRadioButtonView>
{
    public static IPropertyMapper<IRadioButton, TerminalRadioButtonHandler> Mapper =
        new PropertyMapper<IRadioButton, TerminalRadioButtonHandler>(BaseTerminalViewMapper)
        {
            [nameof(IRadioButton.IsChecked)] = (h, v) =>
            {
                h.PlatformView.IsChecked = v.IsChecked;
                h.PlatformView.Invalidate();
            },
            [nameof(IRadioButton.Content)] = (h, v) =>
            {
                h.PlatformView.ContentText = v.Content?.ToString() ?? string.Empty;
                h.PlatformView.InvalidateLayout();
            },
            [nameof(ITextStyle.TextColor)] = (h, v) =>
            {
                if (v.TextColor is not null)
                {
                    var sk = TerminalView.ToSKColor(v.TextColor);
                    h.PlatformView.TextColor = sk;
                    h.PlatformView.AccentColor = sk;
                }
                h.PlatformView.Invalidate();
            },
            [nameof(ITextStyle.Font)] = (h, v) =>
            {
                if (v.Font.Size > 0)
                    h.PlatformView.FontSize = (float)v.Font.Size;
                h.PlatformView.InvalidateLayout();
            }
        };

    public TerminalRadioButtonHandler() : base(Mapper)
    {
    }

    protected override TerminalRadioButtonView CreatePlatformView() => new();

    protected override void ConnectHandler(TerminalRadioButtonView platformView)
    {
        base.ConnectHandler(platformView);
        platformView.OnCheckedChanged = c =>
        {
            if (VirtualView is not null && VirtualView.IsChecked != c)
                VirtualView.IsChecked = c;
        };
    }
}

public sealed class TerminalSliderView : TerminalView
{
    private bool _isDragging;

    public double Minimum { get; set; }
    public double Maximum { get; set; } = 1.0;
    public double Value { get; set; }
    public SKColor MinimumTrackColor { get; set; } = new(99, 102, 241);
    public SKColor MaximumTrackColor { get; set; } = new(51, 65, 85);
    public SKColor ThumbColor { get; set; } = new(248, 250, 252);
    public Action<double>? OnValueChanged { get; set; }
    public Action? OnDragStarted { get; set; }
    public Action? OnDragCompleted { get; set; }

    public TerminalSliderView() => IsFocusable = true;

    protected override Size MeasureContent(double widthConstraint, double heightConstraint) =>
        new(double.IsInfinity(widthConstraint) ? 180 : widthConstraint, 30);

    protected override void OnDraw(SKCanvas canvas, SKRect bounds)
    {
        float pad = 10f;
        float trackW = Math.Max(10f, bounds.Width - pad * 2f);
        float midY = bounds.Height / 2f;
        double range = Math.Max(0.0001, Maximum - Minimum);
        float ratio = (float)Math.Clamp((Value - Minimum) / range, 0.0, 1.0);
        float thumbX = pad + trackW * ratio;

        using (var maxPaint = new SKPaint { Color = MaximumTrackColor, StrokeWidth = 6f, StrokeCap = SKStrokeCap.Round, IsAntialias = true })
        {
            canvas.DrawLine(pad, midY, pad + trackW, midY, maxPaint);
        }

        using (var minPaint = new SKPaint { Color = MinimumTrackColor, StrokeWidth = 6f, StrokeCap = SKStrokeCap.Round, IsAntialias = true })
        {
            canvas.DrawLine(pad, midY, thumbX, midY, minPaint);
        }

        if (_isDragging || IsHovered)
        {
            using var haloPaint = new SKPaint
            {
                Color = MinimumTrackColor.WithAlpha((byte)(_isDragging ? 110 : 70)),
                IsAntialias = true
            };
            canvas.DrawCircle(thumbX, midY, _isDragging ? 13f : 11f, haloPaint);
        }

        using (var thumbPaint = new SKPaint { Color = ThumbColor, IsAntialias = true })
        {
            canvas.DrawCircle(thumbX, midY, _isDragging ? 9.5f : (IsHovered ? 8.5f : 7.5f), thumbPaint);
        }
    }

    private void UpdateFromPixelX(float x)
    {
        float pad = 10f;
        float trackW = Math.Max(1f, Frame.Width - pad * 2f);
        double ratio = Math.Clamp((x - pad) / trackW, 0.0, 1.0);
        double newValue = Minimum + ratio * (Maximum - Minimum);
        if (Math.Abs(Value - newValue) > 0.00001)
        {
            Value = newValue;
            OnValueChanged?.Invoke(Value);
        }
        Invalidate();
    }

    public override bool OnPointerEvent(TerminalPointerEventArgs e)
    {
        if (!IsEnabled)
            return false;

        if (e.Action == TerminalPointerAction.Pressed && e.Button == TerminalMouseButton.Left)
        {
            _isDragging = true;
            OnDragStarted?.Invoke();
            UpdateFromPixelX(e.PixelX);
            return true;
        }

        if (e.Action == TerminalPointerAction.Dragged ||
            (e.Action == TerminalPointerAction.Moved && (_isDragging || e.Button == TerminalMouseButton.Left)))
        {
            if (!_isDragging)
            {
                _isDragging = true;
                OnDragStarted?.Invoke();
            }
            UpdateFromPixelX(e.PixelX);
            return true;
        }

        if (e.Action == TerminalPointerAction.Released && _isDragging)
        {
            _isDragging = false;
            OnDragCompleted?.Invoke();
            Invalidate();
            return true;
        }

        return false;
    }

    public override bool OnKeyEvent(TerminalKeyEventArgs e)
    {
        if (!IsEnabled)
            return false;

        double step = Math.Max(0.01, (Maximum - Minimum) / 20.0);
        if (e.Key == ConsoleKey.LeftArrow)
        {
            Value = Math.Clamp(Value - step, Minimum, Maximum);
            OnValueChanged?.Invoke(Value);
            Invalidate();
            return true;
        }
        if (e.Key == ConsoleKey.RightArrow)
        {
            Value = Math.Clamp(Value + step, Minimum, Maximum);
            OnValueChanged?.Invoke(Value);
            Invalidate();
            return true;
        }
        return false;
    }
}

public sealed class TerminalSliderHandler : TerminalViewHandler<ISlider, TerminalSliderView>
{
    public static IPropertyMapper<ISlider, TerminalSliderHandler> Mapper =
        new PropertyMapper<ISlider, TerminalSliderHandler>(BaseTerminalViewMapper)
        {
            [nameof(ISlider.Minimum)] = (h, v) => { h.PlatformView.Minimum = v.Minimum; h.PlatformView.Invalidate(); },
            [nameof(ISlider.Maximum)] = (h, v) => { h.PlatformView.Maximum = v.Maximum; h.PlatformView.Invalidate(); },
            [nameof(ISlider.Value)] = (h, v) => { h.PlatformView.Value = v.Value; h.PlatformView.Invalidate(); },
            [nameof(ISlider.MinimumTrackColor)] = (h, v) =>
            {
                if (v.MinimumTrackColor is not null)
                    h.PlatformView.MinimumTrackColor = TerminalView.ToSKColor(v.MinimumTrackColor);
                h.PlatformView.Invalidate();
            },
            [nameof(ISlider.MaximumTrackColor)] = (h, v) =>
            {
                if (v.MaximumTrackColor is not null)
                    h.PlatformView.MaximumTrackColor = TerminalView.ToSKColor(v.MaximumTrackColor);
                h.PlatformView.Invalidate();
            },
            [nameof(ISlider.ThumbColor)] = (h, v) =>
            {
                if (v.ThumbColor is not null)
                    h.PlatformView.ThumbColor = TerminalView.ToSKColor(v.ThumbColor);
                h.PlatformView.Invalidate();
            }
        };

    public TerminalSliderHandler() : base(Mapper)
    {
    }

    protected override TerminalSliderView CreatePlatformView() => new();

    protected override void ConnectHandler(TerminalSliderView platformView)
    {
        base.ConnectHandler(platformView);
        platformView.OnDragStarted = () => VirtualView?.DragStarted();
        platformView.OnDragCompleted = () => VirtualView?.DragCompleted();
        platformView.OnValueChanged = val =>
        {
            if (VirtualView is not null && Math.Abs(VirtualView.Value - val) > 0.0001)
                VirtualView.Value = val;
        };
    }
}

public sealed class TerminalProgressBarView : TerminalView
{
    public double Progress { get; set; }
    public SKColor ProgressColor { get; set; } = new(16, 185, 129);

    protected override Size MeasureContent(double widthConstraint, double heightConstraint) =>
        new(double.IsInfinity(widthConstraint) ? 180 : widthConstraint, 12);

    protected override void OnDraw(SKCanvas canvas, SKRect bounds)
    {
        float h = Math.Min(10f, bounds.Height);
        float top = (bounds.Height - h) / 2f;
        var trackRect = new SKRect(0, top, bounds.Width, top + h);

        using (var trackPaint = new SKPaint { Color = new SKColor(51, 65, 85), IsAntialias = true })
        {
            canvas.DrawRoundRect(trackRect, h / 2f, h / 2f, trackPaint);
        }

        float fillW = (float)Math.Clamp(Progress, 0.0, 1.0) * bounds.Width;
        if (fillW > 1f)
        {
            using var fillPaint = new SKPaint { Color = ProgressColor, IsAntialias = true };
            canvas.DrawRoundRect(new SKRect(0, top, fillW, top + h), h / 2f, h / 2f, fillPaint);
        }
    }
}

public sealed class TerminalProgressBarHandler : TerminalViewHandler<IProgress, TerminalProgressBarView>
{
    public static IPropertyMapper<IProgress, TerminalProgressBarHandler> Mapper =
        new PropertyMapper<IProgress, TerminalProgressBarHandler>(BaseTerminalViewMapper)
        {
            [nameof(IProgress.Progress)] = (h, v) => { h.PlatformView.Progress = v.Progress; h.PlatformView.Invalidate(); },
            [nameof(IProgress.ProgressColor)] = (h, v) =>
            {
                if (v.ProgressColor is not null)
                    h.PlatformView.ProgressColor = TerminalView.ToSKColor(v.ProgressColor);
                h.PlatformView.Invalidate();
            }
        };

    public TerminalProgressBarHandler() : base(Mapper)
    {
    }

    protected override TerminalProgressBarView CreatePlatformView() => new();
}

public sealed class TerminalStepperView : TerminalView
{
    public double Minimum { get; set; }
    public double Maximum { get; set; } = 100;
    public double Increment { get; set; } = 1;
    public double Value { get; set; }
    public Action<double>? OnValueChanged { get; set; }

    public TerminalStepperView() => IsFocusable = true;

    protected override Size MeasureContent(double widthConstraint, double heightConstraint) => new(92, 32);

    protected override void OnDraw(SKCanvas canvas, SKRect bounds)
    {
        var rect = new SKRect(1f, 1f, bounds.Width - 1f, bounds.Height - 1f);
        using var bg = new SKPaint { Color = new SKColor(51, 65, 85), IsAntialias = true };
        canvas.DrawRoundRect(rect, 6f, 6f, bg);

        using var border = new SKPaint { Color = new SKColor(100, 116, 139), StrokeWidth = 1f, IsAntialias = true, Style = SKPaintStyle.Stroke };
        canvas.DrawRoundRect(rect, 6f, 6f, border);
        canvas.DrawLine(bounds.Width / 2f, 2f, bounds.Width / 2f, bounds.Height - 2f, border);

        using var font = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 16f);
        using var textPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };
        canvas.DrawText("−", bounds.Width * 0.25f, bounds.Height / 2f + 6f, SKTextAlign.Center, font, textPaint);
        canvas.DrawText("+", bounds.Width * 0.75f, bounds.Height / 2f + 6f, SKTextAlign.Center, font, textPaint);
    }

    public override bool OnPointerEvent(TerminalPointerEventArgs e)
    {
        if (IsEnabled && e.Action == TerminalPointerAction.Pressed && e.Button == TerminalMouseButton.Left)
        {
            double delta = e.PixelX < Frame.Width / 2f ? -Increment : Increment;
            Value = Math.Clamp(Value + delta, Minimum, Maximum);
            OnValueChanged?.Invoke(Value);
            Invalidate();
            return true;
        }
        return false;
    }
}

public sealed class TerminalStepperHandler : TerminalViewHandler<IStepper, TerminalStepperView>
{
    public static IPropertyMapper<IStepper, TerminalStepperHandler> Mapper =
        new PropertyMapper<IStepper, TerminalStepperHandler>(BaseTerminalViewMapper)
        {
            [nameof(IStepper.Minimum)] = (h, v) => h.PlatformView.Minimum = v.Minimum,
            [nameof(IStepper.Maximum)] = (h, v) => h.PlatformView.Maximum = v.Maximum,
            [nameof(IStepper.Interval)] = (h, v) => h.PlatformView.Increment = v.Interval,
            [nameof(IStepper.Value)] = (h, v) => { h.PlatformView.Value = v.Value; h.PlatformView.Invalidate(); }
        };

    public TerminalStepperHandler() : base(Mapper)
    {
    }

    protected override TerminalStepperView CreatePlatformView() => new();

    protected override void ConnectHandler(TerminalStepperView platformView)
    {
        base.ConnectHandler(platformView);
        platformView.OnValueChanged = val =>
        {
            if (VirtualView is not null && Math.Abs(VirtualView.Value - val) > 0.0001)
                VirtualView.Value = val;
        };
    }
}

public sealed class TerminalActivityIndicatorView : TerminalView
{
    public bool IsRunning { get; set; }
    public SKColor IndicatorColor { get; set; } = new(56, 189, 248);

    protected override Size MeasureContent(double widthConstraint, double heightConstraint) => new(28, 28);

    protected override void OnDraw(SKCanvas canvas, SKRect bounds)
    {
        if (!IsRunning)
            return;

        float r = Math.Min(bounds.Width, bounds.Height) / 2f - 4f;
        var arcRect = new SKRect(bounds.MidX - r, bounds.MidY - r, bounds.MidX + r, bounds.MidY + r);
        using var paint = new SKPaint
        {
            Color = IndicatorColor,
            StrokeWidth = 3f,
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round
        };
        float startAngle = (Environment.TickCount / 4) % 360;
        canvas.DrawArc(arcRect, startAngle, 250f, false, paint);
    }
}

public sealed class TerminalActivityIndicatorHandler : TerminalViewHandler<IActivityIndicator, TerminalActivityIndicatorView>
{
    public static IPropertyMapper<IActivityIndicator, TerminalActivityIndicatorHandler> Mapper =
        new PropertyMapper<IActivityIndicator, TerminalActivityIndicatorHandler>(BaseTerminalViewMapper)
        {
            [nameof(IActivityIndicator.IsRunning)] = (h, v) => { h.PlatformView.IsRunning = v.IsRunning; h.PlatformView.Invalidate(); },
            [nameof(IActivityIndicator.Color)] = (h, v) =>
            {
                if (v.Color is not null)
                    h.PlatformView.IndicatorColor = TerminalView.ToSKColor(v.Color);
                h.PlatformView.Invalidate();
            }
        };

    public TerminalActivityIndicatorHandler() : base(Mapper)
    {
    }

    protected override TerminalActivityIndicatorView CreatePlatformView() => new();
}
