using JoesScanner.Models;
using JoesScanner.Services;

namespace JoesScanner.ViewModels;

public partial class MainViewModel
{
    private readonly LivePlaybackScheduler _scheduler;
    private readonly LiveBacklogGuard _backlog = new();
    private LivePlaybackPreferences _livePlaybackPreferences = LivePlaybackPreferences.Read();
    private int _readyWaiting;
    private int _readyCountRevision;
    private bool _refreshingReadyCount;
    private bool _readyCountDirty;
    private Task _pendingFilterProcessing = Task.CompletedTask;

    internal LivePlaybackPreferences LivePlaybackOptions => _livePlaybackPreferences;
    public int CallsWaiting => _readyWaiting;
    public bool HasBacklogWarning => _backlog.WarningActive;
    public string BacklogWarningText => $"Playback backlog · {_readyWaiting} ready";

    internal void ApplyLivePlaybackOptions(LivePlaybackPreferences options)
    {
        options.Save();
        var previous = _livePlaybackPreferences;
        _livePlaybackPreferences = options;
        if (previous != options)
            _automaticPreloads.Retire();
        if (previous.SourceMode != options.SourceMode)
            RefreshAutomaticAudioSource();
        if (previous.GroupCalls != options.GroupCalls || previous.PrioritizeFavorites != options.PrioritizeFavorites)
            _scheduler.Reset();
        if (previous.JumpThreshold != options.JumpThreshold)
            _backlog.ResetJump();
        if (previous.VerifiedLagRecovery != options.VerifiedLagRecovery)
            RetirePlaybackLag();
        PublishReadyCount(_readyWaiting);
        RequestQueueForLiveArrival("PlaybackOptionsChanged");
    }

    private async Task<(CallItem Call, LivePlaybackScheduler.Choice Choice)?> GetNextDurableCallAsync(
        CancellationToken token, int version)
    {
        await _pendingFilterProcessing.WaitAsync(token);
        var sourceRevision = _automaticAudioRevision;
        var next = await _scheduler.SelectAsync(_durableQueue, AutomaticQueueScopes(), LocalRecoveryFloor,
            _livePlaybackPreferences, token, automatic: _automaticAudioFilter);
        if (version != _queuePlaybackVersion || token.IsCancellationRequested || _playbackRequests.HasManualSelection ||
            sourceRevision != _automaticAudioRevision || next == null || !IsCurrentLiveScope(next.Row.Scope))
            return null;

        var card = ResolveDurableCard(next.Row.Scope, next.Row.Row);
        return (card, next.Choice);
    }

    private bool ManualBacklogExemption => _manualLiveTraversal != null || _playbackRequests.HasManualSelection ||
        _transportLookups.HasManualSelection;

    private void RequestReadyCount()
    {
        _readyCountDirty = true;
        if (!_refreshingReadyCount)
            _ = RefreshReadyCountAsync();
    }

