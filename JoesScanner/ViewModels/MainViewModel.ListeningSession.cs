using JoesScanner.Models;
using JoesScanner.Services;

namespace JoesScanner.ViewModels;

public partial class MainViewModel
{
    private bool _handledMonitoringLaunch;
    internal long LiveDisplayGeneration { get; private set; }

    internal Task StartMonitoringWithAutoplayAsync(Func<Task>? waitForWindow = null) =>
        MainThread.InvokeOnMainThreadAsync(async () =>
        {
            if (_handledMonitoringLaunch)
                return;

            _handledMonitoringLaunch = true;
            if (!_settingsService.AutoPlay || !HasEnabledScannerConnections())
                return;

            var stopRevision = _monitoring.StopRevision;
            if (waitForWindow != null)
                await waitForWindow();
            await StartMonitoringCoreAsync(driveQueue: true, automaticStopRevision: stopRevision);
        });

    public Task StartMonitoringAsync() =>
        MainThread.InvokeOnMainThreadAsync(async () => { await StartMonitoringCoreAsync(driveQueue: true); });

    public Task StopMonitoringAsync() =>
        MainThread.InvokeOnMainThreadAsync(StopMonitoringCoreAsync);

    private PlaybackPause _livePause = new();

    private PlaybackPause CurrentPlayerPause => _playbackRequests.Current?.OneShotPause ?? _livePause;

    private bool HasManualLivePlayer => _playbackOwnership.Live != null &&
        _playbackRequests.Current is { IsManual: true } && (_manualLiveTraversal != null || _nativeLiveRequest != null);

    private bool IsStandaloneLivePlayback => _monitoring.Current == null && HasManualLivePlayer;

    private MediaTransportState? LiveTransport()
    {
        var standalone = IsStandaloneLivePlayback;
        var run = _monitoring.Current;
        if (!standalone && run?.IsActive != true) return null;
        object owner = _playbackRequests.Current is { IsManual: true } manual ? manual :
            _nativeLiveRequest is { CanContinue: true } native ? native : run!;
        var play = HasManualLivePlayer ? ManualOffersPlay : _livePause.IsPaused || ShowPausedPlaybackActions || !AudioEnabled;
        var adjacent = AdjacentLiveCards();
        return new(owner, play, !play, true, adjacent.Previous != null, adjacent.Next != null);
    }

    private bool ManualOffersPlay => CurrentPlayerPause.IsPaused || CanResumePlayback;

    private Task PauseLiveAsync() => MainThread.InvokeOnMainThreadAsync(() =>
    {
        if ((!IsStandaloneLivePlayback && _monitoring.Current?.IsActive != true) || _playbackOwnership.Live == null) return;
        PauseLive(CurrentPlayerPause);
    });

    private void PauseLive(PlaybackPause pause)
    {
        pause.Set(true);
        _transportLookups.RetireCurrent();
        CancelSourceRecoveryJump();
        if (_interruption?.RequiresPlay != true)
            _interruption?.DiscardRecovery();
        NotifyPlaybackResumeState();
    }

    private bool OffersQueuePlay => _monitoring.Current?.IsActive != true || _livePause.IsPaused;
    public string MediaPlayStopIcon => OffersQueuePlay ? "mc_play.png" : "mc_pause.png";
    public string MediaPlayStopDescription => OffersQueuePlay ? "Play" : "Pause";

    private Task ToggleConnectionAsync() => MainThread.InvokeOnMainThreadAsync(async () =>
    {
        if (_monitoring.Current is not { } run)
        {
            await StartMonitoringAsync();
            return;
        }
        if (!run.IsActive) return;

        if (_livePause.IsPaused)
        {
            _livePause.Set(false);
            NotifyPlaybackResumeState();
            await ResumeListeningQueueAsync(run);
        }
        else
        {
            PauseLive(_livePause);
        }
    });

    private bool ActivateFreshListeningSession(MonitoringLifecycle.Run run)
    {
        if (!_monitoring.Activate(run))
            return false;

        Interlocked.Increment(ref _audioToggleSerial);
        _livePause = new();
        LiveDisplayGeneration++;
        _recentObservations.Clear();
        Calls.Clear();
        AddressAlerts.Clear();
        _hiddenAddressAlerts.Clear();
        OnPropertyChanged(nameof(HasAddressAlerts));
        _lastPlayedCall = null;
        _lastTransportCall = null;
        SetPlaybackRetry(null);
        return true;
    }

