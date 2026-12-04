using System.Collections.Concurrent;
using System.Reflection;
using BruTile;
using BruTile.Cache;
using BruTile.Predefined;
using BruTile.Web;
using Mapsui;
using Mapsui.Extensions;
using Mapsui.Fetcher;
using Mapsui.Layers;
using Mapsui.Manipulations;
using Mapsui.Nts;
using Mapsui.Projections;
using Mapsui.Rendering.Skia;
using Mapsui.Styles;
using Mapsui.Tiling.Layers;
using Mapsui.Widgets;
using Mapsui.Widgets.InfoWidgets;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using NetTopologySuite.Geometries;
using Platform.Maui.Terminal.Compositor;
using Platform.Maui.Terminal.Terminal;
using SkiaSharp;
using Attribution = BruTile.Attribution;
using Map = Mapsui.Map;
using MapsuiColor = Mapsui.Styles.Color;
using MapsuiPoint = Mapsui.MPoint;
using Size = Microsoft.Maui.Graphics.Size;

namespace Platform.Maui.Terminal.Adapters;

/// <summary>
/// Sample MAUI View that hosts a <see cref="Mapsui.Map"/> in the Terminal Sixel backend
/// with OpenStreetMap XYZ image tile layers, vector overlays, interactive mouse drag panning,
/// scroll-wheel zooming, feature click inspection, and keyboard navigation.
/// </summary>
public class TerminalMapsuiView : View
{
    public const string DefaultOpenStreetMapUrlTemplate = "https://tile.openstreetmap.org/{z}/{x}/{y}.png";
    public const string DefaultUserAgent = "Platform.Maui.Terminal/1.0 (+https://github.com/dotnet/maui)";

    public static readonly BindableProperty MapProperty =
        BindableProperty.Create(
            nameof(Map),
            typeof(Map),
            typeof(TerminalMapsuiView),
            null,
            propertyChanged: (b, _, _) => TerminalOffscreen.Invalidate((IView)b));

    public Map? Map
    {
        get => (Map?)GetValue(MapProperty);
        set => SetValue(MapProperty, value);
    }

    /// <summary>
    /// Maximum time (in milliseconds) to wait on the initial render pass for tile layers
    /// to complete their first fetch so that initial frames (and screenshots) include raster tiles.
    /// </summary>
    public int InitialTileFetchTimeoutMs { get; set; } = 3000;

    /// <summary>
    /// Optional status text displayed in the map HUD overlay (e.g. current GPS fix status).
    /// </summary>
    public string? CustomHudStatus { get; set; }

    /// <summary>
    /// Last GPS location applied to the map via <see cref="SetGpsLocation"/> or <see cref="CenterOnSystemGpsLocationAsync"/>.
    /// </summary>
    public Microsoft.Maui.Devices.Sensors.Location? CurrentGpsLocation { get; private set; }

    internal Task? PendingGpsCenterTask { get; private set; }
    internal static Task? LatestPendingGpsTask { get; private set; }

    public event EventHandler<MapInfoEventArgs>? Info;
    public event EventHandler<Microsoft.Maui.Devices.Sensors.Location>? GpsLocationCentered;

    public TerminalMapsuiView() : this(includeOpenStreetMapTiles: true)
    {
    }

    public TerminalMapsuiView(bool includeOpenStreetMapTiles)
    {
        Map = CreateDefaultWorldMap(includeOpenStreetMapTiles);
    }

    internal void RaiseInfo(MapInfoEventArgs args) => Info?.Invoke(this, args);

