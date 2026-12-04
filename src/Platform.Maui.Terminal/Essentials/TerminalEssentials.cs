using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Devices;
using Microsoft.Maui.Devices.Sensors;
using Microsoft.Maui.Hosting;
using Microsoft.Maui.Storage;
using Platform.Maui.Terminal.Terminal;

namespace Platform.Maui.Terminal.Essentials
{
    public sealed class TerminalAppInfo : IAppInfo
    {
        private readonly Assembly _entry = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();

        public string PackageName => GetMetadata("MauiApplicationId") ?? _entry.GetName().Name ?? "com.maui.terminal.app";
        public string Name => GetMetadata("MauiApplicationTitle") ?? _entry.GetName().Name ?? "MAUI Terminal App";
        public Version Version => _entry.GetName().Version ?? new Version(1, 0, 0, 0);
        public string VersionString => GetMetadata("MauiApplicationDisplayVersion") ?? Version.ToString(2);
        public string BuildString => GetMetadata("MauiApplicationVersion") ?? "1";
        public AppTheme RequestedTheme => AppTheme.Dark;
        public AppPackagingModel PackagingModel => AppPackagingModel.Unpackaged;
        public LayoutDirection RequestedLayoutDirection => LayoutDirection.LeftToRight;

        public void ShowSettingsUI()
        {
        }

