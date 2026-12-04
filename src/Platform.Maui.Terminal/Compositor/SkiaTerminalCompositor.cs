using Microsoft.Maui.Graphics;
using Platform.Maui.Terminal.Terminal;
using SkiaSharp;

namespace Platform.Maui.Terminal.Compositor;

/// <summary>
/// Root offscreen SkiaSharp surface and visual tree compositor for the Terminal backend.
/// Handles full-viewport layout, popup overlays, input routing, and Sixel frame emission.
/// </summary>
public sealed class SkiaTerminalCompositor : IDisposable
{
    private readonly List<TerminalPopupOverlay> _overlays = [];
    private SKBitmap? _bitmap;
    private SKSurface? _surface;
    private TerminalView? _rootView;
    private bool _isDirty = true;
    private bool _isLayoutDirty = true;
    private bool _forceFullFrame = true;
    private long _frameCount;

    public TerminalFocusManager FocusManager { get; } = new();

    public TerminalGeometry Geometry { get; private set; } = TerminalGeometry.Default;

    public SKBitmap? Bitmap => _bitmap;

    public long FrameCount => _frameCount;

    public bool ShowDiagnosticsOverlay { get; set; }

    public SKColor ClearColor { get; set; } = new SKColor(15, 23, 42);

    public TerminalView? RootView
    {
        get => _rootView;
        set
        {
            if (ReferenceEquals(_rootView, value))
                return;

            if (_rootView is not null)
                _rootView.Compositor = null;

            _rootView = value;
            if (_rootView is not null)
                _rootView.Compositor = this;

            InvalidateLayout();
        }
    }

    public IReadOnlyList<TerminalPopupOverlay> Overlays => _overlays;

    public bool IsDirty => _isDirty || _isLayoutDirty;

    public event EventHandler<TerminalGeometry>? SizeChanged;

    public event EventHandler? Invalidated;

    public SkiaTerminalCompositor(TerminalGeometry? initialGeometry = null)
    {
        Resize(initialGeometry ?? TerminalGeometry.Default);
    }

    public void Resize(TerminalGeometry geometry)
    {
        int width = Math.Max(64, geometry.PixelWidth);
        int height = Math.Max(64, geometry.PixelHeight);
        geometry = geometry with { PixelWidth = width, PixelHeight = height };

        bool dimensionsChanged = _bitmap is null || _bitmap.Width != width || _bitmap.Height != height;
        Geometry = geometry;

        if (dimensionsChanged)
        {
            _surface?.Dispose();
            _bitmap?.Dispose();

            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            _bitmap = new SKBitmap(info);
            _surface = SKSurface.Create(info, _bitmap.GetPixels(), _bitmap.RowBytes)
                ?? throw new InvalidOperationException("Failed to create Skia offscreen surface for terminal.");
        }

        _isLayoutDirty = true;
        _isDirty = true;
        _forceFullFrame = true;

        SizeChanged?.Invoke(this, Geometry);
        Invalidated?.Invoke(this, EventArgs.Empty);
    }

    public void Invalidate()
    {
        bool wasDirty = _isDirty;
        _isDirty = true;
        if (!wasDirty)
            Invalidated?.Invoke(this, EventArgs.Empty);
    }

    public void InvalidateLayout()
    {
        bool wasDirty = _isDirty && _isLayoutDirty;
        _isLayoutDirty = true;
        _isDirty = true;
        if (!wasDirty)
            Invalidated?.Invoke(this, EventArgs.Empty);
    }

