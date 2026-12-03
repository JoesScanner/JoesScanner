using JoesScanner.Models;
using JoesScanner.Services;

namespace JoesScanner.ViewModels
{
    public partial class MainViewModel
    {
        // Capture on the UI dispatcher at the tap, before preparation can yield.
        // Retain each card for compacted recordings and freeze its account/recorder identity.
        private sealed class ManualLiveTraversal(IReadOnlyList<CallItem> projection, CallItem selected, Func<CallItem, bool>? favorite)
        {
            private readonly (RecordingIdentity? Identity, CallItem Card)[] _sequence = Capture(projection, selected);
            private int _cursor;

            private static (RecordingIdentity?, CallItem)[] Capture(IReadOnlyList<CallItem> cards, CallItem selected)
            {
                var sequence = new List<(RecordingIdentity?, CallItem)>();
                var index = IndexOfCard(cards, selected);
                // An address alert or a retained active pin can be outside this projection.
                if (index < 0)
                    return [(RecordingIdentity.From(selected), selected)];
                for (var i = index; i >= 0; i--)
                    sequence.Add((RecordingIdentity.From(cards[i]), cards[i]));
                return sequence.ToArray();
            }

            internal CallItem Current => _sequence[_cursor].Card;
            internal bool IsEligibleIdentity => _sequence[_cursor].Identity is { } captured && RecordingIdentity.From(Current) == captured &&
                (favorite?.Invoke(Current) ?? true);
            internal bool IsFirst => _cursor == 0;
            internal bool HasNext => _cursor + 1 < _sequence.Length;
            internal void Advance() => _cursor++;
        }

        private ManualLiveTraversal? _manualLiveTraversal;
        internal Guid? VisibleLiveRecorderId { get; private set; }
        private IReadOnlyList<CallItem>? _visibleLiveCards;
        private Func<CallItem, bool>? _visibleFavoriteFilter;

        internal void SetVisibleLiveView(IReadOnlyList<CallItem> cards, Guid? recorder = null, Func<CallItem, bool>? favorites = null)
        {
            VisibleLiveRecorderId = recorder;
            _visibleLiveCards = cards;
            _visibleFavoriteFilter = favorites;
        }

        private Task<long?>? _liveEdgeBoundary;
        private long _livePlaybackFloor;
        private readonly LiveAudioPreloader _automaticPreloads = new();
        private PlaybackCompletion? _nativeLiveCompletion;
        private PlaybackCompletion? _activeLiveAttempt;
        internal bool IsAutomaticActiveCard { get; private set; }
        internal CallItem? ActiveLiveCard { get; private set; }

        private void PublishActiveLiveCard(CallItem item, PlaybackCompletion completion)
        {
            _activeLiveAttempt = completion;
            if (ReferenceEquals(ActiveLiveCard, item))
                return;
            if (ActiveLiveCard is { } previous)
                previous.IsPlaying = false;
            ActiveLiveCard = item;
            item.IsPlaying = true;
            OnPropertyChanged(nameof(ActiveLiveCard));
        }

        private void ClearActiveLiveCard(PlaybackCompletion? completion = null)
        {
            if (ActiveLiveCard is not { } active || (completion != null && !ReferenceEquals(_activeLiveAttempt, completion)))
                return;
            _activeLiveAttempt = null;
            ActiveLiveCard = null;
            active.IsPlaying = false;
            OnPropertyChanged(nameof(ActiveLiveCard));
        }

        private void ResetLiveTraversal()
        {
            _manualLiveTraversal = null;
            _liveEdgeBoundary = null;
            _livePlaybackFloor = 0;
            ResetAutomaticAudioSource();
            ResetScheduler();
        }

        private Task _silentBacklog = Task.CompletedTask;

