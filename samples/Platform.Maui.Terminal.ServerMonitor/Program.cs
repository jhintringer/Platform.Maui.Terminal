using CommunityToolkit.Maui.Views;
using Platform.Maui.Terminal.Essentials.Hosting;
using Platform.Maui.Terminal.Hosting;
using Platform.Maui.Terminal.Platform;
using Platform.Maui.Terminal.ServerMonitor.Adapters;
using SkiaSharp;
using SkiaSharp.Views.Maui.Controls;

namespace Platform.Maui.Terminal.ServerMonitor;

public sealed class Program : TerminalMauiApplication {
  protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

  public static int Main(string[] args) {
    using var app = new Program();

    int previewIndex = Array.IndexOf(args, "--render-preview");
    if (previewIndex >= 0 && previewIndex + 1 < args.Length) {
      string outputPath = Path.GetFullPath(args[previewIndex + 1]);
      Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

      using var ms = new MemoryStream();
      app.Initialize(1440, 900, ms);
      string sixel = app.RenderSingleSixelFrame(forceFullFrame: true);
      var bitmap = app.Compositor.Bitmap!;
      using var image = SKImage.FromBitmap(bitmap);
      using var data = image.Encode(SKEncodedImageFormat.Png, 100);
      using var fileStream = File.OpenWrite(outputPath);
      data.SaveTo(fileStream);

      Console.WriteLine($"Rendered ServerMonitor preview (1440x900) to: {outputPath} (Sixel: {sixel.Length:N0} bytes)");
      return 0;
    }

    int allTabsIndex = Array.IndexOf(args, "--render-all-tabs");
    if (allTabsIndex >= 0 && allTabsIndex + 1 < args.Length) {
      string outDir = Path.GetFullPath(args[allTabsIndex + 1]);
      Directory.CreateDirectory(outDir);

      using var ms = new MemoryStream();
      app.Initialize(1440, 900, ms);
      app.RenderSingleSixelFrame(forceFullFrame: true);

      var webAdapter = global::Platform.Maui.Terminal.Adapters.TerminalOffscreenRegistry.Default.GetAdapter<global::Platform.Maui.Terminal.Adapters.WebView2OffscreenAdapter>();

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
          string tabPath = Path.Combine(outDir, $"tab-{i + 1}.png");
          using var img = SKImage.FromBitmap(bmp);
          using var encoded = img.Encode(SKEncodedImageFormat.Png, 100);
          using var fs = File.OpenWrite(tabPath);
          encoded.SaveTo(fs);
          Console.WriteLine($"Rendered Tab {i + 1} ({sections[i].Title}) to: {tabPath} (Sixel: {sixel.Length:N0} bytes)");
        }
      }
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
        .UseMauiAppTerminal<ServerMonitorApp>(options => {
          options.TargetFps = 240;
          options.EnableSixelBandDiffing = true;
          options.DefaultPixelWidth = 1440;
          options.DefaultPixelHeight = 900;
        })
        .UseServerMonitorAdapters()
        .AddTerminalEssentials();

    return builder.Build();
  }
}

public sealed class ServerMonitorApp : Application {
  public static ServerMonitorShell? CurrentShell { get; private set; }

  protected override Window CreateWindow(IActivationState? activationState) {
    CurrentShell = new ServerMonitorShell();
    return new Window(CurrentShell) {
      Title = "AEGIS-9 // CYBER-SOC SERVER MONITOR"
    };
  }
}

internal static class CyberTheme {
  public static readonly Color BgDeep = Color.FromArgb("#050B14");
  public static readonly Color BgCard = Color.FromArgb("#0A1526");
  public static readonly Color BgControl = Color.FromArgb("#0F2138");
  public static readonly Color CyanNeon = Color.FromArgb("#00F0FF");
  public static readonly Color CyanBright = Color.FromArgb("#22D3EE");
  public static readonly Color CyanPrimary = Color.FromArgb("#06B6D4");
  public static readonly Color CyanMuted = Color.FromArgb("#0E7490");
  public static readonly Color CyanDark = Color.FromArgb("#083344");
  public static readonly Color TextPrimary = Color.FromArgb("#ECFEFF");
  public static readonly Color TextCyan = Color.FromArgb("#A5F3FC");
  public static readonly Color TextDim = Color.FromArgb("#67E8F9");
  public static readonly Color AlertRose = Color.FromArgb("#F43F5E");
  public static readonly Color WarnAmber = Color.FromArgb("#F59E0B");

  public static Border CreateCard(View content, int padding = 10) {
    return new Border {
      BackgroundColor = BgCard,
      Stroke = CyanMuted,
      StrokeThickness = 1,
      Padding = new Thickness(padding),
      Content = content
    };
  }

  public static Button CreateCyanButton(string text, EventHandler onClicked, bool primary = false) {
    var btn = new Button {
      Text = text,
      BackgroundColor = primary ? CyanPrimary : BgControl,
      TextColor = primary ? BgDeep : TextPrimary,
      FontAttributes = FontAttributes.Bold,
      FontSize = 11.5,
      HeightRequest = 32,
      Padding = new Thickness(10, 4)
    };
    btn.Clicked += onClicked;
    return btn;
  }
}

/// <summary>
/// Dark-Cyan AppShell for the AEGIS-9 Cyber-SOC Server Monitoring Suite.
/// </summary>
public sealed class ServerMonitorShell : Shell {
  public ServerMonitorShell() {
    Title = "AEGIS-9 // CYBER-SOC SERVER MONITOR [CLUSTER: EU-CENTRAL]";
    BackgroundColor = CyberTheme.BgDeep;
    FlyoutBehavior = FlyoutBehavior.Disabled;
    SetNavBarIsVisible(this, true);
    SetBackgroundColor(this, CyberTheme.BgCard);
    SetTitleColor(this, CyberTheme.TextPrimary);
    SetForegroundColor(this, CyberTheme.CyanBright);
    SetTabBarBackgroundColor(this, CyberTheme.BgCard);
    SetTabBarForegroundColor(this, Color.FromArgb("#0E7490"));
    SetTabBarTitleColor(this, CyberTheme.TextPrimary);
    SetTabBarUnselectedColor(this, CyberTheme.TextCyan);

    var tabBar = new TabBar();
    tabBar.Items.Add(CreateTab("SOC Command Center", "soc_overview", new SocCommandCenterPage()));
    tabBar.Items.Add(CreateTab("Traffic Flow Map", "traffic_map", new GlobalTrafficFlowPage()));
    tabBar.Items.Add(CreateTab("Vault CCTV & Biometrics", "cctv_biometrics", new SurveillanceBiometricsPage()));
    tabBar.Items.Add(CreateTab("Rack Matrix & Firewall", "rack_console", new RackMatrixControlPage()));
    tabBar.Items.Add(CreateTab("Mr. Robot Terminal", "mrrobot_webview", new MrRobotWebViewPage()));

    Items.Add(tabBar);
  }

