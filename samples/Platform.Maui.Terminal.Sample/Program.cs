using CommunityToolkit.Maui.Views;
using Mapsui;
using Mapsui.Projections;
using Platform.Maui.Terminal.Adapters;
using Platform.Maui.Terminal.Essentials.Hosting;
using Platform.Maui.Terminal.Hosting;
using Platform.Maui.Terminal.Platform;
using SkiaSharp;
using SkiaSharp.Views.Maui;
using SkiaSharp.Views.Maui.Controls;

namespace Platform.Maui.Terminal.Sample;

public sealed class Program : TerminalMauiApplication {
  protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

  public static int Main(string[] args) {
    using var app = new Program();

    // Optional headless multi-tab preview mode: --render-all-tabs <outputDirectory>
    int allTabsIdx = Array.IndexOf(args, "--render-all-tabs");
    if (allTabsIdx >= 0 && allTabsIdx + 1 < args.Length) {
      string outDir = System.IO.Path.GetFullPath(args[allTabsIdx + 1]);
      Directory.CreateDirectory(outDir);
      using var ms = new MemoryStream();
      app.Initialize(1280, 760, ms);

      var webAdapter = TerminalOffscreenRegistry.Default.GetAdapter<WebView2OffscreenAdapter>();

      if (app.Application.Windows[0].Content is Shell shell && shell.CurrentItem is not null) {
        var sections = shell.CurrentItem.Items;
        for (int i = 0; i < sections.Count; i++) {
          shell.CurrentItem.CurrentItem = sections[i];
          app.RenderSingleSixelFrame(forceFullFrame: true);
          if (webAdapter is not null) {
            webAdapter.WaitForPendingLoadsAsync(TimeSpan.FromSeconds(14)).GetAwaiter().GetResult();
          }
          string sixel = app.RenderSingleSixelFrame(forceFullFrame: true);
          var bmp = app.Compositor.Bitmap!;
          using var image = SKImage.FromBitmap(bmp);
          using var data = image.Encode(SKEncodedImageFormat.Png, 100);
          string filePath = System.IO.Path.Combine(outDir, $"tab-{i + 1}.png");
          using var fs = File.OpenWrite(filePath);
          data.SaveTo(fs);
          Console.WriteLine($"Tab {i + 1} ({sections[i].Title}) -> {filePath} (Sixel: {sixel.Length:N0} bytes)");
        }
      } else if (app.Application.Windows[0].Content is TabbedPage tabbedPage) {
        for (int i = 0; i < tabbedPage.Children.Count; i++) {
          tabbedPage.CurrentPage = tabbedPage.Children[i];
          string sixel = app.RenderSingleSixelFrame(forceFullFrame: true);
          var bmp = app.Compositor.Bitmap!;
          using var image = SKImage.FromBitmap(bmp);
          using var data = image.Encode(SKEncodedImageFormat.Png, 100);
          string filePath = System.IO.Path.Combine(outDir, $"tab-{i + 1}.png");
          using var fs = File.OpenWrite(filePath);
          data.SaveTo(fs);
          Console.WriteLine($"Tab {i + 1} ({tabbedPage.Children[i].Title}) -> {filePath} (Sixel: {sixel.Length:N0} bytes)");
        }
      }
      return 0;
    }
    int previewIdx = Array.IndexOf(args, "--render-preview");
    if (previewIdx >= 0 && previewIdx + 1 < args.Length) {
      string outPath = args[previewIdx + 1];
      using var ms = new MemoryStream();
      app.Initialize(1280, 760, ms);
      string sixel = app.RenderSingleSixelFrame(forceFullFrame: true);
      var bmp = app.Compositor.Bitmap!;

      using var image = SKImage.FromBitmap(bmp);
      using var data = image.Encode(SKEncodedImageFormat.Png, 100);
      Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(outPath))!);
      using var fs = File.OpenWrite(outPath);
      data.SaveTo(fs);

      Console.WriteLine($"Rendered Terminal MAUI frame ({app.Compositor.Geometry.PixelWidth}x{app.Compositor.Geometry.PixelHeight}) -> {outPath}");
      Console.WriteLine($"Generated Sixel payload length: {sixel.Length:N0} bytes");
      return 0;
    }

    app.Run(args);
    return Environment.ExitCode;
  }
}

