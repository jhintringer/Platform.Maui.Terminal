using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Hosting;
using Microsoft.Maui.Platform;
using Platform.Maui.Terminal.Compositor;
using Platform.Maui.Terminal.Essentials;
using Platform.Maui.Terminal.Hosting;
using Platform.Maui.Terminal.Terminal;
using SkiaSharp;

namespace Platform.Maui.Terminal.Platform;

/// <summary>
/// Base class for a .NET MAUI Terminal application, matching the pattern of
/// GtkMauiApplication (Microsoft.Maui.Platforms.Linux.Gtk4) and WebMauiApplication (Platform.Maui.Web).
/// </summary>
public abstract class TerminalMauiApplication : IPlatformApplication, IDisposable
{
    private MauiApp? _mauiApp;
    private IMauiContext? _mauiContext;
    private TerminalConsoleDriver? _consoleDriver;
    private SkiaTerminalCompositor? _compositor;
    private ITerminalFrameEncoder? _encoder;
    private CancellationTokenSource? _cts;
    private TerminalPointerEventArgs? _latestPendingMoveEvent;
    private TerminalPointerEventArgs? _latestPendingDragEvent;
    private readonly SemaphoreSlim _frameWakeSignal = new(0, 1);
    private bool _disposed;

    public static TerminalMauiApplication? Current { get; private set; }

    public IServiceProvider Services => _mauiApp?.Services
        ?? throw new InvalidOperationException("MauiApp has not been initialized yet.");

    public IApplication Application { get; private set; } = null!;

    public TerminalOptions Options { get; private set; } = new();

    public SkiaTerminalCompositor Compositor => _compositor
        ?? throw new InvalidOperationException("Terminal compositor has not been initialized yet.");

    public TerminalConsoleDriver ConsoleDriver => _consoleDriver
        ?? throw new InvalidOperationException("Terminal console driver has not been initialized yet.");

    protected abstract MauiApp CreateMauiApp();

    private void SignalWake()
    {
        if (_frameWakeSignal.CurrentCount == 0)
        {
            try
            {
                _frameWakeSignal.Release();
            }
            catch
            {
            }
        }
    }

    /// <summary>
    /// Initializes the MAUI application, visual tree, and offscreen compositor without starting
    /// the blocking console loop. Useful for headless testing, custom loops, or single-frame capture.
    /// </summary>
    public void Initialize(int initialWidth = 1280, int initialHeight = 720, Stream? outputStream = null)
    {
        if (_mauiApp is not null)
            return;

        Current = this;
        IPlatformApplication.Current = this;

        var dispatcher = new TerminalDispatcher(Environment.CurrentManagedThreadId);
        dispatcher.WorkQueued += SignalWake;

        _mauiApp = CreateMauiApp();
        Options = _mauiApp.Services.GetService<TerminalOptions>() ?? new TerminalOptions();

        int fallbackWidth = initialWidth != 1280 ? initialWidth : Options.DefaultPixelWidth;
        int fallbackHeight = initialHeight != 720 ? initialHeight : Options.DefaultPixelHeight;

        _consoleDriver = _mauiApp.Services.GetService<TerminalConsoleDriver>()
            ?? new TerminalConsoleDriver(stdout: outputStream);
        _consoleDriver.Initialize(fallbackWidth, fallbackHeight);

        TerminalDeviceDisplay.Current.UpdateGeometry(_consoleDriver.Geometry);

        _compositor = _mauiApp.Services.GetService<SkiaTerminalCompositor>()
            ?? new SkiaTerminalCompositor(_consoleDriver.Geometry);
        _compositor.Resize(_consoleDriver.Geometry);
        _compositor.Invalidated += (_, _) => SignalWake();
        _compositor.SizeChanged += (_, geo) =>
        {
            TerminalDeviceDisplay.Current.UpdateGeometry(geo);
            if (Application?.Windows.Count > 0)
            {
                Application.Windows[0].FrameChanged(new Microsoft.Maui.Graphics.Rect(
                    0,
                    0,
                    geo.PixelWidth,
                    geo.PixelHeight));
            }
            SignalWake();
        };

        _encoder = _mauiApp.Services.GetService<ITerminalFrameEncoder>()
            ?? new SixelFrameEncoder { EnableBandDiffing = Options.EnableSixelBandDiffing };

        if (_encoder is SixelFrameEncoder sixelEncoder)
        {
            sixelEncoder.EnableBandDiffing = Options.EnableSixelBandDiffing;
        }

        _consoleDriver.InputParser.PointerEvent += (_, e) =>
        {
            if (e.Action == TerminalPointerAction.Moved)
            {
                Interlocked.Exchange(ref _latestPendingMoveEvent, e);
                SignalWake();
            }
            else if (e.Action == TerminalPointerAction.Dragged)
            {
                Interlocked.Exchange(ref _latestPendingDragEvent, e);
                SignalWake();
            }
            else
            {
                var pendingMove = Interlocked.Exchange(ref _latestPendingMoveEvent, null);
                if (pendingMove is not null)
                {
                    dispatcher.Dispatch(() => _compositor.DispatchPointerEvent(pendingMove));
                }

                var pendingDrag = Interlocked.Exchange(ref _latestPendingDragEvent, null);
                if (pendingDrag is not null)
                {
                    dispatcher.Dispatch(() => _compositor.DispatchPointerEvent(pendingDrag));
                }

                dispatcher.Dispatch(() => _compositor.DispatchPointerEvent(e));
                SignalWake();
            }
        };

        _consoleDriver.InputParser.KeyEvent += (_, e) =>
        {
            if (e.Ctrl && e.Key == ConsoleKey.C)
            {
                Stop();
                return;
            }
            dispatcher.Dispatch(() => _compositor.DispatchKeyEvent(e));
            SignalWake();
        };

        _consoleDriver.InputParser.ResizeDetected += (_, e) =>
        {
            dispatcher.Dispatch(() => ApplyResize(e.Geometry));
            SignalWake();
        };

        var rootContext = new MauiContext(_mauiApp.Services);
        _mauiContext = rootContext;

        Application = _mauiApp.Services.GetRequiredService<IApplication>();
        if (Application is Microsoft.Maui.Controls.Application controlsApp)
        {
            Microsoft.Maui.Controls.Application.Current = controlsApp;
            controlsApp.Handler = Application.ToHandler(_mauiContext);
        }

        MountMainWindow();
    }

