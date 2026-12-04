using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using CommunityToolkit.Maui.Core;
using CommunityToolkit.Maui.Views;
using FlashCap;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Hosting;
using Platform.Maui.Terminal.Hosting;
using Platform.Maui.Terminal.Terminal;
using SkiaSharp;

namespace Platform.Maui.Terminal.Adapters;

/// <summary>
/// Registers the sample's Mapsui and CommunityToolkit Camera offscreen Skia adapters
/// with the Terminal backend.
/// </summary>
public static class SampleOffscreenHostingExtensions
{
    public static MauiAppBuilder UseSampleMapsuiAndCamera(this MauiAppBuilder builder)
    {
        builder.Services.TryAddSingleton<ICameraProvider>(_ => TerminalCameraProvider.Shared);

        builder.AddTerminalOffscreenAdapter<TerminalMapsuiView, MapsuiOffscreenAdapter>();
        builder.AddTerminalOffscreenAdapter<CameraView, CommunityToolkitCameraViewOffscreenAdapter>();
        builder.AddTerminalOffscreenAdapter<ICameraView, CommunityToolkitCameraViewOffscreenAdapter>();
        builder.AddTerminalOffscreenAdapter<TerminalCameraView, FrameBufferOffscreenAdapter>();

        return builder;
    }
}

/// <summary>
/// Offscreen CameraView / Video HUD control for the Terminal sample.
/// Can display pushed hardware camera frames via <see cref="TerminalOffscreenFrameView.PushRgbaFrame"/>
/// or synthesize a live tactical camera + radar reticle stream for terminal previewing.
/// </summary>
public sealed class TerminalCameraView : TerminalOffscreenFrameView
{
    private int _frameIndex;
    private SKPoint _crosshairNormalized = new(0.5f, 0.5f);
    public bool IsStreaming { get; set; } = true;
    public string CameraName { get; set; } = "CAM-01 OPTICAL / IR";

    public void StepSimulationFrame()
    {
        _frameIndex++;
        TerminalOffscreen.Invalidate(this);
    }

    public override void RenderOffscreen(SKCanvas canvas, SKRect bounds)
    {
        base.RenderOffscreen(canvas, bounds);

        using (var bgGrad = SKShader.CreateLinearGradient(
            new SKPoint(0, 0),
            new SKPoint(bounds.Width, bounds.Height),
            [new SKColor(6, 24, 38), new SKColor(15, 42, 58), new SKColor(8, 28, 34)],
            null,
            SKShaderTileMode.Clamp))
        using (var bgPaint = new SKPaint { Shader = bgGrad })
        {
            canvas.DrawRoundRect(bounds, 6f, 6f, bgPaint);
        }

        using var gridPaint = new SKPaint
        {
            Color = new SKColor(16, 185, 129, 75),
            StrokeWidth = 1f,
            IsAntialias = true,
            Style = SKPaintStyle.Stroke
        };

        float stepX = bounds.Width / 6f;
        float stepY = bounds.Height / 4f;
        for (int i = 1; i < 6; i++)
            canvas.DrawLine(i * stepX, 0, i * stepX, bounds.Height, gridPaint);
        for (int j = 1; j < 4; j++)
            canvas.DrawLine(0, j * stepY, bounds.Width, j * stepY, gridPaint);

        float angle = _frameIndex * 0.12f;
        float targetX = bounds.Width * (0.5f + 0.28f * MathF.Cos(angle));
        float targetY = bounds.Height * (0.5f + 0.25f * MathF.Sin(angle * 1.3f));

        using (var targetPaint = new SKPaint { Color = new SKColor(250, 204, 21), StrokeWidth = 2f, IsAntialias = true, Style = SKPaintStyle.Stroke })
        {
            canvas.DrawCircle(targetX, targetY, 12f, targetPaint);
            canvas.DrawRect(new SKRect(targetX - 16, targetY - 16, targetX + 16, targetY + 16), targetPaint);
        }

        float cx = bounds.Width * _crosshairNormalized.X;
        float cy = bounds.Height * _crosshairNormalized.Y;
        using (var reticlePaint = new SKPaint { Color = new SKColor(56, 189, 248), StrokeWidth = 1.5f, IsAntialias = true, Style = SKPaintStyle.Stroke })
        {
            canvas.DrawCircle(cx, cy, 18f, reticlePaint);
            canvas.DrawLine(cx - 26f, cy, cx + 26f, cy, reticlePaint);
            canvas.DrawLine(cx, cy - 26f, cx, cy + 26f, reticlePaint);
        }

        using var font = new SKFont(SKTypeface.FromFamilyName("Consolas", SKFontStyle.Bold), 12f);
        using var hudPaint = new SKPaint { Color = new SKColor(16, 185, 129), IsAntialias = true };
        canvas.DrawText($"● REC [{CameraName}]  FRAME #{_frameIndex:D4}", 10f, 20f, SKTextAlign.Left, font, hudPaint);
        canvas.DrawText($"RETICLE: ({_crosshairNormalized.X:F2}, {_crosshairNormalized.Y:F2}) — Click to lock target", 10f, bounds.Height - 10f, SKTextAlign.Left, font, hudPaint);
    }

