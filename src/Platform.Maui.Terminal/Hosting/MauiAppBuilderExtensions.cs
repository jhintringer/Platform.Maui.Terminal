using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Dispatching;
using Microsoft.Maui.Hosting;
using Platform.Maui.Terminal.Adapters;
using Platform.Maui.Terminal.Compositor;
using Platform.Maui.Terminal.Essentials;
using Platform.Maui.Terminal.Essentials.Hosting;
using Platform.Maui.Terminal.Handlers;
using Platform.Maui.Terminal.Platform;
using Platform.Maui.Terminal.Terminal;
using SkiaSharp.Views.Maui;
using SkiaSharp.Views.Maui.Controls;

namespace Platform.Maui.Terminal.Hosting;

/// <summary>
/// Configuration options for the .NET 10 MAUI Terminal (Sixel) backend.
/// </summary>
public sealed class TerminalOptions
{
    public int TargetFps { get; set; } = 30;
    public bool EnableSixelBandDiffing { get; set; } = true;
    public int DefaultPixelWidth { get; set; } = 1280;
    public int DefaultPixelHeight { get; set; } = 720;
}

/// <summary>
/// <see cref="MauiAppBuilder"/> extensions for configuring the .NET 10 MAUI Terminal (Sixel) backend,
/// following the same pattern as <c>UseMauiAppLinuxGtk4&lt;TApp&gt;()</c> and <c>UseMauiAppWeb&lt;TApp&gt;()</c>.
/// </summary>
public static class MauiAppBuilderExtensions
{
    /// <summary>
    /// Configures the <see cref="MauiAppBuilder"/> to run <typeparamref name="TApp"/> inside the
    /// Terminal Sixel offscreen SkiaSharp backend, registering all standard MAUI control handlers,
    /// Essentials services, and universal offscreen SkiaSharp adapters.
    /// </summary>
    public static MauiAppBuilder UseMauiAppTerminal<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TApp>(
        this MauiAppBuilder builder,
        Action<TerminalOptions>? configure = null)
        where TApp : class, IApplication
    {
        builder.UseMauiApp<TApp>();
        builder.UseTerminalPlatform(configure);
        return builder;
    }