    /// <summary>
    /// Centers the Mapsui map at the specified GPS coordinates, adds/updates a live GPS marker layer,
    /// and triggers an immediate tile refresh and terminal re-render.
    /// </summary>
    public void SetGpsLocation(
        double latitude,
        double longitude,
        double? accuracyMeters = null,
        string? label = null,
        double zoomResolution = 38.0)
    {
        CurrentGpsLocation = new Microsoft.Maui.Devices.Sensors.Location(latitude, longitude, DateTimeOffset.UtcNow)
        {
            Accuracy = accuracyMeters
        };

        if (Map is null)
            return;

        var (x, y) = SphericalMercator.FromLonLat(longitude, latitude);
        string pinLabel = string.IsNullOrWhiteSpace(label)
            ? $"System GPS ({latitude:F4}°, {longitude:F4}°)"
            : $"{label} ({latitude:F4}°, {longitude:F4}°)";

        var haloFeature = new PointFeature(new MapsuiPoint(x, y))
        {
            ["Name"] = pinLabel
        };
        haloFeature.Styles.Add(new SymbolStyle
        {
            SymbolType = SymbolType.Ellipse,
            SymbolScale = 1.35,
            Fill = new Mapsui.Styles.Brush(new MapsuiColor(16, 185, 129, 70)),
            Outline = new Pen(new MapsuiColor(16, 185, 129, 190), 1.5)
        });

        var pinFeature = new PointFeature(new MapsuiPoint(x, y))
        {
            ["Name"] = pinLabel,
            ["Lat"] = latitude,
            ["Lon"] = longitude
        };
        pinFeature.Styles.Add(new SymbolStyle
        {
            SymbolType = SymbolType.Ellipse,
            SymbolScale = 0.75,
            Fill = new Mapsui.Styles.Brush(new MapsuiColor(16, 185, 129)),
            Outline = new Pen(MapsuiColor.White, 2.5)
        });
        pinFeature.Styles.Add(new LabelStyle
        {
            Text = pinLabel,
            ForeColor = MapsuiColor.White,
            BackColor = new Mapsui.Styles.Brush(new MapsuiColor(6, 78, 59, 230)),
            Offset = new Offset(0, -22),
            Font = new Mapsui.Styles.Font { Size = 11.5, Bold = true }
        });

        var existingGpsLayer = Map.Layers.FirstOrDefault(l => l.Name == "GpsLocation") as MemoryLayer;
        if (existingGpsLayer is not null)
        {
            existingGpsLayer.Features = [haloFeature, pinFeature];
            existingGpsLayer.DataHasChanged();
        }
        else
        {
            Map.Layers.Add(new MemoryLayer
            {
                Name = "GpsLocation",
                Features = [haloFeature, pinFeature],
                Style = null
            });
        }

        string accSuffix = accuracyMeters is > 0 ? $" (±{accuracyMeters:F0}m)" : string.Empty;
        CustomHudStatus = $"GPS Centered: {latitude:F4}°, {longitude:F4}°{accSuffix}";

        Map.Navigator.CenterOnAndZoomTo(new MapsuiPoint(x, y), zoomResolution, 0);
        Map.RefreshData();
        GpsLocationCentered?.Invoke(this, CurrentGpsLocation!);
        TerminalOffscreen.Invalidate(this);
    }

    /// <summary>
    /// Queries the current system GPS location via <see cref="Microsoft.Maui.Devices.Sensors.Geolocation.Default"/>
    /// (or <see cref="Essentials.TerminalGeolocation.Current"/>) and centers the map at that location once fetched.
    /// </summary>
    public Task<Microsoft.Maui.Devices.Sensors.Location?> CenterOnSystemGpsLocationAsync(
        double zoomResolution = 38.0,
        CancellationToken cancellationToken = default)
    {
        var task = CenterOnSystemGpsLocationCoreAsync(zoomResolution, cancellationToken);
        PendingGpsCenterTask = task;
        LatestPendingGpsTask = task;
        return task;
    }