public static class MauiProgram {
  public static MauiApp CreateMauiApp() {
    var builder = MauiApp.CreateBuilder();
    builder
        .UseMauiAppTerminal<SampleApp>(options => {
          options.TargetFps = 120;
          options.EnableSixelBandDiffing = true;
        })
        .UseSampleMapsuiAndCamera()
        .AddTerminalEssentials();

    return builder.Build();
  }
}

public sealed class SampleApp : Application {
  protected override Window CreateWindow(IActivationState? activationState) {
    return new Window(new AppShell()) {
      Title = ".NET 10 MAUI Terminal (Sixel) — AppShell Interactive & Offscreen Suite"
    };
  }
}

public sealed class AppShell : Shell {
  public AppShell() {
    Title = "MAUI Terminal AppShell";
    FlyoutBehavior = FlyoutBehavior.Flyout;
    BackgroundColor = Color.FromRgb(15, 23, 42);

    var mainTabBar = new TabBar { Title = "Terminal Suite", Route = "suite" };

    var interactivePage = BuildInteractiveControlsTab();
    var scrollImagePage = BuildScrollViewAndImageTab();
    var mapPage = BuildMapsuiTab();
    var webPage = BuildWebViewTab();
    var cameraPage = BuildCameraAndSkiaTab();

    mainTabBar.Items.Add(new ShellContent { Title = interactivePage.Title, Route = "interactive", Content = interactivePage });
    mainTabBar.Items.Add(new ShellContent { Title = scrollImagePage.Title, Route = "scroll", Content = scrollImagePage });
    mainTabBar.Items.Add(new ShellContent { Title = mapPage.Title, Route = "map", Content = mapPage });
    mainTabBar.Items.Add(new ShellContent { Title = webPage.Title, Route = "web", Content = webPage });
    mainTabBar.Items.Add(new ShellContent { Title = cameraPage.Title, Route = "camera", Content = cameraPage });

    Items.Add(mainTabBar);
  }

