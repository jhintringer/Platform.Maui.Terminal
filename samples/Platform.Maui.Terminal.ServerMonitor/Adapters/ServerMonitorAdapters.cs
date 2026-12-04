using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using BruTile;
using BruTile.Cache;
using BruTile.Predefined;
using BruTile.Web;
using CommunityToolkit.Maui.Core;
using CommunityToolkit.Maui.Views;
using FlashCap;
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
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Hosting;
using NetTopologySuite.Geometries;
using Platform.Maui.Terminal.Adapters;
using Platform.Maui.Terminal.Compositor;
using Platform.Maui.Terminal.Hosting;
using Platform.Maui.Terminal.Terminal;
using SkiaSharp;
using Attribution = BruTile.Attribution;
using Map = Mapsui.Map;
using MapsuiColor = Mapsui.Styles.Color;
using MapsuiPoint = Mapsui.MPoint;
using Size = Microsoft.Maui.Graphics.Size;

namespace Platform.Maui.Terminal.ServerMonitor.Adapters;

/// <summary>
/// Registers the Cyber-SOC Server Monitor's dark-tile Mapsui traffic flow map and
/// local surveillance CameraView offscreen Skia adapters.
/// </summary>
public static class ServerMonitorHostingExtensions
{
    public static MauiAppBuilder UseServerMonitorAdapters(this MauiAppBuilder builder)
    {
        builder.Services.TryAddSingleton<ICameraProvider>(_ => SurveillanceCameraProvider.Shared);

        builder.AddTerminalOffscreenAdapter<ServerTrafficMapView, TrafficFlowMapsuiAdapter>();
        builder.AddTerminalOffscreenAdapter<CameraView, SurveillanceCameraAdapter>();
        builder.AddTerminalOffscreenAdapter<ICameraView, SurveillanceCameraAdapter>();

        return builder;
    }
}

/// <summary>
/// Represents an inbound network traffic flow originating from a remote global node
/// and converging toward the local server cluster's current GPS location.
/// </summary>
public sealed record InboundTrafficFlow(
    string SourceName,
    double SourceLon,
    double SourceLat,
    string Protocol,
    double Gbps,
    int LatencyMs,
    bool IsAnomaly = false);

/// <summary>
/// Dark-tile Mapsui control that visualizes real-time global data traffic flows converging
/// from anywhere in the world toward the local server cluster's current system GPS location.
/// </summary>
public sealed class ServerTrafficMapView : View
{
    public const string EsriDarkGrayBaseTileUrlTemplate = "https://services.arcgisonline.com/ArcGIS/rest/services/Canvas/World_Dark_Gray_Base/MapServer/tile/{z}/{y}/{x}";
    public const string EsriDarkGrayReferenceTileUrlTemplate = "https://services.arcgisonline.com/ArcGIS/rest/services/Canvas/World_Dark_Gray_Reference/MapServer/tile/{z}/{y}/{x}";
    public const string DefaultUserAgent = "Platform.Maui.Terminal.ServerMonitor/1.0 (+https://github.com/dotnet/maui)";
    public const int DefaultZoomLevel = 17;
    public const int PulseIntervalMs = 500;

    public static double GetResolutionForZoomLevel(int zoomLevel) =>
        156543.03392804097 / Math.Pow(2.0, Math.Clamp(zoomLevel, 0, 19));

    public static double DefaultZoomResolution => GetResolutionForZoomLevel(DefaultZoomLevel);

    public static readonly BindableProperty MapProperty =
        BindableProperty.Create(
            nameof(Map),
            typeof(Map),
            typeof(ServerTrafficMapView),
            null,
            propertyChanged: (b, _, _) => TerminalOffscreen.Invalidate((IView)b));

    public Map? Map
    {
        get => (Map?)GetValue(MapProperty);
        set => SetValue(MapProperty, value);
    }

    public int InitialTileFetchTimeoutMs { get; set; } = 3000;
    public double TargetLatitude { get; private set; } = 48.2082;
    public double TargetLongitude { get; private set; } = 16.3738;
    public string TargetLabel { get; private set; } = "CORE-DC01 (System GPS)";
    public string ProtocolFilter { get; private set; } = "ALL";
    public bool ThreatSurgeActive { get; private set; }
    public double TrafficLoadMultiplier { get; private set; } = 1.0;
    public string? CustomHudStatus { get; set; }
    public bool ClickSpawnsTrafficSource { get; set; } = true;

    internal object SyncRoot { get; } = new();
    private readonly Timer _pulseTimer;
    private double _packetPhase;
    private readonly List<InboundTrafficFlow> _flows =
    [
        new("US-EAST // Ashburn", -77.4874, 39.0438, "HTTPS/TLS 1.3", 48.4, 88),
        new("US-WEST // San Jose", -121.8863, 37.3382, "SSH/QUIC", 31.2, 142),
        new("UK-LON // Telehouse", -0.0026, 51.5117, "HTTPS/TLS 1.3", 64.8, 21),
        new("DE-FRA // DE-CIX", 8.6821, 50.1109, "BGP/ANYCAST", 92.5, 11),
        new("JP-TYO // Otemachi", 139.7671, 35.6812, "HTTPS/TLS 1.3", 38.9, 218),
        new("SG-SIN // Equinix", 103.8198, 1.3521, "SSH/QUIC", 29.7, 164),
        new("BR-GRU // Sao Paulo", -46.6333, -23.5505, "BGP/ANYCAST", 19.4, 195),
        new("AU-SYD // Mascot", 151.2093, -33.8688, "HTTPS/TLS 1.3", 16.8, 255),
        new("SE-STO // Bahnhof", 18.0686, 59.3293, "SSH/QUIC", 41.0, 26),
        new("IS-REK // Thor DC", -21.9426, 64.1466, "BGP/ANYCAST", 24.5, 49),
        new("IN-BOM // Mumbai", 72.8777, 19.0760, "HTTPS/TLS 1.3", 33.1, 118),
        new("ZA-JNB // Teraco", 28.0473, -26.2041, "ANOMALY/SYN", 14.2, 172, IsAnomaly: true)
    ];

    internal Task? PendingGpsCenterTask { get; private set; }
    internal static Task? LatestPendingGpsTask { get; private set; }

    public event EventHandler<Microsoft.Maui.Devices.Sensors.Location>? GpsLocationCentered;
    public event EventHandler<string>? TrafficVectorAdded;

    public IReadOnlyList<InboundTrafficFlow> Flows => _flows;

    public ServerTrafficMapView() : this(includeDarkTiles: true)
    {
    }

    public ServerTrafficMapView(bool includeDarkTiles)
    {
        Map = CreateCyberTrafficMap(includeDarkTiles);
        RebuildTrafficLayers();
        _pulseTimer = new Timer(_ =>
        {
            try
            {
                AdvanceTrafficAnimation(0.08);
            }
            catch
            {
            }
        }, null, PulseIntervalMs, PulseIntervalMs);
    }

    public double TotalInboundGbps =>
        _flows.Where(MatchesFilter)
              .Sum(f => f.Gbps * TrafficLoadMultiplier * (ThreatSurgeActive && f.IsAnomaly ? 3.2 : 1.0));

    public int ActiveFlowCount => _flows.Count(MatchesFilter);