  private static ShellSection CreateTab(string title, string route, ContentPage page) {
    Shell.SetNavBarIsVisible(page, true);
    var section = new ShellSection { Title = title, Route = route };
    section.Items.Add(new ShellContent {
      Title = title,
      Route = $"{route}_content",
      Content = page
    });
    return section;
  }
}

/// <summary>
/// Tab 1: Unified Cyber-SOC Command Center combining Server Telemetry, Data Traffic Flow Map
/// (Mapsui with dark tiles and converging lines to current GPS), Local Surveillance Camera,
/// and Fake Fingerprint Biometric Scanner (native PNG resources) on a single high-density view.
/// </summary>
public sealed class SocCommandCenterPage : ContentPage {
  private readonly ServerTrafficMapView _trafficMap;
  private readonly CameraView _surveillanceCam;
  private readonly Image _fingerprintImage;
  private readonly ProgressBar _cpuProgress;
  private readonly ProgressBar _ramProgress;
  private readonly ProgressBar _netProgress;
  private readonly ProgressBar _bioConfidenceBar;
  private readonly ActivityIndicator _bioSpinner;
  private readonly Label _gpsReadoutLabel;
  private readonly Label _bioStatusLabel;
  private readonly Label _socEventBanner;
  private int _fingerprintStateIndex = 1; // Start in active scanning state for instant visual appeal

  private static readonly (string File, string Status, double Confidence)[] FingerprintStates =
  [
      ("fingerprint_idle.png", "STATE: STANDBY // AWAITING OPERATOR THUMBPRINT", 0.12),
        ("fingerprint_scanning.png", "STATE: LASER MINUTIAE ACQUISITION IN PROGRESS (84%)", 0.84),
        ("fingerprint_verified.png", "STATE: VERIFIED // ROOT CLEARANCE GRANTED (99.8%)", 0.998),
        ("fingerprint_rejected.png", "STATE: BIOMETRIC MISMATCH // VAULT LOCK ENGAGED", 0.24)
  ];

  public SocCommandCenterPage() {
    Title = "AEGIS-9 // SOC COMMAND CENTER — LIVE CLUSTER, TRAFFIC MAP, CCTV & BIOMETRICS";
    BackgroundColor = CyberTheme.BgDeep;

    // 1. Top KPI Telemetry Strip
    _cpuProgress = new ProgressBar { Progress = 0.68, ProgressColor = CyberTheme.CyanNeon, HeightRequest = 10 };
    _ramProgress = new ProgressBar { Progress = 0.54, ProgressColor = CyberTheme.CyanBright, HeightRequest = 10 };
    _netProgress = new ProgressBar { Progress = 0.82, ProgressColor = CyberTheme.CyanPrimary, HeightRequest = 10 };

    _gpsReadoutLabel = new Label {
      Text = "GPS TARGET: Acquiring system coordinates...",
      TextColor = CyberTheme.CyanNeon,
      FontSize = 11.5,
      FontAttributes = FontAttributes.Bold
    };

    var ddosSwitch = new Switch {
      IsToggled = false,
      OnColor = CyberTheme.CyanNeon,
      ThumbColor = CyberTheme.CyanBright
    };

    var nodeStepper = new Stepper {
      Minimum = 4,
      Maximum = 64,
      Increment = 4,
      Value = 24,
      BackgroundColor = CyberTheme.BgControl
    };
    var nodeCountLabel = new Label {
      Text = "24 BLADES",
      TextColor = CyberTheme.CyanNeon,
      FontSize = 11.5,
      FontAttributes = FontAttributes.Bold,
      VerticalTextAlignment = TextAlignment.Center
    };
    nodeStepper.ValueChanged += (_, e) => {
      nodeCountLabel.Text = $"{(int)e.NewValue} BLADES";
      _cpuProgress.Progress = Math.Clamp(1.0 - (e.NewValue / 80.0), 0.22, 0.95);
    };

    var topTelemetryGrid = new Grid {
      ColumnSpacing = 12,
      ColumnDefinitions =
        {
                new ColumnDefinition(new GridLength(1.1, GridUnitType.Star)),
                new ColumnDefinition(new GridLength(1.1, GridUnitType.Star)),
                new ColumnDefinition(new GridLength(1.1, GridUnitType.Star)),
                new ColumnDefinition(new GridLength(1.4, GridUnitType.Star))
            }
    };

    topTelemetryGrid.Add(BuildMetricBox("CPU CLUSTER LOAD (EPYC 9654)", "68.4% // 3.7 GHz", _cpuProgress), 0, 0);
    topTelemetryGrid.Add(BuildMetricBox("DDR5 ECC MEMORY POOL", "412 / 768 GB", _ramProgress), 1, 0);
    topTelemetryGrid.Add(BuildMetricBox("GLOBAL INGRESS BANDWIDTH", "488.2 Gbps // TLS 1.3", _netProgress), 2, 0);

    var clusterControlStack = new VerticalStackLayout {
      Spacing = 4,
      Children =
        {
                _gpsReadoutLabel,
                new HorizontalStackLayout
                {
                    Spacing = 8,
                    Children =
                    {
                        new Label { Text = "DDoS Surge Sim:", TextColor = CyberTheme.TextCyan, FontSize = 11, VerticalTextAlignment = TextAlignment.Center },
                        ddosSwitch,
                        new Label { Text = "Scale:", TextColor = CyberTheme.TextCyan, FontSize = 11, VerticalTextAlignment = TextAlignment.Center },
                        nodeStepper,
                        nodeCountLabel
                    }
                }
            }
    };
    topTelemetryGrid.Add(CyberTheme.CreateCard(clusterControlStack, 8), 3, 0);

    // 2. Main 3-Column Cyber-SOC Workspace
    var mainGrid = new Grid {
      ColumnSpacing = 10,
      ColumnDefinitions =
        {
                new ColumnDefinition(new GridLength(1.55, GridUnitType.Star)), // Left: Dark Mapsui Traffic Flow Map
                new ColumnDefinition(new GridLength(1.15, GridUnitType.Star)), // Center: Local Surveillance CameraView
                new ColumnDefinition(new GridLength(1.05, GridUnitType.Star))  // Right: PNG Fingerprint Scanner & Access
            }
    };

    // --- LEFT COLUMN: Mapsui Dark-Tile Global Data Traffic Flow Map ---
    _trafficMap = new ServerTrafficMapView(includeDarkTiles: true) {
      HorizontalOptions = LayoutOptions.Fill,
      VerticalOptions = LayoutOptions.Fill,
      MinimumHeightRequest = 420
    };

    ddosSwitch.Toggled += (_, e) => {
      _trafficMap.SetThreatSurge(e.Value);
      _netProgress.Progress = e.Value ? 0.97 : 0.82;
      _socEventBanner.Text = e.Value
          ? "[!] ALERT: SYN/ANYCAST TRAFFIC SURGE DETECTED CONVERGING ON CURRENT GPS LOCATION"
          : ">> ALL INBOUND TRAFFIC FLOWS NORMAL - CONVERGING ON LOCAL SERVER CLUSTER";
    };

    var protocolPicker = new Picker {
      Title = "Traffic Protocol",
      ItemsSource = new[] { "ALL", "HTTPS/TLS 1.3", "SSH/QUIC", "BGP/ANYCAST", "ANOMALY/SYN" },
      SelectedIndex = 0,
      TextColor = CyberTheme.TextPrimary,
      BackgroundColor = CyberTheme.BgControl,
      WidthRequest = 145
    };
    protocolPicker.SelectedIndexChanged += (_, _) => {
      if (protocolPicker.SelectedItem is string proto)
        _trafficMap.SetProtocolFilter(proto);
    };

    var flowRateSlider = new Slider {
      Minimum = 0.5,
      Maximum = 3.0,
      Value = 1.0,
      MinimumTrackColor = CyberTheme.CyanNeon,
      MaximumTrackColor = CyberTheme.CyanDark,
      ThumbColor = CyberTheme.CyanBright,
      WidthRequest = 120
    };
    flowRateSlider.ValueChanged += (_, e) => {
      _trafficMap.SetTrafficLoadMultiplier(e.NewValue);
      _netProgress.Progress = Math.Clamp(0.45 * e.NewValue, 0.15, 0.99);
    };

    var mapToolbar = new HorizontalStackLayout {
      Spacing = 6,
      Children =
        {
                CyberTheme.CreateCyanButton("GPS LOCK", async (_, _) => await RefreshSystemGpsAsync(), primary: true),
                CyberTheme.CreateCyanButton("PULSE PACKETS", (_, _) => _trafficMap.AdvanceTrafficAnimation(0.14)),
                CyberTheme.CreateCyanButton("+ VECTOR", (_, _) =>
                {
                    double lon = -140 + (Random.Shared.NextDouble() * 290);
                    double lat = -45 + (Random.Shared.NextDouble() * 110);
                    _trafficMap.AddTrafficOriginFromLonLat(lon, lat);
                }),
                CyberTheme.CreateCyanButton("WORLD", (_, _) => _trafficMap.FocusGlobalOverview()),
                protocolPicker,
                flowRateSlider
            }
    };

    var mapSectionGrid = new Grid {
      RowSpacing = 6,
      RowDefinitions =
        {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto)
            }
    };
    mapSectionGrid.Add(new Label {
      Text = ">> GLOBAL DATA TRAFFIC FLOW MAP (MAPSUI DARK TILES -> SYSTEM GPS)",
      TextColor = CyberTheme.CyanNeon,
      FontSize = 12.5,
      FontAttributes = FontAttributes.Bold
    }, 0, 0);
    mapSectionGrid.Add(_trafficMap, 0, 1);
    mapSectionGrid.Add(mapToolbar, 0, 2);