  private static ContentPage BuildInteractiveControlsTab() {
    var statusLabel = new Label {
      Text = "Ready — Drag sliders or scroll content with the mouse. Resize terminal to test responsive layout.",
      TextColor = Color.FromRgb(56, 189, 248),
      FontSize = 13
    };

    string[] resourceImages = ["maui_terminal_hero.png", "dotnet_bot.png", "station_alpha.png", "station_beta.png"];
    int currentImageIndex = 0;

    var heroImage = new Image {
      Source = resourceImages[0],
      Aspect = Aspect.AspectFit,
      HeightRequest = 140
    };

    var operatorEntry = new Entry {
      Text = "Commander Shepard",
      Placeholder = "Enter operator call-sign..."
    };

    var passwordEntry = new Entry {
      Text = "normandy-sr2",
      Placeholder = "Enter access token...",
      IsPassword = true
    };

    var modePicker = new Picker {
      Title = "Select Telemetry Mode..."
    };
    modePicker.Items.Add("Sixel High-Speed Band Diffing");
    modePicker.Items.Add("Full-Frame Sixel Refresh");
    modePicker.Items.Add("Tactical Low-Bandwidth Mode");
    modePicker.Items.Add("Diagnostic Overlay Mode");
    modePicker.SelectedIndex = 0;

    var progressBar = new ProgressBar {
      Progress = 0.65,
      ProgressColor = Color.FromRgb(16, 185, 129)
    };

    var gainSlider = new Slider {
      Minimum = 0,
      Maximum = 100,
      Value = 65
    };

    var sliderValueLabel = new Label {
      Text = "Signal Gain (Drag Slider with Mouse): 65%",
      TextColor = Colors.White,
      FontSize = 13
    };

    gainSlider.ValueChanged += (_, e) => {
      sliderValueLabel.Text = $"Signal Gain (Drag Slider with Mouse): {e.NewValue:F0}%";
      progressBar.Progress = e.NewValue / 100.0;
      statusLabel.Text = $"Slider dragged -> {e.NewValue:F1}%";
    };

    var activeSwitch = new Switch { IsToggled = true };
    var encryptionCheck = new CheckBox { IsChecked = true };

    int clickCount = 0;
    var actionBtn = new Button {
      Text = "Execute Telemetry Pulse (0)",
      BackgroundColor = Color.FromRgb(79, 70, 229),
      TextColor = Colors.White
    };
    actionBtn.Clicked += (_, _) => {
      clickCount++;
      currentImageIndex = (currentImageIndex + 1) % resourceImages.Length;
      actionBtn.Text = $"Execute Telemetry Pulse ({clickCount})";
      heroImage.Source = resourceImages[currentImageIndex];
      statusLabel.Text = $"Pulse #{clickCount} -> Switched Image Source to Resources/Images/{resourceImages[currentImageIndex]}";
    };

    operatorEntry.TextChanged += (_, e) => {
      statusLabel.Text = $"Operator updated: {e.NewTextValue}";
    };

    modePicker.SelectedIndexChanged += (_, _) => {
      statusLabel.Text = $"Selected Picker Mode: {modePicker.SelectedItem}";
    };

    var topRowGrid = new Grid {
      ColumnSpacing = 14,
      ColumnDefinitions = {
        new ColumnDefinition(GridLength.Star),
        new ColumnDefinition(new GridLength(360))
      }
    };

    var credentialsCard = new Border {
      BackgroundColor = Color.FromRgb(30, 41, 59),
      Stroke = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
      StrokeThickness = 1,
      Padding = new Thickness(14),
      Content = new VerticalStackLayout {
        Spacing = 8,
        Children = {
          new Label { Text = "Operator Call-Sign (Entry):", FontAttributes = FontAttributes.Bold },
          operatorEntry,
          new Label { Text = "Security Token (Password Entry):", FontAttributes = FontAttributes.Bold },
          passwordEntry,
          new Label { Text = "Sixel Pipeline Mode (Picker with Dropdown Overlay):", FontAttributes = FontAttributes.Bold },
          modePicker
        }
      }
    };

    var imageCard = new Border {
      BackgroundColor = Color.FromRgb(30, 41, 59),
      Stroke = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
      StrokeThickness = 1,
      Padding = new Thickness(12),
      Content = new VerticalStackLayout {
        Spacing = 8,
        Children = {
          new Label {
            Text = "Native MAUI <Image> (Resources/Images):",
            FontAttributes = FontAttributes.Bold,
            TextColor = Colors.White
          },
          heroImage,
          new Label {
            Text = "Source=\"maui_terminal_hero.png\" (from Resources/Images)",
            FontSize = 11.5,
            TextColor = Color.FromRgb(148, 163, 184)
          }
        }
      }
    };

    topRowGrid.Add(credentialsCard, 0, 0);
    topRowGrid.Add(imageCard, 1, 0);

    var formStack = new VerticalStackLayout {
      Spacing = 12,
      Padding = new Thickness(16),
      Children =
        {
                new Label
                {
                    Text = ".NET 10 MAUI — Interactive Terminal Control Suite",
                    FontSize = 20,
                    FontAttributes = FontAttributes.Bold,
                    TextColor = Colors.White
                },
                statusLabel,
                topRowGrid,
                new Border
                {
                    BackgroundColor = Color.FromRgb(30, 41, 59),
                    Stroke = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                    StrokeThickness = 1,
                    Padding = new Thickness(14),
                    Content = new VerticalStackLayout
                    {
                        Spacing = 10,
                        Children =
                        {
                            sliderValueLabel,
                            gainSlider,
                            progressBar,
                            new HorizontalStackLayout
                            {
                                Spacing = 18,
                                Children =
                                {
                                    new Label { Text = "Live Sixel Stream:", VerticalTextAlignment = TextAlignment.Center },
                                    activeSwitch,
                                    new Label { Text = "AES-256 Channel:", VerticalTextAlignment = TextAlignment.Center },
                                    encryptionCheck,
                                    actionBtn
                                }
                            }
                        }
                    }
                }
            }
    };

    return new ContentPage {
      Title = "Interactive UI",
      BackgroundColor = Color.FromRgb(15, 23, 42),
      Content = new ScrollView { Content = formStack }
    };
  }