    private bool MatchesFilter(InboundTrafficFlow flow)
    {
        if (string.IsNullOrWhiteSpace(ProtocolFilter) ||
            string.Equals(ProtocolFilter, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return flow.Protocol.Contains(ProtocolFilter, StringComparison.OrdinalIgnoreCase) ||
               (ProtocolFilter.Contains("ANOMALY", StringComparison.OrdinalIgnoreCase) && (flow.IsAnomaly || ThreatSurgeActive));
    }

    public void SetProtocolFilter(string filter)
    {
        lock (SyncRoot)
        {
            ProtocolFilter = string.IsNullOrWhiteSpace(filter) ? "ALL" : filter;
            RebuildTrafficLayers();
        }
        TerminalOffscreen.Invalidate(this);
    }

    public void SetThreatSurge(bool active)
    {
        lock (SyncRoot)
        {
            ThreatSurgeActive = active;
            RebuildTrafficLayers();
        }
        TerminalOffscreen.Invalidate(this);
    }

    public void SetTrafficLoadMultiplier(double multiplier)
    {
        lock (SyncRoot)
        {
            TrafficLoadMultiplier = Math.Clamp(multiplier, 0.2, 4.0);
            RebuildTrafficLayers();
        }
        TerminalOffscreen.Invalidate(this);
    }

    public void AdvanceTrafficAnimation(double step = 0.08)
    {
        lock (SyncRoot)
        {
            _packetPhase = (_packetPhase + step) % 1.0;
            RebuildTrafficLayers();
        }
        TerminalOffscreen.Invalidate(this);
    }

    public void AddTrafficOriginFromLonLat(double lon, double lat, string? customName = null, bool isAnomaly = false)
    {
        lon = Math.Clamp(lon, -179.0, 179.0);
        lat = Math.Clamp(lat, -78.0, 78.0);
        string name = string.IsNullOrWhiteSpace(customName)
            ? $"EDGE-{_flows.Count + 1:D2} ({lat:F1}°, {lon:F1}°)"
            : customName;

        string[] protocols = ["HTTPS/TLS 1.3", "SSH/QUIC", "BGP/ANYCAST"];
        string proto = isAnomaly ? "ANOMALY/SYN" : protocols[_flows.Count % protocols.Length];
        double gbps = Math.Round(18.0 + ((Math.Abs(lon) + Math.Abs(lat)) % 65.0), 1);
        int latency = (int)Math.Clamp(Math.Sqrt(Math.Pow(lon - TargetLongitude, 2) + Math.Pow(lat - TargetLatitude, 2)) * 1.6, 8, 290);

        var flow = new InboundTrafficFlow(name, lon, lat, proto, gbps, latency, isAnomaly);
        lock (SyncRoot)
        {
            _flows.Add(flow);
            CustomHudStatus = $"Inbound vector locked: {name} -> {TargetLabel} ({gbps:F1} Gbps {proto})";
            RebuildTrafficLayers();
        }
        TrafficVectorAdded?.Invoke(this, CustomHudStatus!);
        TerminalOffscreen.Invalidate(this);
    }

    /// <summary>
    /// Updates the destination server coordinates, re-converges all global traffic flow arcs
    /// toward this location, and optionally centers the viewport.
    /// </summary>
    public void SetCurrentGpsTarget(
        double latitude,
        double longitude,
        double? accuracyMeters = null,
        string? label = null,
        bool centerViewport = true,
        double zoomResolution = -1)
    {
        if (zoomResolution <= 0)
            zoomResolution = DefaultZoomResolution;

        lock (SyncRoot)
        {
            TargetLatitude = Math.Clamp(latitude, -80.0, 80.0);
            TargetLongitude = Math.Clamp(longitude, -179.9, 179.9);
            if (!string.IsNullOrWhiteSpace(label))
            {
                TargetLabel = label;
            }

            string acc = accuracyMeters is > 0 ? $" +/-{accuracyMeters:F0}m" : string.Empty;
            CustomHudStatus = $"TARGET LOCK: {TargetLabel} [{TargetLatitude:F4}, {TargetLongitude:F4}{acc}] | ZOOM: L{DefaultZoomLevel} | {ActiveFlowCount} vectors | {TotalInboundGbps:F1} Gbps";

            RebuildTrafficLayers();

            if (Map is not null && centerViewport)
            {
                var (tx, ty) = SphericalMercator.FromLonLat(TargetLongitude, TargetLatitude);
                Map.Navigator.CenterOnAndZoomTo(new MapsuiPoint(tx, ty), zoomResolution, 0);
                Map.RefreshData();
            }
        }

        var loc = new Microsoft.Maui.Devices.Sensors.Location(TargetLatitude, TargetLongitude, DateTimeOffset.UtcNow)
        {
            Accuracy = accuracyMeters
        };
        GpsLocationCentered?.Invoke(this, loc);
        TerminalOffscreen.Invalidate(this);
    }

    /// <summary>
    /// Queries the system's current GPS location and converges all global data traffic lines
    /// onto that location.
    /// </summary>
    public Task<Microsoft.Maui.Devices.Sensors.Location?> CenterOnSystemGpsLocationAsync(
        double zoomResolution = -1,
        CancellationToken cancellationToken = default)
    {
        if (zoomResolution <= 0)
            zoomResolution = DefaultZoomResolution;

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
            var req = new Microsoft.Maui.Devices.Sensors.GeolocationRequest(
                Microsoft.Maui.Devices.Sensors.GeolocationAccuracy.Medium,
                TimeSpan.FromSeconds(4));
            location = await Microsoft.Maui.Devices.Sensors.Geolocation.Default
                .GetLocationAsync(req, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
        }

        location ??= await Essentials.TerminalGeolocation.Current
            .GetLocationAsync(
                new Microsoft.Maui.Devices.Sensors.GeolocationRequest(
                    Microsoft.Maui.Devices.Sensors.GeolocationAccuracy.Medium,
                    TimeSpan.FromSeconds(4)),
                cancellationToken)
            .ConfigureAwait(false);

        if (location is not null)
        {
            SetCurrentGpsTarget(
                location.Latitude,
                location.Longitude,
                location.Accuracy,
                "CORE-DC01 (System GPS)",
                centerViewport: true,
                zoomResolution: zoomResolution);
        }

        return location;
    }

    public void ZoomIn()
    {
        if (Map is null) return;
        Map.Navigator.ZoomIn(0);
        Map.RefreshData();
        TerminalOffscreen.Invalidate(this);
    }

    public void ZoomOut()
    {
        if (Map is null) return;
        Map.Navigator.ZoomOut(0);
        Map.RefreshData();
        TerminalOffscreen.Invalidate(this);
    }

    public void FocusGlobalOverview()
    {
        if (Map is null) return;
        var (tx, ty) = SphericalMercator.FromLonLat(TargetLongitude * 0.45, TargetLatitude * 0.55);
        Map.Navigator.CenterOnAndZoomTo(new MapsuiPoint(tx, ty), 28000, 0);
        Map.RefreshData();
        TerminalOffscreen.Invalidate(this);
    }

    public void FocusDestinationCluster()
    {
        if (Map is null) return;
        var (tx, ty) = SphericalMercator.FromLonLat(TargetLongitude, TargetLatitude);
        Map.Navigator.CenterOnAndZoomTo(new MapsuiPoint(tx, ty), 3200, 0);
        Map.RefreshData();
        TerminalOffscreen.Invalidate(this);
    }

    private static readonly HttpClient SharedTileHttpClient = CreateDefaultTileHttpClient();

    private static HttpClient CreateDefaultTileHttpClient()
    {
        var client = new HttpClient(new EsriOverzoomTileHandler(new HttpClientHandler()))
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
        return client;
    }

    /// <summary>
    /// Transparently synthesizes high-zoom (z=17..19) Esri Dark Gray tiles by cropping and upscaling
    /// the z=16 parent tile whenever Esri's regional tile pyramid stops at z=16 and returns its
    /// 2521-byte "Map data not yet available" placeholder tile.
    /// </summary>
    private sealed class EsriOverzoomTileHandler(HttpMessageHandler innerHandler) : DelegatingHandler(innerHandler)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (request.RequestUri is null)
                return response;

            string uri = request.RequestUri.AbsoluteUri;
            int marker = uri.IndexOf("/MapServer/tile/", StringComparison.OrdinalIgnoreCase);
            if (marker < 0)
                return response;

            string[] parts = uri[(marker + "/MapServer/tile/".Length)..].Split('/');
            if (parts.Length < 3 ||
                !int.TryParse(parts[0], out int z) ||
                !int.TryParse(parts[1], out int y) ||
                !int.TryParse(parts[2], out int x) ||
                z <= 16)
            {
                return response;
            }

            byte[]? bytes = response.IsSuccessStatusCode
                ? await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false)
                : null;

            // Esri's "Map data not yet available" placeholder tile is 2521 bytes (or 404 on Reference layer)
            if (bytes is not null && bytes.Length > 2600)
            {
                var passThrough = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bytes)
                };
                passThrough.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
                return passThrough;
            }

            int shift = z - 16;
            int parentX = x >> shift;
            int parentY = y >> shift;
            string parentUrl = $"{uri[..(marker + "/MapServer/tile/".Length)]}16/{parentY}/{parentX}";

            using var parentReq = new HttpRequestMessage(HttpMethod.Get, parentUrl);
            parentReq.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
            using var parentResp = await base.SendAsync(parentReq, cancellationToken).ConfigureAwait(false);
            if (!parentResp.IsSuccessStatusCode)
                return response;

            byte[] parentBytes = await parentResp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            using var parentBmp = SKBitmap.Decode(parentBytes);
            if (parentBmp is null || parentBmp.Width <= 0 || parentBmp.Height <= 0)
                return response;

            int subSize = Math.Max(1, parentBmp.Width >> shift);
            int mask = (1 << shift) - 1;
            int srcX = (x & mask) * subSize;
            int srcY = (y & mask) * subSize;

            using var surface = SKSurface.Create(new SKImageInfo(256, 256, SKColorType.Rgba8888, SKAlphaType.Premul));
            using var img = SKImage.FromBitmap(parentBmp);
            surface.Canvas.Clear(SKColors.Transparent);
            surface.Canvas.DrawImage(
                img,
                new SKRect(srcX, srcY, srcX + subSize, srcY + subSize),
                new SKRect(0, 0, 256, 256),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));

            using var snapshot = surface.Snapshot();
            using var encoded = snapshot.Encode(SKEncodedImageFormat.Png, 100);
            var outResp = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(encoded.ToArray())
            };
            outResp.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
            return outResp;
        }
    }

    public static TileLayer CreateEsriDarkGrayBaseTileLayer()
    {
        var schema = new GlobalSphericalMercator();
        IPersistentCache<byte[]>? diskCache = null;
        try
        {
            string cacheDir = Path.Combine(Path.GetTempPath(), "Platform.Maui.Terminal.TileCache", "esri_dark_gray_base_v2");
            Directory.CreateDirectory(cacheDir);
            diskCache = new FileCache(cacheDir, "png");
        }
        catch
        {
        }

        var tileSource = new HttpTileSource(
            schema,
            EsriDarkGrayBaseTileUrlTemplate,
            name: "EsriDarkGrayBase",
            persistentCache: diskCache,
            attribution: new Attribution("Esri, HERE, Garmin, (c) OpenStreetMap contributors", "https://www.arcgis.com/"),
            configureHttpRequestMessage: req => req.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent));

        return new TileLayer(tileSource, httpClient: SharedTileHttpClient)
        {
            Name = "EsriDarkGrayBase"
        };
    }

    public static TileLayer CreateEsriDarkGrayReferenceTileLayer()
    {
        var schema = new GlobalSphericalMercator();
        IPersistentCache<byte[]>? diskCache = null;
        try
        {
            string cacheDir = Path.Combine(Path.GetTempPath(), "Platform.Maui.Terminal.TileCache", "esri_dark_gray_ref_v2");
            Directory.CreateDirectory(cacheDir);
            diskCache = new FileCache(cacheDir, "png");
        }
        catch
        {
        }

        var tileSource = new HttpTileSource(
            schema,
            EsriDarkGrayReferenceTileUrlTemplate,
            name: "EsriDarkGrayReference",
            persistentCache: diskCache,
            attribution: new Attribution("Esri Dark Gray Reference", "https://www.arcgis.com/"),
            configureHttpRequestMessage: req => req.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent));

        return new TileLayer(tileSource, httpClient: SharedTileHttpClient)
        {
            Name = "EsriDarkGrayReference"
        };
    }

    private Map CreateCyberTrafficMap(bool includeDarkTiles)
    {
        var map = new Map
        {
            BackColor = new MapsuiColor(29, 32, 36)
        };

        map.Layers.Add(CreateCyberGraticuleLayer());
        map.Layers.Add(CreateDarkContinentsFallbackLayer());
        if (includeDarkTiles)
        {
            map.Layers.Add(CreateEsriDarkGrayBaseTileLayer());
            map.Layers.Add(CreateEsriDarkGrayReferenceTileLayer());
        }

        var (tx, ty) = SphericalMercator.FromLonLat(TargetLongitude, TargetLatitude);
        map.Navigator.CenterOnAndZoomTo(new MapsuiPoint(tx, ty), DefaultZoomResolution, 0);
        return map;
    }

    private void RebuildTrafficLayers()
    {
        if (Map is null)
            return;

        var gf = GeometryFactory.Default;
        var (destX, destY) = SphericalMercator.FromLonLat(TargetLongitude, TargetLatitude);

        var arcFeatures = new List<IFeature>();
        var nodeFeatures = new List<IFeature>();

        int flowIndex = 0;
        foreach (var flow in _flows)
        {
            if (!MatchesFilter(flow))
                continue;

            var (srcX, srcY) = SphericalMercator.FromLonLat(flow.SourceLon, flow.SourceLat);
            bool isAlert = ThreatSurgeActive && (flow.IsAnomaly || flowIndex % 3 == 0);

            // Build a smooth quadratic Bezier arc in SphericalMercator space curving poleward
            const int segments = 24;
            var arcCoords = new Coordinate[segments + 1];
            double midX = (srcX + destX) * 0.5;
            double midY = (srcY + destY) * 0.5;
            double dx = destX - srcX;
            double dy = destY - srcY;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            double curvature = (flowIndex % 2 == 0 ? 1.0 : -0.65) * Math.Min(dist * 0.22, 3_200_000);
            double ctrlX = midX - (dy / Math.Max(1.0, dist)) * curvature * 0.35;
            double ctrlY = midY + Math.Abs(dx / Math.Max(1.0, dist)) * Math.Abs(curvature);

            for (int i = 0; i <= segments; i++)
            {
                double t = i / (double)segments;
                double u = 1.0 - t;
                double px = (u * u * srcX) + (2 * u * t * ctrlX) + (t * t * destX);
                double py = (u * u * srcY) + (2 * u * t * ctrlY) + (t * t * destY);
                arcCoords[i] = new Coordinate(px, py);
            }

            var lineGeometry = gf.CreateLineString(arcCoords);

            // Outer cyan glow line
            var glowFeature = new GeometryFeature(lineGeometry);
            glowFeature.Styles.Add(new VectorStyle
            {
                Line = new Pen(
                    isAlert ? new MapsuiColor(251, 113, 133, 90) : new MapsuiColor(6, 182, 212, 85),
                    Math.Clamp(2.8 + (flow.Gbps / 32.0), 3.0, 6.5))
            });
            arcFeatures.Add(glowFeature);

            // Inner high-intensity flow vector line
            var coreFeature = new GeometryFeature(lineGeometry)
            {
                ["Source"] = flow.SourceName,
                ["Protocol"] = flow.Protocol,
                ["Gbps"] = flow.Gbps
            };
            coreFeature.Styles.Add(new VectorStyle
            {
                Line = new Pen(
                    isAlert ? new MapsuiColor(244, 63, 94, 235) : new MapsuiColor(34, 211, 238, 235),
                    isAlert ? 2.6 : 2.0)
                {
                    PenStyle = flow.Protocol.Contains("SSH", StringComparison.OrdinalIgnoreCase)
                        ? PenStyle.Dash
                        : PenStyle.Solid
                }
            });
            arcFeatures.Add(coreFeature);

            // Animated ingress packets moving along the global arc toward the current GPS location
            for (int p = 0; p < 2; p++)
            {
                double tPacket = (_packetPhase + (flowIndex * 0.13) + (p * 0.5)) % 1.0;
                double u = 1.0 - tPacket;
                double pktX = (u * u * srcX) + (2 * u * tPacket * ctrlX) + (tPacket * tPacket * destX);
                double pktY = (u * u * srcY) + (2 * u * tPacket * ctrlY) + (tPacket * tPacket * destY);

                var packetFeature = new PointFeature(new MapsuiPoint(pktX, pktY));
                packetFeature.Styles.Add(new SymbolStyle
                {
                    SymbolType = SymbolType.Ellipse,
                    SymbolScale = isAlert ? 0.45 : 0.36,
                    Fill = new Mapsui.Styles.Brush(isAlert ? new MapsuiColor(253, 164, 175) : new MapsuiColor(165, 243, 252)),
                    Outline = new Pen(isAlert ? new MapsuiColor(244, 63, 94) : new MapsuiColor(0, 240, 255), 1.5)
                });
                nodeFeatures.Add(packetFeature);
            }

            // Local street-level (zoom 17) & regional approach packets converging along the final tangent into (destX, destY)
            double tanX = ctrlX - destX;
            double tanY = ctrlY - destY;
            double tanLen = Math.Max(1.0, Math.Sqrt(tanX * tanX + tanY * tanY));
            double ux = tanX / tanLen;
            double uy = tanY / tanLen;

            for (int lp = 0; lp < 2; lp++)
            {
                double localPhase = (_packetPhase + (flowIndex * 0.11) + (lp * 0.5)) % 1.0;
                double localDistMeters = 18.0 + (1.0 - localPhase) * 320.0;
                var localPacket = new PointFeature(new MapsuiPoint(destX + ux * localDistMeters, destY + uy * localDistMeters));
                localPacket.Styles.Add(new SymbolStyle
                {
                    SymbolType = SymbolType.Ellipse,
                    SymbolScale = isAlert ? 0.48 : 0.38,
                    Fill = new Mapsui.Styles.Brush(isAlert ? new MapsuiColor(253, 164, 175) : new MapsuiColor(0, 240, 255)),
                    Outline = new Pen(MapsuiColor.White, 1.5)
                });
                nodeFeatures.Add(localPacket);
            }

            // Street-level vector callout badge ~195m out along the incoming vector so origin names are visible at zoom 17
            double badgeDist = 140.0 + (flowIndex % 3) * 48.0;
            var vectorBadge = new PointFeature(new MapsuiPoint(destX + ux * badgeDist, destY + uy * badgeDist));
            vectorBadge.Styles.Add(new LabelStyle
            {
                Text = $"{flow.SourceName.Split("//")[0].Trim()} ({flow.Gbps * TrafficLoadMultiplier:F0}G)",
                ForeColor = isAlert ? new MapsuiColor(253, 164, 175) : new MapsuiColor(165, 243, 252),
                BackColor = new Mapsui.Styles.Brush(new MapsuiColor(5, 14, 26, 215)),
                Font = new Mapsui.Styles.Font { Size = 8.5, Bold = true }
            });
            nodeFeatures.Add(vectorBadge);

            // Origin PoP node marker
            var originNode = new PointFeature(new MapsuiPoint(srcX, srcY))
            {
                ["Name"] = flow.SourceName
            };
            originNode.Styles.Add(new SymbolStyle
            {
                SymbolType = SymbolType.Ellipse,
                SymbolScale = 0.52,
                Fill = new Mapsui.Styles.Brush(isAlert ? new MapsuiColor(244, 63, 94) : new MapsuiColor(6, 182, 212)),
                Outline = new Pen(new MapsuiColor(165, 243, 252), 1.5)
            });
            originNode.Styles.Add(new LabelStyle
            {
                Text = $"{flow.SourceName} ({flow.Gbps * TrafficLoadMultiplier:F0}G)",
                ForeColor = new MapsuiColor(165, 243, 252),
                BackColor = new Mapsui.Styles.Brush(new MapsuiColor(5, 14, 26, 210)),
                Offset = new Offset(0, -15),
                Font = new Mapsui.Styles.Font { Size = 9.5, Bold = true }
            });
            nodeFeatures.Add(originNode);

            flowIndex++;
        }

        // Destination Server Cluster (Current GPS Location) multi-ring beacon
        var outerRing = new PointFeature(new MapsuiPoint(destX, destY));
        outerRing.Styles.Add(new SymbolStyle
        {
            SymbolType = SymbolType.Ellipse,
            SymbolScale = 1.65,
            Fill = new Mapsui.Styles.Brush(new MapsuiColor(0, 240, 255, 50)),
            Outline = new Pen(new MapsuiColor(34, 211, 238, 210), 2.0)
        });
        nodeFeatures.Add(outerRing);

        var destCore = new PointFeature(new MapsuiPoint(destX, destY))
        {
            ["Name"] = TargetLabel
        };
        destCore.Styles.Add(new SymbolStyle
        {
            SymbolType = SymbolType.Ellipse,
            SymbolScale = 0.85,
            Fill = new Mapsui.Styles.Brush(new MapsuiColor(0, 240, 255)),
            Outline = new Pen(MapsuiColor.White, 2.5)
        });
        destCore.Styles.Add(new LabelStyle
        {
            Text = $"[*] {TargetLabel} [{TargetLatitude:F2}, {TargetLongitude:F2}]",
            ForeColor = new MapsuiColor(5, 11, 20),
            BackColor = new Mapsui.Styles.Brush(new MapsuiColor(34, 211, 238, 245)),
            Offset = new Offset(0, -22),
            Font = new Mapsui.Styles.Font { Size = 10.5, Bold = true }
        });
        nodeFeatures.Add(destCore);

        UpsertMemoryLayer("TrafficArcs", arcFeatures);
        UpsertMemoryLayer("TrafficNodes", nodeFeatures);
    }

    private void UpsertMemoryLayer(string layerName, IReadOnlyList<IFeature> features)
    {
        if (Map is null)
            return;

        if (Map.Layers.FirstOrDefault(l => l.Name == layerName) is MemoryLayer existing)
        {
            existing.Features = features;
            existing.DataHasChanged();
        }
        else
        {
            Map.Layers.Add(new MemoryLayer
            {
                Name = layerName,
                Features = features,
                Style = null
            });
        }
    }

    private static MemoryLayer CreateCyberGraticuleLayer()
    {
        var features = new List<IFeature>();
        var gf = GeometryFactory.Default;

        for (int lon = -180; lon <= 180; lon += 30)
        {
            var (x1, y1) = SphericalMercator.FromLonLat(lon, -80);
            var (x2, y2) = SphericalMercator.FromLonLat(lon, 80);
            features.Add(new GeometryFeature(gf.CreateLineString([new Coordinate(x1, y1), new Coordinate(x2, y2)])));
        }

        for (int lat = -60; lat <= 75; lat += 15)
        {
            var (x1, y1) = SphericalMercator.FromLonLat(-180, lat);
            var (x2, y2) = SphericalMercator.FromLonLat(180, lat);
            features.Add(new GeometryFeature(gf.CreateLineString([new Coordinate(x1, y1), new Coordinate(x2, y2)])));
        }

        return new MemoryLayer
        {
            Name = "CyberGraticule",
            Features = features,
            Style = new VectorStyle
            {
                Line = new Pen(new MapsuiColor(14, 116, 144, 90), 1)
            }
        };
    }

    private static MemoryLayer CreateDarkContinentsFallbackLayer()
    {
        var gf = GeometryFactory.Default;
        var polygons = new List<(string Name, (double Lon, double Lat)[] Coords)>
        {
            ("Europe", [(-10, 36), (30, 36), (42, 48), (35, 70), (10, 71), (-5, 58), (-10, 44), (-10, 36)]),
            ("North America", [(-165, 65), (-60, 68), (-55, 45), (-80, 25), (-100, 18), (-122, 35), (-165, 65)]),
            ("South America", [(-80, 10), (-35, -5), (-40, -25), (-68, -54), (-75, -40), (-78, -5), (-80, 10)]),
            ("Africa", [(-17, 15), (-5, 35), (33, 31), (50, 11), (35, -34), (18, -34), (9, 4), (-17, 15)]),
            ("Asia", [(30, 36), (60, 22), (77, 8), (103, 2), (122, 24), (142, 45), (170, 65), (90, 73), (42, 48), (30, 36)]),
            ("Australia", [(114, -22), (135, -12), (153, -26), (146, -38), (115, -34), (114, -22)])
        };

        var features = new List<IFeature>();
        foreach (var (name, coords) in polygons)
        {
            var ring = coords.Select(c =>
            {
                var (x, y) = SphericalMercator.FromLonLat(c.Lon, c.Lat);
                return new Coordinate(x, y);
            }).ToArray();

            var f = new GeometryFeature(gf.CreatePolygon(ring)) { ["Name"] = name };
            f.Styles.Add(new VectorStyle
            {
                Fill = new Mapsui.Styles.Brush(new MapsuiColor(10, 22, 38)),
                Outline = new Pen(new MapsuiColor(6, 182, 212, 140), 1.4)
            });
            features.Add(f);
        }

        return new MemoryLayer
        {
            Name = "DarkContinentsFallback",
            Features = features,
            Style = null
        };
    }
}