    private Task PlayVisibleCallAsync(CallItem? item) =>
        item == null ? Task.CompletedTask :
        Calls.Contains(item) ? OnCallTappedAsync(item) :
        IsSelectableActivePin(item) ? OnCallTappedAsync(item, _activeLiveAttempt) : Task.CompletedTask;

    private bool IsSelectableActivePin(CallItem item) =>
        IsAutomaticActiveCard && ReferenceEquals(item, ActiveLiveCard) &&
        _activeLiveAttempt is { IsFinished: false } attempt && ReferenceEquals(_nativeLiveCompletion, attempt) &&
        _nativeLiveRequest is { CanContinue: true } && _playbackOwnership.Live != null &&
        ScopeOf(item) is { } scope && !string.IsNullOrEmpty(item.BackendId) && scope.MatchesCard(item, item.BackendId);

    private Task SystemPlayAsync()
    {
        var run = _monitoring.Current;
        var stopRevision = _monitoring.StopRevision;
        return MainThread.InvokeOnMainThreadAsync(async () =>
        {
            if (_playbackOwnership.Live == null || _monitoring.Current != run ||
                _monitoring.StopRevision != stopRevision || run is { IsActive: false })
                return;

            if (HasManualLivePlayer)
            {
                CurrentPlayerPause.Set(false);
                NotifyPlaybackResumeState();
                if (CanResumePlayback) await ResumeMobilePlaybackAsync();
                return;
            }
            if (run == null)
            {
                await StartMonitoringAsync();
                return;
            }

            _livePause.Set(false);
            NotifyPlaybackResumeState();
            if (!AudioEnabled) await ApplyAudioMenuSelectionAsync(PlaybackSpeedStep);
            await ResumeListeningQueueAsync(run);
        });
    }

    private async Task ResumeListeningQueueAsync(MonitoringLifecycle.Run run)
    {
        if (!_monitoring.CanRecover(run) || !AudioEnabled) return;
        if (CanResumePlayback)
        {
            await ResumeMobilePlaybackAsync();
            return;
        }
        _userRunShouldDriveQueue = true;
        await RequestQueuePlaybackAsync("UserPlay", true);
    }

    private Task SystemStopAsync()
    {
        var run = _monitoring.Current;
        var standalone = _playbackRequests.Current;
        return MainThread.InvokeOnMainThreadAsync(() =>
        {
            if (run != null && _monitoring.Current == run) return StopMonitoringAsync();
            if (IsStandaloneLivePlayback && ReferenceEquals(standalone, _playbackRequests.Current))
            {
                InvalidateLivePlayback();
                _livePause = new();
                NotifyPlaybackResumeState();
            }
            return Task.CompletedTask;
        });
    }

    private Task SystemNavigateAsync(int direction)
    {
        var run = _monitoring.Current;
        return MainThread.InvokeOnMainThreadAsync(() =>
            (_monitoring.CanRecover(run) || IsStandaloneLivePlayback) ? NavigateToAdjacentCallAsync(direction) : Task.CompletedTask);
    }

    public async Task RefreshStaleCallMetadataAsync(int maxToRefresh = 20)
    {
        if (Interlocked.Exchange(ref _refreshingCallMetadata, 1) != 0)
            return;

        try
        {
            var groups = await MainThread.InvokeOnMainThreadAsync(() => LiveQueueScopes()
                .Select(scope => (Scope: scope, Calls: SnapshotLiveCalls()
                    .Where(call => call.ServerId == scope.ServerId && call.LivePlaybackOwner == scope.Owner && call.RecordingServer == scope.Server &&
                        call.LiveState?.NeedsNotificationLookup() == true)
                    .Take(maxToRefresh).ToArray()))
                .Where(group => group.Calls.Length > 0).ToArray());
            await Task.WhenAll(groups.Select(group => RefreshRecorderMetadataAsync(group.Scope, group.Calls)));
        }
        finally { Interlocked.Exchange(ref _refreshingCallMetadata, 0); }
    }
}
