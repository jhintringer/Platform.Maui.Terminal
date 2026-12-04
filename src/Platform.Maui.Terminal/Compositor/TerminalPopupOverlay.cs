using Platform.Maui.Terminal.Terminal;
using SkiaSharp;

namespace Platform.Maui.Terminal.Compositor;

/// <summary>
/// Represents a modal or dropdown popup overlay rendered above the main visual tree
/// (used by Picker dropdowns, dialogs, and action sheets).
/// </summary>
public abstract class TerminalPopupOverlay
{
    public SkiaTerminalCompositor? Compositor { get; internal set; }

    public abstract void Render(SKCanvas canvas, int viewportWidth, int viewportHeight);

    public abstract bool OnPointerEvent(TerminalPointerEventArgs e);

    public abstract bool OnKeyEvent(TerminalKeyEventArgs e);

    public void Dismiss() => Compositor?.DismissOverlay(this);
}