/// <summary>
/// Offscreen Skia adapter that renders <see cref="ServerTrafficMapView"/> with dark CartoDB tiles,
/// converging cyan traffic arcs, and a tactical cyber HUD overlay.
/// </summary>
public sealed class TrafficFlowMapsuiAdapter : IOffscreenControlAdapter
{
    private sealed class MapState
    {
        public Map? AttachedMap { get; set; }
        public HashSet<ILayer> SubscribedLayers { get; } = [];
        public Action? Invalidate { get; set; }
        public bool IsDragging { get; set; }
        public ScreenPosition PressPosition { get; set; }
        public ScreenPosition LastPosition { get; set; }
        public bool MovedDuringDrag { get; set; }
        public bool InitialFetchCompleted { get; set; }
        public double LastCenterX { get; set; } = double.NaN;
        public double LastCenterY { get; set; } = double.NaN;
        public double LastResolution { get; set; } = double.NaN;
    }

    private readonly MapRenderer _mapRenderer = new();
    private readonly ConcurrentDictionary<IView, MapState> _states = new();

    public bool CanHandle(IView view) => view is ServerTrafficMapView;

    public void OnBeforeRenderFrame()
    {
        if (ServerTrafficMapView.LatestPendingGpsTask is { IsCompleted: false } gpsTask)
        {
            try
            {
                gpsTask.Wait(1800);
            }
            catch
            {
            }
        }
    }