    private async Task<Microsoft.Maui.Devices.Sensors.Location?> CenterOnSystemGpsLocationCoreAsync(
        double zoomResolution,
        CancellationToken cancellationToken)
    {
        Microsoft.Maui.Devices.Sensors.Location? location = null;
        try
        {
            var request = new Microsoft.Maui.Devices.Sensors.GeolocationRequest(
                Microsoft.Maui.Devices.Sensors.GeolocationAccuracy.Medium,
                TimeSpan.FromSeconds(5));
            location = await Microsoft.Maui.Devices.Sensors.Geolocation.Default
                .GetLocationAsync(request, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
        }

        location ??= await Essentials.TerminalGeolocation.Current
            .GetLocationAsync(
                new Microsoft.Maui.Devices.Sensors.GeolocationRequest(
                    Microsoft.Maui.Devices.Sensors.GeolocationAccuracy.Medium,
                    TimeSpan.FromSeconds(5)),
                cancellationToken)
            .ConfigureAwait(false);

        if (location is not null)
        {
            SetGpsLocation(
                location.Latitude,
                location.Longitude,
                location.Accuracy,
                "System GPS Fix",
                zoomResolution);
        }

        return location;
    }

    public void ZoomIn()
    {
        if (Map is null)
            return;
        Map.Navigator.ZoomIn(0);
        Map.RefreshData();
        TerminalOffscreen.Invalidate(this);
    }

    public void ZoomOut()
    {
        if (Map is null)
            return;
        Map.Navigator.ZoomOut(0);
        Map.RefreshData();
        TerminalOffscreen.Invalidate(this);
    }

    public void PanBy(double deltaX, double deltaY)
    {
        if (Map is null)
            return;
        var vp = Map.Navigator.Viewport;
        var center = new ScreenPosition(vp.Width / 2.0, vp.Height / 2.0);
        var prev = new ScreenPosition(center.X + deltaX, center.Y + deltaY);
        Map.Navigator.Manipulate(new Manipulation(center, prev, 1.0, 0.0, 0.0));
        Map.RefreshData();
        TerminalOffscreen.Invalidate(this);
    }

    private static readonly HttpClient SharedTileHttpClient = CreateDefaultTileHttpClient();

    private static HttpClient CreateDefaultTileHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
        return client;
    }

    /// <summary>
    /// Creates an OpenStreetMap <see cref="TileLayer"/> backed by <c>https://tile.openstreetmap.org/{z}/{x}/{y}.png</c>
    /// with a persistent local disk cache and compliant User-Agent header.
    /// </summary>
    public static TileLayer CreateOpenStreetMapTileLayer(
        string? userAgent = null,
        IPersistentCache<byte[]>? persistentCache = null)
    {
        return CreateXyzTileLayer(
            DefaultOpenStreetMapUrlTemplate,
            name: "OpenStreetMap",
            attribution: "© OpenStreetMap contributors",
            userAgent: userAgent,
            persistentCache: persistentCache ?? CreateDefaultDiskTileCache("osm"));
    }

    /// <summary>
    /// Creates a raster <see cref="TileLayer"/> for any XYZ slippy-map tile server URL template
    /// (such as OpenStreetMap, OpenTopoMap, Carto, or self-hosted tile servers).
    /// </summary>
    public static TileLayer CreateXyzTileLayer(
        string urlTemplate,
        string name = "TileLayer",
        string attribution = "© OpenStreetMap contributors",
        string? userAgent = null,
        IPersistentCache<byte[]>? persistentCache = null)
    {
        string effectiveUserAgent = string.IsNullOrWhiteSpace(userAgent) ? DefaultUserAgent : userAgent;
        var schema = new GlobalSphericalMercator();
        var tileSource = new HttpTileSource(
            schema,
            urlTemplate,
            name: name,
            persistentCache: persistentCache,
            attribution: new Attribution(attribution, "https://www.openstreetmap.org/copyright"),
            configureHttpRequestMessage: req => req.Headers.TryAddWithoutValidation("User-Agent", effectiveUserAgent));

        return CreateTileLayer(tileSource, name, SharedTileHttpClient);
    }

    /// <summary>
    /// Creates a <see cref="TileLayer"/> from any <see cref="ITileSource"/> (HTTP, MBTiles, or in-memory).
    /// </summary>
    public static TileLayer CreateTileLayer(
        ITileSource tileSource,
        string name = "TileLayer",
        HttpClient? httpClient = null)
    {
        return new TileLayer(tileSource, httpClient: httpClient ?? SharedTileHttpClient)
        {
            Name = name
        };
    }