    mainGrid.Add(CyberTheme.CreateCard(mapSectionGrid, 8), 0, 0);

    // --- CENTER COLUMN: Local Surveillance CameraView + Rack Topology PNG ---
    _surveillanceCam = new CameraView {
      HorizontalOptions = LayoutOptions.Fill,
      VerticalOptions = LayoutOptions.Fill,
      MinimumHeightRequest = 240
    };

    var irSwitch = new Switch {
      IsToggled = SurveillanceCameraAdapter.CyanNightVisionFilter,
      OnColor = CyberTheme.CyanNeon,
      ThumbColor = CyberTheme.CyanBright
    };
    irSwitch.Toggled += (_, e) => {
      SurveillanceCameraAdapter.CyanNightVisionFilter = e.Value;
      SurveillanceCameraAdapter.StepSurveillanceSimulation();
    };

    var motionCheck = new CheckBox {
      IsChecked = SurveillanceCameraAdapter.MotionTrackingBoxes,
      Color = CyberTheme.CyanNeon
    };
    motionCheck.CheckedChanged += (_, e) => {
      SurveillanceCameraAdapter.MotionTrackingBoxes = e.Value;
      SurveillanceCameraAdapter.StepSurveillanceSimulation();
    };

    var camToolbar = new HorizontalStackLayout {
      Spacing = 6,
      Children =
        {
                new Label { Text = "IR-Cyan:", TextColor = CyberTheme.TextCyan, FontSize = 11, VerticalTextAlignment = TextAlignment.Center },
                irSwitch,
                new Label { Text = "HUD Box:", TextColor = CyberTheme.TextCyan, FontSize = 11, VerticalTextAlignment = TextAlignment.Center },
                motionCheck,
                CyberTheme.CreateCyanButton("STEP FEED", (_, _) => SurveillanceCameraAdapter.StepSurveillanceSimulation(), primary: true)
            }
    };

    var rackTopologyImg = new Image {
      Source = ImageSource.FromFile("server_rack_topology.png"),
      Aspect = Aspect.AspectFit,
      HeightRequest = 108,
      HorizontalOptions = LayoutOptions.Fill
    };

