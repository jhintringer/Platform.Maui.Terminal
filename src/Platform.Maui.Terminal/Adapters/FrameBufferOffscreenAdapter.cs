using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Platform.Maui.Terminal.Terminal;
using SkiaSharp;

namespace Platform.Maui.Terminal.Adapters;

/// <summary>
/// Interface that any custom MAUI control (such as CameraView, MapLibre, video player, or 3D viewport)
/// can implement to render offscreen frames into the Terminal Sixel compositor.
/// </summary>
public interface IOffscreenFrameSource : IView
{
    void RenderOffscreen(SKCanvas canvas, SKRect bounds);
    bool HandlePointer(TerminalPointerEventArgs e, SKRect bounds) => false;
    bool HandleKey(TerminalKeyEventArgs e) => false;
}

/// <summary>
/// Ready-to-use MAUI View that accepts raw RGBA/BGRA pixel buffers, <see cref="SKBitmap"/> frames,
/// or a custom <see cref="SKCanvas"/> draw callback and renders them offscreen into the Terminal.
/// </summary>
public class TerminalOffscreenFrameView : View, IOffscreenFrameSource
{
    private SKBitmap? _currentFrame;
    private readonly object _frameLock = new();

    public Action<SKCanvas, SKRect>? CustomRenderer { get; set; }
    public Func<TerminalPointerEventArgs, SKRect, bool>? PointerHandler { get; set; }
    public Func<TerminalKeyEventArgs, bool>? KeyHandler { get; set; }

    /// <summary>
    /// Pushes a raw RGBA8888 pixel frame into the view and triggers a terminal Sixel re-render.
    /// </summary>
    public void PushRgbaFrame(ReadOnlySpan<byte> rgbaBytes, int width, int height)
    {
        if (width <= 0 || height <= 0 || rgbaBytes.Length < width * height * 4)
            return;

        lock (_frameLock)
        {
            if (_currentFrame is null || _currentFrame.Width != width || _currentFrame.Height != height)
            {
                _currentFrame?.Dispose();
                _currentFrame = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
            }

            unsafe
            {
                byte* dst = (byte*)_currentFrame.GetPixels().ToPointer();
                rgbaBytes[..(width * height * 4)].CopyTo(new Span<byte>(dst, width * height * 4));
            }
        }

        TerminalOffscreen.Invalidate(this);
    }

    /// <summary>
    /// Pushes an <see cref="SKBitmap"/> frame into the view and triggers a terminal Sixel re-render.
    /// </summary>
    public void PushBitmapFrame(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        lock (_frameLock)
        {
            _currentFrame?.Dispose();
            _currentFrame = bitmap.Copy();
        }
        TerminalOffscreen.Invalidate(this);
    }

    public virtual void RenderOffscreen(SKCanvas canvas, SKRect bounds)
    {
        lock (_frameLock)
        {
            if (_currentFrame is not null)
            {
                using var paint = new SKPaint { IsAntialias = true };
                canvas.DrawBitmap(_currentFrame, bounds, paint);
            }
        }

        CustomRenderer?.Invoke(canvas, bounds);
    }

    public virtual bool HandlePointer(TerminalPointerEventArgs e, SKRect bounds) =>
        PointerHandler?.Invoke(e, bounds) ?? false;

    public virtual bool HandleKey(TerminalKeyEventArgs e) =>
        KeyHandler?.Invoke(e) ?? false;
}

/// <summary>
/// Universal offscreen adapter for <see cref="IOffscreenFrameSource"/> controls
/// (<see cref="TerminalOffscreenFrameView"/>) and views using <see cref="TerminalOffscreen"/> attached properties.
/// </summary>
public sealed class FrameBufferOffscreenAdapter : IOffscreenControlAdapter
{
    public bool CanHandle(IView view)
    {
        if (view is IOffscreenFrameSource)
            return true;

        if (view is BindableObject b)
        {
            return TerminalOffscreen.GetPaintCallback(b) is not null
                || TerminalOffscreen.GetFrameBitmap(b) is not null;
        }

        return false;
    }

    public void Attach(IView view, Action invalidateCallback) { }
    public void Detach(IView view) { }

    public Size Measure(IView view, double widthConstraint, double heightConstraint)
    {
        double w = double.IsInfinity(widthConstraint) ? 320 : widthConstraint;
        double h = double.IsInfinity(heightConstraint) ? 180 : heightConstraint;
        return new Size(w, h);
    }

    public void Render(IView view, SKCanvas canvas, SKRect bounds)
    {
        if (view is IOffscreenFrameSource frameSource)
        {
            frameSource.RenderOffscreen(canvas, bounds);
            return;
        }

        if (view is BindableObject b)
        {
            if (TerminalOffscreen.GetFrameBitmap(b) is { } bmp)
            {
                using var paint = new SKPaint { IsAntialias = true };
                canvas.DrawBitmap(bmp, bounds, paint);
            }
            TerminalOffscreen.GetPaintCallback(b)?.Invoke(canvas, bounds);
        }
    }

    public bool OnPointerEvent(IView view, TerminalPointerEventArgs e, SKRect bounds)
    {
        if (view is IOffscreenFrameSource frameSource)
            return frameSource.HandlePointer(e, bounds);

        if (view is BindableObject b && TerminalOffscreen.GetPointerCallback(b) is { } cb)
            return cb(e, bounds);

        return false;
    }

    public bool OnKeyEvent(IView view, TerminalKeyEventArgs e)
    {
        if (view is IOffscreenFrameSource frameSource)
            return frameSource.HandleKey(e);

        if (view is BindableObject b && TerminalOffscreen.GetKeyCallback(b) is { } cb)
            return cb(e);

        return false;
    }
}