  private static ContentPage BuildScrollViewAndImageTab() {
    string currentSource = "maui_terminal_hero.png";

    var showcaseImage = new Image {
      Source = currentSource,
      Aspect = Aspect.AspectFit,
      HeightRequest = 175
    };

    var svgPreviewImage = new Image {
      Source = "dotnet_bot.png", // Resolved from Resources/Images/dotnet_bot.svg via MAUI convention
      Aspect = Aspect.AspectFit,
      WidthRequest = 84,
      HeightRequest = 64
    };

    var imageInfoLabel = new Label {
      Text = $"Source: \"{currentSource}\" (Resources/Images) | Aspect: AspectFit",
      TextColor = Color.FromRgb(56, 189, 248),
      FontSize = 12
    };

    void UpdateImageStatus() {
      imageInfoLabel.Text = $"Source: \"{currentSource}\" | Aspect: {showcaseImage.Aspect} | H: {showcaseImage.HeightRequest:F0}px";
    }

    var heroPngBtn = new Button { Text = "Hero PNG" };
    heroPngBtn.Clicked += (_, _) => {
      currentSource = "maui_terminal_hero.png";
      showcaseImage.Source = currentSource;
      UpdateImageStatus();
    };

    var botSvgBtn = new Button { Text = "Bot SVG (.png)" };
    botSvgBtn.Clicked += (_, _) => {
      currentSource = "dotnet_bot.png";
      showcaseImage.Source = currentSource;
      UpdateImageStatus();
    };

    var stationPngBtn = new Button { Text = "Station PNG" };
    stationPngBtn.Clicked += (_, _) => {
      currentSource = "station_alpha.png";
      showcaseImage.Source = currentSource;
      UpdateImageStatus();
    };

    var heightSlider = new Slider {
      Minimum = 90,
      Maximum = 220,
      Value = 175
    };
    heightSlider.ValueChanged += (_, e) => {
      showcaseImage.HeightRequest = e.NewValue;
      UpdateImageStatus();
    };

    var fitBtn = new Button { Text = "AspectFit" };
    fitBtn.Clicked += (_, _) => { showcaseImage.Aspect = Aspect.AspectFit; UpdateImageStatus(); };

    var fillBtn = new Button { Text = "Fill" };
    fillBtn.Clicked += (_, _) => { showcaseImage.Aspect = Aspect.Fill; UpdateImageStatus(); };

    var aspectFillBtn = new Button { Text = "AspectFill" };
    aspectFillBtn.Clicked += (_, _) => { showcaseImage.Aspect = Aspect.AspectFill; UpdateImageStatus(); };

    var leftPanel = new Border {
      BackgroundColor = Color.FromRgb(30, 41, 59),
      Stroke = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
      StrokeThickness = 1,
      Padding = new Thickness(14),
      Content = new VerticalStackLayout {
        Spacing = 9,
        Children = {
          new Label {
            Text = "Native <Image> from Resources/Images",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            TextColor = Colors.White
          },
          imageInfoLabel,
          showcaseImage,
          new HorizontalStackLayout {
            Spacing = 8,
            Children = { heroPngBtn, botSvgBtn, stationPngBtn }
          },
          new HorizontalStackLayout {
            Spacing = 8,
            Children = { fitBtn, fillBtn, aspectFillBtn }
          },
          new Label { Text = "Drag Slider to Resize Image Height (90px - 220px):", FontSize = 12.5 },
          heightSlider,
          new HorizontalStackLayout {
            Spacing = 10,
            Children = {
              svgPreviewImage,
              new VerticalStackLayout {
                Spacing = 2,
                Children = {
                  new Label { Text = "SVG Resource: dotnet_bot.svg", FontAttributes = FontAttributes.Bold, FontSize = 12.5 },
                  new Label { Text = "Loaded via Source=\"dotnet_bot.png\"", FontSize = 11.5, TextColor = Color.FromRgb(148, 163, 184) }
                }
              }
            }
          }
        }
      }
    };

    // Right panel: Interactive ScrollView with 16 rich telemetry items + native Resources/Images icons
    var scrollStatusLabel = new Label {
      Text = "ScrollY: 0 px — Drag list content, drag scrollbar thumb, or use Mouse Wheel",
      TextColor = Color.FromRgb(16, 185, 129),
      FontSize = 12.5
    };

    var itemsStack = new VerticalStackLayout {
      Spacing = 10,
      Padding = new Thickness(6, 4, 18, 8)
    };

    string[] stations = [
      "Alpha-01 Orbital Relay", "Beta-02 Deep Space Array", "Gamma-03 Sixel Uplink",
      "Delta-04 Quantum Transceiver", "Epsilon-05 Polar Beacon", "Zeta-06 Lunar Gateway",
      "Eta-07 Skia Compositor Node", "Theta-08 Cryo Telemetry", "Iota-09 Horizon Sensor",
      "Kappa-10 Solar Collector", "Lambda-11 Lagrange Probe", "Mu-12 Ion Thruster Bay",
      "Nu-13 Starlight Spectrometer", "Xi-14 AtmosphericLidar", "Omicron-15 Subspace Core",
      "Pi-16 Sentinel Outpost"
    ];

    string[] stationBadges = [
      "station_alpha.png",
      "station_beta.png",
      "station_gamma.png",
      "station_delta.png"
    ];

    SKColor[] accents = [
      new SKColor(56, 189, 248),
      new SKColor(16, 185, 129),
      new SKColor(168, 85, 247),
      new SKColor(250, 204, 21)
    ];

    for (int i = 0; i < stations.Length; i++) {
      int idx = i + 1;
      string stationName = stations[i];
      string badgeFile = stationBadges[i % stationBadges.Length];
      var accent = accents[i % accents.Length];
      double load = 0.25 + ((i * 19) % 70) / 100.0;

      var badgeImg = new Image {
        Source = badgeFile,
        WidthRequest = 42,
        HeightRequest = 42,
        Aspect = Aspect.AspectFit
      };

      var pingBtn = new Button {
        Text = "Inspect",
        BackgroundColor = Color.FromRgb(51, 65, 85),
        TextColor = Colors.White
      };
      pingBtn.Clicked += (_, _) => {
        scrollStatusLabel.Text = $"Selected Node #{idx:D2}: {stationName} (Load {load * 100:F0}%)";
      };

      var cardRow = new Grid {
        ColumnSpacing = 10,
        ColumnDefinitions = {
          new ColumnDefinition(new GridLength(46)),
          new ColumnDefinition(GridLength.Star),
          new ColumnDefinition(new GridLength(90))
        }
      };

      var detailsStack = new VerticalStackLayout {
        Spacing = 4,
        Children = {
          new Label {
            Text = $"{stationName}",
            FontAttributes = FontAttributes.Bold,
            FontSize = 13.5,
            TextColor = Colors.White
          },
          new Label {
            Text = $"Channel Bandwidth: {load * 100:F0}% • Status: NOMINAL",
            FontSize = 11.5,
            TextColor = Color.FromRgb(148, 163, 184)
          },
          new ProgressBar {
            Progress = load,
            ProgressColor = Color.FromRgba(accent.Red, accent.Green, accent.Blue, (byte)255)
          }
        }
      };

      cardRow.Add(badgeImg, 0, 0);
      cardRow.Add(detailsStack, 1, 0);
      cardRow.Add(pingBtn, 2, 0);

      itemsStack.Children.Add(new Border {
        BackgroundColor = Color.FromRgb(15, 23, 42),
        Stroke = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
        StrokeThickness = 1,
        Padding = new Thickness(10, 8),
        Content = cardRow
      });
    }

    var demoScrollView = new ScrollView {
      Orientation = ScrollOrientation.Vertical,
      Content = itemsStack
    };

    demoScrollView.Scrolled += (_, e) => {
      scrollStatusLabel.Text = $"ScrollY: {e.ScrollY:F0} px — Drag list content, drag scrollbar thumb, or use Mouse Wheel";
    };

    var topBtn = new Button { Text = "Scroll Top" };
    topBtn.Clicked += (_, _) => _ = demoScrollView.ScrollToAsync(0, 0, false);

    var midBtn = new Button { Text = "Scroll 500px" };
    midBtn.Clicked += (_, _) => _ = demoScrollView.ScrollToAsync(0, 500, false);

    var botBtn = new Button { Text = "Scroll Bottom" };
    botBtn.Clicked += (_, _) => _ = demoScrollView.ScrollToAsync(0, 2000, false);

    var rightGrid = new Grid {
      RowSpacing = 8,
      RowDefinitions = {
        new RowDefinition(GridLength.Auto),
        new RowDefinition(GridLength.Auto),
        new RowDefinition(GridLength.Star)
      }
    };

    rightGrid.Add(new HorizontalStackLayout {
      Spacing = 8,
      Children = {
        new Label {
          Text = "ScrollView Demo (16 Image Cards):",
          FontSize = 16,
          FontAttributes = FontAttributes.Bold,
          VerticalTextAlignment = TextAlignment.Center,
          TextColor = Colors.White
        },
        topBtn,
        midBtn,
        botBtn
      }
    }, 0, 0);
    rightGrid.Add(scrollStatusLabel, 0, 1);
    rightGrid.Add(demoScrollView, 0, 2);

    var rightPanel = new Border {
      BackgroundColor = Color.FromRgb(30, 41, 59),
      Stroke = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
      StrokeThickness = 1,
      Padding = new Thickness(14),
      Content = rightGrid
    };

    var pageGrid = new Grid {
      Padding = new Thickness(14),
      ColumnSpacing = 14,
      ColumnDefinitions = {
        new ColumnDefinition(new GridLength(430)),
        new ColumnDefinition(GridLength.Star)
      }
    };

    pageGrid.Add(leftPanel, 0, 0);
    pageGrid.Add(rightPanel, 1, 0);

    return new ContentPage {
      Title = "ScrollView & Image",
      BackgroundColor = Color.FromRgb(15, 23, 42),
      Content = pageGrid
    };
  }