    var camSectionGrid = new Grid {
      RowSpacing = 6,
      RowDefinitions =
        {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto)
            }
    };
    camSectionGrid.Add(new Label {
      Text = ">> SURVEILLANCE CAMERA (LOCAL CAMERAVIEW // AISLE B)",
      TextColor = CyberTheme.CyanNeon,
      FontSize = 12.5,
      FontAttributes = FontAttributes.Bold
    }, 0, 0);
    camSectionGrid.Add(_surveillanceCam, 0, 1);
    camSectionGrid.Add(camToolbar, 0, 2);
    camSectionGrid.Add(new Label {
      Text = ">> BLADE RACK TOPOLOGY MATRIX (PNG RESOURCE)",
      TextColor = CyberTheme.TextCyan,
      FontSize = 11.5,
      FontAttributes = FontAttributes.Bold
    }, 0, 3);
    camSectionGrid.Add(rackTopologyImg, 0, 4);

    mainGrid.Add(CyberTheme.CreateCard(camSectionGrid, 8), 1, 0);

    // --- RIGHT COLUMN: Fake Fingerprint Scanning (PNG Images) & Biometric Vault Control ---
    _fingerprintImage = new Image {
      Source = ImageSource.FromFile(FingerprintStates[_fingerprintStateIndex].File),
      Aspect = Aspect.AspectFit,
      HeightRequest = 225,
      HorizontalOptions = LayoutOptions.Center
    };

    _bioConfidenceBar = new ProgressBar {
      Progress = FingerprintStates[_fingerprintStateIndex].Confidence,
      ProgressColor = CyberTheme.CyanNeon,
      HeightRequest = 10
    };

    _bioSpinner = new ActivityIndicator {
      IsRunning = true,
      Color = CyberTheme.CyanNeon,
      WidthRequest = 20,
      HeightRequest = 20
    };

    _bioStatusLabel = new Label {
      Text = FingerprintStates[_fingerprintStateIndex].Status,
      TextColor = CyberTheme.CyanBright,
      FontSize = 11,
      FontAttributes = FontAttributes.Bold
    };

    var pinEntry = new Entry {
      Placeholder = "Operator Override Token...",
      Text = "CYBER-ROOT-9941",
      TextColor = CyberTheme.TextPrimary,
      PlaceholderColor = CyberTheme.CyanMuted,
      BackgroundColor = CyberTheme.BgControl,
      HeightRequest = 32
    };

    var bioButtonsRow = new HorizontalStackLayout {
      Spacing = 6,
      Children =
        {
                CyberTheme.CreateCyanButton("SCAN PNG", (_, _) => SetFingerprintState(1), primary: true),
                CyberTheme.CreateCyanButton("VERIFY", (_, _) => SetFingerprintState(2)),
                CyberTheme.CreateCyanButton("DENY", (_, _) => SetFingerprintState(3)),
                CyberTheme.CreateCyanButton("IDLE", (_, _) => SetFingerprintState(0))
            }
    };

    var bioSectionGrid = new Grid {
      RowSpacing = 6,
      RowDefinitions =
        {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            }
    };

    bioSectionGrid.Add(new Label {
      Text = ">> BIOMETRIC FINGERPRINT SCANNER (PNG)",
      TextColor = CyberTheme.CyanNeon,
      FontSize = 12.5,
      FontAttributes = FontAttributes.Bold
    }, 0, 0);
    bioSectionGrid.Add(_fingerprintImage, 0, 1);

    bioSectionGrid.Add(new HorizontalStackLayout {
      Spacing = 8,
      Children =
        {
                _bioSpinner,
                new Label { Text = "Minutiae Match Confidence:", TextColor = CyberTheme.TextCyan, FontSize = 11, VerticalTextAlignment = TextAlignment.Center }
            }
    }, 0, 2);
    bioSectionGrid.Add(_bioConfidenceBar, 0, 3);
    bioSectionGrid.Add(_bioStatusLabel, 0, 4);
    bioSectionGrid.Add(pinEntry, 0, 5);
    bioSectionGrid.Add(bioButtonsRow, 0, 6);

    mainGrid.Add(CyberTheme.CreateCard(bioSectionGrid, 8), 2, 0);

    // 3. Bottom Live Cyber Event Footer
    _socEventBanner = new Label {
      Text = ">> AEGIS-9 TELEMETRY ONLINE - Dark-tile Mapsui converging 12 global traffic flows toward system GPS | Local CameraView active | PNG Biometric Scanner ready",
      TextColor = CyberTheme.TextCyan,
      FontSize = 11.5,
      FontAttributes = FontAttributes.Bold,
      VerticalTextAlignment = TextAlignment.Center
    };

    var rootGrid = new Grid {
      Padding = new Thickness(10, 8),
      RowSpacing = 8,
      RowDefinitions =
        {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto)
            }
    };
    rootGrid.Add(topTelemetryGrid, 0, 0);
    rootGrid.Add(mainGrid, 0, 1);
    rootGrid.Add(CyberTheme.CreateCard(_socEventBanner, 6), 0, 2);

    Content = rootGrid;

    _trafficMap.GpsLocationCentered += (_, loc) => {
      _gpsReadoutLabel.Text = $"GPS LOCK: {loc.Latitude:F4}°, {loc.Longitude:F4}° ({_trafficMap.ActiveFlowCount} Flows)";
    };

    _ = RefreshSystemGpsAsync();
  }

  private void SetFingerprintState(int index) {
    _fingerprintStateIndex = Math.Clamp(index, 0, FingerprintStates.Length - 1);
    var state = FingerprintStates[_fingerprintStateIndex];
    _fingerprintImage.Source = ImageSource.FromFile(state.File);
    _bioStatusLabel.Text = state.Status;
    _bioConfidenceBar.Progress = state.Confidence;
    _bioSpinner.IsRunning = _fingerprintStateIndex == 1;
    _socEventBanner.Text = $">> BIOMETRIC SENSOR EVENT: Loaded native resource '{state.File}' -> {state.Status}";
  }

  private async Task RefreshSystemGpsAsync() {
    var loc = await _trafficMap.CenterOnSystemGpsLocationAsync(zoomResolution: ServerTrafficMapView.DefaultZoomResolution);
    if (loc is not null) {
      _gpsReadoutLabel.Text = $"GPS LOCK: {loc.Latitude:F4}°, {loc.Longitude:F4}° (Z17 | {_trafficMap.ActiveFlowCount} Flows)";
    }
  }

  private static View BuildMetricBox(string title, string valueText, ProgressBar bar) {
    return CyberTheme.CreateCard(new VerticalStackLayout {
      Spacing = 4,
      Children =
        {
                new Label { Text = title, TextColor = CyberTheme.TextCyan, FontSize = 10.5, FontAttributes = FontAttributes.Bold },
                new Label { Text = valueText, TextColor = CyberTheme.CyanNeon, FontSize = 13.5, FontAttributes = FontAttributes.Bold },
                bar
            }
    }, 8);
  }
}