        private void EnterSilentMode()
        {
            ResetLiveTraversal();
            SetPlaybackRetry(null);
            InvalidateLivePlayback();
            var run = _monitoring.Current;
            _silentBacklog = _monitoring.CanRecover(run)
                ? Task.WhenAll(LiveQueueScopes().Select(scope => ProcessSilentScopeAsync(scope, run!.Token)))
                : Task.CompletedTask;
        }

        private async Task ProcessSilentScopeAsync(DurableLiveQueue.Run scope, CancellationToken token)
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, scope.Operation?.Token ?? default);
            try
            {
                await _durableQueue.ProcessSilentBacklogAsync(scope, LocalRecoveryFloor(scope),
                    ex => AppLog.Add(() => $"Live queue storage unavailable; retrying silent processing ({ex.GetType().Name})."),
                    lifetime.Token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested || scope.Operation?.Token.IsCancellationRequested == true) { }
            catch (Exception ex) { AppLog.Add(() => $"Could not retire pending Live audio ({ex.GetType().Name})."); }
        }

        private void BeginAudioAtLiveEdge(bool skipOutstandingRecovery = false)
        {
            ResetAutomaticAudioSource();
            _manualLiveTraversal = null;
            ResetScheduler();
            _liveEdgeBoundary = _monitoring.Current is { } run && _monitoring.CanRecover(run)
                ? ReserveLiveEdgeAsync(run, LiveQueueScopes(), skipOutstandingRecovery) : null;
        }

        private async Task<long?> ReserveLiveEdgeAsync(MonitoringLifecycle.Run run, IReadOnlyList<DurableLiveQueue.Run> scopes,
            bool skipOutstandingRecovery)
        {
            try
            {
                var floor = await _durableQueue.SetPlaybackFloorAtLiveEdgeAsync(scopes, run.Token, skipOutstandingRecovery);
                return floor > 0 ? floor : null;
            }
            catch (OperationCanceledException) when (run.Token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                AppLog.Add(() => $"Could not reserve the Live playback edge ({ex.GetType().Name}).");
            }
            return null;
        }

        private async Task<bool> WaitForLiveEdgeAsync(CancellationToken token)
        {
            if (_liveEdgeBoundary is not { } boundary)
                return true;

            var floor = await boundary.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (!floor.HasValue)
                return false;
            if (ReferenceEquals(_liveEdgeBoundary, boundary))
            {
                _livePlaybackFloor = floor.Value;
                _liveEdgeBoundary = null;
                UpdateQueueDerivedState();
            }
            return true;
        }

        private void OnPlaybackOwnershipChanged()
        {
            if (_playbackOwnership.Live == null)
            {
                ResetInterruptionRecovery();
                InvalidateLivePlayback();
                ResetAutomaticAudioSource();
                ResetScheduler();
                UpdateQueueDerivedState();
                return;
            }

            if (!_monitoring.CanRecover(_monitoring.Current))
                return;

            // Reserve the boundary synchronously with the lease change, ahead of later admissions.
            BeginAudioAtLiveEdge(skipOutstandingRecovery: true);
            RefreshNativeInterruptionState();
            SetPlaybackRetry(null);

            _lastPlayedCall = Calls.FirstOrDefault();
            _lastTransportCall = null;
            UpdateQueueDerivedState();
            if (AudioEnabled && (_settingsService.AutoPlay || _userRunShouldDriveQueue))
                _ = RequestQueuePlaybackAsync("HistoryReleasedAudio", userInitiated: _userRunShouldDriveQueue);
        }

        private void InvalidateLivePlayback()
        {
            _automaticPreloads.Retire();
            ++_queuePlaybackVersion;
            _isQueuePlaybackRunning = false;
            _playbackRequests.RetireCurrent();
            _transportLookups.RetireCurrent();
            _manualLiveTraversal = null;
            _manualPlaybackTarget = null;

            ClearPlayingSelection();
        }

