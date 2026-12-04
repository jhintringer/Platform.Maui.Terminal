using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Internals;
using Microsoft.Maui.Graphics;
using Platform.Maui.Terminal.Terminal;
using SkiaSharp;

namespace Platform.Maui.Terminal.Compositor;

/// <summary>
/// Base platform view for all MAUI controls in the Terminal backend.
/// Manages layout bounds, child visual tree, Skia rendering, hit-testing, and input events.
/// </summary>
public class TerminalView : IDisposable
{
    private readonly List<TerminalView> _children = [];
    private SkiaTerminalCompositor? _compositor;

    public IView? VirtualView { get; set; }

    public TerminalView? Parent { get; private set; }

    public IReadOnlyList<TerminalView> Children => _children;

    public SkiaTerminalCompositor? Compositor
    {
        get => _compositor ?? Parent?.Compositor;
        internal set
        {
            _compositor = value;
            foreach (var child in _children)
                child.Compositor = value;
        }
    }

    public SKRect Frame { get; set; }

    public SKRect ScreenBounds { get; protected set; }

    public SKPoint ChildContentOffset { get; set; }

    public bool ClipChildrenToBounds { get; set; }

    public bool IsVisible { get; set; } = true;

    public bool IsEnabled { get; set; } = true;

    public bool IsFocusable { get; set; }

    public bool IsFocused { get; internal set; }

    public bool IsHovered { get; internal set; }

    public bool IsPressed { get; internal set; }

    public float Opacity { get; set; } = 1.0f;

    public float TranslationX { get; set; }

    public float TranslationY { get; set; }

    public float Scale { get; set; } = 1.0f;

    public float Rotation { get; set; }

    public SKColor? BackgroundColor { get; set; }

    public float CornerRadius { get; set; }

    public void AddChild(TerminalView child)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (child.Parent == this)
            return;