/// <summary>
/// Tab 2: Dedicated Full-Screen Dark-Tile Mapsui Data Traffic Flow Map with interactive
/// vector injection, protocol filtering, system GPS lock, and live ingress routing table.
/// </summary>
public sealed class GlobalTrafficFlowPage : ContentPage {
  public GlobalTrafficFlowPage() {
    Title = "GLOBAL DATA TRAFFIC FLOW MAP — DARK TILES & CONVERGING INGRESS VECTORS";
    BackgroundColor = CyberTheme.BgDeep;

    var trafficMap = new ServerTrafficMapView(includeDarkTiles: true) {
      HorizontalOptions = LayoutOptions.Fill,
      VerticalOptions = LayoutOptions.Fill
    };
    _ = trafficMap.CenterOnSystemGpsLocationAsync(zoomResolution: ServerTrafficMapView.DefaultZoomResolution);

    var statusLabel = new Label {
      Text = "Esri Dark Gray Canvas (Zoom Level 17) | Packets pulsing every 500ms toward your current GPS location.",
      TextColor = CyberTheme.CyanNeon,
      FontSize = 11.5,
      FontAttributes = FontAttributes.Bold
    };

    var latEntry = new Entry {
      Placeholder = "Origin Lat",
      Text = "35.6895",
      TextColor = CyberTheme.TextPrimary,
      BackgroundColor = CyberTheme.BgControl,
      WidthRequest = 95
    };
    var lonEntry = new Entry {
      Placeholder = "Origin Lon",
      Text = "-118.2437",
      TextColor = CyberTheme.TextPrimary,
      BackgroundColor = CyberTheme.BgControl,
      WidthRequest = 95
    };
    var nameEntry = new Entry {
      Placeholder = "Origin Node Name",
      Text = "US-LAX // Core-Edge",
      TextColor = CyberTheme.TextPrimary,
      BackgroundColor = CyberTheme.BgControl,
      WidthRequest = 165
    };

    var flowListStack = new VerticalStackLayout { Spacing = 5 };
    void RebuildFlowList() {
      flowListStack.Children.Clear();
      foreach (var f in trafficMap.Flows) {
        flowListStack.Children.Add(new Border {
          BackgroundColor = CyberTheme.BgControl,
          Stroke = f.IsAnomaly ? CyberTheme.AlertRose : CyberTheme.CyanMuted,
          StrokeThickness = 1,
          Padding = new Thickness(8, 5),
          Content = new VerticalStackLayout {
            Spacing = 2,
            Children =
                {
                            new Label
                            {
                                Text = $"{f.SourceName}  ->  {trafficMap.TargetLabel}",
                                TextColor = f.IsAnomaly ? CyberTheme.AlertRose : CyberTheme.CyanNeon,
                                FontSize = 11,
                                FontAttributes = FontAttributes.Bold
                            },
                            new Label
                            {
                                Text = $"Proto: {f.Protocol}  |  Rate: {f.Gbps * trafficMap.TrafficLoadMultiplier:F1} Gbps  |  RTT: {f.LatencyMs} ms",
                                TextColor = CyberTheme.TextCyan,
                                FontSize = 10.5
                            }
                        }
          }
        });
      }
    }
    RebuildFlowList();

    trafficMap.TrafficVectorAdded += (_, msg) => {
      statusLabel.Text = msg;
      RebuildFlowList();
    };

    var controlsBar = new HorizontalStackLayout {
      Spacing = 8,
      Children =
        {
                CyberTheme.CreateCyanButton("CENTER SYSTEM GPS (Z17)", async (_, _) =>
                {
                    var loc = await trafficMap.CenterOnSystemGpsLocationAsync(zoomResolution: ServerTrafficMapView.DefaultZoomResolution);
                    if (loc is not null)
                        statusLabel.Text = $"Centered on system GPS ({loc.Latitude:F4}, {loc.Longitude:F4}) at Zoom Level 17";
                }, primary: true),
                CyberTheme.CreateCyanButton("GLOBAL VIEW", (_, _) => trafficMap.FocusGlobalOverview()),
                CyberTheme.CreateCyanButton("ZOOM +", (_, _) => trafficMap.ZoomIn()),
                CyberTheme.CreateCyanButton("ZOOM -", (_, _) => trafficMap.ZoomOut()),
                CyberTheme.CreateCyanButton("STEP PACKETS", (_, _) => trafficMap.AdvanceTrafficAnimation(0.15)),
                latEntry,
                lonEntry,
                nameEntry,
                CyberTheme.CreateCyanButton("INJECT VECTOR", (_, _) =>
                {
                    if (double.TryParse(lonEntry.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double lon) &&
                        double.TryParse(latEntry.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double lat))
                    {
                        trafficMap.AddTrafficOriginFromLonLat(lon, lat, nameEntry.Text);
                    }
                }, primary: true)
            }
    };

    var bodyGrid = new Grid {
      ColumnSpacing = 10,
      ColumnDefinitions =
        {
                new ColumnDefinition(new GridLength(2.6, GridUnitType.Star)),
                new ColumnDefinition(new GridLength(1.0, GridUnitType.Star))
            }
    };

    bodyGrid.Add(CyberTheme.CreateCard(trafficMap, 6), 0, 0);

    var rightSidebar = new Grid {
      RowSpacing = 6,
      RowDefinitions =
        {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            }
    };
    rightSidebar.Add(new Label {
      Text = ">> CONVERGING INGRESS VECTORS",
      TextColor = CyberTheme.CyanNeon,
      FontSize = 12,
      FontAttributes = FontAttributes.Bold
    }, 0, 0);
    rightSidebar.Add(new ScrollView { Content = flowListStack }, 0, 1);

    bodyGrid.Add(CyberTheme.CreateCard(rightSidebar, 8), 1, 0);

    var pageGrid = new Grid {
      Padding = new Thickness(10, 8),
      RowSpacing = 8,
      RowDefinitions =
        {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto)
            }
    };
    pageGrid.Add(CyberTheme.CreateCard(controlsBar, 8), 0, 0);
    pageGrid.Add(bodyGrid, 0, 1);
    pageGrid.Add(CyberTheme.CreateCard(statusLabel, 8), 0, 2);

    Content = pageGrid;
  }
}