    private void MountMainWindow()
    {
        if (_mauiContext is null || _compositor is null)
            return;

        IWindow window;
        if (Application.Windows.Count > 0)
        {
            window = Application.Windows[0];
        }
        else
        {
            window = Application.CreateWindow(new ActivationState(_mauiContext));
        }

        var windowHandler = window.ToHandler(_mauiContext);
        if (windowHandler.PlatformView is TerminalView rootTerminalView)
        {
            _compositor.RootView = rootTerminalView;
        }

        if (window is Window mauiWindow)
        {
            string? effectiveTitle = mauiWindow.Page is Shell shell && !string.IsNullOrWhiteSpace(shell.Title)
                ? shell.Title
                : mauiWindow.Title;
            if (!string.IsNullOrWhiteSpace(effectiveTitle))
            {
                _consoleDriver?.SetWindowTitle(effectiveTitle);
            }
        }

        window.Created();
        window.Activated();
        window.FrameChanged(new Microsoft.Maui.Graphics.Rect(
            0,
            0,
            _compositor.Geometry.PixelWidth,
            _compositor.Geometry.PixelHeight));
    }

    private void ApplyResize(TerminalGeometry newGeometry)
    {
        if (_compositor is null)
            return;

        TerminalDeviceDisplay.Current.UpdateGeometry(newGeometry);
        _compositor.Resize(newGeometry);
        _encoder?.ResetState();

        if (Application.Windows.Count > 0)
        {
            Application.Windows[0].FrameChanged(new Microsoft.Maui.Graphics.Rect(
                0,
                0,
                newGeometry.PixelWidth,
                newGeometry.PixelHeight));
        }
    }

    /// <summary>
    /// Renders a single frame offscreen and returns the composited SKBitmap.
    /// </summary>
    public SKBitmap RenderSingleFrame()
    {
        Initialize();
        (_mauiApp?.Services.GetService<Adapters.TerminalOffscreenRegistry>()
            ?? Adapters.TerminalOffscreenRegistry.Default).NotifyBeforeRenderFrame();
        FlushCoalescedPointerEvents();
        TerminalDispatcher.Main.DrainPendingWork();
        return Compositor.RenderOffscreen();
    }

    private void FlushCoalescedPointerEvents()
    {
        if (_compositor is null)
            return;

        var pendingMove = Interlocked.Exchange(ref _latestPendingMoveEvent, null);
        if (pendingMove is not null)
        {
            _compositor.DispatchPointerEvent(pendingMove);
        }

        var pendingDrag = Interlocked.Exchange(ref _latestPendingDragEvent, null);
        if (pendingDrag is not null)
        {
            _compositor.DispatchPointerEvent(pendingDrag);
        }
    }

    /// <summary>
    /// Renders a single frame offscreen and encodes it as a DEC Sixel escape sequence string.
    /// </summary>
    public string RenderSingleSixelFrame(bool forceFullFrame = true)
    {
        var bmp = RenderSingleFrame();
        var encoder = _encoder as SixelFrameEncoder ?? new SixelFrameEncoder();
        return encoder.EncodeToString(bmp, 1, 1, forceFullFrame);
    }