        private void RequestQueueForLiveArrival(string reason)
        {
            RequestReadyCount();
            if (!AudioEnabled || _playbackOwnership.Live == null || _playbackRequests.HasManualSelection)
                return;
            _automaticPreloads.Wake();
            if (_isQueuePlaybackRunning)
            {
                _queueWake.Signal();
                return;
            }
            if (_settingsService.AutoPlay || _userRunShouldDriveQueue)
                _ = RequestQueuePlaybackAsync(reason, _userRunShouldDriveQueue);
        }

        private async Task EnsureQueuePlaybackAsync(PlaybackOwnership.Lease live)
        {
            if (_isQueuePlaybackRunning || _playbackRequests.HasManualSelection || _transportLookups.HasManualSelection)
                return;

            var run = _monitoring.Current;
            if (!_playbackOwnership.IsCurrent(live) || !_monitoring.CanRecover(run) || !AudioEnabled || !IsRunning)
                return;

            _isQueuePlaybackRunning = true;
            var version = ++_queuePlaybackVersion;

            using var selection = CancellationTokenSource.CreateLinkedTokenSource(run!.Token, live.Token);
            var token = selection.Token;
            var aborted = false;
            var hadFailure = false;

            LastQueueEvent = "Queue playback started";

            try
            {
                // A rapidly reopened Live queue must read after a completed
                // clip from the previous lease has saved its disposition.
                if (!await WaitForLiveEdgeAsync(token))
                    return;
                await FlushLiveCompletionAsync(token);
                while (OwnsSelection() && AudioEnabled && !IsLiveInterruptionBlockingPlayback)
                {
                    if (!await WaitForAutomaticAudioSourceAsync(token))
                        break;
                    var sourceRevision = _automaticAudioRevision;
                    var beforeRead = _queueWake.BeforeRead();
                    await ApplyVerifiedPlaybackLagAsync(token);
                    if (_retryPlaybackCall != null)
                        break;
                    if (sourceRevision == _automaticAudioRevision && OwnsSelection() && AudioEnabled &&
                        !IsLiveInterruptionBlockingPlayback && await TryAutomaticBacklogJumpAsync(run!, live, version, token))
                        continue;
                    if (sourceRevision != _automaticAudioRevision)
                        continue;
                    if (!OwnsSelection() || !AudioEnabled || IsLiveInterruptionBlockingPlayback)
                        break;

                    var selectedCall = await GetNextDurableCallAsync(token, version);
                    if (sourceRevision != _automaticAudioRevision)
                        continue;
                    if (!OwnsSelection() || !AudioEnabled || IsLiveInterruptionBlockingPlayback)
                        break;
                    if (selectedCall is not { } selectedAtBoundary)
                    {
                        if (ShouldRecheck(beforeRead))
                            continue;
                        break;
                    }

                    var (next, choice) = selectedAtBoundary;
                    UpdateQueueDerivedState();
                    if (!OwnsSelection()) break;

                    using var request = _playbackRequests.Begin(manual: false, live.Token);
                    var outcome = await PlayAudioAsync(next, request, forecastFrom: choice);
                    hadFailure = outcome == PlaybackOutcome.Failed;
                    if (sourceRevision != _automaticAudioRevision)
                        continue;
                    if (request.CanContinue && outcome == PlaybackOutcome.Completed)
                        _scheduler.Complete(choice);
                    if (request.CanContinue && outcome == PlaybackOutcome.Withheld)
                        continue;

                    if (!outcome.AdvancesQueue() || !AudioEnabled || !IsRunning || !request.CanContinue)
                    {
                        // A late audio update can clear the retry while this attempt is unwinding.
                        if (ShouldRecheck(beforeRead))
                            continue;
                        aborted = true;
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                aborted = true;
                AppLog.DebugWriteLine(() => $"Error in EnsureQueuePlaybackAsync: {DiagnosticRedaction.Describe(ex)}");
            }
            finally
            {
                if (version == _queuePlaybackVersion)
                {
                    _isQueuePlaybackRunning = false;
                    RequestReadyCount();
                    UpdateQueueDerivedState();
                    if (!hadFailure)
                        LastQueueEvent = aborted ? "Queue playback aborted" : "Queue playback finished";
                    if (hadFailure && HasLagRecoveryForAutomaticRetry)
                        RequestQueueForLiveArrival("RecorderLagAfterAutomaticRetry");
                }
            }

            bool OwnsSelection() =>
                version == _queuePlaybackVersion && _playbackOwnership.IsCurrent(live) &&
                _monitoring.CanRecover(run) && !_playbackRequests.HasManualSelection && !_transportLookups.HasManualSelection;

            bool ShouldRecheck(long beforeRead) =>
                OwnsSelection() && AudioEnabled && _retryPlaybackCall == null && _queueWake.ChangedSince(beforeRead);
        }

        private LivePlaybackRequests.Request BeginLiveManualRequest(PlaybackOwnership.Lease live)
        {
            // Retire an automatic loop immediately. Its canceled I/O may still be unwinding
            // when the newer manual selection finishes and requests queue playback again.
            RetirePlaybackLag();
            ++_queuePlaybackVersion;
            _isQueuePlaybackRunning = false;
            _manualPlaybackTarget = null;
            _transportLookups.RetireCurrent();
            _backlog.CancelPendingJump();
            return _playbackRequests.Begin(manual: true, live.Token);
        }

        private static async Task RunLivePlaybackInputAsync(Func<Task> input)
        {
            try { await input(); }
            catch (Exception error)
            {
                // The dispatcher command is async void. Failures during input
                // setup or teardown must be logged inside the Task boundary.
                AppLog.Add(() => $"Live playback command failed ({error.GetType().Name}).");
            }
        }

        private bool IsFilteredForPlayback(CallItem item, bool allowFilteredPlayback = false) =>
            item.ExcludedFromLiveSession == LiveDisplayGeneration || !_filterService.Evaluate(item).CanPlay(allowFilteredPlayback);

        private async Task OnCallTappedAsync(CallItem? item, PlaybackCompletion? pinnedAttempt = null)
        {
            if (item == null || IsFilteredForPlayback(item, true) || _monitoring.Current is { IsActive: false } ||
                _playbackOwnership.Live is not { } live)
                return;

            var run = _monitoring.Current;
            var continuous = AudioEnabled && !_livePause.IsPaused;
            var favoriteFilter = _visibleFavoriteFilter;
            if (favoriteFilter != null && !favoriteFilter(item))
                return;
            var traversal = new ManualLiveTraversal(_visibleLiveCards ?? Calls, item, favoriteFilter);

            RetirePlaybackLag();
            _backlog.CancelPendingJump();
            _automaticPreloads.Retire();
            using var preparation = _transportLookups.Begin(manual: true, live.Token);
            var token = preparation.Token;
            PlaybackAudioLease? prepared = null;
            try
            {
                prepared = await PrepareManualAudioAsync(item, token);
                if (!preparation.CanContinue || !_playbackOwnership.IsCurrent(live) || _monitoring.Current != run ||
                    !traversal.IsEligibleIdentity || !_filterService.Evaluate(item).CanPresent)
                    return;
                if (pinnedAttempt != null &&
                    (!ReferenceEquals(_activeLiveAttempt, pinnedAttempt) || !IsSelectableActivePin(item))) return;
                prepared.Owner?.Validate();
                RequireLiveRecordingEntitlement(item);

                // A failed or superseded preparation never cancels the current clip
                // or changes its traversal. The prepared recording can now take over.
                preparation.Dispose();
                using var request = BeginManualPlayback(live);
                if (!request.CanContinue)
                    return;
                continuous &= AudioEnabled && !_livePause.IsPaused;
                if (!continuous) request.OneShotPause = new();
                NotifyPlaybackResumeState();
                _manualLiveTraversal = traversal;
                if (continuous && _monitoring.CanRecover(run))
                    _userRunShouldDriveQueue = true;
                ClearPlayingSelection();
#if ANDROID
                using var androidPlayback = run == null ? SystemMediaService.BeginAndroidStandalonePlayback() : null;
#endif
                try
                {
                    await PlayCapturedCardAsync(traversal, request, prepared);
                    prepared.Dispose();
                    prepared = null;

                    while (continuous && traversal.HasNext && request.CanContinue && AudioEnabled &&
                        (run == null || _monitoring.CanRecover(run)))
                    {
                        await WaitForManualPlaybackAsync(request.Token);
                        traversal.Advance();
                        // Stopped review uses the usual recording-access checks. During
                        // monitoring, a retired recorder cannot supply a successor.
                        if (run == null || ScopeOf(traversal.Current) != null)
                            await PlayCapturedCardAsync(traversal, request);
                    }

                    // If the final native end coincides with a pause or interruption,
                    // retain the handoff until the pending queue can actually run.
                    if (continuous && request.CanContinue && AudioEnabled && _monitoring.CanRecover(run))
                        await WaitForManualPlaybackAsync(request.Token);
                }
                catch (OperationCanceledException) when (request.Token.IsCancellationRequested) { }
                finally
                {
                    if (request.IsCurrent)
                    {
                        var resume = continuous && request.CanContinue && AudioEnabled && _monitoring.CanRecover(run);
                        _manualPlaybackTarget = null;
                        _manualLiveTraversal = null;
                        request.Dispose();
                        NotifyPlaybackResumeState();
                        UpdateQueueDerivedState();
                        if (resume)
                            _ = RequestQueuePlaybackAsync("TappedCallFinished", true);
                    }
                }
            }
            catch (OperationCanceledException ex) when (LivePlaybackRequests.IsExpectedCancellation(ex, token)) { }
            catch (Exception ex) { ReportPlaybackFailure(ex, preparation); }
            finally
            {
                prepared?.Dispose();
                if (preparation.IsCurrent)
                {
                    preparation.Dispose();
                    RequestQueueForLiveArrival("ManualPreparationReleased");
                }
            }
        }

        private async Task PlayCapturedCardAsync(ManualLiveTraversal traversal, LivePlaybackRequests.Request request,
            PlaybackAudioLease? prepared = null)
        {
            var card = traversal.Current;
            if (!traversal.IsEligibleIdentity || IsFilteredForPlayback(card, allowFilteredPlayback: traversal.IsFirst))
                return;
            _manualPlaybackTarget = card;
            try
            {
                await PlayAudioAsync(card, request, allowFilteredPlayback: traversal.IsFirst, preparedAudio: prepared);
            }
            catch (Exception ex) when (request.CanContinue)
            {
                // Failure acquiring one recorder's credentials or audio leaves the next entry eligible.
                ReportPlaybackFailure(ex, request);
            }
        }

        private async Task WaitForManualPlaybackAsync(CancellationToken token)
        {
            do
            {
                await CurrentPlayerPause.WaitAsync(token);
                if (_interruption is { } episode)
                    await episode.WaitForUnblockedAsync(token);
                token.ThrowIfCancellationRequested();
            }
            while (CurrentPlayerPause.IsPaused || _interruption?.IsInterrupted == true);
        }

        private async Task JumpToLiveAsync()
        {
            if (_monitoring.Current is { IsActive: false } || _playbackOwnership.Live is not { } live)
                return;
#if ANDROID
            using var androidPlayback = _monitoring.Current == null ? SystemMediaService.BeginAndroidStandalonePlayback() : null;
#endif
            var failedRecording = _retryPlaybackCall;
            using var request = BeginManualPlayback(live);
            _livePause.Set(false);
            NotifyPlaybackResumeState();
            var token = request.Token;
            var resumeOnExit = false;
            try
            {
                if (!request.CanContinue)
                    return;

                ClearPlayingSelection();
                _manualLiveTraversal = null;
                ResetScheduler();
                // Return the reader to Live for this accepted user action, independent
                // of which automatic audio source has an eligible recording. Publish
                // synchronously before any await so a retired request cannot scroll
                // a subsequent listening session.
                try
                {
                    if (request.CanContinue)
                        RequestJumpToLiveScroll?.Invoke();
                }
                catch (Exception ex)
                {
                    AppLog.DebugWriteLine(() => $"Jump to Live could not publish visual navigation ({ex.GetType().Name}).");
                }
                if (!request.CanContinue)
                    return;
                if (!await WaitForAutomaticAudioSourceAsync(token))
                    return;
                var scopes = AutomaticQueueScopes();
                var run = _monitoring.Current;
                var playTarget = AudioEnabled;
                CallItem? newest;
                if (scopes.Length != 0 && _monitoring.CanRecover(run))
                {
                    var jump = await _durableQueue.JumpToLiveAsync(scopes, LocalRecoveryFloor, !playTarget, token,
                        // Returning to All retains a source edge for target selection.
                        // That edge does not narrow which recovery windows Jump retires.
                        skipOutstandingRecovery: _automaticAudioSource.Kind == LiveAudioSourceKind.All,
                        failed: row => failedRecording != null && TryGetDurableRecording(failedRecording, row.Scope, out var id) &&
                            id == row.Row.Id,
                        prepareBoundary: () => FlushLiveCompletionAsync(token),
                        automatic: AutomaticJumpFilter);
                    if (!request.CanContinue || !_monitoring.CanRecover(run))
                        return;
                    if (jump == null)
                    {
                        resumeOnExit = true;
                        LastQueueEvent = "No live call available";
                        return;
                    }

                    var (durable, row) = jump.Target;
                    _liveEdgeBoundary = null;
                    _livePlaybackFloor = row.ArrivalSequence;
                    playTarget = jump.PlayTarget;
                    // A skipped or already-terminal edge should not hold up
                    // future Live arrivals, even if its explicit replay fails.
                    resumeOnExit = !playTarget || row.Snapshot == null;
                    newest = ResolveDurableCard(durable, row);
                    _manualPlaybackTarget = newest;
                    if (playTarget && row.Snapshot == null)
                        await RefreshTransportCardAsync(newest, token);
                    if (!request.CanContinue || !_monitoring.CanRecover(run))
                        return;
                }
                else
                {
                    newest = SnapshotLiveCalls().Where(call => call.LiveArrivalSequence.HasValue &&
                        (!IsSelectedLiveAudioMode || AutomaticAudioIncludes(call)))
                        .MaxBy(call => call.LiveArrivalSequence);
                    if (newest == null)
                    {
                        _lastPlayedCall = null;
                        UpdateQueueDerivedState();
                        LastQueueEvent = "Jump to live ignored (no calls)";
                        return;
                    }
                    _manualPlaybackTarget = newest;
                }

                // Cached cards can otherwise request automatic late-audio playback
                // for a recording the user just chose to skip.
                foreach (var card in KnownLiveCards())
                    card.ConsumeLateAudio();

                if (!playTarget || !AudioEnabled)
                {
                    _lastPlayedCall = newest;
                    _lastTransportCall = newest;
                    UpdateQueueDerivedState();
                    LastQueueEvent = AudioEnabled ? "Jumped to live; waiting for new calls" : "Jumped to live (audio off)";
                    return;
                }

                LastQueueEvent = "Jump to live (playing newest call)";

                _currentPlayingCall = newest;
                UpdateQueueDerivedState();

                var outcome = await PlayAudioAsync(newest, request);
                if (!request.CanContinue || !outcome.AdvancesQueue())
                    return;

                if (AudioEnabled && IsRunning && (_settingsService.AutoPlay || _userRunShouldDriveQueue) &&
                    (scopes.Length != 0 || CallsWaiting > 0))
                {
                    LastQueueEvent = "Jump to live finished; restarting queue";
                    _manualPlaybackTarget = null;
                    request.Dispose();
					_ = RequestQueuePlaybackAsync("JumpToLiveFinished", true);
                }
                else
                {
                    LastQueueEvent = "Jump to live finished";
                }
            }
            catch (OperationCanceledException ex) when (LivePlaybackRequests.IsExpectedCancellation(ex, token))
            {
            }
            catch (Exception ex)
            {
                ReportPlaybackFailure(ex, request);
            }
            finally
            {
                if (request.IsCurrent)
                {
                    _manualPlaybackTarget = null;
                    if (resumeOnExit && request.CanContinue && IsRunning && AudioEnabled &&
                        (_settingsService.AutoPlay || _userRunShouldDriveQueue))
                    {
                        SetPlaybackRetry(null);
                        request.Dispose();
                        _ = RequestQueuePlaybackAsync("JumpToLiveResume", true);
                    }
                }
            }
        }

        private Task NavigateToAdjacentCallAsync(int direction)
        {
            if (_playbackOwnership.Live == null || direction is not (1 or -1))
                return Task.CompletedTask;

            var adjacent = AdjacentLiveCards();
            if ((direction == 1 ? adjacent.Previous : adjacent.Next) is { } card)
                return OnCallTappedAsync(card);

            LastQueueEvent = direction == 1 ? "No previous call available" : "No next call available";
            return Task.CompletedTask;
        }

        private (CallItem? Previous, CallItem? Next) AdjacentLiveCards()
        {
            var visible = _visibleLiveCards ?? Calls;
            var anchor = _manualPlaybackTarget ?? _currentPlayingCall ?? _lastTransportCall;
            var index = IndexOfCard(visible, anchor);
            // The first card is the navigation anchor when the current recording
            // belongs to a different view or has aged out of the display.
            index = Math.Max(index, 0);
            return (index + 1 < visible.Count ? visible[index + 1] : null,
                index > 0 ? visible[index - 1] : null);
        }

        private static int IndexOfCard(IReadOnlyList<CallItem> cards, CallItem? target)
        {
            if (target == null)
                return -1;
            var match = RecordingIdentity.Find(cards, target);
            for (var i = 0; i < cards.Count; i++)
                if (ReferenceEquals(cards[i], match)) return i;
            return -1;
        }

        private async Task<double> GetEffectivePlaybackRateAsync(CallItem item, CancellationToken token)
        {
            var step = PlaybackSpeedStep;
            if (step == 0 || !AudioEnabled)
                return 1.0;

            var catchingUp = _manualLiveTraversal is { } traversal ? traversal.HasNext :
                item.LiveArrivalSequence is { } sequence && ScopeOf(item) != null &&
                await _durableQueue.CountReadyAsync(AutomaticQueueScopes(), LocalRecoveryFloor, sequence, token,
                    _automaticAudioFilter) > 0;

            if (!catchingUp)
                return 1.0;

            return step switch
            {
                0 => 1.0,
                1 => 1.25,
                2 => 1.5,
                3 => 1.75,
                4 => 2.0,
                _ => 1.0
            };
        }

        private async Task PlayOnDeviceAsync(CallItem item, string url, double rate,
            LivePlaybackRequests.Request request, CancellationToken cancellationToken, PlaybackCompletion completion,
            Action? enteringNative = null, LivePlaybackScheduler.Choice? forecastFrom = null, Action? invalidateAudio = null,
            RecorderOperation? owner = null)
        {
            using var recorderLifetime = owner == null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, owner.Token);
            cancellationToken = recorderLifetime?.Token ?? cancellationToken;
            completion.Bind(owner);
            if (_playbackOwnership.Live is not { } live || !request.CanContinue || cancellationToken.IsCancellationRequested)
                return;

            var sourceRevision = _automaticAudioRevision;
            var preloadRevision = _automaticPreloads.Revision;
            if (!request.IsManual)
                await FlushLiveCompletionAsync(cancellationToken);

            Task? saveCompletion = null;
            await _playbackOwnership.RunNativeAsync(live, cancellationToken, async token =>
            {
                token.ThrowIfCancellationRequested();

                var scope = ScopeOf(item);
                try
                {
                    if (!request.IsManual && scope == null)
                        return;
                    owner?.Validate();
                    if (IsFilteredForPlayback(item, request.IsManual && _manualLiveTraversal?.IsFirst == true)) return;
                    if (request.IsManual && _manualLiveTraversal is { } traversal &&
                        !traversal.IsEligibleIdentity)
                        return;
                    RequireCurrentRecordingAccount(item);
                    if (!request.IsManual && !AutomaticAudioIncludes(item))
                    {
                        request.Cancel();
                        token.ThrowIfCancellationRequested();
                    }

                    var generation = LiveDisplayGeneration;
                    _nativeLiveRequest = request;
                    _nativeLiveCompletion = completion;
                    NotifyPlaybackResumeState();
                    try
                    {
                        enteringNative?.Invoke();
                        completion.OnEnded(RetirePresentation);
                        completion.OnStarted(() =>
                        {
                            _startedCalls.Enqueue((generation, item, owner));
                            MainThread.BeginInvokeOnMainThread(() =>
                            {
                                PresentNativeStarts();
                                if (!ReferenceEquals(_nativeLiveCompletion, completion) || !request.CanContinue ||
                                    !_playbackOwnership.IsCurrent(live) || token.IsCancellationRequested || owner?.Token.IsCancellationRequested == true || completion.IsFinished)
                                    return;
                                if (IsFilteredForPlayback(item, request.IsManual && _manualLiveTraversal?.IsFirst == true)) return;
                                IsAutomaticActiveCard = !request.IsManual;
                                PublishActiveLiveCard(item, completion);
                                if (forecastFrom is { } choice && sourceRevision == _automaticAudioRevision &&
                                    preloadRevision == _automaticPreloads.Revision)
                                    StartAutomaticPreloads(choice, token, preloadRevision);
                            });
                        });
                        await _audioPlaybackService.PlayAsync(url, rate, token, completion);
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested && !completion.Confirmed &&
                        ex is not (OperationCanceledException or RecordingAccessException))
                    {
                        invalidateAudio?.Invoke();
                        throw;
                    }
                    finally
                    {
                        _automaticPreloads.Retire();
                        _nativeLiveCompletion = null;
                        _nativeLiveRequest = null;
                        NotifyPlaybackResumeState();
                        if (!completion.IsFinished)
                            RetirePresentation();
#if IOS
                        OnIosAudioInterruption();
#endif
                    }
                }
                catch (Exception ex) when (completion.Confirmed)
                {
                    AppLog.DebugWriteLine(() => $"Audio teardown after confirmed playback ({ex.GetType().Name}).");
                }

                if (completion.Confirmed && scope != null &&
                    TryGetDurableRecording(item, scope, out var id))
                    saveCompletion = _playbackCommit.ConfirmAsync(scope, id);
            }, item.ServerId);

            if (saveCompletion != null)
                await saveCompletion;

            void RetirePresentation() => MainThread.BeginInvokeOnMainThread(() => ClearActiveLiveCard(completion));
        }

        private async Task FlushLiveCompletionAsync(CancellationToken token = default, Guid? recorderId = null)
        {
            await _playbackOwnership.WaitForLiveReleaseAsync(token, recorderId);
            await _playbackCommit.FlushAsync(token, recorderId);
        }

        private async Task<LiveStreamRecovery> StartRecorderRecoveryAsync(DurableLiveQueue.Run scope, DateTimeOffset since,
            CancellationToken token)
        {
            // A confirmed native end enters the completion queue before its player is released.
            // Finish that recorder's write while its previous journal owner can still accept it.
            await FlushLiveCompletionAsync(token, scope.ServerId).ConfigureAwait(false);
            return await LiveStreamRecovery.StartListeningAsync(_durableQueue, scope, since, token).ConfigureAwait(false);
        }
    }
}