    private static IPersistentCache<byte[]>? CreateDefaultDiskTileCache(string subfolder)
    {
        try
        {
            string cacheDir = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "Platform.Maui.Terminal.TileCache",
                subfolder);
            Directory.CreateDirectory(cacheDir);
            return new FileCache(cacheDir, "png");
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Creates a multi-layer map combining an OpenStreetMap raster <see cref="TileLayer"/>
    /// with offline fallback graticule/continents and live vector telemetry overlays.
    /// </summary>
    public static Map CreateDefaultWorldMap(bool includeOpenStreetMapTiles = true)
    {
        var map = new Map
        {
            BackColor = new MapsuiColor(11, 25, 44)
        };

        map.Layers.Add(CreateGraticuleLayer());
        map.Layers.Add(CreateContinentsLayer());
        if (includeOpenStreetMapTiles)
        {
            map.Layers.Add(CreateOpenStreetMapTileLayer());
        }
        map.Layers.Add(CreateRoutesLayer());
        map.Layers.Add(CreateCitiesLayer());

        var (cx, cy) = SphericalMercator.FromLonLat(16.3738, 48.2082); // Vienna default focus
        map.Navigator.CenterOnAndZoomTo(new MapsuiPoint(cx, cy), 1200, 0);
        return map;
    }

    private static MemoryLayer CreateGraticuleLayer()
    {
        var features = new List<IFeature>();
        var gf = GeometryFactory.Default;

        for (int lon = -180; lon <= 180; lon += 30)
        {
            var (x1, y1) = SphericalMercator.FromLonLat(lon, -80);
            var (x2, y2) = SphericalMercator.FromLonLat(lon, 80);
            var line = gf.CreateLineString([new Coordinate(x1, y1), new Coordinate(x2, y2)]);
            features.Add(new GeometryFeature(line));
        }

        for (int lat = -60; lat <= 75; lat += 15)
        {
            var (x1, y1) = SphericalMercator.FromLonLat(-180, lat);
            var (x2, y2) = SphericalMercator.FromLonLat(180, lat);
            var line = gf.CreateLineString([new Coordinate(x1, y1), new Coordinate(x2, y2)]);
            features.Add(new GeometryFeature(line));
        }

        return new MemoryLayer
        {
            Name = "Graticule",
            Features = features,
            Style = new VectorStyle
            {
                Line = new Pen(new MapsuiColor(30, 58, 95, 160), 1)
            }
        };
    }

    private static MemoryLayer CreateContinentsLayer()
    {
        var gf = GeometryFactory.Default;
        var polygons = new List<(string Name, (double Lon, double Lat)[] Coords, MapsuiColor Fill)>
        {
            ("Europe", [(-10, 36), (30, 36), (42, 48), (35, 70), (10, 71), (-5, 58), (-10, 44), (-10, 36)], new MapsuiColor(30, 64, 110)),
            ("North America", [(-165, 65), (-60, 68), (-55, 45), (-80, 25), (-100, 18), (-122, 35), (-165, 65)], new MapsuiColor(27, 77, 102)),
            ("South America", [(-80, 10), (-35, -5), (-40, -25), (-68, -54), (-75, -40), (-78, -5), (-80, 10)], new MapsuiColor(25, 84, 92)),
            ("Africa", [(-17, 15), (-5, 35), (33, 31), (50, 11), (35, -34), (18, -34), (9, 4), (-17, 15)], new MapsuiColor(36, 72, 98)),
            ("Asia", [(30, 36), (60, 22), (77, 8), (103, 2), (122, 24), (142, 45), (170, 65), (90, 73), (42, 48), (30, 36)], new MapsuiColor(32, 68, 108)),
            ("Australia", [(114, -22), (135, -12), (153, -26), (146, -38), (115, -34), (114, -22)], new MapsuiColor(38, 78, 104))
        };

        var features = new List<IFeature>();
        foreach (var (name, coords, fill) in polygons)
        {
            var ringCoords = coords
                .Select(c =>
                {
                    var (x, y) = SphericalMercator.FromLonLat(c.Lon, c.Lat);
                    return new Coordinate(x, y);
                })
                .ToArray();

            var poly = gf.CreatePolygon(ringCoords);
            var f = new GeometryFeature(poly) { ["Name"] = name };
            f.Styles.Add(new VectorStyle
            {
                Fill = new Mapsui.Styles.Brush(fill),
                Outline = new Pen(new MapsuiColor(56, 189, 248, 210), 1.8)
            });
            features.Add(f);
        }

        return new MemoryLayer
        {
            Name = "Continents",
            Features = features,
            Style = null
        };
    }

    private static MemoryLayer CreateRoutesLayer()
    {
        var gf = GeometryFactory.Default;
        (double Lon, double Lat)[] route =
        [
            (-74.006, 40.7128),  // New York
            (-0.1276, 51.5072),  // London
            (11.5820, 48.1351),  // Munich
            (16.3738, 48.2082),  // Vienna
            (139.6917, 35.6895)  // Tokyo
        ];

        var coords = route.Select(p =>
        {
            var (x, y) = SphericalMercator.FromLonLat(p.Lon, p.Lat);
            return new Coordinate(x, y);
        }).ToArray();

        var feature = new GeometryFeature(gf.CreateLineString(coords));
        feature.Styles.Add(new VectorStyle
        {
            Line = new Pen(new MapsuiColor(250, 204, 21), 2.5)
            {
                PenStyle = PenStyle.Dash
            }
        });

        return new MemoryLayer
        {
            Name = "TelemetryRoutes",
            Features = [feature],
            Style = null
        };
    }

    private static MemoryLayer CreateCitiesLayer()
    {
        var cities = new (string Name, double Lon, double Lat, MapsuiColor Color)[]
        {
            ("Vienna HQ", 16.3738, 48.2082, new MapsuiColor(16, 185, 129)),
            ("Munich Node", 11.5820, 48.1351, new MapsuiColor(56, 189, 248)),
            ("London Relay", -0.1276, 51.5072, new MapsuiColor(129, 140, 248)),
            ("New York Hub", -74.0060, 40.7128, new MapsuiColor(244, 63, 94)),
            ("Tokyo Uplink", 139.6917, 35.6895, new MapsuiColor(250, 204, 21)),
            ("Sydney Station", 151.2093, -33.8688, new MapsuiColor(168, 85, 247))
        };

        var features = new List<IFeature>();
        foreach (var (name, lon, lat, color) in cities)
        {
            var (x, y) = SphericalMercator.FromLonLat(lon, lat);
            var pt = new PointFeature(new MapsuiPoint(x, y))
            {
                ["Name"] = name,
                ["Lon"] = lon,
                ["Lat"] = lat
            };

            pt.Styles.Add(new SymbolStyle
            {
                SymbolType = SymbolType.Ellipse,
                SymbolScale = 0.65,
                Fill = new Mapsui.Styles.Brush(color),
                Outline = new Pen(MapsuiColor.White, 2)
            });

            pt.Styles.Add(new LabelStyle
            {
                Text = name,
                ForeColor = MapsuiColor.White,
                BackColor = new Mapsui.Styles.Brush(new MapsuiColor(15, 23, 42, 210)),
                Offset = new Offset(0, -18),
                Font = new Mapsui.Styles.Font { Size = 11, Bold = true }
            });

            features.Add(pt);
        }

        return new MemoryLayer
        {
            Name = "Cities",
            Features = features,
            Style = null
        };
    }
}

/// <summary>
/// Offscreen adapter for <see cref="TerminalMapsuiView"/> and any control exposing a
/// <see cref="Mapsui.Map"/> property, rendering via <see cref="Mapsui.Rendering.Skia.MapRenderer"/>
/// onto the Terminal backend's SkiaSharp surface.
/// </summary>
public sealed class MapsuiOffscreenAdapter : IOffscreenControlAdapter
{
    private sealed class MapState
    {
        public Map? AttachedMap { get; set; }
        public HashSet<ILayer> SubscribedLayers { get; } = [];
        public Action? Invalidate { get; set; }
        public bool IsDragging { get; set; }
        public ScreenPosition LastPosition { get; set; }
        public bool InitialFetchCompleted { get; set; }
        public double LastCenterX { get; set; } = double.NaN;
        public double LastCenterY { get; set; } = double.NaN;
        public double LastResolution { get; set; } = double.NaN;
        public string LastHudText { get; set; } = "Drag to pan • Wheel/+/- to zoom • Click marker for info";
    }