    public void PushOverlay(TerminalPopupOverlay overlay)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        FocusManager.CapturePointer(null);
        overlay.Compositor = this;
        _overlays.Add(overlay);
        _isDirty = true;
        _forceFullFrame = true;
    }

    public void DismissOverlay(TerminalPopupOverlay overlay)
    {
        if (_overlays.Remove(overlay))
        {
            overlay.Compositor = null;
            _isDirty = true;
            _forceFullFrame = true;
        }
    }

    public void PerformLayout()
    {
        if (_rootView is null)
            return;

        double w = Geometry.PixelWidth;
        double h = Geometry.PixelHeight;
        _rootView.Measure(w, h);
        _rootView.Arrange(new Rect(0, 0, w, h));
        _isLayoutDirty = false;
    }

    public bool RenderIfNeeded(
        ITerminalFrameEncoder? encoder = null,
        Stream? outputStream = null,
        bool force = false)
    {
        if (!_isDirty && !_isLayoutDirty && !force)
            return false;

        RenderOffscreen();

        if (encoder is not null && outputStream is not null && _bitmap is not null)
        {
            encoder.EncodeFrame(_bitmap, outputStream, 1, 1, _forceFullFrame || force);
        }

        _isDirty = false;
        _forceFullFrame = false;
        _frameCount++;
        return true;
    }

    public SKBitmap RenderOffscreen()
    {
        if (_surface is null || _bitmap is null)
            Resize(Geometry);

        if (_isLayoutDirty)
            PerformLayout();

        var canvas = _surface!.Canvas;
        canvas.Clear(ClearColor);

        if (_rootView is not null)
        {
            _rootView.Render(canvas, SKPoint.Empty);

            // Ensure an initial focusable control is focused if none is active
            if (FocusManager.FocusedView is null)
            {
                FocusManager.FocusNext(_rootView);
            }
        }

        foreach (var overlay in _overlays.ToArray())
        {
            overlay.Render(canvas, Geometry.PixelWidth, Geometry.PixelHeight);
        }

        if (ShowDiagnosticsOverlay)
        {
            DrawDiagnosticsHud(canvas);
        }

        canvas.Flush();
        return _bitmap!;
    }

    private float _pressStartX;
    private float _pressStartY;

    public void DispatchPointerEvent(TerminalPointerEventArgs e)
    {
        // 1. Route to top-most modal/popup overlay first
        if (_overlays.Count > 0)
        {
            var topOverlay = _overlays[^1];
            if (topOverlay.OnPointerEvent(e))
            {
                FocusManager.UpdateHover(null, e);
                Invalidate();
                return;
            }
        }

        if (_rootView is null)
            return;

        var previousHover = FocusManager.HoveredView;
        var target = _rootView.HitTest(e.PixelX, e.PixelY);
        FocusManager.UpdateHover(target, e);
        bool hoverChanged = !ReferenceEquals(previousHover, FocusManager.HoveredView);
        if (e.Action is TerminalPointerAction.Moved or TerminalPointerAction.Dragged)
        {
            for (var view = target; view is not null; view = view.Parent)
                view.SendPointerGesture("SendPointerMoved", e);
        }

        if (e.Action == TerminalPointerAction.Pressed)
        {
            _pressStartX = e.PixelX;
            _pressStartY = e.PixelY;
        }

        // 2. If a view has captured the pointer (during drag/release), route directly to it
        if (FocusManager.CapturedView is not null &&
            e.Action is not (TerminalPointerAction.WheelUp or TerminalPointerAction.WheelDown
                or TerminalPointerAction.WheelLeft or TerminalPointerAction.WheelRight))
        {
            var captured = FocusManager.CapturedView;
            var localEvent = e.WithLocalOffset(
                e.PixelX - captured.ScreenBounds.Left,
                e.PixelY - captured.ScreenBounds.Top);
            bool capturedHandled = captured.OnPointerEvent(localEvent);

            // If the captured child does not consume drag gestures (e.g. a Button inside a ScrollView)
            // and the pointer has dragged past a small threshold, transfer pointer capture to the enclosing ScrollView.
            if (!capturedHandled && e.Action == TerminalPointerAction.Dragged &&
                (Math.Abs(e.PixelX - _pressStartX) > 5f || Math.Abs(e.PixelY - _pressStartY) > 5f))
            {
                var ancestor = captured.Parent;
                while (ancestor is not null)
                {
                    if (ancestor is Handlers.TerminalScrollPlatformView scrollAncestor && scrollAncestor.CanScroll)
                    {
                        captured.IsPressed = false;
                        captured.Invalidate();
                        FocusManager.CapturePointer(scrollAncestor);
                        scrollAncestor.BeginContentDragFromScreen(_pressStartX, _pressStartY);
                        var scrollLocal = e.WithLocalOffset(
                            e.PixelX - scrollAncestor.ScreenBounds.Left,
                            e.PixelY - scrollAncestor.ScreenBounds.Top);
                        capturedHandled = scrollAncestor.OnPointerEvent(scrollLocal);
                        break;
                    }
                    ancestor = ancestor.Parent;
                }
            }

            if (e.Action == TerminalPointerAction.Released)
            {
                captured.IsPressed = false;
                FocusManager.CapturePointer(null);
                Invalidate();
            }
            else if (hoverChanged || capturedHandled || e.Action is not (TerminalPointerAction.Moved or TerminalPointerAction.Dragged))
            {
                Invalidate();
            }
            return;
        }

        if (e.Action is TerminalPointerAction.WheelUp or TerminalPointerAction.WheelDown
            or TerminalPointerAction.WheelLeft or TerminalPointerAction.WheelRight)
        {
            // Bubble wheel event up from hit target to nearest scrollable/interactive ancestor
            var cursor = target ?? _rootView.FindDeepestViewAt(e.PixelX, e.PixelY);
            while (cursor is not null)
            {
                var localWheel = e.WithLocalOffset(
                    e.PixelX - cursor.ScreenBounds.Left,
                    e.PixelY - cursor.ScreenBounds.Top);
                if (cursor.OnPointerEvent(localWheel))
                {
                    Invalidate();
                    return;
                }
                cursor = cursor.Parent;
            }
            return;
        }

        if (target is null)
        {
            if (hoverChanged)
                Invalidate();
            return;
        }

        if (e.Action == TerminalPointerAction.Pressed)
        {
            target.IsPressed = true;
            if (target.IsFocusable)
                FocusManager.SetFocus(target);

            FocusManager.CapturePointer(target);
        }

        // Bubble pointer event up if target does not handle it
        bool handled = false;
        TerminalView? bubble = target;
        while (bubble is not null)
        {
            var bLocal = e.WithLocalOffset(
                e.PixelX - bubble.ScreenBounds.Left,
                e.PixelY - bubble.ScreenBounds.Top);
            if (bubble.OnPointerEvent(bLocal))
            {
                handled = true;
                break;
            }
            bubble = bubble.Parent;
        }

        if (e.Action == TerminalPointerAction.Released)
        {
            target.IsPressed = false;
            FocusManager.CapturePointer(null);
        }

        if (hoverChanged || handled || e.Action is not (TerminalPointerAction.Moved or TerminalPointerAction.Dragged))
        {
            Invalidate();
        }
    }

    public void DispatchKeyEvent(TerminalKeyEventArgs e)
    {
        if (_overlays.Count > 0)
        {
            var topOverlay = _overlays[^1];
            if (topOverlay.OnKeyEvent(e))
            {
                Invalidate();
                return;
            }
        }

        if (_rootView is null)
            return;

        if (e.Key == ConsoleKey.F12)
        {
            ShowDiagnosticsOverlay = !ShowDiagnosticsOverlay;
            Invalidate();
            return;
        }

        // Support F1..F9 or Alt+1..9 for top-level tab switching
        int? tabShortcutIndex = e.Key switch
        {
            >= ConsoleKey.F1 and <= ConsoleKey.F9 when !e.Alt && !e.Ctrl && !e.Shift => (int)(e.Key - ConsoleKey.F1),
            >= ConsoleKey.D1 and <= ConsoleKey.D9 when e.Alt => (int)(e.Key - ConsoleKey.D1),
            _ => null
        };

        if (tabShortcutIndex.HasValue && TrySelectTab(_rootView, tabShortcutIndex.Value))
        {
            Invalidate();
            return;
        }

        if (e.Key == ConsoleKey.Tab)
        {
            FocusManager.FocusNext(_rootView, reverse: e.Shift);
            Invalidate();
            return;
        }

        if (FocusManager.FocusedView is not null)
        {
            if (FocusManager.FocusedView.OnKeyEvent(e))
            {
                Invalidate();
                return;
            }
        }
    }

    private static bool TrySelectTab(TerminalView view, int tabIndex)
    {
        if (view is Handlers.TerminalTabbedView tabbed)
        {
            tabbed.SelectedIndex = tabIndex;
            tabbed.OnTabSelected?.Invoke(tabbed.SelectedIndex);
            return true;
        }

        if (view is Handlers.TerminalShellView shellView)
        {
            return shellView.SelectTabByShortcut(tabIndex);
        }

        foreach (var child in view.Children)
        {
            if (TrySelectTab(child, tabIndex))
                return true;
        }

        return false;
    }

    private void DrawDiagnosticsHud(SKCanvas canvas)
    {
        string text = $"Sixel {Geometry.PixelWidth}x{Geometry.PixelHeight}px ({Geometry.Columns}x{Geometry.Rows} cells)";
        using var font = new SKFont(SKTypeface.Default, 12f);
        using var bgPaint = new SKPaint { Color = new SKColor(0, 0, 0, 190), IsAntialias = true };
        using var fgPaint = new SKPaint { Color = new SKColor(52, 211, 153), IsAntialias = true };

        float textW = font.MeasureText(text);
        var rect = new SKRect(Geometry.PixelWidth - textW - 20, 6, Geometry.PixelWidth - 6, 28);
        canvas.DrawRoundRect(rect, 4, 4, bgPaint);
        canvas.DrawText(text, rect.Left + 7, rect.Top + 15, SKTextAlign.Left, font, fgPaint);
    }

    public void Dispose()
    {
        _surface?.Dispose();
        _bitmap?.Dispose();
        _rootView?.Dispose();
    }
}

internal static class TerminalViewHitTestExtensions
{
    public static TerminalView? FindDeepestViewAt(this TerminalView view, float screenX, float screenY)
    {
        if (!view.IsVisible || !view.ScreenBounds.Contains(screenX, screenY))
            return null;

        for (int i = view.Children.Count - 1; i >= 0; i--)
        {
            var child = view.Children[i].FindDeepestViewAt(screenX, screenY);
            if (child is not null)
                return child;
        }

        return view;
    }
}
