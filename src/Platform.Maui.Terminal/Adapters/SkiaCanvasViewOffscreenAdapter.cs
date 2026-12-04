using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using Platform.Maui.Terminal.Terminal;
using SkiaSharp;
using SkiaSharp.Views.Maui;
using SkiaSharp.Views.Maui.Controls;

namespace Platform.Maui.Terminal.Adapters;

/// <summary>
/// Universal offscreen adapter for <see cref="SKCanvasView"/> (<see cref="ISKCanvasView"/>),
/// rendering its <c>PaintSurface</c> event directly into the Terminal Sixel compositor
/// and translating terminal SGR mouse events into <see cref="SKTouchEventArgs"/>.
/// </summary>
public sealed class SkiaCanvasViewOffscreenAdapter : IOffscreenControlAdapter
{
    public bool CanHandle(IView view) => view is ISKCanvasView;

    public void Attach(IView view, Action invalidateCallback)
    {
        if (view is SKCanvasView canvasView)
        {
            canvasView.PropertyChanged += (_, _) => invalidateCallback();
        }
    }

    public void Detach(IView view)
    {
    }

    public Size Measure(IView view, double widthConstraint, double heightConstraint)
    {
        double w = double.IsInfinity(widthConstraint) ? 320 : widthConstraint;
        double h = double.IsInfinity(heightConstraint) ? 200 : heightConstraint;
        return new Size(w, h);
    }

    public void Render(IView view, SKCanvas canvas, SKRect bounds)
    {
        if (view is not ISKCanvasView skiaView)
            return;

        int w = Math.Max(1, (int)Math.Round(bounds.Width));
        int h = Math.Max(1, (int)Math.Round(bounds.Height));
        var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);

        using var surface = SKSurface.Create(info);
        if (surface is null)
            return;

        surface.Canvas.Clear(SKColors.Transparent);
        skiaView.OnCanvasSizeChanged(new SKSizeI(w, h));
        skiaView.OnPaintSurface(new SKPaintSurfaceEventArgs(surface, info, info));
        surface.Canvas.Flush();

        canvas.DrawSurface(surface, bounds.Left, bounds.Top);
    }

    public bool OnPointerEvent(IView view, TerminalPointerEventArgs e, SKRect bounds)
    {
        if (view is not ISKCanvasView skiaView || !skiaView.EnableTouchEvents)
            return false;

        var action = e.Action switch
        {
            TerminalPointerAction.Pressed => SKTouchAction.Pressed,
            TerminalPointerAction.Released => SKTouchAction.Released,
            TerminalPointerAction.Dragged => SKTouchAction.Moved,
            TerminalPointerAction.Moved => SKTouchAction.Moved,
            TerminalPointerAction.WheelUp or TerminalPointerAction.WheelDown => SKTouchAction.WheelChanged,
            _ => SKTouchAction.Moved
        };

        var mouseButton = e.Button switch
        {
            TerminalMouseButton.Left => SKMouseButton.Left,
            TerminalMouseButton.Middle => SKMouseButton.Middle,
            TerminalMouseButton.Right => SKMouseButton.Right,
            _ => SKMouseButton.Unknown
        };

        bool inContact = e.Action is TerminalPointerAction.Pressed or TerminalPointerAction.Dragged
            || (e.Action == TerminalPointerAction.Moved && e.Button != TerminalMouseButton.None);

        int wheelDelta = e.Action switch
        {
            TerminalPointerAction.WheelUp => 120,
            TerminalPointerAction.WheelDown => -120,
            _ => 0
        };

        var touchArgs = new SKTouchEventArgs(
            0,
            action,
            mouseButton,
            SKTouchDeviceType.Mouse,
            new SKPoint(e.PixelX, e.PixelY),
            inContact,
            wheelDelta);

        skiaView.OnTouch(touchArgs);
        return touchArgs.Handled || e.Action != TerminalPointerAction.Moved;
    }

    public bool OnKeyEvent(IView view, TerminalKeyEventArgs e) => false;
}