  private static ContentPage BuildMapsuiTab() {
    var mapView = new TerminalMapsuiView(includeOpenStreetMapTiles: true);

    var gpsStatusLabel = new Label {
      Text = "GPS: Fetching system location...",
      TextColor = Color.FromRgb(16, 185, 129),
      FontSize = 12,
      VerticalTextAlignment = TextAlignment.Center
    };

    mapView.GpsLocationCentered += (_, location) => {
      string acc = location.Accuracy is > 0 ? $" ±{location.Accuracy:F0}m" : string.Empty;
      gpsStatusLabel.Text = $"● GPS: {location.Latitude:F4}°, {location.Longitude:F4}°{acc}";
    };

    async Task LocateAndCenterOnSystemGpsAsync() {
      gpsStatusLabel.Text = "GPS: Querying system sensor...";
      var location = await mapView.CenterOnSystemGpsLocationAsync(zoomResolution: 38.0);
      if (location is not null) {
        string acc = location.Accuracy is > 0 ? $" ±{location.Accuracy:F0}m" : string.Empty;
        gpsStatusLabel.Text = $"● GPS: {location.Latitude:F4}°, {location.Longitude:F4}°{acc}";
      } else {
        gpsStatusLabel.Text = "GPS: Unavailable";
      }
    }

    // Automatically fetch the current system GPS location and center the map once fetched
    _ = LocateAndCenterOnSystemGpsAsync();

    var locateGpsBtn = new Button { Text = "Locate Me (GPS)" };
    locateGpsBtn.Clicked += (_, _) => _ = LocateAndCenterOnSystemGpsAsync();

    var zoomInBtn = new Button { Text = "Zoom (+)" };
    zoomInBtn.Clicked += (_, _) => mapView.ZoomIn();

    var zoomOutBtn = new Button { Text = "Zoom (-)" };
    zoomOutBtn.Clicked += (_, _) => mapView.ZoomOut();

    var viennaStreetBtn = new Button { Text = "Vienna" };
    viennaStreetBtn.Clicked += (_, _) => {
      var (x, y) = SphericalMercator.FromLonLat(16.3738, 48.2082);
      mapView.Map?.Navigator.CenterOnAndZoomTo(new MPoint(x, y), 38, 0);
      mapView.Map?.RefreshData();
      TerminalOffscreen.Invalidate(mapView);
    };

    var europeBtn = new Button { Text = "Europe" };
    europeBtn.Clicked += (_, _) => {
      var (x, y) = SphericalMercator.FromLonLat(14.0, 48.2);
      mapView.Map?.Navigator.CenterOnAndZoomTo(new MPoint(x, y), 1200, 0);
      mapView.Map?.RefreshData();
      TerminalOffscreen.Invalidate(mapView);
    };

    var worldBtn = new Button { Text = "World" };
    worldBtn.Clicked += (_, _) => {
      var (x, y) = SphericalMercator.FromLonLat(10, 30);
      mapView.Map?.Navigator.CenterOnAndZoomTo(new MPoint(x, y), 35000, 0);
      mapView.Map?.RefreshData();
      TerminalOffscreen.Invalidate(mapView);
    };

    var toggleOsmBtn = new Button { Text = "OSM Tiles: ON" };
    toggleOsmBtn.Clicked += (_, _) => {
      var osmLayer = mapView.Map?.Layers.FirstOrDefault(l => l.Name == "OpenStreetMap");
      if (osmLayer is not null) {
        osmLayer.Enabled = !osmLayer.Enabled;
        toggleOsmBtn.Text = osmLayer.Enabled ? "OSM Tiles: ON" : "OSM Tiles: OFF";
        mapView.Map?.RefreshData();
        TerminalOffscreen.Invalidate(mapView);
      }
    };

    var rootGrid = new Grid {
      Padding = new Thickness(12),
      RowSpacing = 8,
      RowDefinitions =
        {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            }
    };

    var toolbar = new HorizontalStackLayout {
      Spacing = 8,
      Children =
        {
                new Label
                {
                    Text = "Mapsui 5.2 + OSM:",
                    FontAttributes = FontAttributes.Bold,
                    VerticalTextAlignment = TextAlignment.Center
                },
                locateGpsBtn,
                zoomInBtn,
                zoomOutBtn,
                viennaStreetBtn,
                europeBtn,
                worldBtn,
                toggleOsmBtn,
                gpsStatusLabel
            }
    };

    rootGrid.Add(toolbar, 0, 0);
    rootGrid.Add(mapView, 0, 1);

    return new ContentPage {
      Title = "Mapsui Map",
      BackgroundColor = Color.FromRgb(15, 23, 42),
      Content = rootGrid
    };
  }

