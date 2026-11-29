namespace JoesScanner.Services;

// One marker per native player attempt. Cancellation after a confirmed end
// can still stop the operation's UI, but cannot revoke the end of the clip.
public sealed class PlaybackCompletion
{
    internal PlaybackPause Pause { get; init; } = new();
    private int _result;
    private Action? _started;
    private Action? _ended;
    private RecorderOperation? _recorder;
    internal Action? ValidateGrant { private get; set; }

    internal void ValidateAccess(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _recorder?.Validate();
        ValidateGrant?.Invoke();
        token.ThrowIfCancellationRequested();
    }

    internal IDisposable ObserveNativeTransport(CancellationToken token, Func<bool> ownsPlayer,
        Action pause, Action play, TaskCompletionSource finished)
    {
        return Pause.Observe(paused =>
        {
            if (token.IsCancellationRequested || IsFinished) return;
            try
            {
                if (!ownsPlayer())
                    throw new OperationCanceledException("Playback ownership changed.");
                if (paused)
                    pause();
                else
                {
                    ValidateAccess(token);
                    play();
                }
            }
            catch (Exception ex)
            {
                Reject();
                finished.TrySetException(ex);
            }
        });
    }

    internal bool RecorderRetired => _recorder?.Token.IsCancellationRequested == true;
    internal void Bind(RecorderOperation? recorder) => _recorder = recorder;
    internal bool Confirmed => Volatile.Read(ref _result) == 1;
    internal bool IsFinished => Volatile.Read(ref _result) != 0;

    internal void OnStarted(Action callback) => _started = callback;
    internal void OnEnded(Action callback) => _ended = callback;

    internal void NotifyStarted(CancellationToken token)
    {
        if (token.IsCancellationRequested || Volatile.Read(ref _result) != 0)
            return;
        try { Interlocked.Exchange(ref _started, null)?.Invoke(); }
        catch (Exception ex) { AppLog.DebugWriteLine(() => $"Playback start observer failed ({ex.GetType().Name})."); }
    }

    internal bool Confirm(CancellationToken token)
    {
        if (_recorder is not { } recorder)
            return !token.IsCancellationRequested && Finish(1);
        bool confirmed = false;
        recorder.TryApply(() =>
        {
            if (!token.IsCancellationRequested)
                confirmed = Interlocked.CompareExchange(ref _result, 1, 0) == 0;
        });
        if (confirmed)
            NotifyEnded();
        return confirmed;
    }

    internal bool Reject() => Finish(2);

    private bool Finish(int result)
    {
        if (Interlocked.CompareExchange(ref _result, result, 0) != 0)
            return false;
        NotifyEnded();
        return true;
    }

    private void NotifyEnded()
    {
        Interlocked.Exchange(ref _started, null);
        try { Interlocked.Exchange(ref _ended, null)?.Invoke(); }
        catch (Exception ex) { AppLog.DebugWriteLine(() => $"Playback end observer failed ({ex.GetType().Name})."); }
    }
}

// One intent per owner. A native attempt observes the current intent when it attaches,
// including pauses requested during preparation or between recordings.
internal sealed class PlaybackPause
{
    private readonly object gate = new();
    private bool paused;
    private event Action<bool>? changed;
    private TaskCompletionSource? resume;

    internal Task WaitAsync(CancellationToken token)
    {
        lock (gate) return resume?.Task.WaitAsync(token) ?? Task.CompletedTask;
    }
    internal bool IsPaused { get { lock (gate) return paused; } }

    internal void Set(bool value)
    {
        lock (gate)
        {
            if (paused == value) return;
            paused = value;
            if (value) resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
            else
            {
                resume?.TrySetResult();
                resume = null;
            }
            changed?.Invoke(value);
        }
    }

    internal IDisposable Observe(Action<bool> apply)
    {
        lock (gate)
        {
            apply(paused);
            changed += apply;
        }
        return new Subscription(this, apply);
    }

    private sealed class Subscription(PlaybackPause owner, Action<bool> apply) : IDisposable
    {
        public void Dispose() { lock (owner.gate) owner.changed -= apply; }
    }
}

internal static class NativePlayerCleanup
{
    internal static void Release<T>(ref T? current, T retiring, Action detach) where T : class, IDisposable
    {
        try { detach(); }
        finally
        {
            Interlocked.CompareExchange(ref current, null, retiring);
            retiring.Dispose();
        }
    }
}