    public override bool HandlePointer(TerminalPointerEventArgs e, SKRect bounds)
    {
        if (e.Action is TerminalPointerAction.Pressed or TerminalPointerAction.Moved && e.Button == TerminalMouseButton.Left)
        {
            _crosshairNormalized = new SKPoint(
                Math.Clamp(e.PixelX / Math.Max(1f, bounds.Width), 0.05f, 0.95f),
                Math.Clamp(e.PixelY / Math.Max(1f, bounds.Height), 0.05f, 0.95f));
            _frameIndex++;
            return true;
        }
        return base.HandlePointer(e, bounds);
    }
}

/// <summary>
/// Terminal implementation of <see cref="ICameraProvider"/> from <c>CommunityToolkit.Maui.Camera</c>
/// backed by <see cref="FlashCap.CaptureDevices"/> (DirectShow on Windows, V4L2 on Linux).
/// </summary>
public sealed class TerminalCameraProvider : ICameraProvider
{
    private readonly CaptureDevices _captureDevices = new();
    private readonly List<(CameraInfo Info, CaptureDeviceDescriptor? Descriptor)> _discovered = [];
    private IReadOnlyList<CameraInfo> _availableCameras = [];

    public static TerminalCameraProvider Shared { get; } = new();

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

                    bool isRear = desc.Name.Contains("Rear", StringComparison.OrdinalIgnoreCase) ||
                                  desc.Name.Contains("Back", StringComparison.OrdinalIgnoreCase);

                    string deviceId = desc.Identity?.ToString() ?? $"camera-{index}";
                    var info = new CameraInfo(
                        desc.Name,
                        deviceId,
                        isRear ? CameraPosition.Rear : CameraPosition.Front,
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
                    "Terminal Fallback Camera",
                    "terminal-fallback-0",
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
/// Extension methods for controlling <see cref="CameraView"/> (<c>CommunityToolkit.Maui.Camera</c>)
/// when running on the .NET 10 MAUI Terminal Sixel backend.
/// </summary>
public static class CommunityToolkitCameraViewTerminalExtensions
{
    public static Task<Stream?> CaptureTerminalImageAsync(
        this CameraView cameraView,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cameraView);
        return CommunityToolkitCameraViewOffscreenAdapter.CaptureImageFromViewAsync(cameraView, cancellationToken);
    }

    public static Task<bool> StartTerminalCameraPreviewAsync(
        this CameraView cameraView,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cameraView);
        return CommunityToolkitCameraViewOffscreenAdapter.StartPreviewForViewAsync(cameraView, cancellationToken);
    }

    public static void StopTerminalCameraPreview(this CameraView cameraView)
    {
        ArgumentNullException.ThrowIfNull(cameraView);
        CommunityToolkitCameraViewOffscreenAdapter.StopPreviewForView(cameraView);
    }

    public static SKBitmap? GetLatestCameraBitmap(this CameraView cameraView)
    {
        ArgumentNullException.ThrowIfNull(cameraView);
        return CommunityToolkitCameraViewOffscreenAdapter.GetLatestBitmapForView(cameraView);
    }
}

