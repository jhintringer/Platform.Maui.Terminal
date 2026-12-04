using System.Collections.Concurrent;
using Microsoft.Maui.Dispatching;

namespace Platform.Maui.Terminal.Terminal;

public sealed class TerminalDispatcher : IDispatcher
{
    private int _uiThreadId;
    private readonly ConcurrentQueue<Action> _workQueue = new();
    private readonly List<TerminalDispatcherTimer> _timers = [];
    private readonly object _timerLock = new();

    public static TerminalDispatcher Main { get; private set; } = new(Environment.CurrentManagedThreadId);

    public bool IsMessageLoopRunning { get; internal set; }

    public event Action? WorkQueued;

    public TerminalDispatcher(int uiThreadId)
    {
        _uiThreadId = uiThreadId;
        Main = this;
        SynchronizationContext.SetSynchronizationContext(new TerminalSynchronizationContext(this));
        DispatcherProvider.SetCurrent(new TerminalDispatcherProvider());
    }

    public bool IsDispatchRequired => Environment.CurrentManagedThreadId != _uiThreadId;

    public bool Dispatch(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _workQueue.Enqueue(action);
        WorkQueued?.Invoke();
        if (!IsMessageLoopRunning)
        {
            ThreadPool.UnsafeQueueUserWorkItem(static state => ((TerminalDispatcher)state!).DrainPendingWork(), this);
        }
        return true;
    }

    public bool DispatchDelayed(TimeSpan delay, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var timer = CreateTimer();
        timer.Interval = delay;
        timer.IsRepeating = false;
        timer.Tick += (_, _) => action();
        timer.Start();
        return true;
    }

    public IDispatcherTimer CreateTimer()
    {
        var timer = new TerminalDispatcherTimer(this);
        lock (_timerLock)
        {
            _timers.Add(timer);
        }
        return timer;
    }

    public int DrainPendingWork(int maxItems = 256)
    {
        _uiThreadId = Environment.CurrentManagedThreadId;
        int processed = 0;

        // Check active timers
        DateTime now = DateTime.UtcNow;
        List<TerminalDispatcherTimer>? dueTimers = null;
        lock (_timerLock)
        {
            for (int i = _timers.Count - 1; i >= 0; i--)
            {
                var t = _timers[i];
                if (!t.IsRunning)
                    continue;

                if (now >= t.NextFireUtc)
                {
                    dueTimers ??= [];
                    dueTimers.Add(t);
                }
            }
        }

        if (dueTimers is not null)
        {
            foreach (var timer in dueTimers)
            {
                timer.Fire(now);
                processed++;
            }
        }

        while (processed < maxItems && _workQueue.TryDequeue(out var action))
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[TerminalDispatcher] Unhandled dispatch error: {ex}");
            }
            processed++;
        }

        return processed;
    }

    internal void UnregisterTimer(TerminalDispatcherTimer timer)
    {
        lock (_timerLock)
        {
            _timers.Remove(timer);
        }
    }
}

internal sealed class TerminalDispatcherTimer(TerminalDispatcher owner) : IDispatcherTimer
{
    public TimeSpan Interval { get; set; } = TimeSpan.FromMilliseconds(16);
    public bool IsRepeating { get; set; } = true;
    public bool IsRunning { get; private set; }
    internal DateTime NextFireUtc { get; private set; }

    public event EventHandler? Tick;

    public void Start()
    {
        IsRunning = true;
        NextFireUtc = DateTime.UtcNow + Interval;
    }

    public void Stop()
    {
        IsRunning = false;
        owner.UnregisterTimer(this);
    }

    internal void Fire(DateTime now)
    {
        if (!IsRunning)
            return;

        if (IsRepeating)
        {
            NextFireUtc = now + Interval;
        }
        else
        {
            IsRunning = false;
            owner.UnregisterTimer(this);
        }

        try
        {
            Tick?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[TerminalDispatcherTimer] Error in Tick handler: {ex}");
        }
    }
}

public sealed class TerminalDispatcherProvider : IDispatcherProvider
{
    public IDispatcher? GetForCurrentThread() => TerminalDispatcher.Main;
}

internal sealed class TerminalSynchronizationContext(TerminalDispatcher dispatcher) : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state)
    {
        if (!dispatcher.IsMessageLoopRunning)
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ => d(state), null);
            return;
        }

        dispatcher.Dispatch(() => d(state));
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (!dispatcher.IsDispatchRequired)
        {
            d(state);
            return;
        }

        using var done = new ManualResetEventSlim(false);
        Exception? captured = null;
        dispatcher.Dispatch(() =>
        {
            try
            {
                d(state);
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                done.Set();
            }
        });
        done.Wait();
        if (captured is not null)
            throw new AggregateException(captured);
    }
}