    private readonly MapRenderer _mapRenderer = new();
    private readonly ConcurrentDictionary<IView, MapState> _states = new();

    public bool CanHandle(IView view)
    {
        if (view is TerminalMapsuiView)
            return true;

        var prop = view.GetType().GetProperty("Map", BindingFlags.Public | BindingFlags.Instance);
        return prop is not null && typeof(Map).IsAssignableFrom(prop.PropertyType);
    }

    public void OnBeforeRenderFrame()
    {
        if (TerminalMapsuiView.LatestPendingGpsTask is { IsCompleted: false } gpsTask)
        {
            try
            {
                gpsTask.Wait(2000);
            }
            catch
            {
            }
        }
    }

    private static Map? ExtractMap(IView view)
    {
        if (view is TerminalMapsuiView tmv)
            return tmv.Map;

        var prop = view.GetType().GetProperty("Map", BindingFlags.Public | BindingFlags.Instance);
        return prop?.GetValue(view) as Map;
    }

    public void Attach(IView view, Action invalidateCallback)
    {
        var state = _states.GetOrAdd(view, _ => new MapState());
        state.Invalidate = invalidateCallback;
        BindMapEvents(state, ExtractMap(view));
    }

    public void Detach(IView view)
    {
        if (_states.TryRemove(view, out var state))
        {
            BindMapEvents(state, null);
        }
    }