    /// <summary>
    /// Registers the Terminal platform handlers, dispatcher, essentials, and universal offscreen adapters
    /// on an existing <see cref="MauiAppBuilder"/>.
    /// </summary>
    public static MauiAppBuilder UseTerminalPlatform(
        this MauiAppBuilder builder,
        Action<TerminalOptions>? configure = null)
    {
        var options = new TerminalOptions();
        configure?.Invoke(options);

        var provider = new TerminalDispatcherProvider();
        DispatcherProvider.SetCurrent(provider);

        builder.Services.TryAddSingleton(options);
        builder.Services.TryAddSingleton(TerminalOffscreenRegistry.Default);
        builder.Services.TryAddSingleton<IDispatcherProvider>(_ => provider);
        builder.Services.TryAddSingleton<IDispatcher>(_ => TerminalDispatcher.Main);
        builder.Services.Replace(ServiceDescriptor.Singleton<IFontRegistrar, TerminalFontRegistrar>());

        builder.AddTerminalEssentials();

        builder.ConfigureMauiHandlers(handlers =>
        {
            // Application, Window, Page & Navigation containers
            handlers.AddHandler<IApplication, TerminalApplicationHandler>();
            handlers.AddHandler<Application, TerminalApplicationHandler>();
            handlers.AddHandler<IWindow, TerminalWindowHandler>();
            handlers.AddHandler<Window, TerminalWindowHandler>();
            handlers.AddHandler<ContentPage, TerminalPageHandler>();
            handlers.AddHandler<Page, TerminalPageHandler>();
            handlers.AddHandler<TabbedPage, TerminalTabbedPageHandler>();
            handlers.AddHandler<NavigationPage, TerminalNavigationPageHandler>();
            handlers.AddHandler<Shell, TerminalShellHandler>();
            handlers.AddHandler<ShellItem, TerminalShellItemHandler>();
            handlers.AddHandler<TabBar, TerminalShellItemHandler>();
            handlers.AddHandler<FlyoutItem, TerminalShellItemHandler>();
            handlers.AddHandler<ShellSection, TerminalShellSectionHandler>();
            handlers.AddHandler<Tab, TerminalShellSectionHandler>();
            handlers.AddHandler<ShellContent, TerminalShellContentHandler>();

            // Layouts & containers
            handlers.AddHandler<Layout, TerminalLayoutHandler>();
            handlers.AddHandler<Grid, TerminalLayoutHandler>();
            handlers.AddHandler<StackLayout, TerminalLayoutHandler>();
            handlers.AddHandler<VerticalStackLayout, TerminalLayoutHandler>();
            handlers.AddHandler<HorizontalStackLayout, TerminalLayoutHandler>();
            handlers.AddHandler<FlexLayout, TerminalLayoutHandler>();
            handlers.AddHandler<AbsoluteLayout, TerminalLayoutHandler>();
            handlers.AddHandler<ContentView, TerminalContentViewHandler>();
            handlers.AddHandler<Border, TerminalBorderHandler>();
#pragma warning disable CS0618 // Keep existing applications using legacy Frame controls working.
            handlers.AddHandler<Frame, TerminalBorderHandler>();
#pragma warning restore CS0618
            handlers.AddHandler<ScrollView, TerminalScrollViewHandler>();

            // Basic display controls
            handlers.AddHandler<Label, TerminalLabelHandler>();
            handlers.AddHandler<Button, TerminalButtonHandler>();
            handlers.AddHandler<BoxView, TerminalShapeViewHandler>();
            handlers.AddHandler<Shape, TerminalShapeViewHandler>();
            handlers.AddHandler<Rectangle, TerminalShapeViewHandler>();
            handlers.AddHandler<Ellipse, TerminalShapeViewHandler>();
            handlers.AddHandler<Image, TerminalImageHandler>();
            handlers.AddHandler<GraphicsView, TerminalGraphicsViewHandler>();

            // Interactive input controls
            handlers.AddHandler<Entry, TerminalEntryHandler>();
            handlers.AddHandler<Editor, TerminalEditorHandler>();
            handlers.AddHandler<Picker, TerminalPickerHandler>();
            handlers.AddHandler<Switch, TerminalSwitchHandler>();
            handlers.AddHandler<CheckBox, TerminalCheckBoxHandler>();
            handlers.AddHandler<RadioButton, TerminalRadioButtonHandler>();
            handlers.AddHandler<Slider, TerminalSliderHandler>();
            handlers.AddHandler<Stepper, TerminalStepperHandler>();
            handlers.AddHandler<ProgressBar, TerminalProgressBarHandler>();
            handlers.AddHandler<ActivityIndicator, TerminalActivityIndicatorHandler>();

            // Universal Offscreen SkiaSharp Adapters (SKCanvasView, WebView, FrameBuffer)
            handlers.AddHandler<SKCanvasView, UniversalOffscreenViewHandler>();
            handlers.AddHandler<ISKCanvasView, UniversalOffscreenViewHandler>();
            handlers.AddHandler<WebView, UniversalOffscreenViewHandler>();
            handlers.AddHandler<TerminalOffscreenFrameView, UniversalOffscreenViewHandler>();
            handlers.AddHandler<IOffscreenFrameSource, UniversalOffscreenViewHandler>();
        });

        return builder;
    }

    /// <summary>
    /// Registers a custom <see cref="IOffscreenControlAdapter"/> for <typeparamref name="TView"/>
    /// so any third-party control (e.g. <c>MapControl</c>, <c>MapLibreView</c>, <c>CameraView</c>)
    /// is rendered offscreen into the Terminal Sixel compositor.
    /// </summary>
    public static MauiAppBuilder AddTerminalOffscreenAdapter<
        TView,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TAdapter>(
        this MauiAppBuilder builder)
        where TView : class, IView
        where TAdapter : class, IOffscreenControlAdapter, new()
    {
        var adapter = new TAdapter();
        TerminalOffscreenRegistry.Default.Register(adapter);

        builder.ConfigureMauiHandlers(handlers =>
        {
            handlers.AddHandler<TView, UniversalOffscreenViewHandler>();
        });

        return builder;
    }

    /// <summary>
    /// Registers a custom <see cref="IOffscreenControlAdapter"/> instance for <typeparamref name="TView"/>.
    /// </summary>
    public static MauiAppBuilder AddTerminalOffscreenAdapter<TView>(
        this MauiAppBuilder builder,
        IOffscreenControlAdapter adapter)
        where TView : class, IView
    {
        TerminalOffscreenRegistry.Default.Register(adapter);

        builder.ConfigureMauiHandlers(handlers =>
        {
            handlers.AddHandler<TView, UniversalOffscreenViewHandler>();
        });

        return builder;
    }
}
