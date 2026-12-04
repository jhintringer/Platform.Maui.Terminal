using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Platform.Maui.Terminal.Compositor;
using Platform.Maui.Terminal.Terminal;
using SkiaSharp;

namespace Platform.Maui.Terminal.Adapters;

/// <summary>
/// Attached properties that allow any MAUI <see cref="BindableObject"/> / <see cref="View"/>
/// to provide custom offscreen SkiaSharp rendering, frame bitmaps, and pointer/keyboard handling
/// in the Terminal backend without needing a custom handler class.
/// </summary>
public static class TerminalOffscreen
{
    public static readonly BindableProperty PaintCallbackProperty =
        BindableProperty.CreateAttached(
            "PaintCallback",
            typeof(Action<SKCanvas, SKRect>),
            typeof(TerminalOffscreen),
            null,
            propertyChanged: OnOffscreenPropertyChanged);

    public static readonly BindableProperty PointerCallbackProperty =
        BindableProperty.CreateAttached(
            "PointerCallback",
            typeof(Func<TerminalPointerEventArgs, SKRect, bool>),
            typeof(TerminalOffscreen),
            null);

    public static readonly BindableProperty KeyCallbackProperty =
        BindableProperty.CreateAttached(
            "KeyCallback",
            typeof(Func<TerminalKeyEventArgs, bool>),
            typeof(TerminalOffscreen),
            null);

    public static readonly BindableProperty FrameBitmapProperty =
        BindableProperty.CreateAttached(
            "FrameBitmap",
            typeof(SKBitmap),
            typeof(TerminalOffscreen),
            null,
            propertyChanged: OnOffscreenPropertyChanged);

    public static Action<SKCanvas, SKRect>? GetPaintCallback(BindableObject obj) =>
        (Action<SKCanvas, SKRect>?)obj.GetValue(PaintCallbackProperty);

    public static void SetPaintCallback(BindableObject obj, Action<SKCanvas, SKRect>? value) =>
        obj.SetValue(PaintCallbackProperty, value);

    public static Func<TerminalPointerEventArgs, SKRect, bool>? GetPointerCallback(BindableObject obj) =>
        (Func<TerminalPointerEventArgs, SKRect, bool>?)obj.GetValue(PointerCallbackProperty);

    public static void SetPointerCallback(BindableObject obj, Func<TerminalPointerEventArgs, SKRect, bool>? value) =>
        obj.SetValue(PointerCallbackProperty, value);

    public static Func<TerminalKeyEventArgs, bool>? GetKeyCallback(BindableObject obj) =>
        (Func<TerminalKeyEventArgs, bool>?)obj.GetValue(KeyCallbackProperty);

    public static void SetKeyCallback(BindableObject obj, Func<TerminalKeyEventArgs, bool>? value) =>
        obj.SetValue(KeyCallbackProperty, value);

    public static SKBitmap? GetFrameBitmap(BindableObject obj) =>
        (SKBitmap?)obj.GetValue(FrameBitmapProperty);

    public static void SetFrameBitmap(BindableObject obj, SKBitmap? value) =>
        obj.SetValue(FrameBitmapProperty, value);

    /// <summary>
    /// Requests the Terminal Sixel compositor to re-render the specified view on the next frame.
    /// </summary>
    public static void Invalidate(IView? view)
    {
        if (view?.Handler?.PlatformView is TerminalView tv)
        {
            tv.Invalidate();
        }
    }

    private static void OnOffscreenPropertyChanged(BindableObject bindable, object oldValue, object newValue)
    {
        if (bindable is IView view)
            Invalidate(view);
    }
}
