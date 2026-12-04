using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Platform.Maui.Terminal.Compositor;
using Platform.Maui.Terminal.Handlers;
using Platform.Maui.Terminal.Terminal;
using SkiaSharp;

namespace Platform.Maui.Terminal.Adapters;

/// <summary>
/// Central registry of <see cref="IOffscreenControlAdapter"/> implementations used by
/// <see cref="UniversalOffscreenViewHandler"/> to resolve the right offscreen Skia renderer for any control.
/// </summary>
public sealed class TerminalOffscreenRegistry
{
    private readonly List<IOffscreenControlAdapter> _adapters = [];

    public static TerminalOffscreenRegistry Default { get; } = CreateDefault();

    private static TerminalOffscreenRegistry CreateDefault()
    {
        var registry = new TerminalOffscreenRegistry();
        registry.Register(new SkiaCanvasViewOffscreenAdapter());
        registry.Register(new WebView2OffscreenAdapter());
        registry.Register(new FrameBufferOffscreenAdapter());
        return registry;
    }

    public void Register(IOffscreenControlAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        // Remove existing instance of the same adapter type to avoid duplicates
        _adapters.RemoveAll(a => a.GetType() == adapter.GetType());
        // Insert at index 0 so user-registered adapters take precedence over defaults
        _adapters.Insert(0, adapter);
    }

    public void NotifyBeforeRenderFrame()
    {
        foreach (var adapter in _adapters.ToArray())
        {
            adapter.OnBeforeRenderFrame();
        }
    }

    public void NotifyShutdown()
    {
        foreach (var adapter in _adapters.ToArray())
        {
            adapter.OnShutdown();
        }
    }

    public IOffscreenControlAdapter? Resolve(IView view)
    {
        foreach (var adapter in _adapters)
        {
            if (adapter.CanHandle(view))
                return adapter;
        }
        return null;
    }

    public T? GetAdapter<T>() where T : class, IOffscreenControlAdapter =>
        _adapters.OfType<T>().FirstOrDefault();
}

/// <summary>
/// Platform view that hosts an <see cref="IOffscreenControlAdapter"/> inside the Terminal compositor tree.
/// </summary>
public sealed class TerminalOffscreenPlatformView : TerminalView
{
    public IOffscreenControlAdapter? Adapter { get; set; }

    public TerminalOffscreenPlatformView()
    {
        IsFocusable = true;
        ClipChildrenToBounds = true;
    }

    public override bool HandlesInput => true;

    protected override Size MeasureContent(double widthConstraint, double heightConstraint)
    {
        if (Adapter is not null && VirtualView is not null)
            return Adapter.Measure(VirtualView, widthConstraint, heightConstraint);

        double w = double.IsInfinity(widthConstraint) ? 320 : widthConstraint;
        double h = double.IsInfinity(heightConstraint) ? 200 : heightConstraint;
        return new Size(w, h);
    }

    protected override void OnDraw(SKCanvas canvas, SKRect bounds)
    {
        if (VirtualView is null || bounds.Width <= 0 || bounds.Height <= 0)
            return;

        if (Adapter is not null)
        {
            canvas.Save();
            canvas.ClipRect(bounds);
            Adapter.Render(VirtualView, canvas, bounds);
            canvas.Restore();
            return;
        }

        // Check attached TerminalOffscreen properties
        if (VirtualView is BindableObject bindable)
        {
            var bmp = TerminalOffscreen.GetFrameBitmap(bindable);
            if (bmp is not null)
            {
                using var paint = new SKPaint { IsAntialias = true };
                canvas.DrawBitmap(bmp, bounds, paint);
            }

            var paintCallback = TerminalOffscreen.GetPaintCallback(bindable);
            paintCallback?.Invoke(canvas, bounds);
        }
    }

    public override bool OnPointerEvent(TerminalPointerEventArgs e)
    {
        if (!IsEnabled || VirtualView is null)
            return false;

        var bounds = new SKRect(0, 0, Frame.Width, Frame.Height);
        if (Adapter is not null && Adapter.OnPointerEvent(VirtualView, e, bounds))
        {
            Invalidate();
            return true;
        }

        if (VirtualView is BindableObject bindable)
        {
            var cb = TerminalOffscreen.GetPointerCallback(bindable);
            if (cb is not null && cb(e, bounds))
            {
                Invalidate();
                return true;
            }
        }

        return false;
    }