    /// <summary>
    /// Runs the interactive terminal event and Sixel rendering loop synchronously.
    /// </summary>
    public void Run(string[]? args = null)
    {
        RunAsync(args).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Runs the interactive terminal event and Sixel rendering loop asynchronously.
    /// </summary>
    public async Task RunAsync(string[]? args = null, CancellationToken cancellationToken = default)
    {
        bool sixelSupported;
        using (var probe = new TerminalConsoleDriver())
        {
            sixelSupported = probe.ProbeSixelSupport();
        }

        if (!sixelSupported)
        {
            Environment.ExitCode = 1;
            Console.Error.WriteLine("Error: The current terminal does not advertise SIXEL support (or did not respond). Please use a SIXEL-capable terminal.");
            Console.Error.WriteLine("Press any key to exit...");
            if (!Console.IsInputRedirected)
                Console.ReadKey(intercept: true);
            return;
        }

        Initialize();

        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            Stop();
        };

        try
        {
            Console.CancelKeyPress += cancelHandler;
        }
        catch
        {
        }

        // Re-apply raw console modes after subscribing to CancelKeyPress (which modifies ConsoleMode on Windows)
        _consoleDriver!.EnsureRawInputMode();

        // Start background raw input reader if running in an interactive terminal
        Task? inputTask = null;
        if (_consoleDriver.IsInteractiveTerminal)
        {
            inputTask = Task.Run(() => ReadConsoleInputLoop(_cts.Token), _cts.Token);
        }

        try
        {
            TerminalDispatcher.Main.IsMessageLoopRunning = true;

            // Render initial full frame immediately
            TerminalDispatcher.Main.DrainPendingWork();
            FlushCoalescedPointerEvents();
            _compositor!.RenderIfNeeded(_encoder, _consoleDriver.OutputStream, force: true);

            long lastResizePollTicks = Stopwatch.GetTimestamp();
            long lastFrameRenderTicks = Stopwatch.GetTimestamp();
            double resizePollIntervalMs = 200.0;

            while (!_cts.Token.IsCancellationRequested)
            {
                int targetFps = Math.Clamp(Options.TargetFps, 1, 240);
                double targetFrameMs = 1000.0 / targetFps;

                if (Stopwatch.GetElapsedTime(lastResizePollTicks).TotalMilliseconds >= resizePollIntervalMs)
                {
                    lastResizePollTicks = Stopwatch.GetTimestamp();
                    var before = _compositor.Geometry;
                    var after = _consoleDriver.PollResize();
                    if (after != before)
                    {
                        ApplyResize(after);
                    }
                }

                TerminalDispatcher.Main.DrainPendingWork();
                FlushCoalescedPointerEvents();

                if (_compositor.IsDirty)
                {
                    double elapsedMs = Stopwatch.GetElapsedTime(lastFrameRenderTicks).TotalMilliseconds;
                    if (elapsedMs < targetFrameMs)
                    {
                        double remainingMs = targetFrameMs - elapsedMs;
                        if (remainingMs >= 2.0)
                        {
                            await Task.Delay(TimeSpan.FromMilliseconds(remainingMs), _cts.Token).ConfigureAwait(false);
                        }
                    }

                    // Drain any input or work that arrived while pacing the frame
                    TerminalDispatcher.Main.DrainPendingWork();
                    FlushCoalescedPointerEvents();

                    lastFrameRenderTicks = Stopwatch.GetTimestamp();
                    _compositor.RenderIfNeeded(_encoder, _consoleDriver.OutputStream);
                }

                if (args is not null && args.Contains("--once", StringComparer.OrdinalIgnoreCase))
                {
                    break;
                }

                if (!_compositor.IsDirty
                    && Volatile.Read(ref _latestPendingMoveEvent) is null
                    && Volatile.Read(ref _latestPendingDragEvent) is null)
                {
                    int waitMs = Math.Clamp((int)Math.Ceiling(targetFrameMs), 1, 16);
                    await _frameWakeSignal.WaitAsync(waitMs, _cts.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            TerminalDispatcher.Main.IsMessageLoopRunning = false;
            try
            {
                Console.CancelKeyPress -= cancelHandler;
            }
            catch
            {
            }

            (_mauiApp?.Services.GetService<Adapters.TerminalOffscreenRegistry>()
                ?? Adapters.TerminalOffscreenRegistry.Default).NotifyShutdown();
            _consoleDriver.Dispose();
        }
    }

    private void ReadConsoleInputLoop(CancellationToken token)
    {
        try
        {
            _consoleDriver?.EnsureRawInputMode();
            using var stdin = Console.OpenStandardInput();
            byte[] byteBuffer = new byte[1024];

            while (!token.IsCancellationRequested)
            {
                if (_consoleDriver is not null && _consoleDriver.PumpConsoleInput(stdin, byteBuffer))
                {
                    SignalWake();
                    continue;
                }

                if (_consoleDriver is not null)
                {
                    _consoleDriver.WaitForInput(8);
                }
                else
                {
                    Thread.Sleep(4);
                }
            }
        }
        catch
        {
        }
    }

    public void Stop()
    {
        try
        {
            _cts?.Cancel();
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
        if (SynchronizationContext.Current is TerminalSynchronizationContext)
        {
            SynchronizationContext.SetSynchronizationContext(null);
        }
        _compositor?.Dispose();
        _consoleDriver?.Dispose();
        _cts?.Dispose();
    }
}