    public void Attach(IView view, Action invalidateCallback)
    {
        var state = _states.GetOrAdd(view, _ => new MapState());
        state.Invalidate = invalidateCallback;
        if (view is ServerTrafficMapView tmv)
        {
            BindMapEvents(state, tmv.Map);
        }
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

        var sw = Stopwatch.StartNew();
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
        double w = double.IsInfinity(widthConstraint) ? 560 : widthConstraint;
        double h = double.IsInfinity(heightConstraint) ? 320 : heightConstraint;
        return new Size(w, h);
    }

    public void Render(IView view, SKCanvas canvas, SKRect bounds)
    {
        if (bounds.Width <= 4 || bounds.Height <= 4 || view is not ServerTrafficMapView tmv || tmv.Map is not { } map)
            return;

        var state = _states.GetOrAdd(view, _ => new MapState());
        BindMapEvents(state, map);

        bool sizeChanged = Math.Abs(map.Navigator.Viewport.Width - bounds.Width) > 0.5 ||
                           Math.Abs(map.Navigator.Viewport.Height - bounds.Height) > 0.5;
        if (sizeChanged)
        {
            map.Navigator.SetSize(bounds.Width, bounds.Height);
        }

        var vp = map.Navigator.Viewport;
        bool viewChanged = sizeChanged ||
                           !state.InitialFetchCompleted ||
                           Math.Abs(vp.CenterX - state.LastCenterX) > 0.5 ||
                           Math.Abs(vp.CenterY - state.LastCenterY) > 0.5 ||
                           Math.Abs(vp.Resolution - state.LastResolution) > 1e-4;

        if (viewChanged)
        {
            state.LastCenterX = vp.CenterX;
            state.LastCenterY = vp.CenterY;
            state.LastResolution = vp.Resolution;
            map.RefreshData();
        }

        if (tmv.PendingGpsCenterTask is { IsCompleted: false } gpsTask && tmv.InitialTileFetchTimeoutMs > 0)
        {
            try
            {
                gpsTask.Wait(Math.Min(tmv.InitialTileFetchTimeoutMs, 2000));
                BindMapEvents(state, map);
            }
            catch
            {
            }
        }

        if (!state.InitialFetchCompleted)
        {
            state.InitialFetchCompleted = true;
            WaitForBusyLayers(map, tmv.InitialTileFetchTimeoutMs, waitForFeatures: true);
        }
        else if (viewChanged)
        {
            WaitForBusyLayers(map, 120, waitForFeatures: false);
        }

        lock (tmv.SyncRoot)
        {
            foreach (var layer in map.Layers)
            {
                if (layer.Enabled)
                {
                    _mapRenderer.UpdateDrawables(map.Navigator.Viewport, layer, map.RenderService);
                }
            }

            canvas.Save();
            canvas.ClipRect(new SKRect(0, 0, bounds.Width, bounds.Height));
            _mapRenderer.Render(canvas, map.Navigator.Viewport, map.Layers, map.Widgets, map.RenderService, map.BackColor);
        }

        // Subtle cyan tactical vignette & border
        using var borderPaint = new SKPaint
        {
            Color = tmv.ThreatSurgeActive ? new SKColor(244, 63, 94, 210) : new SKColor(6, 182, 212, 190),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.5f,
            IsAntialias = true
        };
        canvas.DrawRect(new SKRect(0.75f, 0.75f, bounds.Width - 0.75f, bounds.Height - 0.75f), borderPaint);

        // Top-left Cyber-SOC telemetry overlay banner
        using var hudBgPaint = new SKPaint
        {
            Color = new SKColor(5, 11, 20, 218),
            Style = SKPaintStyle.Fill,
            IsAntialias = true
        };
        float topBarH = 24f;
        canvas.DrawRect(new SKRect(0, 0, bounds.Width, topBarH), hudBgPaint);

        using var hudFont = new SKFont(SKTypeface.FromFamilyName("Consolas", SKFontStyle.Bold), 10.5f);
        using var cyanTextPaint = new SKPaint
        {
            Color = tmv.ThreatSurgeActive ? new SKColor(253, 164, 175) : new SKColor(103, 232, 249),
            IsAntialias = true
        };

        string topStatus = $">> GLOBAL INGRESS | DEST: {tmv.TargetLabel} ({tmv.TargetLatitude:F2}, {tmv.TargetLongitude:F2}) | FLOWS: {tmv.ActiveFlowCount} | {tmv.TotalInboundGbps:F1} Gbps";
        canvas.DrawText(topStatus, 8f, 16f, SKTextAlign.Left, hudFont, cyanTextPaint);

        // Bottom HUD status bar
        float bottomBarH = 22f;
        canvas.DrawRect(new SKRect(0, bounds.Height - bottomBarH, bounds.Width, bounds.Height), hudBgPaint);
        using var subPaint = new SKPaint { Color = new SKColor(34, 211, 238), IsAntialias = true };
        string bottomText = tmv.CustomHudStatus
            ?? "Drag to pan | Wheel/+/- to zoom | Click anywhere on map to spawn inbound traffic vector toward current GPS";
        canvas.DrawText(bottomText, 8f, bounds.Height - 6f, SKTextAlign.Left, hudFont, subPaint);

        canvas.Restore();
    }