    private void BindMapEvents(MapState state, Map? newMap)
    {
        if (!ReferenceEquals(state.AttachedMap, newMap))
        {
            if (state.AttachedMap is not null)
            {
                state.AttachedMap.RefreshGraphicsRequest -= OnMapRefresh;
                state.AttachedMap.DataChanged -= OnDataChanged;
            }

            foreach (var oldLayer in state.SubscribedLayers)
            {
                oldLayer.DataChanged -= OnDataChanged;
            }
            state.SubscribedLayers.Clear();

            state.AttachedMap = newMap;
            state.InitialFetchCompleted = false;
            state.LastCenterX = double.NaN;
            state.LastCenterY = double.NaN;
            state.LastResolution = double.NaN;

            if (newMap is not null)
            {
                newMap.RenderService.CreateDrawable = _mapRenderer.CreateDrawableForFeature;
                newMap.RefreshGraphicsRequest += OnMapRefresh;
                newMap.DataChanged += OnDataChanged;
            }
        }

        if (newMap is not null)
        {
            foreach (var layer in newMap.Layers)
            {
                if (state.SubscribedLayers.Add(layer))
                {
                    layer.DataChanged += OnDataChanged;
                }
            }
        }

        void OnMapRefresh(object? s, EventArgs e) => state.Invalidate?.Invoke();

        void OnDataChanged(object? s, DataChangedEventArgs e)
        {
            if (state.AttachedMap is { } m)
            {
                try
                {
                    foreach (var layer in m.Layers)
                    {
                        if (layer.Enabled)
                        {
                            _mapRenderer.UpdateDrawables(m.Navigator.Viewport, layer, m.RenderService);
                        }
                    }
                }
                catch
                {
                }
            }

            state.Invalidate?.Invoke();
        }
    }

    private static void WaitForBusyLayers(Map map, int maxWaitMs, bool waitForFeatures = false)
    {
        if (maxWaitMs <= 0)
            return;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < maxWaitMs)
        {
            bool shouldWait = false;
            var vp = map.Navigator.Viewport;
            var extent = vp.ToExtent();

            foreach (var layer in map.Layers)
            {
                if (!layer.Enabled || layer is not IFetchableSource)
                    continue;

                if (layer.Busy)
                {
                    shouldWait = true;
                    break;
                }

                if (waitForFeatures && extent is not null && !layer.GetFeatures(extent, vp.Resolution).Any())
                {
                    shouldWait = true;
                    break;
                }
            }

            if (!shouldWait)
                break;

            Thread.Sleep(15);
        }
    }