        child.Parent?.RemoveChild(child);
        child.Parent = this;
        child.Compositor = Compositor;
        _children.Add(child);
        InvalidateLayout();
    }

    public void InsertChild(int index, TerminalView child)
    {
        ArgumentNullException.ThrowIfNull(child);
        child.Parent?.RemoveChild(child);
        child.Parent = this;
        child.Compositor = Compositor;
        index = Math.Clamp(index, 0, _children.Count);
        _children.Insert(index, child);
        InvalidateLayout();
    }

    public void RemoveChild(TerminalView child)
    {
        if (_children.Remove(child))
        {
            child.Parent = null;
            child.Compositor = null;
            InvalidateLayout();
        }
    }

    public void ClearChildren()
    {
        foreach (var child in _children)
        {
            child.Parent = null;
            child.Compositor = null;
        }
        _children.Clear();
        InvalidateLayout();
    }

    public virtual Size Measure(double widthConstraint, double heightConstraint)
    {
        if (!IsVisible)
            return Size.Zero;

        double minW = VirtualView is not null && VirtualView.MinimumWidth >= 0 ? VirtualView.MinimumWidth : 0;
        double minH = VirtualView is not null && VirtualView.MinimumHeight >= 0 ? VirtualView.MinimumHeight : 0;
        double reqW = VirtualView is not null && VirtualView.Width >= 0 ? VirtualView.Width : -1;
        double reqH = VirtualView is not null && VirtualView.Height >= 0 ? VirtualView.Height : -1;

        double targetWConstraint = reqW >= 0 ? reqW : widthConstraint;
        double targetHConstraint = reqH >= 0 ? reqH : heightConstraint;

        Size measured = MeasureContent(targetWConstraint, targetHConstraint);

        double finalW = reqW >= 0 ? reqW : Math.Max(minW, measured.Width);
        double finalH = reqH >= 0 ? reqH : Math.Max(minH, measured.Height);

        if (!double.IsInfinity(widthConstraint))
            finalW = Math.Min(finalW, Math.Max(0, widthConstraint));
        if (!double.IsInfinity(heightConstraint))
            finalH = Math.Min(finalH, Math.Max(0, heightConstraint));

        return new Size(Math.Max(0, finalW), Math.Max(0, finalH));
    }

    public static Size MeasureChild(TerminalView child, double widthConstraint, double heightConstraint)
    {
        if (child.VirtualView is not null)
            return child.VirtualView.Measure(widthConstraint, heightConstraint);
        return child.Measure(widthConstraint, heightConstraint);
    }

    public static void ArrangeChild(TerminalView child, Rect bounds)
    {
        if (child.VirtualView is not null)
        {
            child.VirtualView.Measure(bounds.Width, bounds.Height);
            child.VirtualView.Arrange(bounds);
        }
        else
        {
            child.Measure(bounds.Width, bounds.Height);
            child.Arrange(bounds);
        }
    }

    protected virtual Size MeasureContent(double widthConstraint, double heightConstraint)
    {
        if (_children.Count == 1)
            return MeasureChild(_children[0], widthConstraint, heightConstraint);

        double maxW = 0;
        double maxH = 0;
        foreach (var child in _children)
        {
            var s = MeasureChild(child, widthConstraint, heightConstraint);
            if (s.Width > maxW) maxW = s.Width;
            if (s.Height > maxH) maxH = s.Height;
        }
        return new Size(maxW, maxH);
    }

    public virtual void Arrange(Rect bounds)
    {
        Frame = new SKRect(
            (float)bounds.Left,
            (float)bounds.Top,
            (float)bounds.Right,
            (float)bounds.Bottom);

        ArrangeContent(new Rect(0, 0, bounds.Width, bounds.Height));
    }

    protected virtual void ArrangeContent(Rect contentBounds)
    {
        foreach (var child in _children)
        {
            ArrangeChild(child, contentBounds);
        }
    }

    public virtual void Render(SKCanvas canvas, SKPoint parentScreenOrigin)
    {
        if (!IsVisible || Opacity <= 0.001f)
            return;

        float screenLeft = parentScreenOrigin.X + Frame.Left + TranslationX;
        float screenTop = parentScreenOrigin.Y + Frame.Top + TranslationY;
        ScreenBounds = new SKRect(
            screenLeft,
            screenTop,
            screenLeft + Frame.Width,
            screenTop + Frame.Height);

        if (ScreenBounds.Width <= 0 || ScreenBounds.Height <= 0)
            return;

        canvas.Save();
        try
        {
            canvas.Translate(Frame.Left + TranslationX, Frame.Top + TranslationY);

            if (Math.Abs(Rotation) > 0.01f)
                canvas.RotateDegrees(Rotation, Frame.Width / 2f, Frame.Height / 2f);

            if (Math.Abs(Scale - 1.0f) > 0.001f)
                canvas.Scale(Scale, Scale, Frame.Width / 2f, Frame.Height / 2f);

            var localBounds = new SKRect(0, 0, Frame.Width, Frame.Height);

            OnDrawBackground(canvas, localBounds);
            OnDraw(canvas, localBounds);

            if (_children.Count > 0)
            {
                canvas.Save();
                try
                {
                    if (ClipChildrenToBounds)
                    {
                        if (CornerRadius > 0)
                            canvas.ClipRoundRect(new SKRoundRect(localBounds, CornerRadius), SKClipOperation.Intersect, true);
                        else
                            canvas.ClipRect(localBounds);
                    }

                    canvas.Translate(ChildContentOffset.X, ChildContentOffset.Y);
                    var childScreenOrigin = new SKPoint(
                        ScreenBounds.Left + ChildContentOffset.X,
                        ScreenBounds.Top + ChildContentOffset.Y);

                    foreach (var child in _children)
                    {
                        child.Render(canvas, childScreenOrigin);
                    }
                }
                finally
                {
                    canvas.Restore();
                }
            }

            OnDrawForeground(canvas, localBounds);

            if (IsFocused && DrawDefaultFocusRing)
            {
                DrawFocusRing(canvas, localBounds);
            }
        }
        finally
        {
            canvas.Restore();
        }
    }

    protected virtual bool DrawDefaultFocusRing => IsFocusable;

    protected virtual void OnDrawBackground(SKCanvas canvas, SKRect bounds)
    {
        SKColor? bg = BackgroundColor;
        if (bg is null && VirtualView?.Background is SolidPaint solidPaint && solidPaint.Color is not null)
        {
            bg = ToSKColor(solidPaint.Color);
        }

        if (bg.HasValue && bg.Value.Alpha > 0)
        {
            using var paint = new SKPaint
            {
                Color = bg.Value,
                IsAntialias = true,
                Style = SKPaintStyle.Fill
            };

            if (CornerRadius > 0)
                canvas.DrawRoundRect(bounds, CornerRadius, CornerRadius, paint);
            else
                canvas.DrawRect(bounds, paint);
        }
    }

    protected virtual void OnDraw(SKCanvas canvas, SKRect bounds)
    {
    }

    protected virtual void OnDrawForeground(SKCanvas canvas, SKRect bounds)
    {
    }

    protected virtual void DrawFocusRing(SKCanvas canvas, SKRect bounds)
    {
        using var paint = new SKPaint
        {
            Color = new SKColor(99, 102, 241, 220),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2f
        };
        var inset = bounds;
        inset.Inflate(-1f, -1f);
        float r = Math.Max(4f, CornerRadius);
        canvas.DrawRoundRect(inset, r, r, paint);
    }

    public virtual TerminalView? HitTest(float screenX, float screenY)
    {
        if (!IsVisible || !IsEnabled || VirtualView is VisualElement { InputTransparent: true })
            return null;

        if (!ScreenBounds.Contains(screenX, screenY))
            return null;

        for (int i = _children.Count - 1; i >= 0; i--)
        {
            var hit = _children[i].HitTest(screenX, screenY);
            if (hit is not null)
                return hit;
        }

        return HandlesInput || IsFocusable ? this : null;
    }

    public virtual bool HandlesInput => IsFocusable || VirtualView is IGestureController gestures &&
        gestures.CompositeGestureRecognizers.Any(gesture => gesture is PointerGestureRecognizer or TapGestureRecognizer);

    private static readonly Dictionary<string, System.Reflection.MethodInfo> PointerGestureMethods =
        new[] { "SendPointerEntered", "SendPointerExited", "SendPointerMoved" }.ToDictionary(name => name, name =>
            typeof(PointerGestureRecognizer).GetMethod(name,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new MissingMethodException(typeof(PointerGestureRecognizer).FullName, name));

    internal void SendPointerGesture(string methodName, TerminalPointerEventArgs e)
    {
        if (VirtualView is not View view)
            return;

        Func<IElement?, Point?> getPosition = relativeTo =>
        {
            var relativeView = relativeTo is null ? this : relativeTo.Handler?.PlatformView as TerminalView;
            return relativeView is null ? null :
                new Point(e.PixelX - relativeView.ScreenBounds.Left, e.PixelY - relativeView.ScreenBounds.Top);
        };
        foreach (var gesture in ((IGestureController)view).CompositeGestureRecognizers.OfType<PointerGestureRecognizer>().ToArray())
            PointerGestureMethods[methodName].Invoke(gesture, [view, getPosition, null, ButtonsMask.Primary]);
    }

    public virtual bool OnPointerEvent(TerminalPointerEventArgs e)
    {
        if (e.Action == TerminalPointerAction.Released && VirtualView is View mauiView && mauiView.GestureRecognizers.Count > 0)
        {
            bool triggered = false;
            foreach (var recognizer in mauiView.GestureRecognizers)
            {
                if (recognizer is TapGestureRecognizer tap)
                {
                    if (tap.Command?.CanExecute(tap.CommandParameter) == true)
                        tap.Command.Execute(tap.CommandParameter);

                    var sendTapped = typeof(TapGestureRecognizer).GetMethod(
                        "SendTapped",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                    sendTapped?.Invoke(tap, [mauiView, null]);
                    triggered = true;
                }
            }
            if (triggered)
            {
                Invalidate();
                return true;
            }
        }
        return false;
    }

    public virtual bool OnKeyEvent(TerminalKeyEventArgs e) => false;

    public virtual void OnFocusChanged(bool focused)
    {
        IsFocused = focused;
        if (VirtualView is VisualElement ve)
        {
            VisualStateManager.GoToState(ve, focused ? VisualStateManager.CommonStates.Focused : VisualStateManager.CommonStates.Normal);
        }
        Invalidate();
    }

    public void Invalidate() => Compositor?.Invalidate();

    public void InvalidateLayout() => Compositor?.InvalidateLayout();

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Family, bool Bold, bool Italic), SKTypeface> _typefaceCache = new();

    public SKTypeface ResolveTypeface(string? family, bool bold, bool italic) =>
        GetCachedTypeface(family, bold, italic, VirtualView?.Handler?.MauiContext?.Services.GetService<IFontRegistrar>());

    public static SKTypeface GetCachedTypeface(string? family, bool bold, bool italic, IFontRegistrar? registrar = null)
    {
        string keyFamily = string.IsNullOrWhiteSpace(family) ? string.Empty : family.Trim();
        if (registrar is TerminalFontRegistrar terminalRegistrar && terminalRegistrar.GetTypeface(keyFamily) is { } registered)
            return registered;

        return _typefaceCache.GetOrAdd((keyFamily, bold, italic), static k =>
        {
            var style = (k.Bold, k.Italic) switch
            {
                (true, true) => SKFontStyle.BoldItalic,
                (true, false) => SKFontStyle.Bold,
                (false, true) => SKFontStyle.Italic,
                _ => SKFontStyle.Normal
            };

            if (string.IsNullOrEmpty(k.Family))
                return SKTypeface.FromFamilyName(null, style);

            return SKTypeface.FromFamilyName(k.Family, style) ?? SKTypeface.FromFamilyName(null, style);
        });
    }

    public static SKColor ToSKColor(Color? color, SKColor fallback = default)
    {
        if (color is null)
            return fallback;

        color.ToRgba(out byte r, out byte g, out byte b, out byte a);
        return new SKColor(r, g, b, a);
    }

    public virtual void Dispose()
    {
        foreach (var child in _children)
            child.Dispose();
        _children.Clear();
    }
}