/// <summary>
/// Tab 3: Local Surveillance CameraView + Fake Fingerprint Scanning (native PNG images)
/// + Multi-Factor Vault Access Controls.
/// </summary>
public sealed class SurveillanceBiometricsPage : ContentPage {
  public SurveillanceBiometricsPage() {
    Title = "VAULT SURVEILLANCE CAMERAVIEW & BIOMETRIC FINGERPRINT SCANNER";
    BackgroundColor = CyberTheme.BgDeep;

    var cameraView = new CameraView {
      HorizontalOptions = LayoutOptions.Fill,
      VerticalOptions = LayoutOptions.Fill,
      MinimumHeightRequest = 380
    };

    var zonePicker = new Picker {
      Title = "Surveillance Zone",
      ItemsSource = new[]
        {
                "CAM-04 // COLD AISLE RACK B01-B08",
                "CAM-01 // BIOMETRIC MANTRA AIRLOCK",
                "CAM-02 // CORE ROUTER CAGE 400G",
                "CAM-03 // SUB-FLOOR CRAC COOLING"
            },
      SelectedIndex = 0,
      TextColor = CyberTheme.TextPrimary,
      BackgroundColor = CyberTheme.BgControl,
      WidthRequest = 270
    };
    zonePicker.SelectedIndexChanged += (_, _) => {
      if (zonePicker.SelectedItem is string z) {
        SurveillanceCameraAdapter.ActiveZoneLabel = z;
        SurveillanceCameraAdapter.StepSurveillanceSimulation();
      }
    };

    var mainFpImage = new Image {
      Source = ImageSource.FromFile("fingerprint_verified.png"),
      Aspect = Aspect.AspectFit,
      HeightRequest = 240,
      HorizontalOptions = LayoutOptions.Center
    };

    var thumbIdle = new Image { Source = ImageSource.FromFile("fingerprint_idle.png"), HeightRequest = 72, WidthRequest = 72 };
    var thumbScan = new Image { Source = ImageSource.FromFile("fingerprint_scanning.png"), HeightRequest = 72, WidthRequest = 72 };
    var thumbVer = new Image { Source = ImageSource.FromFile("fingerprint_verified.png"), HeightRequest = 72, WidthRequest = 72 };
    var thumbRej = new Image { Source = ImageSource.FromFile("fingerprint_rejected.png"), HeightRequest = 72, WidthRequest = 72 };

    var fpReadout = new Label {
      Text = "ACTIVE PNG: fingerprint_verified.png // MATCH 99.8% (SHA-256: 7F4E..C902)",
      TextColor = CyberTheme.CyanNeon,
      FontSize = 11.5,
      FontAttributes = FontAttributes.Bold
    };

    var auditEditor = new Editor {
      Text = "[14:20:01 UTC] CCTV-04 optical sensor initialized via CommunityToolkit.Maui.Camera.\n" +
               "[14:20:04 UTC] Loaded biometric templates from Resources/Images/fingerprint_*.png.\n" +
               "[14:20:09 UTC] Operator #0428 thumbprint verified (99.8% minutiae correlation) — Cold Aisle B unlocked.",
      TextColor = CyberTheme.TextCyan,
      BackgroundColor = CyberTheme.BgControl,
      HeightRequest = 110,
      FontSize = 11
    };

    void SwitchFingerprintPng(string fileName, string description) {
      mainFpImage.Source = ImageSource.FromFile(fileName);
      fpReadout.Text = $"ACTIVE PNG: {fileName} // {description}";
      auditEditor.Text = $"[{DateTime.UtcNow:HH:mm:ss} UTC] Switched <Image> Source to '{fileName}' ({description})\n" + auditEditor.Text;
    }

    var leftCamColumn = new Grid {
      RowSpacing = 8,
      RowDefinitions =
        {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto)
            }
    };
    leftCamColumn.Add(new Label {
      Text = ">> LIVE HARDWARE SURVEILLANCE FEED (COMMUNITYTOOLKIT CAMERAVIEW)",
      TextColor = CyberTheme.CyanNeon,
      FontSize = 12.5,
      FontAttributes = FontAttributes.Bold
    }, 0, 0);
    leftCamColumn.Add(cameraView, 0, 1);
    leftCamColumn.Add(new HorizontalStackLayout {
      Spacing = 8,
      Children =
        {
                zonePicker,
                CyberTheme.CreateCyanButton("TOGGLE IR-CYAN", (_, _) =>
                {
                    SurveillanceCameraAdapter.CyanNightVisionFilter = !SurveillanceCameraAdapter.CyanNightVisionFilter;
                    SurveillanceCameraAdapter.StepSurveillanceSimulation();
                }, primary: true),
                CyberTheme.CreateCyanButton("STEP FRAME", (_, _) => SurveillanceCameraAdapter.StepSurveillanceSimulation())
            }
    }, 0, 2);

    var rightBioColumn = new VerticalStackLayout {
      Spacing = 8,
      Children =
        {
                new Label
                {
                    Text = ">> OPTICAL FINGERPRINT SCANNER (<IMAGE> PNG RESOURCES)",
                    TextColor = CyberTheme.CyanNeon,
                    FontSize = 12.5,
                    FontAttributes = FontAttributes.Bold
                },
                mainFpImage,
                fpReadout,
                new HorizontalStackLayout
                {
                    Spacing = 8,
                    Children =
                    {
                        CyberTheme.CreateCyanButton("1. IDLE PNG", (_, _) => SwitchFingerprintPng("fingerprint_idle.png", "SENSOR READY")),
                        CyberTheme.CreateCyanButton("2. SCANNING PNG", (_, _) => SwitchFingerprintPng("fingerprint_scanning.png", "LASER SCANNING"), primary: true),
                        CyberTheme.CreateCyanButton("3. VERIFIED PNG", (_, _) => SwitchFingerprintPng("fingerprint_verified.png", "MATCH 99.8%")),
                        CyberTheme.CreateCyanButton("4. REJECTED PNG", (_, _) => SwitchFingerprintPng("fingerprint_rejected.png", "ACCESS DENIED"))
                    }
                },
                new Label { Text = "All 4 Native PNG Assets in Resources/Images:", TextColor = CyberTheme.TextCyan, FontSize = 11 },
                new HorizontalStackLayout
                {
                    Spacing = 12,
                    Children = { thumbIdle, thumbScan, thumbVer, thumbRej }
                },
                new HorizontalStackLayout
                {
                    Spacing = 12,
                    Children =
                    {
                        new RadioButton { Content = "Tier-1 ReadOnly", TextColor = CyberTheme.TextCyan, GroupName = "clearance" },
                        new RadioButton { Content = "Tier-2 NetOps", TextColor = CyberTheme.TextCyan, GroupName = "clearance" },
                        new RadioButton { Content = "Tier-3 Root Vault", IsChecked = true, TextColor = CyberTheme.CyanNeon, GroupName = "clearance" }
                    }
                },
                new Label { Text = "Biometric & Airlock Security Log (Editable):", TextColor = CyberTheme.TextCyan, FontSize = 11 },
                auditEditor
            }
    };

    var splitGrid = new Grid {
      Padding = new Thickness(10, 8),
      ColumnSpacing = 10,
      ColumnDefinitions =
        {
                new ColumnDefinition(new GridLength(1.25, GridUnitType.Star)),
                new ColumnDefinition(new GridLength(1.15, GridUnitType.Star))
            }
    };
    splitGrid.Add(CyberTheme.CreateCard(leftCamColumn, 10), 0, 0);
    splitGrid.Add(CyberTheme.CreateCard(new ScrollView { Content = rightBioColumn }, 10), 1, 0);

    Content = splitGrid;
  }
}

/// <summary>
/// Tab 4: Server Blade Rack Matrix, Interactive Control Suite (ScrollView, Entry, Editor,
/// Slider, Stepper, Switch, Picker, CheckBox, ProgressBar) & Live Cyan SKCanvasView Telemetry.
/// </summary>
public sealed class RackMatrixControlPage : ContentPage {
  private double _fanSpeedRpm = 6400;
  private double _wavePhase = 0.0;