    public Size Measure(IView view, double widthConstraint, double heightConstraint)
    {
        double w = double.IsInfinity(widthConstraint) ? 420 : widthConstraint;
        double h = double.IsInfinity(heightConstraint) ? 260 : heightConstraint;
        return new Size(w, h);
    }

    public void Render(IView view, SKCanvas canvas, SKRect bounds)
    {
        var state = _states.GetOrAdd(view, _ => new MapState());
        var map = ExtractMap(view);
        BindMapEvents(state, map);

        if (map is null || bounds.Width <= 4 || bounds.Height <= 4)
            return;

        map.RenderService.CreateDrawable ??= _mapRenderer.CreateDrawableForFeature;

        if (Math.Abs(map.Navigator.Viewport.Width - bounds.Width) > 0.5 ||
            Math.Abs(map.Navigator.Viewport.Height - bounds.Height) > 0.5)
        {
            map.Navigator.SetSize(bounds.Width, bounds.Height);
            map.OnViewportSizeInitialized();
        }

        int timeoutMs = view is TerminalMapsuiView tmv ? tmv.InitialTileFetchTimeoutMs : 2500;

        if (view is TerminalMapsuiView { PendingGpsCenterTask: { IsCompleted: false } gpsTask } && timeoutMs > 0)
        {
            try
            {
                gpsTask.Wait(Math.Min(timeoutMs, 2000));
                BindMapEvents(state, map);
            }
            catch
            {
            }
        }

        var vp = map.Navigator.Viewport;
        bool hasFetchableLayer = map.Layers.Any(l => l.Enabled && l is IFetchableSource);

        if (!state.InitialFetchCompleted)
        {
            state.InitialFetchCompleted = true;
            state.LastCenterX = vp.CenterX;
            state.LastCenterY = vp.CenterY;
            state.LastResolution = vp.Resolution;

            map.RefreshData();
            if (hasFetchableLayer && timeoutMs > 0)
            {
                WaitForBusyLayers(map, timeoutMs, waitForFeatures: true);
            }
        }
        else if (Math.Abs(state.LastCenterX - vp.CenterX) > 0.5 ||
                 Math.Abs(state.LastCenterY - vp.CenterY) > 0.5 ||
                 Math.Abs(state.LastResolution - vp.Resolution) > 0.001)
        {
            state.LastCenterX = vp.CenterX;
            state.LastCenterY = vp.CenterY;
            state.LastResolution = vp.Resolution;
            map.RefreshData();
            if (hasFetchableLayer && !state.IsDragging && timeoutMs > 0)
            {
                WaitForBusyLayers(map, Math.Min(timeoutMs, 1800), waitForFeatures: true);
            }
        }

        foreach (var layer in map.Layers)
        {
            if (layer.Enabled)
            {
                _mapRenderer.UpdateDrawables(map.Navigator.Viewport, layer, map.RenderService);
            }
        }

        _mapRenderer.Render(
            canvas,
            map.Navigator.Viewport,
            map.Layers,
            map.Widgets,
            map.RenderService,
            map.BackColor);

        string effectiveHud = view is TerminalMapsuiView { CustomHudStatus: { Length: > 0 } customHud } &&
                              state.LastHudText == "Drag to pan • Wheel/+/- to zoom • Click marker for info"
            ? customHud
            : state.LastHudText;

        DrawHudOverlay(canvas, bounds, map, effectiveHud);
    }