        private string? GetMetadata(string key) =>
            _entry.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase))
                ?.Value;
    }

    public sealed class TerminalFileSystem : IFileSystem
    {
        public string CacheDirectory
        {
            get
            {
                string path = Path.Combine(Path.GetTempPath(), "Platform.Maui.Terminal", "Cache");
                Directory.CreateDirectory(path);
                return path;
            }
        }

        public string AppDataDirectory
        {
            get
            {
                string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(baseDir))
                    baseDir = Path.GetTempPath();
                string path = Path.Combine(baseDir, "Platform.Maui.Terminal", "AppData");
                Directory.CreateDirectory(path);
                return path;
            }
        }

        public Task<Stream> OpenAppPackageFileAsync(string filename)
        {
            string fullPath = ResolvePackagePath(filename);
            if (!File.Exists(fullPath))
                throw new FileNotFoundException($"App package file '{filename}' was not found.", fullPath);

            return Task.FromResult<Stream>(File.OpenRead(fullPath));
        }

        public Task<bool> AppPackageFileExistsAsync(string filename)
        {
            string fullPath = ResolvePackagePath(filename);
            return Task.FromResult(File.Exists(fullPath));
        }

        private static string ResolvePackagePath(string filename)
        {
            string normalized = filename.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            string candidate = Path.Combine(AppContext.BaseDirectory, normalized);
            if (File.Exists(candidate))
                return candidate;

            string fileNameOnly = Path.GetFileName(normalized);
            string rootCandidate = Path.Combine(AppContext.BaseDirectory, fileNameOnly);
            return rootCandidate;
        }
    }

    public sealed class TerminalDeviceInfo : IDeviceInfo
    {
        public string Model => "Sixel Terminal";
        public string Manufacturer => "ANSI/VT";
        public string Name => Environment.MachineName;
        public string VersionString => Environment.OSVersion.VersionString;
        public Version Version => Environment.OSVersion.Version;
        public DevicePlatform Platform => DevicePlatform.Create("Terminal");
        public DeviceIdiom Idiom => DeviceIdiom.Desktop;
        public DeviceType DeviceType => DeviceType.Physical;
    }

    public sealed class TerminalDeviceDisplay : IDeviceDisplay
    {
        private DisplayInfo _mainDisplayInfo = new(1200, 800, 1.0, DisplayOrientation.Landscape, DisplayRotation.Rotation0, 60f);

        public static TerminalDeviceDisplay Current { get; } = new();

        public bool KeepScreenOn { get; set; }

        public DisplayInfo MainDisplayInfo => _mainDisplayInfo;

        public event EventHandler<DisplayInfoChangedEventArgs>? MainDisplayInfoChanged;

        public void UpdateGeometry(TerminalGeometry geometry)
        {
            var next = new DisplayInfo(
                geometry.PixelWidth,
                geometry.PixelHeight,
                1.0,
                geometry.PixelWidth >= geometry.PixelHeight ? DisplayOrientation.Landscape : DisplayOrientation.Portrait,
                DisplayRotation.Rotation0,
                60f);

            if (next != _mainDisplayInfo)
            {
                _mainDisplayInfo = next;
                MainDisplayInfoChanged?.Invoke(this, new DisplayInfoChangedEventArgs(next));
            }
        }
    }

    public sealed class TerminalClipboard(TerminalConsoleDriver? consoleDriver = null) : IClipboard
    {
        private string? _lastText;

        public bool HasText => !string.IsNullOrEmpty(_lastText);

        public event EventHandler<EventArgs>? ClipboardContentChanged;

        public Task SetTextAsync(string? text)
        {
            _lastText = text;
            consoleDriver?.WriteClipboardOsc52(text ?? string.Empty);
            ClipboardContentChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public Task<string?> GetTextAsync() => Task.FromResult(_lastText);
    }

    public sealed class TerminalPreferences : IPreferences
    {
        private readonly Dictionary<string, Dictionary<string, string>> _store = new(StringComparer.Ordinal);
        private readonly string _storageFile;
        private readonly object _sync = new();

        public TerminalPreferences()
        {
            string dir = new TerminalFileSystem().AppDataDirectory;
            _storageFile = Path.Combine(dir, "preferences.json");
            Load();
        }

        public bool ContainsKey(string key, string? sharedName = null)
        {
            lock (_sync)
            {
                return _store.TryGetValue(sharedName ?? string.Empty, out var bag) && bag.ContainsKey(key);
            }
        }

        public void Remove(string key, string? sharedName = null)
        {
            lock (_sync)
            {
                if (_store.TryGetValue(sharedName ?? string.Empty, out var bag) && bag.Remove(key))
                    Save();
            }
        }

        public void Clear(string? sharedName = null)
        {
            lock (_sync)
            {
                if (_store.Remove(sharedName ?? string.Empty))
                    Save();
            }
        }

        public void Set<T>(string key, T value, string? sharedName = null)
        {
            lock (_sync)
            {
                string scope = sharedName ?? string.Empty;
                if (!_store.TryGetValue(scope, out var bag))
                {
                    bag = new Dictionary<string, string>(StringComparer.Ordinal);
                    _store[scope] = bag;
                }

                if (value is null)
                    bag.Remove(key);
                else
                    bag[key] = JsonSerializer.Serialize(value);

                Save();
            }
        }

        public T Get<T>(string key, T defaultValue, string? sharedName = null)
        {
            lock (_sync)
            {
                if (_store.TryGetValue(sharedName ?? string.Empty, out var bag) &&
                    bag.TryGetValue(key, out string? raw))
                {
                    try
                    {
                        return JsonSerializer.Deserialize<T>(raw) ?? defaultValue;
                    }
                    catch
                    {
                    }
                }
                return defaultValue;
            }
        }

        private void Load()
        {
            try
            {
                if (File.Exists(_storageFile))
                {
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(_storageFile));
                    if (loaded is not null)
                    {
                        foreach (var kvp in loaded)
                            _store[kvp.Key] = kvp.Value;
                    }
                }
            }
            catch
            {
            }
        }

        private void Save()
        {
            try
            {
                File.WriteAllText(_storageFile, JsonSerializer.Serialize(_store));
            }
            catch
            {
            }
        }
    }

    public sealed class TerminalLauncher : ILauncher
    {
        public Task<bool> CanOpenAsync(Uri uri) => Task.FromResult(uri is not null);

        public Task<bool> OpenAsync(Uri uri)
        {
            try
            {
                Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
                return Task.FromResult(true);
            }
            catch
            {
                return Task.FromResult(false);
            }
        }

        public Task<bool> OpenAsync(OpenFileRequest request)
        {
            if (request?.File?.FullPath is string path && File.Exists(path))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                    return Task.FromResult(true);
                }
                catch
                {
                }
            }
            return Task.FromResult(false);
        }

        public Task<bool> TryOpenAsync(Uri uri) => OpenAsync(uri);
    }

    /// <summary>
    /// Terminal implementation of <see cref="IGeolocation"/> that queries the native OS location sensor
    /// (Windows Location Service / <c>GeoCoordinateWatcher</c>) and falls back to system network geolocation.
    /// </summary>
    public sealed class TerminalGeolocation : IGeolocation
    {
        private static readonly HttpClient GeoHttpClient = CreateGeoHttpClient();
        private Location? _lastKnownLocation;
        private CancellationTokenSource? _listeningCts;

        public static TerminalGeolocation Current { get; } = new();

        public bool IsListeningForeground => _listeningCts is not null;

        public bool IsEnabled => true;

        public event EventHandler<GeolocationLocationChangedEventArgs>? LocationChanged;
        public event EventHandler<GeolocationListeningFailedEventArgs>? ListeningFailed;

        private static HttpClient CreateGeoHttpClient()
        {
            var client = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(4)
            };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Platform.Maui.Terminal/1.0");
            return client;
        }

        public async Task<Location?> GetLastKnownLocationAsync()
        {
            if (_lastKnownLocation is not null)
                return _lastKnownLocation;

            return await GetLocationAsync(
                new GeolocationRequest(GeolocationAccuracy.Default, TimeSpan.FromSeconds(3)),
                CancellationToken.None);
        }

        public async Task<Location?> GetLocationAsync(GeolocationRequest request, CancellationToken cancelToken)
        {
            TimeSpan timeout = request?.Timeout is { TotalMilliseconds: > 0 } t
                ? t
                : TimeSpan.FromSeconds(5);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancelToken);
            timeoutCts.CancelAfter(timeout);
            var token = timeoutCts.Token;

            if (OperatingSystem.IsWindows())
            {
                var winLoc = await TryGetWindowsNativeLocationOnMtaThreadAsync(token).ConfigureAwait(false);
                if (winLoc is not null)
                {
                    _lastKnownLocation = winLoc;
                    return winLoc;
                }
            }

            var netLoc = await TryGetNetworkGeoIpLocationAsync(token).ConfigureAwait(false);
            if (netLoc is not null)
            {
                _lastKnownLocation = netLoc;
                return netLoc;
            }

            return _lastKnownLocation;
        }

        public Task<bool> StartListeningForegroundAsync(GeolocationListeningRequest request)
        {
            if (_listeningCts is not null)
                return Task.FromResult(true);

            var cts = new CancellationTokenSource();
            _listeningCts = cts;
            TimeSpan interval = request?.MinimumTime is { TotalMilliseconds: >= 250 } minTime
                ? minTime
                : TimeSpan.FromSeconds(2);

            _ = Task.Run(async () =>
            {
                try
                {
                    while (!cts.Token.IsCancellationRequested)
                    {
                        var loc = await GetLocationAsync(
                            new GeolocationRequest(request?.DesiredAccuracy ?? GeolocationAccuracy.Medium, TimeSpan.FromSeconds(3)),
                            cts.Token).ConfigureAwait(false);

                        if (loc is not null)
                        {
                            LocationChanged?.Invoke(this, new GeolocationLocationChangedEventArgs(loc));
                        }

                        await Task.Delay(interval, cts.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception)
                {
                    ListeningFailed?.Invoke(this, new GeolocationListeningFailedEventArgs(GeolocationError.PositionUnavailable));
                }
            });

            return Task.FromResult(true);
        }

        public void StopListeningForeground()
        {
            var cts = Interlocked.Exchange(ref _listeningCts, null);
            if (cts is not null)
            {
                try
                {
                    cts.Cancel();
                    cts.Dispose();
                }
                catch
                {
                }
            }
        }

        private static Task<Location?> TryGetWindowsNativeLocationOnMtaThreadAsync(CancellationToken cancelToken)
        {
            var tcs = new TaskCompletionSource<Location?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    tcs.TrySetResult(TryGetWindowsNativeLocation(cancelToken));
                }
                catch
                {
                    tcs.TrySetResult(null);
                }
            })
            {
                IsBackground = true,
                Name = "TerminalGeolocationSensor"
            };

            if (OperatingSystem.IsWindows())
            {
                thread.SetApartmentState(ApartmentState.MTA);
            }

            thread.Start();
            return tcs.Task;
        }

        private static Location? TryGetWindowsNativeLocation(CancellationToken cancelToken)
        {
            try
            {
                string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                string sysDevicePath = Path.Combine(
                    winDir,
                    Environment.Is64BitProcess ? "Microsoft.NET\\Framework64" : "Microsoft.NET\\Framework",
                    "v4.0.30319",
                    "System.Device.dll");

                if (!File.Exists(sysDevicePath))
                    return null;

                var asm = Assembly.LoadFile(sysDevicePath);
                var watcherType = asm.GetType("System.Device.Location.GeoCoordinateWatcher");
                if (watcherType is null)
                    return null;

                using var watcher = Activator.CreateInstance(watcherType) as IDisposable;
                if (watcher is null)
                    return null;

                var tryStartMethod = watcherType.GetMethod("TryStart", [typeof(bool), typeof(TimeSpan)]);
                var stopMethod = watcherType.GetMethod("Stop", Type.EmptyTypes);
                var posProp = watcherType.GetProperty("Position");

                tryStartMethod?.Invoke(watcher, [false, TimeSpan.FromMilliseconds(1500)]);

                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 1500 && !cancelToken.IsCancellationRequested)
                {
                    var pos = posProp?.GetValue(watcher);
                    var coord = pos?.GetType().GetProperty("Location")?.GetValue(pos);
                    if (coord is not null)
                    {
                        bool isUnknown = (bool)(coord.GetType().GetProperty("IsUnknown")?.GetValue(coord) ?? true);
                        if (!isUnknown)
                        {
                            double lat = Convert.ToDouble(coord.GetType().GetProperty("Latitude")?.GetValue(coord), CultureInfo.InvariantCulture);
                            double lon = Convert.ToDouble(coord.GetType().GetProperty("Longitude")?.GetValue(coord), CultureInfo.InvariantCulture);
                            double acc = Convert.ToDouble(coord.GetType().GetProperty("HorizontalAccuracy")?.GetValue(coord), CultureInfo.InvariantCulture);
                            double alt = Convert.ToDouble(coord.GetType().GetProperty("Altitude")?.GetValue(coord), CultureInfo.InvariantCulture);

                            stopMethod?.Invoke(watcher, null);

                            var location = new Location(lat, lon, DateTimeOffset.UtcNow)
                            {
                                Accuracy = double.IsNaN(acc) || acc <= 0 ? 100 : acc
                            };
                            if (!double.IsNaN(alt))
                                location.Altitude = alt;

                            return location;
                        }
                    }

                    Thread.Sleep(25);
                }

                stopMethod?.Invoke(watcher, null);
            }
            catch
            {
            }

            return null;
        }

        private static async Task<Location?> TryGetNetworkGeoIpLocationAsync(CancellationToken cancelToken)
        {
            string[] endpoints =
            [
                "https://get.geojs.io/v1/ip/geo.json",
                "https://ipwho.is/"
            ];

            foreach (string url in endpoints)
            {
                if (cancelToken.IsCancellationRequested)
                    break;

                try
                {
                    using var response = await GeoHttpClient.GetAsync(url, cancelToken).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                        continue;

                    string json = await response.Content.ReadAsStringAsync(cancelToken).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;

                    if (TryReadDouble(root, "latitude", out double lat) &&
                        TryReadDouble(root, "longitude", out double lon))
                    {
                        double accKm = TryReadDouble(root, "accuracy", out double a) ? a : 5.0;
                        return new Location(lat, lon, DateTimeOffset.UtcNow)
                        {
                            Accuracy = accKm * 1000.0
                        };
                    }
                }
                catch
                {
                }
            }

            return null;
        }

        private static bool TryReadDouble(JsonElement root, string propertyName, out double value)
        {
            value = 0;
            if (!root.TryGetProperty(propertyName, out var prop))
                return false;

            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out value))
                return true;

            if (prop.ValueKind == JsonValueKind.String &&
                double.TryParse(prop.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                return true;

            return false;
        }
    }
}

