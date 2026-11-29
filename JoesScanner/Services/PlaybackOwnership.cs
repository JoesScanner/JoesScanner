namespace JoesScanner.Services;

// Page transitions happen on the UI dispatcher. A native player can be used
// by only one attempt, including its teardown, even across page transitions.
internal enum MediaCommand { Play, Pause, Stop, Previous, Next }

internal sealed record MediaTransportState(object Owner, bool Play, bool Pause, bool Stop, bool Previous, bool Next)
{
    internal bool Allows(MediaCommand command) => command switch
    {
        MediaCommand.Play => Play,
        MediaCommand.Pause => Pause,
        MediaCommand.Stop => Stop,
        MediaCommand.Previous => Previous,
        MediaCommand.Next => Next,
        _ => false
    };

    internal bool CanDispatch(MediaTransportState? current, MediaCommand command) =>
        current != null && ReferenceEquals(Owner, current.Owner) && Allows(command) && current.Allows(command);
}

public sealed class PlaybackOwnership
{
    private Lease _current = new(isLive: true);
    private NativePlayback? _nativePlayback;
    private readonly SemaphoreSlim _nativeGate = new(1);

    internal static bool MobileTransportPlaying(bool clipPlaying, bool offersPause, bool blocked) =>
        !blocked && (clipPlaying || offersPause);

    internal event Action? MetadataChanged;
    internal JoesScanner.Models.CallItem? HistoryRecording => Current.Recording;

    internal void SetHistoryRecording(Lease? owner, JoesScanner.Models.CallItem? recording)
    {
        if (owner == null || owner.IsLive || !IsCurrent(owner) || ReferenceEquals(owner.Recording, recording)) return;
        owner.Recording = recording;
        MetadataChanged?.Invoke();
    }

    internal event Action? Changed;
    internal Lease Current => Volatile.Read(ref _current);
    internal Func<bool>? LiveOffersPause { get; set; }
    internal Func<bool>? LivePaused { get; set; }
    internal Func<MediaTransportState?>? LiveTransport { get; set; }
    internal MediaTransportState? Transport => Current.IsLive ? LiveTransport?.Invoke() : Current.Transport?.Invoke();
    internal bool UserPaused => Current.IsLive ? LivePaused?.Invoke() == true : Current.UserPaused?.Invoke() == true;
    internal bool OffersPause => Current.IsLive ? LiveOffersPause?.Invoke() == true : Current.OffersPause?.Invoke() == true;
    internal event Action? TransportChanged;
    internal void RefreshTransport() => TransportChanged?.Invoke();
    internal Lease? Live => Volatile.Read(ref _current) is { IsLive: true } lease ? lease : null;
    internal bool CanPublishLivePlayback => Volatile.Read(ref _nativePlayback)?.Owner is { IsLive: true } owner && IsCurrent(owner);
    internal bool IsCurrent(Lease lease) => ReferenceEquals(Volatile.Read(ref _current), lease);

    internal Lease EnterHistory()
    {
        if (!_current.IsLive)
            return _current;
        var history = new Lease(isLive: false);
        Replace(history);
        return history;
    }

    internal void LeaveHistory(Lease lease)
    {
        if (!lease.IsLive && IsCurrent(lease))
            Replace(new Lease(isLive: true));
    }

    private void Replace(Lease next)
    {
        var prior = Interlocked.Exchange(ref _current, next);
        try { prior.Retire(); }
        finally { Changed?.Invoke(); }
    }

    internal Task WaitForLiveReleaseAsync(CancellationToken token, Guid? recorderId = null)
    {
        token.ThrowIfCancellationRequested();
        var active = Volatile.Read(ref _nativePlayback);
        return active?.Owner.IsLive == true && (recorderId == null || active.RecorderId == recorderId)
            ? active.Released.Task.WaitAsync(token) : Task.CompletedTask;
    }

    internal async Task RunNativeAsync(Lease lease, CancellationToken token, Func<CancellationToken, Task> play,
        Guid? recorderId = null)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(lease.Token, token);
        await _nativeGate.WaitAsync(lifetime.Token);
        var active = new NativePlayback(lease, recorderId);
        try
        {
            lifetime.Token.ThrowIfCancellationRequested();
            if (!IsCurrent(lease))
                throw new OperationCanceledException(lease.Token);

            Volatile.Write(ref _nativePlayback, active);
            await play(lifetime.Token);
        }
        finally
        {
            Volatile.Write(ref _nativePlayback, null);
            _nativeGate.Release();
            active.Released.TrySetResult();
        }
    }

    private sealed record NativePlayback(Lease Owner, Guid? RecorderId)
    {
        internal TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal sealed class Lease
    {
        private readonly CancellationTokenSource _lifetime = new();

        internal Lease(bool isLive)
        {
            IsLive = isLive;
            Token = _lifetime.Token;
        }

        internal Func<MediaTransportState?>? Transport { get; set; }
        internal Func<MediaCommand, Task>? Control { get; set; }
        internal Func<bool>? UserPaused { get; set; }
        internal Func<bool>? OffersPause { get; set; }
        internal JoesScanner.Models.CallItem? Recording { get; set; }
        internal bool IsLive { get; }
        internal CancellationToken Token { get; }

        internal void Retire()
        {
            try { _lifetime.Cancel(); }
            finally { _lifetime.Dispose(); }
        }
    }
}
