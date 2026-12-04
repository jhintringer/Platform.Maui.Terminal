using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using Platform.Maui.Terminal.Terminal;
using SkiaSharp;

namespace Platform.Maui.Terminal.Adapters;

/// <summary>
/// Universal adapter contract for rendering any SkiaSharp-compatible or frame-producing control
/// (e.g. SKCanvasView, Mapsui, WebView2, MapLibre, CameraView) into the terminal's offscreen SKCanvas
/// and forwarding terminal mouse and keyboard events to the control.
/// </summary>
public interface IOffscreenControlAdapter
{
    /// <summary>
    /// Determines whether this adapter can handle the specified virtual view.
    /// </summary>
    bool CanHandle(IView view);

    /// <summary>
    /// Called when the virtual view is connected to the terminal visual tree.
    /// The <paramref name="invalidateCallback"/> can be invoked from any thread (e.g. async map tile fetch,
    /// WebView2 frame capture, or camera frame arrival) to trigger a terminal re-render.
    /// </summary>
    void Attach(IView view, Action invalidateCallback);

    /// <summary>
    /// Called when the virtual view is disconnected from the terminal visual tree.
    /// </summary>
    void Detach(IView view);

    /// <summary>
    /// Measures the desired size of the offscreen control.
    /// </summary>
    Size Measure(IView view, double widthConstraint, double heightConstraint);

    /// <summary>
    /// Renders the control directly onto the compositor's offscreen <see cref="SKCanvas"/>
    /// within local <paramref name="bounds"/> (<c>0, 0, Width, Height</c>).
    /// </summary>
    void Render(IView view, SKCanvas canvas, SKRect bounds);

    /// <summary>
    /// Forwards a terminal mouse/pointer event (in local pixel coordinates relative to <paramref name="bounds"/>)
    /// to the underlying control.
    /// </summary>
    bool OnPointerEvent(IView view, TerminalPointerEventArgs e, SKRect bounds);

    /// <summary>
    /// Forwards a terminal keyboard event to the underlying control when focused.
    /// </summary>
    bool OnKeyEvent(IView view, TerminalKeyEventArgs e);

    /// <summary>
    /// Optional hook invoked before a full offscreen frame is rendered.
    /// </summary>
    void OnBeforeRenderFrame() { }

    /// <summary>
    /// Optional hook invoked when the terminal application shuts down.
    /// </summary>
    void OnShutdown() { }
}

/// <summary>
/// Strongly-typed universal offscreen control adapter for <typeparamref name="TView"/>.
/// </summary>
public interface IOffscreenControlAdapter<in TView> : IOffscreenControlAdapter
    where TView : class, IView
{
}

/// <summary>
/// Convenient strongly-typed base class for building custom offscreen SkiaSharp control adapters.
/// </summary>
public abstract class OffscreenControlAdapter<TView> : IOffscreenControlAdapter<TView>
    where TView : class, IView
{
    public virtual bool CanHandle(IView view) => view is TView;

    public void Attach(IView view, Action invalidateCallback)
    {
        if (view is TView typed)
            OnAttach(typed, invalidateCallback);
    }

    public void Detach(IView view)
    {
        if (view is TView typed)
            OnDetach(typed);
    }

    public Size Measure(IView view, double widthConstraint, double heightConstraint)
    {
        if (view is TView typed)
            return OnMeasure(typed, widthConstraint, heightConstraint);
        return new Size(200, 150);
    }

    public void Render(IView view, SKCanvas canvas, SKRect bounds)
    {
        if (view is TView typed)
            OnRender(typed, canvas, bounds);
    }

    public bool OnPointerEvent(IView view, TerminalPointerEventArgs e, SKRect bounds)
    {
        if (view is TView typed)
            return OnPointer(typed, e, bounds);
        return false;
    }

    public bool OnKeyEvent(IView view, TerminalKeyEventArgs e)
    {
        if (view is TView typed)
            return OnKey(typed, e);
        return false;
    }

    protected virtual void OnAttach(TView view, Action invalidateCallback) { }
    protected virtual void OnDetach(TView view) { }

    protected virtual Size OnMeasure(TView view, double widthConstraint, double heightConstraint) =>
        new(
            double.IsInfinity(widthConstraint) ? 320 : widthConstraint,
            double.IsInfinity(heightConstraint) ? 200 : heightConstraint);

    protected abstract void OnRender(TView view, SKCanvas canvas, SKRect bounds);
    protected virtual bool OnPointer(TView view, TerminalPointerEventArgs e, SKRect bounds) => false;
    protected virtual bool OnKey(TView view, TerminalKeyEventArgs e) => false;
}