namespace Platform.Maui.Terminal.Essentials.Hosting
{
    public static class TerminalEssentialsHostingExtensions
    {
        public static MauiAppBuilder AddTerminalEssentials(this MauiAppBuilder builder)
        {
            var appInfo = new TerminalAppInfo();
            var fileSystem = new TerminalFileSystem();
            var deviceInfo = new TerminalDeviceInfo();
            var clipboard = new TerminalClipboard();
            var preferences = new TerminalPreferences();
            var launcher = new TerminalLauncher();
            var geolocation = TerminalGeolocation.Current;

            builder.Services.TryAddSingleton<IAppInfo>(appInfo);
            builder.Services.TryAddSingleton<IFileSystem>(fileSystem);
            builder.Services.TryAddSingleton<IDeviceInfo>(deviceInfo);
            builder.Services.TryAddSingleton<IDeviceDisplay>(_ => TerminalDeviceDisplay.Current);
            builder.Services.TryAddSingleton<IClipboard>(clipboard);
            builder.Services.TryAddSingleton<IPreferences>(preferences);
            builder.Services.TryAddSingleton<ILauncher>(launcher);
            builder.Services.TryAddSingleton<IGeolocation>(geolocation);

            TrySetStaticImplementation(typeof(AppInfo), "SetCurrent", appInfo);
            TrySetStaticImplementation(typeof(FileSystem), "SetCurrent", fileSystem);
            TrySetStaticImplementation(typeof(DeviceInfo), "SetCurrent", deviceInfo);
            TrySetStaticImplementation(typeof(DeviceDisplay), "SetCurrent", TerminalDeviceDisplay.Current);
            TrySetStaticImplementation(typeof(Clipboard), "SetDefault", clipboard);
            TrySetStaticImplementation(typeof(Preferences), "SetDefault", preferences);
            TrySetStaticImplementation(typeof(Launcher), "SetDefault", launcher);
            TrySetStaticImplementation(typeof(Geolocation), "SetDefault", geolocation);

            return builder;
        }

        private static void TrySetStaticImplementation(Type staticType, string methodName, object instance)
        {
            try
            {
                var method = staticType.GetMethod(
                    methodName,
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                method?.Invoke(null, [instance]);
            }
            catch
            {
            }
        }

        public static MauiAppBuilder UseTerminalEssentials(this MauiAppBuilder builder) =>
            builder.AddTerminalEssentials();
    }
}
