using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Handlers;
using Platform.Maui.Terminal.Compositor;
using SkiaSharp;

namespace Platform.Maui.Terminal.Handlers;

/// <summary>
/// Base ViewHandler for all Terminal backend controls, bridging MAUI's IView properties,
/// Measure (GetDesiredSize), and Arrange (PlatformArrange) to <see cref="TerminalView"/>.
/// </summary>
public abstract class TerminalViewHandler<TVirtualView, TPlatformView> : ViewHandler<TVirtualView, TPlatformView>
    where TVirtualView : class, IView
    where TPlatformView : TerminalView
{
    public static IPropertyMapper<IView, TerminalViewHandler<TVirtualView, TPlatformView>> BaseTerminalViewMapper =
        new PropertyMapper<IView, TerminalViewHandler<TVirtualView, TPlatformView>>(ViewMapper)
        {
            [nameof(IView.Visibility)] = MapVisibility,
            [nameof(IView.IsEnabled)] = MapIsEnabled,
            [nameof(IView.Opacity)] = MapOpacity,
            [nameof(IView.Background)] = MapBackground,
            [nameof(VisualElement.BackgroundColor)] = MapBackgroundColor,
            [nameof(IView.TranslationX)] = MapTranslationX,
            [nameof(IView.TranslationY)] = MapTranslationY,
            [nameof(IView.Scale)] = MapScale,
            [nameof(IView.Rotation)] = MapRotation,
            [nameof(IView.Width)] = MapDimensions,
            [nameof(IView.Height)] = MapDimensions,
            [nameof(IView.MinimumWidth)] = MapDimensions,
            [nameof(IView.MinimumHeight)] = MapDimensions,
        };

    protected TerminalViewHandler(IPropertyMapper mapper, CommandMapper? commandMapper = null)
        : base(mapper, commandMapper)
    {
    }

    public override void SetVirtualView(IView view)
    {
        base.SetVirtualView(view);
        PlatformView.VirtualView = view;
    }

    public override Size GetDesiredSize(double widthConstraint, double heightConstraint)
    {
        return PlatformView.Measure(widthConstraint, heightConstraint);
    }

    public override void PlatformArrange(Rect rect)
    {
        PlatformView.Arrange(rect);
    }

    public static void MapVisibility(TerminalViewHandler<TVirtualView, TPlatformView> handler, IView view)
    {
        handler.PlatformView.IsVisible = view.Visibility == Visibility.Visible;
        handler.PlatformView.InvalidateLayout();
    }

    public static void MapIsEnabled(TerminalViewHandler<TVirtualView, TPlatformView> handler, IView view)
    {
        handler.PlatformView.IsEnabled = view.IsEnabled;
        handler.PlatformView.Invalidate();
    }

    public static void MapOpacity(TerminalViewHandler<TVirtualView, TPlatformView> handler, IView view)
    {
        handler.PlatformView.Opacity = (float)Math.Clamp(view.Opacity, 0.0, 1.0);
        handler.PlatformView.Invalidate();
    }

    public static void MapBackground(TerminalViewHandler<TVirtualView, TPlatformView> handler, IView view)
    {
        if (view.Background is SolidPaint solid && solid.Color is not null)
        {
            handler.PlatformView.BackgroundColor = TerminalView.ToSKColor(solid.Color);
        }
        else if (view is VisualElement ve && ve.BackgroundColor is not null)
        {
            handler.PlatformView.BackgroundColor = TerminalView.ToSKColor(ve.BackgroundColor);
        }
        handler.PlatformView.Invalidate();
    }

    public static void MapBackgroundColor(TerminalViewHandler<TVirtualView, TPlatformView> handler, IView view)
    {
        if (view is VisualElement ve && ve.BackgroundColor is not null)
        {
            handler.PlatformView.BackgroundColor = TerminalView.ToSKColor(ve.BackgroundColor);
            handler.PlatformView.Invalidate();
        }
    }

    public static void MapTranslationX(TerminalViewHandler<TVirtualView, TPlatformView> handler, IView view)
    {
        handler.PlatformView.TranslationX = (float)view.TranslationX;
        handler.PlatformView.Invalidate();
    }

    public static void MapTranslationY(TerminalViewHandler<TVirtualView, TPlatformView> handler, IView view)
    {
        handler.PlatformView.TranslationY = (float)view.TranslationY;
        handler.PlatformView.Invalidate();
    }

    public static void MapScale(TerminalViewHandler<TVirtualView, TPlatformView> handler, IView view)
    {
        handler.PlatformView.Scale = (float)view.Scale;
        handler.PlatformView.Invalidate();
    }

    public static void MapRotation(TerminalViewHandler<TVirtualView, TPlatformView> handler, IView view)
    {
        handler.PlatformView.Rotation = (float)view.Rotation;
        handler.PlatformView.Invalidate();
    }

    public static void MapDimensions(TerminalViewHandler<TVirtualView, TPlatformView> handler, IView view)
    {
        handler.PlatformView.InvalidateLayout();
    }
}