    public bool OnPointerEvent(IView view, TerminalPointerEventArgs e, SKRect bounds)
    {
        if (view is not ServerTrafficMapView tmv || tmv.Map is not { } map)
            return false;

        var state = _states.GetOrAdd(view, _ => new MapState());
        var pos = new ScreenPosition(e.PixelX, e.PixelY);

        switch (e.Action)
        {
            case TerminalPointerAction.Pressed when e.Button == TerminalMouseButton.Left:
                state.IsDragging = true;
                state.MovedDuringDrag = false;
                state.PressPosition = pos;
                state.LastPosition = pos;
                return true;

            case TerminalPointerAction.Moved or TerminalPointerAction.Dragged when state.IsDragging:
            {
                double dx = pos.X - state.PressPosition.X;
                double dy = pos.Y - state.PressPosition.Y;
                if (Math.Abs(dx) > 4 || Math.Abs(dy) > 4)
                {
                    state.MovedDuringDrag = true;
                }

                map.Navigator.Manipulate(new Manipulation(pos, state.LastPosition, 1.0, 0.0, 0.0));
                state.LastPosition = pos;
                map.RefreshData();
                state.Invalidate?.Invoke();
                return true;
            }

            case TerminalPointerAction.Released:
                if (state.IsDragging && !state.MovedDuringDrag && tmv.ClickSpawnsTrafficSource)
                {
                    var worldPos = map.Navigator.Viewport.ScreenToWorld(pos);
                    var (lon, lat) = SphericalMercator.ToLonLat(worldPos.X, worldPos.Y);
                    tmv.AddTrafficOriginFromLonLat(lon, lat);
                }
                state.IsDragging = false;
                return true;

            case TerminalPointerAction.WheelUp:
                map.Navigator.ZoomIn(pos, 0);
                map.RefreshData();
                state.Invalidate?.Invoke();
                return true;

            case TerminalPointerAction.WheelDown:
                map.Navigator.ZoomOut(pos, 0);
                map.RefreshData();
                state.Invalidate?.Invoke();
                return true;
        }

        return false;
    }