    private async Task RefreshReadyCountAsync()
    {
        _refreshingReadyCount = true;
        try
        {
            while (_readyCountDirty)
            {
                _readyCountDirty = false;
                var run = _monitoring.Current;
                if (!AudioEnabled || !_monitoring.CanRecover(run) || _playbackOwnership.Live == null)
                {
                    PublishReadyCount(0);
                    continue;
                }

                var revision = ++_readyCountRevision;
                var sourceRevision = _automaticAudioRevision;
                var activeSequence = _currentPlayingCall?.LiveArrivalSequence;
                await _pendingFilterProcessing.WaitAsync(run!.Token);
                var count = await _durableQueue.CountReadyAsync(AutomaticQueueScopes(), LocalRecoveryFloor, activeSequence,
                    run.Token, _automaticAudioFilter);
                if (revision == _readyCountRevision && sourceRevision == _automaticAudioRevision && AudioEnabled && _monitoring.CanRecover(run) &&
                    _playbackOwnership.Live != null && activeSequence == _currentPlayingCall?.LiveArrivalSequence)
                    PublishReadyCount(count);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Add(() => $"Could not count ready Live recordings ({ex.GetType().Name}).");
        }
        finally
        {
            _refreshingReadyCount = false;
            if (_readyCountDirty)
                RequestReadyCount();
        }
    }

    private void PublishReadyCount(int count)
    {
        _readyWaiting = count;
        if (_backlog.Observe(count, _livePlaybackPreferences, ManualBacklogExemption))
            AppLog.Add(() => $"Live playback backlog reached {count} ready recordings.");
        OnPropertyChanged(nameof(CallsWaiting));
        OnPropertyChanged(nameof(HasBacklogWarning));
        OnPropertyChanged(nameof(BacklogWarningText));
    }

    private void ResetScheduler()
    {
        _automaticPreloads.Retire();
        ++_readyCountRevision;
        _scheduler.Reset();
        _backlog.Reset();
        PublishReadyCount(0);
    }

    private async Task<bool> TryAutomaticBacklogJumpAsync(MonitoringLifecycle.Run run, PlaybackOwnership.Lease live,
        int version, CancellationToken token)
    {
        if (ManualBacklogExemption)
            return false;
        await _pendingFilterProcessing.WaitAsync(token);
        var revision = ++_readyCountRevision;
        var sourceRevision = _automaticAudioRevision;
        var scopes = AutomaticQueueScopes();
        var count = await _durableQueue.CountReadyAsync(scopes, LocalRecoveryFloor, null, token, _automaticAudioFilter);
        if (version != _queuePlaybackVersion || sourceRevision != _automaticAudioRevision ||
            !_monitoring.CanRecover(run) || !_playbackOwnership.IsCurrent(live))
            return false;
        if (revision == _readyCountRevision)
            PublishReadyCount(count);
        if (IsLiveInterruptionBlockingPlayback || scopes.Length == 0 || !_backlog.JumpPending || ManualBacklogExemption)
            return false;

        // The journal reserves the edge in arrival order after the current
        // clip has completed, including arrivals since the threshold was hit.
        using var jump = _transportLookups.Begin(manual: false, token);
        if (!await SkipAutomaticAudioBacklogAsync(scopes, jump, sourceRevision) || version != _queuePlaybackVersion)
            return false;
        _lastTransportCall = null;
        _lastPlayedCall = Calls.FirstOrDefault();
        ResetScheduler();
        UpdateQueueDerivedState();
        LastQueueEvent = "Playback backlog skipped to Live";
        RequestReadyCount();
        return true;
    }

    private bool IsFilteredForPlayback(DurableLiveQueue.Run scope, CallCardMetadata metadata) =>
        !_filterService.Evaluate(scope.ServerId, metadata, scope.Server).CanAutoplay;

    private async Task ApplyAutomaticAudioFiltersAsync()
    {
        if (_filterClip is { } playingClip) RefreshLiveFilter(playingClip);
        foreach (var card in KnownLiveCards().ToArray()) RefreshLiveFilter(card);
        RetirePlaybackLag();
        _automaticPreloads.Retire();
        UpdateQueueDerivedState();
        var run = _monitoring.Current;
        if (!_monitoring.CanRecover(run))
            return;

        var scopes = LiveQueueScopes();
        var filters = scopes.ToDictionary(scope => scope.Owner, scope => _filterService.CaptureAutomaticFilter(scope.ServerId, scope.Server));
        var processing = _durableQueue.ProcessFilteredAsync(scopes, LocalRecoveryFloor,
            candidate => candidate.Row.Snapshot is { } snapshot && filters[candidate.Scope.Owner](snapshot.Metadata),
            run!.Token);
        _pendingFilterProcessing = processing;
        if (_currentPlayingCall is { } playing && !_playbackRequests.HasManualSelection && IsFilteredForPlayback(playing))
        {
            _queueWake.Signal();
            _playbackRequests.CancelCurrent();
        }
        try { await processing; }
        catch (OperationCanceledException) when (run.Token.IsCancellationRequested) { }
        catch (Exception ex) { AppLog.Add(() => $"Could not save processed Live filter results ({ex.GetType().Name})."); }
        finally
        {
            if (ReferenceEquals(_pendingFilterProcessing, processing))
                _pendingFilterProcessing = Task.CompletedTask;
        }
        if (_monitoring.CanRecover(run))
            RequestQueueForLiveArrival("AutomaticAudioFiltersChanged");
    }

    private void StartAutomaticPreloads(LivePlaybackScheduler.Choice current, CancellationToken playback, long revision)
    {
        if (!AudioEnabled || !IsRunning || _playbackOwnership.Live == null || IsLiveInterruptionBlockingPlayback ||
            ManualBacklogExemption || _backlog.JumpPending)
            return;

        _ = _automaticPreloads.Start(async token =>
        {
            if (!await _audioCache.CanPreloadAsync(token))
                return [];
            var predicted = await _scheduler.ForecastAsync(_durableQueue, AutomaticQueueScopes(), LocalRecoveryFloor,
                _livePlaybackPreferences, current, row => row.Row.Snapshot is { } snapshot &&
                    !IsFilteredForPlayback(row.Scope, snapshot.Metadata), _automaticAudioFilter, token);
            token.ThrowIfCancellationRequested();
            return predicted.Where(row => IsCurrentLiveScope(row.Scope)).Select(row =>
            {
                // Read an in-memory signed URL when available without modifying cards.
                var card = KnownLiveCards().FirstOrDefault(item => item.LiveArrivalSequence == row.Row.ArrivalSequence &&
                    item.ServerId == row.Scope.ServerId && row.Scope.Owns(item.RecordingAccess)) ??
                    row.Row.ToCallItem(row.Scope.Server, row.Scope.ServerId);
                return new LiveAudioPreloader.Candidate(row.Row.ArrivalSequence, async preloadToken =>
                {
                    if (_backlog.JumpPending || IsLiveInterruptionBlockingPlayback || !IsCurrentLiveScope(row.Scope) ||
                        !AutomaticAudioIncludes(card) ||
                        IsFilteredForPlayback(card))
                        return;
                    using var audio = await AcquireRecordingAudioAsync(card, preloadToken, automatic: true, speculative: true);
                });
            }).ToArray();
        }, playback, revision);
    }
}