    public override bool OnKeyEvent(TerminalKeyEventArgs e)
    {
        if (!IsEnabled || VirtualView is null)
            return false;

        if (Adapter is not null && Adapter.OnKeyEvent(VirtualView, e))
        {
            Invalidate();
            return true;
        }

        if (VirtualView is BindableObject bindable)
        {
            var cb = TerminalOffscreen.GetKeyCallback(bindable);
            if (cb is not null && cb(e))
            {
                Invalidate();
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Universal MAUI ViewHandler that connects any SkiaSharp-compatible or frame-producing control
/// to an <see cref="IOffscreenControlAdapter"/> and renders it in the Terminal Sixel compositor.
/// </summary>
public class UniversalOffscreenViewHandler : TerminalViewHandler<IView, TerminalOffscreenPlatformView>
{
    public static IPropertyMapper<IView, UniversalOffscreenViewHandler> Mapper =
        new PropertyMapper<IView, UniversalOffscreenViewHandler>(BaseTerminalViewMapper)
        {
            ["Source"] = MapInvalidate,
            ["Map"] = MapInvalidate,
            ["EnableTouchEvents"] = MapInvalidate
        };

    public static CommandMapper<IView, UniversalOffscreenViewHandler> CommandMapper =
        new(ViewCommandMapper)
        {
            ["InvalidateSurface"] = MapInvalidateCommand,
            ["Reload"] = MapReloadCommand,
            ["GoBack"] = MapGoBackCommand,
            ["GoForward"] = MapGoForwardCommand,
            ["Eval"] = MapEvalCommand
        };

    private IOffscreenControlAdapter? _boundAdapter;

    public UniversalOffscreenViewHandler() : base(Mapper, CommandMapper)
    {
    }

    public UniversalOffscreenViewHandler(IOffscreenControlAdapter explicitAdapter) : base(Mapper, CommandMapper)
    {
        _boundAdapter = explicitAdapter;
    }

    protected override TerminalOffscreenPlatformView CreatePlatformView() => new();

    public override void SetVirtualView(IView view)
    {
        if (_boundAdapter is not null && VirtualView is not null)
        {
            _boundAdapter.Detach(VirtualView);
        }

        base.SetVirtualView(view);

        var registry = MauiContext?.Services.GetService<TerminalOffscreenRegistry>()
            ?? TerminalOffscreenRegistry.Default;

        _boundAdapter ??= registry.Resolve(view);
        PlatformView.Adapter = _boundAdapter;

        _boundAdapter?.Attach(view, () => PlatformView.Invalidate());
        PlatformView.Invalidate();
    }

    protected override void DisconnectHandler(TerminalOffscreenPlatformView platformView)
    {
        if (_boundAdapter is not null && VirtualView is not null)
        {
            _boundAdapter.Detach(VirtualView);
        }
        base.DisconnectHandler(platformView);
    }

    public static void MapInvalidate(UniversalOffscreenViewHandler handler, IView view) =>
        handler.PlatformView.Invalidate();

    public static void MapInvalidateCommand(UniversalOffscreenViewHandler handler, IView view, object? args) =>
        handler.PlatformView.Invalidate();

    public static void MapReloadCommand(UniversalOffscreenViewHandler handler, IView view, object? args)
    {
        if (handler._boundAdapter is WebView2OffscreenAdapter webAdapter && view is IWebView wv)
            webAdapter.Reload(wv);
        handler.PlatformView.Invalidate();
    }

    public static void MapGoBackCommand(UniversalOffscreenViewHandler handler, IView view, object? args)
    {
        if (handler._boundAdapter is WebView2OffscreenAdapter webAdapter && view is IWebView wv)
            webAdapter.GoBack(wv);
        handler.PlatformView.Invalidate();
    }

    public static void MapGoForwardCommand(UniversalOffscreenViewHandler handler, IView view, object? args)
    {
        if (handler._boundAdapter is WebView2OffscreenAdapter webAdapter && view is IWebView wv)
            webAdapter.GoForward(wv);
        handler.PlatformView.Invalidate();
    }

    public static void MapEvalCommand(UniversalOffscreenViewHandler handler, IView view, object? args)
    {
        if (handler._boundAdapter is WebView2OffscreenAdapter webAdapter && view is IWebView wv && args is string script)
            webAdapter.Eval(wv, script);
        handler.PlatformView.Invalidate();
    }
}