    public bool OnKeyEvent(IView view, TerminalKeyEventArgs e)
    {
        if (view is not ServerTrafficMapView tmv)
            return false;

        switch (e.Key)
        {
            case ConsoleKey.Add or ConsoleKey.OemPlus:
                tmv.ZoomIn();
                return true;
            case ConsoleKey.Subtract or ConsoleKey.OemMinus:
                tmv.ZoomOut();
                return true;
        }

        return false;
    }
}

/// <summary>
/// Hardware camera provider for the Cyber-SOC Server Monitor sample backed by FlashCap.
/// </summary>
public sealed class SurveillanceCameraProvider : ICameraProvider
{
    private readonly CaptureDevices _captureDevices = new();
    private readonly List<(CameraInfo Info, CaptureDeviceDescriptor? Descriptor)> _discovered = [];
    private IReadOnlyList<CameraInfo> _availableCameras = [];

    public static SurveillanceCameraProvider Shared { get; } = new();

    public IReadOnlyList<CameraInfo> AvailableCameras => _availableCameras;

    public event EventHandler<IReadOnlyList<CameraInfo>>? AvailableCamerasChanged;

    public Task RefreshAvailableCameras(CancellationToken token)
    {
        EnsureEnumerated();
        AvailableCamerasChanged?.Invoke(this, _availableCameras);
        return Task.CompletedTask;
    }

    internal IReadOnlyList<(CameraInfo Info, CaptureDeviceDescriptor? Descriptor)> GetDiscoveredDevices()
    {
        EnsureEnumerated();
        return _discovered;
    }

    internal CaptureDeviceDescriptor? FindDescriptor(CameraInfo? selected)
    {
        EnsureEnumerated();
        if (_discovered.Count == 0)
            return null;

        if (selected is not null)
        {
            var match = _discovered.FirstOrDefault(d =>
                string.Equals(d.Info.DeviceId, selected.DeviceId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(d.Info.Name, selected.Name, StringComparison.OrdinalIgnoreCase));
            if (match.Descriptor is not null)
                return match.Descriptor;
        }

        return _discovered.FirstOrDefault(d => d.Descriptor is not null).Descriptor;
    }

    private void EnsureEnumerated()
    {
        lock (_discovered)
        {
            if (_discovered.Count > 0)
                return;

            try
            {
                var allDescriptors = _captureDevices.EnumerateDescriptors()
                    .Where(d => d.Characteristics.Length > 0)
                    .ToList();

                var preferred = allDescriptors
                    .Where(d => d.DeviceType != DeviceTypes.VideoForWindows)
                    .ToList();

                var candidates = preferred.Count > 0 ? preferred : allDescriptors;

                int index = 0;
                foreach (var desc in candidates)
                {
                    var resolutions = desc.Characteristics
                        .Where(c => c.Width > 0 && c.Height > 0 && c.PixelFormat != PixelFormats.Unknown)
                        .Select(c => new Size(c.Width, c.Height))
                        .Distinct()
                        .OrderByDescending(s => s.Width * s.Height)
                        .ToList();

                    if (resolutions.Count == 0)
                        resolutions.Add(new Size(640, 480));

                    var info = new CameraInfo(
                        desc.Name,
                        desc.Identity?.ToString() ?? $"cctv-cam-{index}",
                        CameraPosition.Front,
                        false,
                        1.0f,
                        5.0f,
                        resolutions);

                    _discovered.Add((info, desc));
                    index++;
                }
            }
            catch
            {
            }

            if (_discovered.Count == 0)
            {
                var fallbackInfo = new CameraInfo(
                    "CCTV-01 // Server Vault Aisle B",
                    "cctv-vault-0",
                    CameraPosition.Front,
                    false,
                    1.0f,
                    5.0f,
                    [new Size(640, 480), new Size(1280, 720)]);

                _discovered.Add((fallbackInfo, null));
            }

            _availableCameras = _discovered.Select(d => d.Info).ToList();
        }
    }

    public void Dispose()
    {
    }
}

/// <summary>
/// Offscreen adapter for <see cref="CommunityToolkit.Maui.Views.CameraView"/> that renders
/// the local hardware camera feed (or synthesized Server Room CCTV feed) with a dark-cyan
/// surveillance HUD, motion detection reticle, and optional cyan night-vision tint.
/// </summary>
public sealed class SurveillanceCameraAdapter : IOffscreenControlAdapter
{
    private sealed class ViewCameraState
    {
        public Action? Invalidate { get; set; }
        public SKPoint ReticleNormalized { get; set; } = new(0.52f, 0.48f);
        public DateTime LastFlashUtc { get; set; } = DateTime.MinValue;
    }