  public RackMatrixControlPage() {
    Title = "SERVER BLADE RACK MATRIX, FIREWALL POLICY & LIVE OSCILLOSCOPE";
    BackgroundColor = CyberTheme.BgDeep;

    var bladeList = new VerticalStackLayout { Spacing = 6 };
    string[] blades =
    [
        "BLADE-01 // EPYC-9654 • K8S-CONTROL-01 • 400GbE",
            "BLADE-02 // EPYC-9654 • K8S-CONTROL-02 • 400GbE",
            "BLADE-03 // H100-NVLINK • AI-INFERENCE-A • 800GbE",
            "BLADE-04 // H100-NVLINK • AI-INFERENCE-B • 800GbE",
            "BLADE-05 // XEON-8592+ • BGP-EDGE-ROUTER • 400GbE",
            "BLADE-06 // XEON-8592+ • ZERO-TRUST-GW • 200GbE",
            "BLADE-07 // NVME-SAN-01 • CEPH-OSD-POOL • 400GbE",
            "BLADE-08 // NVME-SAN-02 • CEPH-OSD-POOL • 400GbE",
            "BLADE-09 // SIEM-INDEXER • CLICKHOUSE-01 • 200GbE",
            "BLADE-10 // VAULT-HSM-01 • FIPS-140-3-CORE • 100GbE"
    ];

    for (int i = 0; i < blades.Length; i++) {
      double load = 0.38 + ((i * 17) % 55) / 100.0;
      bladeList.Children.Add(new Border {
        BackgroundColor = CyberTheme.BgControl,
        Stroke = CyberTheme.CyanMuted,
        StrokeThickness = 1,
        Padding = new Thickness(8, 6),
        Content = new VerticalStackLayout {
          Spacing = 4,
          Children =
              {
                        new HorizontalStackLayout
                        {
                            Spacing = 10,
                            Children =
                            {
                                new CheckBox { IsChecked = true, Color = CyberTheme.CyanNeon },
                                new Label
                                {
                                    Text = blades[i],
                                    TextColor = CyberTheme.CyanNeon,
                                    FontSize = 11.5,
                                    FontAttributes = FontAttributes.Bold,
                                    VerticalTextAlignment = TextAlignment.Center
                                },
                                new Label
                                {
                                    Text = $"LOAD: {load * 100:F0}%  |  TEMP: {34 + (i * 2)} C",
                                    TextColor = CyberTheme.TextCyan,
                                    FontSize = 11,
                                    VerticalTextAlignment = TextAlignment.Center
                                }
                            }
                        },
                        new ProgressBar
                        {
                            Progress = load,
                            ProgressColor = load > 0.80 ? CyberTheme.WarnAmber : CyberTheme.CyanBright,
                            HeightRequest = 8
                        }
                    }
        }
      });
    }

    var waveCanvas = new SKCanvasView {
      HeightRequest = 175,
      HorizontalOptions = LayoutOptions.Fill
    };
    waveCanvas.PaintSurface += (_, e) => {
      var c = e.Surface.Canvas;
      var rect = new SKRect(0, 0, e.Info.Width, e.Info.Height);
      c.Clear(new SKColor(4, 10, 18));

      using var gridPen = new SKPaint { Color = new SKColor(14, 116, 144, 70), StrokeWidth = 1f };
      for (float x = 0; x < rect.Width; x += 36f) c.DrawLine(x, 0, x, rect.Height, gridPen);
      for (float y = 0; y < rect.Height; y += 28f) c.DrawLine(0, y, rect.Width, y, gridPen);

      using var path = new SKPath();
      float midY = rect.Height * 0.52f;
      float amp = rect.Height * 0.30f;
      for (int x = 0; x <= (int)rect.Width; x += 4) {
        float t = (float)(_wavePhase + x * 0.032);
        float y = midY + MathF.Sin(t) * amp * 0.65f + MathF.Cos(t * 2.3f) * amp * 0.35f;
        if (x == 0) path.MoveTo(x, y);
        else path.LineTo(x, y);
      }

      using var glowPen = new SKPaint {
        Color = new SKColor(0, 240, 255, 85),
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 6f,
        IsAntialias = true
      };
      using var linePen = new SKPaint {
        Color = new SKColor(34, 211, 238),
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 2.2f,
        IsAntialias = true
      };
      c.DrawPath(path, glowPen);
      c.DrawPath(path, linePen);

      using var font = new SKFont(SKTypeface.FromFamilyName("Consolas", SKFontStyle.Bold), 11f);
      using var txt = new SKPaint { Color = new SKColor(165, 243, 252), IsAntialias = true };
      c.DrawText($"400GbE OPTICAL SIGNAL WAVEFORM  |  CRAC FAN: {_fanSpeedRpm:F0} RPM  |  JITTER: 0.08 ms", 10f, 18f, SKTextAlign.Left, font, txt);
    };

    var fanSlider = new Slider {
      Minimum = 2000,
      Maximum = 12000,
      Value = _fanSpeedRpm,
      MinimumTrackColor = CyberTheme.CyanNeon,
      MaximumTrackColor = CyberTheme.CyanDark,
      ThumbColor = CyberTheme.CyanBright
    };
    fanSlider.ValueChanged += (_, e) => {
      _fanSpeedRpm = e.NewValue;
      _wavePhase += 0.35;
      waveCanvas.InvalidateSurface();
    };

    var cmdOutputEditor = new Editor {
      Text = "table inet aegis_soc_filter {\n" +
               "  chain ingress_400g {\n" +
               "    type filter hook ingress device eth0 priority -450;\n" +
               "    tcp flags syn tcp option maxseg size 1-535 drop\n" +
               "    ip saddr @geoblock_anomalies counter drop\n" +
               "  }\n" +
               "}",
      TextColor = CyberTheme.CyanNeon,
      BackgroundColor = CyberTheme.BgControl,
      HeightRequest = 135,
      FontSize = 11
    };

    var sshEntry = new Entry {
      Placeholder = "Execute cluster command (e.g. kubectl get nodes -o wide)...",
      Text = "nft list ruleset && ip -s link show eth0",
      TextColor = CyberTheme.TextPrimary,
      BackgroundColor = CyberTheme.BgControl
    };

    var leftRackGrid = new Grid {
      RowSpacing = 6,
      RowDefinitions =
        {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            }
    };
    leftRackGrid.Add(new Label {
      Text = ">> BLADE SERVER SCROLLVIEW (10 RACK UNITS)",
      TextColor = CyberTheme.CyanNeon,
      FontSize = 12.5,
      FontAttributes = FontAttributes.Bold
    }, 0, 0);
    leftRackGrid.Add(new ScrollView { Content = bladeList }, 0, 1);

    var leftRackCard = CyberTheme.CreateCard(leftRackGrid, 10);

    var rightTelemetryStack = new VerticalStackLayout {
      Spacing = 8,
      Children =
        {
                new Label
                {
                    Text = ">> 400GbE OPTICAL OSCILLOSCOPE (SKCANVASVIEW)",
                    TextColor = CyberTheme.CyanNeon,
                    FontSize = 12.5,
                    FontAttributes = FontAttributes.Bold
                },
                waveCanvas,
                new HorizontalStackLayout
                {
                    Spacing = 8,
                    Children =
                    {
                        new Label { Text = "CRAC Cooling RPM Slider:", TextColor = CyberTheme.TextCyan, FontSize = 11, VerticalTextAlignment = TextAlignment.Center },
                        CyberTheme.CreateCyanButton("STEP WAVEFORM", (_, _) =>
                        {
                            _wavePhase += 0.6;
                            waveCanvas.InvalidateSurface();
                        }, primary: true)
                    }
                },
                fanSlider,
                new Label
                {
                    Text = ">> REMOTE SSH COMMAND & NFTABLES FIREWALL EDITOR",
                    TextColor = CyberTheme.CyanNeon,
                    FontSize = 12,
                    FontAttributes = FontAttributes.Bold
                },
                new Grid
                {
                    ColumnSpacing = 6,
                    ColumnDefinitions =
                    {
                        new ColumnDefinition(GridLength.Star),
                        new ColumnDefinition(GridLength.Auto)
                    },
                    Children =
                    {
                        sshEntry
                    }
                },
                cmdOutputEditor
            }
    };

    var runBtn = CyberTheme.CreateCyanButton("EXECUTE", (_, _) => {
      _wavePhase += 0.5;
      waveCanvas.InvalidateSurface();
      cmdOutputEditor.Text = $"$ {sshEntry.Text}\n[OK] Executed across 10 blades in 14.2ms at {DateTime.UtcNow:HH:mm:ss} UTC\n" + cmdOutputEditor.Text;
    }, primary: true);
    ((Grid)rightTelemetryStack.Children[5]).Add(runBtn, 1, 0);

    var mainGrid = new Grid {
      Padding = new Thickness(10, 8),
      ColumnSpacing = 10,
      ColumnDefinitions =
        {
                new ColumnDefinition(new GridLength(1.15, GridUnitType.Star)),
                new ColumnDefinition(new GridLength(1.15, GridUnitType.Star))
            }
    };
    mainGrid.Add(leftRackCard, 0, 0);
    mainGrid.Add(CyberTheme.CreateCard(new ScrollView { Content = rightTelemetryStack }, 10), 1, 0);

    Content = mainGrid;
  }
}