/// <summary>
/// Offscreen adapter for <see cref="CommunityToolkit.Maui.Views.CameraView"/> (<see cref="ICameraView"/>)
/// that captures real hardware camera frames via <see cref="FlashCap"/> and composites them into the Terminal Sixel canvas.
/// </summary>
public sealed class CommunityToolkitCameraViewOffscreenAdapter : IOffscreenControlAdapter
{
    private sealed class ViewCameraState
    {
        public Action? Invalidate { get; set; }
        public bool IsPreviewActive { get; set; } = true;
        public SKPoint FocusNormalized { get; set; } = new(0.5f, 0.5f);
        public DateTime LastFlashUtc { get; set; } = DateTime.MinValue;
        public intCapturedInfo LastCaptureInfo { get; set; }
        public PropertyChangedEventHandler? PropertyChangedHandler { get; set; }
    }

    private readonly record struct intCapturedInfo(int Width, int Height, int Bytes, DateTime TimestampUtc);

    private static readonly ConcurrentDictionary<IView, ViewCameraState> ViewStates = new();
    private static readonly object HardwareLock = new();
    private static CaptureDevice? _activeDevice;
    private static string? _activeDeviceName;
    private static VideoCharacteristics? _activeCharacteristics;
    private static SKBitmap? _latestHardwareBitmap;
    private static int _hardwareFrameCount;
    private static long _lastInvalidateTick;
    private static bool _hardwareStartAttempted;
    private static string? _hardwareStatusError;
    private static Task? _startingTask;

    public static int InitialHardwareFrameTimeoutMs { get; set; } = 3000;

    public bool CanHandle(IView view) => view is CameraView or ICameraView;

    public void OnShutdown() => ShutdownHardwareCamera();

    public void Attach(IView view, Action invalidateCallback)
    {
        var state = ViewStates.GetOrAdd(view, _ => new ViewCameraState());
        state.Invalidate = invalidateCallback;

        if (view is ICameraView cameraView)
        {
            InitializeCameraViewMetadata(cameraView);
        }

        if (view is BindableObject bindable && state.PropertyChangedHandler is null)
        {
            PropertyChangedEventHandler handler = (_, e) =>
            {
                if (e.PropertyName is nameof(CameraView.SelectedCamera) &&
                    view is ICameraView cv &&
                    _activeDevice is not null)
                {
                    EnsureHardwareCaptureStarted(cv.SelectedCamera);
                }
                state.Invalidate?.Invoke();
            };
            state.PropertyChangedHandler = handler;
            bindable.PropertyChanged += handler;
        }
    }

    public void Detach(IView view)
    {
        if (ViewStates.TryRemove(view, out var state) &&
            view is BindableObject bindable &&
            state.PropertyChangedHandler is not null)
        {
            bindable.PropertyChanged -= state.PropertyChangedHandler;
        }
    }

    public Size Measure(IView view, double widthConstraint, double heightConstraint)
    {
        double w = double.IsInfinity(widthConstraint) ? 360 : widthConstraint;
        double h = double.IsInfinity(heightConstraint) ? 240 : heightConstraint;
        return new Size(w, h);
    }