    private static readonly ConcurrentDictionary<IView, ViewCameraState> ViewStates = new();
    private static readonly object HardwareLock = new();
    private static CaptureDevice? _activeDevice;
    private static string? _activeDeviceName;
    private static VideoCharacteristics? _activeCharacteristics;
    private static SKBitmap? _latestHardwareBitmap;
    private static int _frameCount;
    private static long _lastInvalidateTick;
    private static bool _hardwareStartAttempted;
    private static Task? _startingTask;

    public static int InitialHardwareFrameTimeoutMs { get; set; } = 2500;
    public static bool CyanNightVisionFilter { get; set; } = true;
    public static bool MotionTrackingBoxes { get; set; } = true;
    public static string ActiveZoneLabel { get; set; } = "CAM-04 // COLD AISLE RACK B01-B08";

    public bool CanHandle(IView view) => view is CameraView or ICameraView;

    public void OnShutdown()
    {
        CaptureDevice? dev;
        lock (HardwareLock)
        {
            dev = _activeDevice;
            _activeDevice = null;
        }

        if (dev is not null)
        {
            try
            {
                dev.StopAsync().GetAwaiter().GetResult();
                dev.DisposeAsync().GetAwaiter().GetResult();
            }
            catch
            {
            }
        }
    }

    public void Attach(IView view, Action invalidateCallback)
    {
        var state = ViewStates.GetOrAdd(view, _ => new ViewCameraState());
        state.Invalidate = invalidateCallback;

        if (view is CameraView concreteView &&
            concreteView.SelectedCamera is null &&
            SurveillanceCameraProvider.Shared.AvailableCameras.Count > 0)
        {
            concreteView.SelectedCamera = SurveillanceCameraProvider.Shared.AvailableCameras[0];
        }
    }

    public void Detach(IView view) => ViewStates.TryRemove(view, out _);

    public Size Measure(IView view, double widthConstraint, double heightConstraint)
    {
        double w = double.IsInfinity(widthConstraint) ? 380 : widthConstraint;
        double h = double.IsInfinity(heightConstraint) ? 230 : heightConstraint;
        return new Size(w, h);
    }

    public static void StepSurveillanceSimulation()
    {
        Interlocked.Increment(ref _frameCount);
        foreach (var kvp in ViewStates)
        {
            kvp.Value.Invalidate?.Invoke();
        }
    }

    private static void EnsureHardwareStarted(CameraInfo? preferred)
    {
        lock (HardwareLock)
        {
            var descriptor = SurveillanceCameraProvider.Shared.FindDescriptor(preferred);
            if (descriptor is null)
            {
                _hardwareStartAttempted = true;
                return;
            }

            if (_activeDevice is not null || (_startingTask is not null && !_startingTask.IsCompleted))
                return;

            _hardwareStartAttempted = true;
            _startingTask = Task.Run(async () =>
            {
                try
                {
                    var characteristics = descriptor.Characteristics
                        .Where(c => c.Width > 0 && c.Height > 0 && c.PixelFormat != PixelFormats.Unknown)
                        .OrderBy(c => Math.Abs(c.Width - 640) + Math.Abs(c.Height - 480))
                        .FirstOrDefault() ?? descriptor.Characteristics[0];

                    var device = await descriptor.OpenAsync(characteristics, OnBufferAsync).ConfigureAwait(false);
                    await device.StartAsync().ConfigureAwait(false);

                    lock (HardwareLock)
                    {
                        _activeDevice = device;
                        _activeDeviceName = descriptor.Name;
                        _activeCharacteristics = characteristics;
                    }
                }
                catch
                {
                }
            });
        }
    }

    private static Task OnBufferAsync(PixelBufferScope scope)
    {
        try
        {
            byte[] bytes = scope.Buffer.ExtractImage();
            scope.ReleaseNow();
            if (bytes is { Length: > 0 })
            {
                var bmp = SKBitmap.Decode(bytes);
                if (bmp is not null)
                {
                    lock (HardwareLock)
                    {
                        var old = _latestHardwareBitmap;
                        _latestHardwareBitmap = bmp;
                        _frameCount++;
                        old?.Dispose();
                    }

                    long now = Environment.TickCount64;
                    long prev = Interlocked.Read(ref _lastInvalidateTick);
                    if (now - prev >= 50 && Interlocked.CompareExchange(ref _lastInvalidateTick, now, prev) == prev)
                    {
                        foreach (var kvp in ViewStates)
                            kvp.Value.Invalidate?.Invoke();
                    }
                }
            }
        }
        catch
        {
        }
        return Task.CompletedTask;
    }

    private static void WaitForInitialFrame(int maxWaitMs)
    {
        if (maxWaitMs <= 0)
            return;

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < maxWaitMs)
        {
            lock (HardwareLock)
            {
                if (_latestHardwareBitmap is not null && _frameCount >= 2)
                    return;
                if (_hardwareStartAttempted && _startingTask is { IsCompleted: true } && _activeDevice is null)
                    return;
            }
            Thread.Sleep(20);
        }
    }

    public void Render(IView view, SKCanvas canvas, SKRect bounds)
    {
        if (bounds.Width <= 4 || bounds.Height <= 4)
            return;

        var state = ViewStates.GetOrAdd(view, _ => new ViewCameraState());
        var cameraView = view as ICameraView;
        EnsureHardwareStarted(cameraView?.SelectedCamera);
        WaitForInitialFrame(InitialHardwareFrameTimeoutMs);

        SKBitmap? hwCopy = null;
        int frameNum;
        string deviceName;
        string resLabel;

        lock (HardwareLock)
        {
            if (_latestHardwareBitmap is not null)
                hwCopy = _latestHardwareBitmap.Copy();
            frameNum = _frameCount;
            deviceName = _activeDeviceName ?? cameraView?.SelectedCamera?.Name ?? "LOCAL OPTICAL SENSOR";
            resLabel = _activeCharacteristics is { } vc ? $"{vc.Width}x{vc.Height}" : "640x480";
        }

        canvas.Save();
        canvas.ClipRect(new SKRect(0, 0, bounds.Width, bounds.Height));

        using (hwCopy)
        {
            if (hwCopy is not null)
            {
                DrawHardwareFrame(canvas, bounds, hwCopy);
            }
            else
            {
                DrawSyntheticServerVaultFeed(canvas, bounds, frameNum);
            }

            DrawCyanSurveillanceHud(canvas, bounds, state, deviceName, resLabel, frameNum, hwCopy is not null);
        }

        canvas.Restore();
    }