  private static ContentPage BuildWebViewTab() {
    var webView = new WebView {
      Source = new UrlWebViewSource { Url = "https://html5test.com" }
    };

    var html5TestBtn = new Button { Text = "Load html5test.com" };
    html5TestBtn.Clicked += (_, _) => {
      webView.Source = new UrlWebViewSource { Url = "https://html5test.com" };
    };

    var evalBtn = new Button { Text = "Execute JS Eval()" };
    evalBtn.Clicked += (_, _) => {
      webView.Eval($"document.title = 'Updated at {DateTime.Now:HH:mm:ss}'");
    };

    var telemetryBtn = new Button { Text = "Load Telemetry URL" };
    telemetryBtn.Clicked += (_, _) => {
      webView.Source = new UrlWebViewSource { Url = "https://maui.terminal.local/telemetry" };
    };

    var docsBtn = new Button { Text = "Load Architecture Docs" };
    docsBtn.Clicked += (_, _) => {
      webView.Source = new UrlWebViewSource { Url = "https://maui.terminal.local/docs" };
    };

    var grid = new Grid {
      Padding = new Thickness(12),
      RowSpacing = 8,
      RowDefinitions =
        {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            }
    };

    grid.Add(new HorizontalStackLayout {
      Spacing = 10,
      Children = { html5TestBtn, evalBtn, telemetryBtn, docsBtn }
    }, 0, 0);
    grid.Add(webView, 0, 1);

    return new ContentPage {
      Title = "Offscreen WebView",
      BackgroundColor = Color.FromRgb(15, 23, 42),
      Content = grid
    };
  }