/// <summary>
/// Tab 5: Full-screen Headless Chromium WebView page loading https://geektyper.com/mrrobot/
/// with interactive URL bar, keyboard forwarding, and simulated keystroke burst triggers.
/// </summary>
public sealed class MrRobotWebViewPage : ContentPage {
  public const string DefaultMrRobotUrl = "https://geektyper.com/mrrobot/";

  public MrRobotWebViewPage() {
    Title = "FSOCIETY // MR. ROBOT CYBER CONSOLE WEBVIEW (https://geektyper.com/mrrobot/)";
    BackgroundColor = CyberTheme.BgDeep;

    var webView = new WebView {
      Source = new UrlWebViewSource { Url = DefaultMrRobotUrl },
      HorizontalOptions = LayoutOptions.Fill,
      VerticalOptions = LayoutOptions.Fill,
      MinimumHeightRequest = 680
    };

    var urlEntry = new Entry {
      Text = DefaultMrRobotUrl,
      Placeholder = "https://geektyper.com/mrrobot/",
      TextColor = CyberTheme.TextPrimary,
      BackgroundColor = CyberTheme.BgControl,
      HorizontalOptions = LayoutOptions.Fill
    };

    var statusLabel = new Label {
      Text = ">> HEADLESS CHROMIUM CDP WEBVIEW ACTIVE: Loading https://geektyper.com/mrrobot/ (Click inside WebView and type, or press AUTO-TYPE HACK)",
      TextColor = CyberTheme.CyanNeon,
      FontSize = 11.5,
      FontAttributes = FontAttributes.Bold
    };

    webView.Navigated += (_, e) => {
      if (!string.IsNullOrWhiteSpace(e.Url)) {
        urlEntry.Text = e.Url;
        statusLabel.Text = $">> WEBVIEW NAVIGATED [{e.Result}]: {e.Url} — Click inside the WebView and type any keys to trigger GeekTyper!";
      }
    };

    var toolbarGrid = new Grid {
      ColumnSpacing = 8,
      ColumnDefinitions =
        {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto)
            }
    };

    toolbarGrid.Add(new Label {
      Text = "TARGET URL:",
      TextColor = CyberTheme.CyanNeon,
      FontSize = 11.5,
      FontAttributes = FontAttributes.Bold,
      VerticalTextAlignment = TextAlignment.Center
    }, 0, 0);
    toolbarGrid.Add(urlEntry, 1, 0);
    toolbarGrid.Add(CyberTheme.CreateCyanButton("LOAD URL", (_, _) => {
      if (!string.IsNullOrWhiteSpace(urlEntry.Text)) {
        webView.Source = new UrlWebViewSource { Url = urlEntry.Text.Trim() };
      }
    }, primary: true), 2, 0);
    toolbarGrid.Add(CyberTheme.CreateCyanButton("MR. ROBOT", (_, _) => {
      urlEntry.Text = DefaultMrRobotUrl;
      webView.Source = new UrlWebViewSource { Url = DefaultMrRobotUrl };
    }), 3, 0);
    toolbarGrid.Add(CyberTheme.CreateCyanButton("AUTO-TYPE HACK", (_, _) => {
      webView.Eval("""
        (() => {
          for (let i = 0; i < 18; i++) {
            const code = 65 + (i % 26);
            document.dispatchEvent(new KeyboardEvent('keydown', { key: String.fromCharCode(code), keyCode: code, which: code, bubbles: true }));
            window.dispatchEvent(new KeyboardEvent('keydown', { key: String.fromCharCode(code), keyCode: code, which: code, bubbles: true }));
          }
        })()
        """);
      statusLabel.Text = ">> DISPATCHED 18 SYNTHETIC KEYDOWN EVENTS INTO GEEKTYPER MR. ROBOT CONSOLE";
    }, primary: true), 4, 0);
    toolbarGrid.Add(CyberTheme.CreateCyanButton("RELOAD", (_, _) => webView.Reload()), 5, 0);

    var pageGrid = new Grid {
      Padding = new Thickness(10, 8),
      RowSpacing = 8,
      RowDefinitions =
        {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto)
            }
    };

    pageGrid.Add(CyberTheme.CreateCard(toolbarGrid, 8), 0, 0);
    pageGrid.Add(CyberTheme.CreateCard(webView, 6), 0, 1);
    pageGrid.Add(CyberTheme.CreateCard(statusLabel, 8), 0, 2);

    Content = pageGrid;
  }
}