    private static void DrawHardwareFrame(SKCanvas canvas, SKRect bounds, SKBitmap bmp)
    {
        canvas.Clear(new SKColor(4, 10, 18));
        float scale = Math.Max(bounds.Width / Math.Max(1f, bmp.Width), bounds.Height / Math.Max(1f, bmp.Height));
        float dw = bmp.Width * scale;
        float dh = bmp.Height * scale;
        float dx = (bounds.Width - dw) * 0.5f;
        float dy = (bounds.Height - dh) * 0.5f;

        using var paint = new SKPaint { IsAntialias = true };
        if (CyanNightVisionFilter)
        {
            // Apply a subtle cyber-cyan night-vision grading matrix while keeping image detail crisp
            paint.ColorFilter = SKColorFilter.CreateColorMatrix(
            [
                0.20f, 0.45f, 0.10f, 0f, 0.02f,
                0.18f, 0.72f, 0.25f, 0f, 0.06f,
                0.25f, 0.80f, 0.45f, 0f, 0.10f,
                0.00f, 0.00f, 0.00f, 1f, 0.00f
            ]);
        }

        canvas.DrawBitmap(bmp, new SKRect(dx, dy, dx + dw, dy + dh), paint);
    }

    private static void DrawSyntheticServerVaultFeed(SKCanvas canvas, SKRect bounds, int frameNum)
    {
        using var bgGrad = SKShader.CreateLinearGradient(
            new SKPoint(0, 0),
            new SKPoint(bounds.Width, bounds.Height),
            [new SKColor(4, 12, 24), new SKColor(8, 26, 44), new SKColor(4, 15, 28)],
            null,
            SKShaderTileMode.Clamp);
        using var bgPaint = new SKPaint { Shader = bgGrad };
        canvas.DrawRect(new SKRect(0, 0, bounds.Width, bounds.Height), bgPaint);

        // Perspective server rack corridor bars & blinking blade LEDs
        using var rackPen = new SKPaint
        {
            Color = new SKColor(6, 182, 212, 110),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.2f,
            IsAntialias = true
        };
        using var ledPaint = new SKPaint
        {
            Color = new SKColor(0, 240, 255),
            Style = SKPaintStyle.Fill,
            IsAntialias = true
        };

        int cols = 6;
        float colW = bounds.Width / cols;
        for (int c = 0; c < cols; c++)
        {
            float rx = c * colW + 8f;
            float ry = 28f;
            float rw = colW - 16f;
            float rh = bounds.Height - 54f;
            canvas.DrawRect(new SKRect(rx, ry, rx + rw, ry + rh), rackPen);

            for (int u = 0; u < 7; u++)
            {
                float by = ry + 8f + u * ((rh - 16f) / 7f);
                canvas.DrawLine(rx + 4f, by, rx + rw - 4f, by, rackPen);
                if (((c + u + frameNum) % 3) != 0)
                {
                    canvas.DrawCircle(rx + 10f, by + 5f, 2.5f, ledPaint);
                }
            }
        }
    }

    private static void DrawCyanSurveillanceHud(
        SKCanvas canvas,
        SKRect bounds,
        ViewCameraState state,
        string deviceName,
        string resLabel,
        int frameNum,
        bool isLiveHardware)
    {
        // Horizontal CCTV scanlines
        using var scanlinePaint = new SKPaint
        {
            Color = new SKColor(0, 240, 255, 18),
            StrokeWidth = 1f
        };
        for (float y = 26f; y < bounds.Height - 24f; y += 4f)
        {
            canvas.DrawLine(0, y, bounds.Width, y, scanlinePaint);
        }

        // Top & bottom translucent HUD bars
        using var barBg = new SKPaint { Color = new SKColor(5, 11, 20, 210), Style = SKPaintStyle.Fill };
        canvas.DrawRect(new SKRect(0, 0, bounds.Width, 24f), barBg);
        canvas.DrawRect(new SKRect(0, bounds.Height - 22f, bounds.Width, bounds.Height), barBg);

        // Recording indicator dot
        using var recPaint = new SKPaint { Color = new SKColor(0, 240, 255), IsAntialias = true };
        canvas.DrawCircle(12f, 12f, 4.5f, recPaint);

        using var font = new SKFont(SKTypeface.FromFamilyName("Consolas", SKFontStyle.Bold), 10.5f);
        using var textPaint = new SKPaint { Color = new SKColor(165, 243, 252), IsAntialias = true };

        string modeTag = isLiveHardware ? "LIVE CAM" : "VAULT SIM";
        string irTag = CyanNightVisionFilter ? "IR-CYAN" : "OPTICAL";
        int maxZoneChars = bounds.Width < 520f ? 10 : 24;
        string zoneShort = ActiveZoneLabel.Length > maxZoneChars ? ActiveZoneLabel[..maxZoneChars] : ActiveZoneLabel;
        canvas.DrawText($"REC [{modeTag}:{irTag}] {zoneShort}", 22f, 16f, SKTextAlign.Left, font, textPaint);

        string timeStr = DateTime.UtcNow.ToString("HH:mm:ss");
        canvas.DrawText($"{resLabel} #{frameNum:D4} {timeStr}", bounds.Width - 8f, 16f, SKTextAlign.Right, font, textPaint);

        // Motion detection bounding box + thermal telemetry
        if (MotionTrackingBoxes)
        {
            float cx = bounds.Width * state.ReticleNormalized.X;
            float cy = bounds.Height * state.ReticleNormalized.Y;
            float boxW = Math.Min(110f, bounds.Width * 0.30f);
            float boxH = Math.Min(76f, bounds.Height * 0.34f);

            using var boxPen = new SKPaint
            {
                Color = new SKColor(0, 240, 255, 220),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.6f,
                IsAntialias = true
            };
            var rect = new SKRect(cx - boxW * 0.5f, cy - boxH * 0.5f, cx + boxW * 0.5f, cy + boxH * 0.5f);
            canvas.DrawRect(rect, boxPen);
            canvas.DrawLine(cx - 14f, cy, cx + 14f, cy, boxPen);
            canvas.DrawLine(cx, cy - 14f, cx, cy + 14f, boxPen);

            using var smallFont = new SKFont(SKTypeface.FromFamilyName("Consolas", SKFontStyle.Bold), 9.5f);
            canvas.DrawText("THERMAL: 21.4°C // CLEAR", rect.Left, Math.Max(36f, rect.Top - 5f), SKTextAlign.Left, smallFont, recPaint);
        }

        using var bottomPaint = new SKPaint { Color = new SKColor(34, 211, 238), IsAntialias = true };
        canvas.DrawText(
            $"PTZ LOCK ({state.ReticleNormalized.X:F2}, {state.ReticleNormalized.Y:F2}) • Click feed to aim PTZ sensor • Perimeter: SECURE",
            8f,
            bounds.Height - 6f,
            SKTextAlign.Left,
            font,
            bottomPaint);

        // Outer cyan border
        using var borderPen = new SKPaint
        {
            Color = new SKColor(6, 182, 212, 195),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.5f
        };
        canvas.DrawRect(new SKRect(0.75f, 0.75f, bounds.Width - 0.75f, bounds.Height - 0.75f), borderPen);
    }

    public bool OnPointerEvent(IView view, TerminalPointerEventArgs e, SKRect bounds)
    {
        if (e.Action is TerminalPointerAction.Pressed or TerminalPointerAction.Dragged && e.Button == TerminalMouseButton.Left)
        {
            var state = ViewStates.GetOrAdd(view, _ => new ViewCameraState());
            state.ReticleNormalized = new SKPoint(
                Math.Clamp(e.PixelX / Math.Max(1f, bounds.Width), 0.12f, 0.88f),
                Math.Clamp(e.PixelY / Math.Max(1f, bounds.Height), 0.18f, 0.82f));
            Interlocked.Increment(ref _frameCount);
            state.Invalidate?.Invoke();
            return true;
        }
        return false;
    }

    public bool OnKeyEvent(IView view, TerminalKeyEventArgs e) => false;
}