  private static ContentPage BuildCameraAndSkiaTab() {
    var cameraView = new CameraView {
      ZoomFactor = 1.0f
    };

    var cameraStatusLabel = new Label {
      Text = "CommunityToolkit.Maui.Camera.CameraView (Live Hardware Stream)",
      TextColor = Color.FromRgb(56, 189, 248),
      FontSize = 12,
      VerticalTextAlignment = TextAlignment.Center
    };

    cameraView.MediaCaptured += (_, e) => {
      long bytes = e.Media.CanSeek ? e.Media.Length : 0;
      cameraStatusLabel.Text = $"MediaCaptured: {bytes / 1024.0:F1} KB PNG from {cameraView.SelectedCamera?.Name ?? "Camera"} at {DateTime.Now:HH:mm:ss}";
    };

    var skiaCanvasView = new SKCanvasView { EnableTouchEvents = true };
    int wavePhase = 0;

    skiaCanvasView.PaintSurface += (_, e) => {
      var c = e.Surface.Canvas;
      int w = e.Info.Width;
      int h = e.Info.Height;
      c.Clear(new SKColor(15, 23, 42));

      using var border = new SKPaint {
        Color = new SKColor(99, 102, 241),
        StrokeWidth = 2f,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true
      };
      c.DrawRoundRect(new SKRect(1, 1, w - 1, h - 1), 6, 6, border);

      using var wavePaint = new SKPaint {
        Color = new SKColor(56, 189, 248),
        StrokeWidth = 2.5f,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true
      };

      using var path = new SKPath();
      for (int x = 12; x < w - 12; x += 4) {
        float y = h / 2f + MathF.Sin((x + wavePhase * 8) * 0.04f) * (h * 0.28f);
        if (x == 12)
          path.MoveTo(x, y);
        else
          path.LineTo(x, y);
      }
      c.DrawPath(path, wavePaint);

      using var font = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 13f);
      using var textPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };
      c.DrawText("SKCanvasView Offscreen Waveform (Click or Drag to Scrub Phase)", 12f, 24f, SKTextAlign.Left, font, textPaint);
    };

    skiaCanvasView.Touch += (_, e) => {
      if (e.InContact && e.ActionType is SKTouchAction.Pressed or SKTouchAction.Moved) {
        wavePhase = (int)(e.Location.X * 0.25f);
        skiaCanvasView.InvalidateSurface();
        e.Handled = true;
      }
    };

    var captureBtn = new Button { Text = "Capture Photo" };
    captureBtn.Clicked += async (_, _) => {
      await cameraView.CaptureTerminalImageAsync();
    };

    var zoomInBtn = new Button { Text = "Zoom (+)" };
    zoomInBtn.Clicked += (_, _) => {
      cameraView.ZoomFactor = Math.Clamp(cameraView.ZoomFactor + 0.5f, 1.0f, 5.0f);
    };

    var zoomOutBtn = new Button { Text = "Zoom (-)" };
    zoomOutBtn.Clicked += (_, _) => {
      cameraView.ZoomFactor = Math.Clamp(cameraView.ZoomFactor - 0.5f, 1.0f, 5.0f);
    };

    bool isPreviewRunning = true;
    var togglePreviewBtn = new Button { Text = "Pause Preview" };
    togglePreviewBtn.Clicked += async (_, _) => {
      if (isPreviewRunning) {
        cameraView.StopTerminalCameraPreview();
        isPreviewRunning = false;
        togglePreviewBtn.Text = "Resume Preview";
      } else {
        await cameraView.StartTerminalCameraPreviewAsync();
        isPreviewRunning = true;
        togglePreviewBtn.Text = "Pause Preview";
      }
    };

    var stepBtn = new Button { Text = "Step Waveform" };
    stepBtn.Clicked += (_, _) => {
      wavePhase += 4;
      skiaCanvasView.InvalidateSurface();
    };

    var toolbar = new HorizontalStackLayout {
      Spacing = 8,
      Children =
        {
                captureBtn,
                zoomInBtn,
                zoomOutBtn,
                togglePreviewBtn,
                stepBtn,
                cameraStatusLabel
            }
    };

    var grid = new Grid {
      Padding = new Thickness(12),
      RowSpacing = 10,
      ColumnSpacing = 10,
      RowDefinitions =
        {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            },
      ColumnDefinitions =
        {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star)
            }
    };

    grid.Add(toolbar, 0, 0);
    Grid.SetColumnSpan(toolbar, 2);
    grid.Add(cameraView, 0, 1);
    grid.Add(skiaCanvasView, 1, 1);

    return new ContentPage {
      Title = "Camera & SKCanvas",
      BackgroundColor = Color.FromRgb(15, 23, 42),
      Content = grid
    };
  }
}