    private static readonly MethodInfo? OnMediaCapturedMethod =
        typeof(ICameraView).GetMethod("OnMediaCaptured", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    private static readonly PropertyInfo? IsAvailableProperty =
        typeof(ICameraView).GetProperty("IsAvailable", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    private static void InitializeCameraViewMetadata(ICameraView cameraView)
    {
        var discovered = TerminalCameraProvider.Shared.GetDiscoveredDevices();
        bool hasHardware = discovered.Any(d => d.Descriptor is not null);
        try
        {
            IsAvailableProperty?.SetValue(cameraView, hasHardware || discovered.Count > 0);
        }
        catch
        {
        }

        if (cameraView is CameraView concreteView &&
            concreteView.SelectedCamera is null &&
            TerminalCameraProvider.Shared.AvailableCameras.Count > 0)
        {
            concreteView.SelectedCamera = TerminalCameraProvider.Shared.AvailableCameras[0];
        }
    }

    private static void EnsureHardwareCaptureStarted(CameraInfo? preferredCamera)
    {
        lock (HardwareLock)
        {
            var descriptor = TerminalCameraProvider.Shared.FindDescriptor(preferredCamera);
            if (descriptor is null)
            {
                _hardwareStartAttempted = true;
                _hardwareStatusError ??= "No physical camera detected";
                return;
            }

            if (_activeDevice is not null &&
                string.Equals(_activeDeviceName, descriptor.Name, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (_startingTask is not null && !_startingTask.IsCompleted)
                return;

            _hardwareStartAttempted = true;
            _startingTask = Task.Run(() => StartHardwareDeviceInternalAsync(descriptor));
        }
    }

    private static async Task StartHardwareDeviceInternalAsync(CaptureDeviceDescriptor descriptor)
    {
        try
        {
            CaptureDevice? previous;
            lock (HardwareLock)
            {
                previous = _activeDevice;
                _activeDevice = null;
            }

            if (previous is not null)
            {
                try
                {
                    await previous.StopAsync().ConfigureAwait(false);
                    await previous.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                }
            }

            var characteristics = descriptor.Characteristics
                .Where(c => c.Width > 0 && c.Height > 0 && c.PixelFormat != PixelFormats.Unknown)
                .OrderBy(c => Math.Abs(c.Width - 640) + Math.Abs(c.Height - 480))
                .ThenByDescending(c => c.FramesPerSecond)
                .FirstOrDefault()
                ?? descriptor.Characteristics[0];

            var device = await descriptor.OpenAsync(
                characteristics,
                OnPixelBufferArrivedAsync).ConfigureAwait(false);

            await device.StartAsync().ConfigureAwait(false);

            lock (HardwareLock)
            {
                _activeDevice = device;
                _activeDeviceName = descriptor.Name;
                _activeCharacteristics = characteristics;
                _hardwareStatusError = null;
            }
        }
        catch (Exception ex)
        {
            lock (HardwareLock)
            {
                _hardwareStatusError = ex.Message;
            }
        }
    }

    private static Task OnPixelBufferArrivedAsync(PixelBufferScope bufferScope)
    {
        try
        {
            byte[] imageBytes = bufferScope.Buffer.ExtractImage();
            bufferScope.ReleaseNow();

            if (imageBytes is { Length: > 0 })
            {
                var decoded = SKBitmap.Decode(imageBytes);
                if (decoded is not null && decoded.Width > 0 && decoded.Height > 0)
                {
                    lock (HardwareLock)
                    {
                        var old = _latestHardwareBitmap;
                        _latestHardwareBitmap = decoded;
                        _hardwareFrameCount++;
                        old?.Dispose();
                    }

                    long now = Environment.TickCount64;
                    long prev = Interlocked.Read(ref _lastInvalidateTick);
                    if (now - prev >= 45 && Interlocked.CompareExchange(ref _lastInvalidateTick, now, prev) == prev)
                    {
                        foreach (var kvp in ViewStates)
                        {
                            if (kvp.Value.IsPreviewActive)
                            {
                                kvp.Value.Invalidate?.Invoke();
                            }
                        }
                    }
                }
            }
        }
        catch
        {
        }

        return Task.CompletedTask;
    }

    private static void WaitForInitialHardwareFrame(int maxWaitMs)
    {
        if (maxWaitMs <= 0)
            return;

        lock (HardwareLock)
        {
            if (_latestHardwareBitmap is not null && _hardwareFrameCount >= 2)
                return;
        }

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < maxWaitMs)
        {
            lock (HardwareLock)
            {
                if (_latestHardwareBitmap is not null &&
                    (_hardwareFrameCount >= 3 || sw.ElapsedMilliseconds > maxWaitMs - 400))
                {
                    return;
                }

                if (_hardwareStartAttempted && _startingTask is { IsCompleted: true } && _activeDevice is null)
                {
                    return;
                }
            }

            Thread.Sleep(25);
        }
    }

    public void Render(IView view, SKCanvas canvas, SKRect bounds)
    {
        if (bounds.Width <= 4 || bounds.Height <= 4)
            return;

        var state = ViewStates.GetOrAdd(view, _ => new ViewCameraState());
        var cameraView = view as ICameraView;
        if (cameraView is not null)
        {
            InitializeCameraViewMetadata(cameraView);
        }

        EnsureHardwareCaptureStarted(cameraView?.SelectedCamera);
        if (state.IsPreviewActive)
        {
            WaitForInitialHardwareFrame(InitialHardwareFrameTimeoutMs);
        }

        SKBitmap? frameCopy = null;
        int frameNumber;
        string cameraTitle;
        string resolutionText;

        lock (HardwareLock)
        {
            if (_latestHardwareBitmap is not null)
            {
                frameCopy = _latestHardwareBitmap.Copy();
            }
            frameNumber = _hardwareFrameCount;
            cameraTitle = cameraView?.SelectedCamera?.Name
                ?? _activeDeviceName
                ?? "Integrated Camera";
            resolutionText = _activeCharacteristics is { } vc
                ? $"{vc.Width}x{vc.Height}"
                : frameCopy is not null
                    ? $"{frameCopy.Width}x{frameCopy.Height}"
                    : "640x480";
        }

        using (frameCopy)
        {
            if (frameCopy is not null)
            {
                DrawHardwareFrame(canvas, bounds, frameCopy, cameraView, state);
            }
            else
            {
                DrawFallbackCameraFeed(canvas, bounds, cameraTitle, _hardwareStatusError);
            }

            DrawCameraOverlayHud(canvas, bounds, cameraView, state, cameraTitle, resolutionText, frameNumber, frameCopy is not null);
        }
    }

    private static void DrawHardwareFrame(
        SKCanvas canvas,
        SKRect bounds,
        SKBitmap bitmap,
        ICameraView? cameraView,
        ViewCameraState state)
    {
        canvas.Clear(new SKColor(10, 15, 28));

        float zoom = Math.Clamp(cameraView?.ZoomFactor ?? 1.0f, 1.0f, 5.0f);
        float srcW = bitmap.Width / zoom;
        float srcH = bitmap.Height / zoom;

        float centerX = bitmap.Width * state.FocusNormalized.X;
        float centerY = bitmap.Height * state.FocusNormalized.Y;

        float left = Math.Clamp(centerX - srcW / 2f, 0f, Math.Max(0f, bitmap.Width - srcW));
        float top = Math.Clamp(centerY - srcH / 2f, 0f, Math.Max(0f, bitmap.Height - srcH));
        var srcRect = new SKRect(left, top, left + srcW, top + srcH);

        float scale = Math.Max(bounds.Width / srcRect.Width, bounds.Height / srcRect.Height);
        float drawW = srcRect.Width * scale;
        float drawH = srcRect.Height * scale;
        float drawX = bounds.Left + (bounds.Width - drawW) / 2f;
        float drawY = bounds.Top + (bounds.Height - drawH) / 2f;
        var destRect = new SKRect(drawX, drawY, drawX + drawW, drawY + drawH);

        using var paint = new SKPaint
        {
            IsAntialias = true
        };
        canvas.DrawBitmap(bitmap, srcRect, destRect, paint);

        if (cameraView?.IsTorchOn == true)
        {
            using var torchPaint = new SKPaint
            {
                Color = new SKColor(254, 240, 138, 28)
            };
            canvas.DrawRect(bounds, torchPaint);
        }

        double msSinceCapture = (DateTime.UtcNow - state.LastFlashUtc).TotalMilliseconds;
        if (msSinceCapture is >= 0 and < 350)
        {
            byte alpha = (byte)Math.Clamp((int)(180 * (1.0 - msSinceCapture / 350.0)), 0, 180);
            using var flashPaint = new SKPaint { Color = new SKColor(255, 255, 255, alpha) };
            canvas.DrawRect(bounds, flashPaint);
        }
    }

    private static void DrawFallbackCameraFeed(
        SKCanvas canvas,
        SKRect bounds,
        string cameraTitle,
        string? statusError)
    {
        using var bgGrad = SKShader.CreateLinearGradient(
            new SKPoint(bounds.Left, bounds.Top),
            new SKPoint(bounds.Right, bounds.Bottom),
            [new SKColor(15, 23, 42), new SKColor(30, 41, 59), new SKColor(15, 23, 42)],
            null,
            SKShaderTileMode.Clamp);
        using var bgPaint = new SKPaint { Shader = bgGrad };
        canvas.DrawRect(bounds, bgPaint);

        using var font = new SKFont(SKTypeface.Default, 13f);
        using var paint = new SKPaint { Color = new SKColor(148, 163, 184), IsAntialias = true };
        canvas.DrawText($"CameraView ({cameraTitle})", bounds.MidX, bounds.MidY - 8f, SKTextAlign.Center, font, paint);
        if (!string.IsNullOrWhiteSpace(statusError))
        {
            canvas.DrawText(statusError, bounds.MidX, bounds.MidY + 14f, SKTextAlign.Center, font, paint);
        }
    }

    private static void DrawCameraOverlayHud(
        SKCanvas canvas,
        SKRect bounds,
        ICameraView? cameraView,
        ViewCameraState state,
        string cameraTitle,
        string resolutionText,
        int frameNumber,
        bool isHardwareLive)
    {
        float fx = bounds.Left + bounds.Width * state.FocusNormalized.X;
        float fy = bounds.Top + bounds.Height * state.FocusNormalized.Y;
        using (var reticlePaint = new SKPaint
        {
            Color = new SKColor(56, 189, 248, 190),
            StrokeWidth = 1.5f,
            Style = SKPaintStyle.Stroke,
            IsAntialias = true
        })
        {
            canvas.DrawRoundRect(new SKRect(fx - 18f, fy - 18f, fx + 18f, fy + 18f), 4f, 4f, reticlePaint);
            canvas.DrawCircle(fx, fy, 2.5f, reticlePaint);
        }

        var topPill = new SKRect(bounds.Left + 8f, bounds.Top + 8f, Math.Min(bounds.Right - 8f, bounds.Left + 460f), bounds.Top + 32f);
        using (var pillBg = new SKPaint { Color = new SKColor(15, 23, 42, 200), IsAntialias = true })
        {
            canvas.DrawRoundRect(topPill, 5f, 5f, pillBg);
        }

        float zoom = Math.Clamp(cameraView?.ZoomFactor ?? 1.0f, 1.0f, 5.0f);
        string statusPrefix = !state.IsPreviewActive
            ? "[PAUSED]"
            : isHardwareLive
                ? "● LIVE"
                : "○ STANDBY";

        SKColor dotColor = !state.IsPreviewActive
            ? new SKColor(250, 204, 21)
            : isHardwareLive
                ? new SKColor(16, 185, 129)
                : new SKColor(148, 163, 184);

        using var font = new SKFont(SKTypeface.Default, 11.5f);
        using var statusPaint = new SKPaint { Color = dotColor, IsAntialias = true };
        string topText = $"{statusPrefix} [{cameraTitle}] {resolutionText} • Zoom {zoom:F1}x • #{frameNumber:D4}";
        canvas.DrawText(topText, topPill.Left + 8f, topPill.MidY + 4f, SKTextAlign.Left, font, statusPaint);

        if (state.LastCaptureInfo.Bytes > 0)
        {
            var botPill = new SKRect(bounds.Left + 8f, bounds.Bottom - 30f, Math.Min(bounds.Right - 8f, bounds.Left + 460f), bounds.Bottom - 6f);
            using var pillBg = new SKPaint { Color = new SKColor(15, 23, 42, 200), IsAntialias = true };
            canvas.DrawRoundRect(botPill, 5f, 5f, pillBg);

            using var textPaint = new SKPaint { Color = new SKColor(226, 232, 240), IsAntialias = true };
            string capText = $"[SNAP] MediaCaptured: {state.LastCaptureInfo.Width}x{state.LastCaptureInfo.Height} PNG ({state.LastCaptureInfo.Bytes / 1024.0:F1} KB)";
            canvas.DrawText(capText, botPill.Left + 8f, botPill.MidY + 4f, SKTextAlign.Left, font, textPaint);
        }

        using var borderPaint = new SKPaint
        {
            Color = new SKColor(56, 189, 248, 140),
            StrokeWidth = 1.5f,
            Style = SKPaintStyle.Stroke,
            IsAntialias = true
        };
        canvas.DrawRoundRect(
            new SKRect(bounds.Left + 1f, bounds.Top + 1f, bounds.Right - 1f, bounds.Bottom - 1f),
            6f,
            6f,
            borderPaint);
    }

    public bool OnPointerEvent(IView view, TerminalPointerEventArgs e, SKRect bounds)
    {
        var state = ViewStates.GetOrAdd(view, _ => new ViewCameraState());

        switch (e.Action)
        {
            case TerminalPointerAction.Pressed when e.Button == TerminalMouseButton.Left:
            case TerminalPointerAction.Dragged when e.Button == TerminalMouseButton.Left:
                state.FocusNormalized = new SKPoint(
                    Math.Clamp(e.PixelX / Math.Max(1f, bounds.Width), 0.08f, 0.92f),
                    Math.Clamp(e.PixelY / Math.Max(1f, bounds.Height), 0.08f, 0.92f));
                return true;

            case TerminalPointerAction.WheelUp when view is CameraView cvUp:
                cvUp.ZoomFactor = Math.Clamp(cvUp.ZoomFactor + 0.25f, 1.0f, 5.0f);
                return true;

            case TerminalPointerAction.WheelDown when view is CameraView cvDown:
                cvDown.ZoomFactor = Math.Clamp(cvDown.ZoomFactor - 0.25f, 1.0f, 5.0f);
                return true;
        }

        return false;
    }

    public bool OnKeyEvent(IView view, TerminalKeyEventArgs e)
    {
        if (view is not CameraView cameraView)
            return false;

        switch (e.Key)
        {
            case ConsoleKey.Spacebar or ConsoleKey.Enter:
                _ = CaptureImageFromViewAsync(cameraView, CancellationToken.None);
                return true;
            case ConsoleKey.Add or ConsoleKey.OemPlus:
                cameraView.ZoomFactor = Math.Clamp(cameraView.ZoomFactor + 0.25f, 1.0f, 5.0f);
                return true;
            case ConsoleKey.Subtract or ConsoleKey.OemMinus:
                cameraView.ZoomFactor = Math.Clamp(cameraView.ZoomFactor - 0.25f, 1.0f, 5.0f);
                return true;
        }

        return false;
    }

    internal static async Task<Stream?> CaptureImageFromViewAsync(CameraView cameraView, CancellationToken cancellationToken)
    {
        EnsureHardwareCaptureStarted(cameraView.SelectedCamera);
        WaitForInitialHardwareFrame(InitialHardwareFrameTimeoutMs);

        SKBitmap? snapshot = GetLatestBitmapForView(cameraView);
        if (snapshot is null)
        {
            snapshot = new SKBitmap(640, 480, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(snapshot);
            DrawFallbackCameraFeed(canvas, new SKRect(0, 0, 640, 480), "Fallback Camera", null);
        }

        using (snapshot)
        {
            using var image = SKImage.FromBitmap(snapshot);
            using var data = image.Encode(SKEncodedImageFormat.Png, 95);
            byte[] bytes = data.ToArray();
            var stream = new MemoryStream(bytes, writable: false);

            var state = ViewStates.GetOrAdd(cameraView, _ => new ViewCameraState());
            state.LastFlashUtc = DateTime.UtcNow;
            state.LastCaptureInfo = new intCapturedInfo(snapshot.Width, snapshot.Height, bytes.Length, DateTime.UtcNow);

            try
            {
                OnMediaCapturedMethod?.Invoke(cameraView, [stream]);
            }
            catch
            {
            }
            state.Invalidate?.Invoke();
            TerminalOffscreen.Invalidate(cameraView);

            await Task.CompletedTask;
            return new MemoryStream(bytes, writable: false);
        }
    }

    internal static Task<bool> StartPreviewForViewAsync(CameraView cameraView, CancellationToken cancellationToken)
    {
        var state = ViewStates.GetOrAdd(cameraView, _ => new ViewCameraState());
        state.IsPreviewActive = true;
        EnsureHardwareCaptureStarted(cameraView.SelectedCamera);
        WaitForInitialHardwareFrame(Math.Min(InitialHardwareFrameTimeoutMs, 1500));
        state.Invalidate?.Invoke();
        TerminalOffscreen.Invalidate(cameraView);
        return Task.FromResult(true);
    }

    internal static void StopPreviewForView(CameraView cameraView)
    {
        var state = ViewStates.GetOrAdd(cameraView, _ => new ViewCameraState());
        state.IsPreviewActive = false;
        state.Invalidate?.Invoke();
        TerminalOffscreen.Invalidate(cameraView);
    }

    internal static SKBitmap? GetLatestBitmapForView(CameraView cameraView)
    {
        EnsureHardwareCaptureStarted(cameraView.SelectedCamera);
        WaitForInitialHardwareFrame(InitialHardwareFrameTimeoutMs);

        lock (HardwareLock)
        {
            return _latestHardwareBitmap?.Copy();
        }
    }

    public static void ShutdownHardwareCamera()
    {
        CaptureDevice? device;
        lock (HardwareLock)
        {
            device = _activeDevice;
            _activeDevice = null;
            _activeDeviceName = null;
            _startingTask = null;
        }

        if (device is not null)
        {
            try
            {
                Task.Run(async () =>
                {
                    try
                    {
                        await device.StopAsync().ConfigureAwait(false);
                        await device.DisposeAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }).Wait(1500);
            }
            catch
            {
            }
        }
    }
}