    private static void DrawHudOverlay(SKCanvas canvas, SKRect bounds, Map map, string hudStatus)
    {
        var vp = map.Navigator.Viewport;
        var (lon, lat) = SphericalMercator.ToLonLat(vp.CenterX, vp.CenterY);
        bool hasOsmTiles = map.Layers.Any(l => l.Enabled && l is TileLayer);
        string sourceTag = hasOsmTiles ? "OSM Tiles" : "Vector";

        var hudRect = new SKRect(8f, bounds.Height - 32f, Math.Min(bounds.Width - 8f, 560f), bounds.Height - 6f);
        using var bgPaint = new SKPaint { Color = new SKColor(15, 23, 42, 215), IsAntialias = true };
        canvas.DrawRoundRect(hudRect, 5f, 5f, bgPaint);

        using var borderPaint = new SKPaint
        {
            Color = new SKColor(56, 189, 248, 160),
            StrokeWidth = 1f,
            IsAntialias = true,
            Style = SKPaintStyle.Stroke
        };
        canvas.DrawRoundRect(hudRect, 5f, 5f, borderPaint);

        using var font = new SKFont(SKTypeface.Default, 11.5f);
        using var textPaint = new SKPaint { Color = new SKColor(226, 232, 240), IsAntialias = true };
        string coords = $"Mapsui {sourceTag} | {lat:F2}°, {lon:F2}° | Res: {vp.Resolution:F0} | {hudStatus}";
        canvas.DrawText(coords, hudRect.Left + 8f, hudRect.MidY + 4f, SKTextAlign.Left, font, textPaint);
    }

    public bool OnPointerEvent(IView view, TerminalPointerEventArgs e, SKRect bounds)
    {
        var map = ExtractMap(view);
        if (map is null)
            return false;

        var state = _states.GetOrAdd(view, _ => new MapState());
        var screenPos = new ScreenPosition(e.PixelX, e.PixelY);

        switch (e.Action)
        {
            case TerminalPointerAction.Pressed when e.Button == TerminalMouseButton.Left:
                state.IsDragging = true;
                state.LastPosition = screenPos;

                var mapInfo = _mapRenderer.GetMapInfo(
                    screenPos,
                    map.Navigator.Viewport,
                    map.Layers,
                    map.RenderService,
                    4);

                if (mapInfo.Feature is not null)
                {
                    string? name = mapInfo.Feature["Name"]?.ToString();
                    if (!string.IsNullOrEmpty(name))
                    {
                        state.LastHudText = $"Selected: {name}";
                    }
                }
                return true;

            case TerminalPointerAction.Dragged when state.IsDragging:
            case TerminalPointerAction.Moved when state.IsDragging:
                map.Navigator.Manipulate(new Manipulation(screenPos, state.LastPosition, 1.0, 0.0, 0.0));
                state.LastPosition = screenPos;
                return true;

            case TerminalPointerAction.Released:
                state.IsDragging = false;
                return true;

            case TerminalPointerAction.WheelUp:
            {
                double newRes = Math.Max(1.0, map.Navigator.Viewport.Resolution * 0.75);
                map.Navigator.ZoomTo(newRes, screenPos, 0);
                return true;
            }

            case TerminalPointerAction.WheelDown:
            {
                double newRes = Math.Min(150000.0, map.Navigator.Viewport.Resolution * 1.33);
                map.Navigator.ZoomTo(newRes, screenPos, 0);
                return true;
            }
        }

        return false;
    }

    public bool OnKeyEvent(IView view, TerminalKeyEventArgs e)
    {
        var map = ExtractMap(view);
        if (map is null)
            return false;

        var vp = map.Navigator.Viewport;
        var center = new ScreenPosition(vp.Width / 2.0, vp.Height / 2.0);

        switch (e.Key)
        {
            case ConsoleKey.Add:
            case ConsoleKey.OemPlus:
                map.Navigator.ZoomIn(0);
                return true;
            case ConsoleKey.Subtract:
            case ConsoleKey.OemMinus:
                map.Navigator.ZoomOut(0);
                return true;
            case ConsoleKey.LeftArrow:
                map.Navigator.Manipulate(new Manipulation(center, new ScreenPosition(center.X - 40, center.Y), 1, 0, 0));
                return true;
            case ConsoleKey.RightArrow:
                map.Navigator.Manipulate(new Manipulation(center, new ScreenPosition(center.X + 40, center.Y), 1, 0, 0));
                return true;
            case ConsoleKey.UpArrow:
                map.Navigator.Manipulate(new Manipulation(center, new ScreenPosition(center.X, center.Y - 40), 1, 0, 0));
                return true;
            case ConsoleKey.DownArrow:
                map.Navigator.Manipulate(new Manipulation(center, new ScreenPosition(center.X, center.Y + 40), 1, 0, 0));
                return true;
        }
        return false;
    }
}
