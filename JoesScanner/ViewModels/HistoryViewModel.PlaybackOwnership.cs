using System.Collections.Immutable;
using System.Collections.Specialized;
using JoesScanner.Models;
using JoesScanner.Services;
using Microsoft.Maui.Dispatching;

namespace JoesScanner.ViewModels
{
    public sealed partial class HistoryViewModel
    {
        private const string HistoryPlayingStatus = "Playing";
        private const string HistoryPreparingStatus = "Preparing recording…";
        private readonly PlaybackOwnership _playbackOwnership;
        private readonly LivePlaybackRequests _historyPlaybackRequests = new();
        private readonly LivePlaybackRequests _historySelectionRequests = new();
        private PlaybackOwnership.Lease? _historyOwnership;
        private IDispatcher? _historyDispatcher;
        private int _historyStopRevision;

        private enum HistoryNavigation { Play, Recording, Previous, Next }

        private sealed record HistoryPlayback(PlaybackOwnership.Lease Lease, HistorySearchSnapshot Snapshot,
            LivePlaybackRequests.Request Request);

        private sealed record HistoryTraversal(HistoryPlayback Playback, ImmutableArray<CallItem> Recordings,
            HistoryOlderPrefetch? OlderPrefetch);

        private sealed record HistorySelection(HistoryPlayback Playback, CallItem? Target, CallItem? PageAnchor,
            Task<bool>? PendingPage, IDisposable? Foreground);

        internal void UseHistoryDispatcher(IDispatcher dispatcher) => _historyDispatcher = dispatcher;

        private Task<T> ReadHistoryUiAsync<T>(Func<T> action)
        {
            if (_historyDispatcher is { } dispatcher)
                return dispatcher.IsDispatchRequired ? dispatcher.DispatchAsync(action) : Task.FromResult(action());
            return MainThread.IsMainThread ? Task.FromResult(action()) : MainThread.InvokeOnMainThreadAsync(action);
        }

        private Task RunOnMainThreadAsync(Action action)
        {
            if (_historyDispatcher is { } dispatcher)
            {
                if (dispatcher.IsDispatchRequired)
                    return dispatcher.DispatchAsync(action);
            }
            else if (!MainThread.IsMainThread)
                return MainThread.InvokeOnMainThreadAsync(action);

            action();
            return Task.CompletedTask;
        }

        private void TakeHistoryPlaybackOwnership()
        {
            _historyOwnership ??= _playbackOwnership.EnterHistory();
            _historyOwnership.Control = HandleHistoryCommand;
            _historyOwnership.Transport = HistoryTransport;
            _historyOwnership.UserPaused = () => _isQueuePlaybackRunning && _historyPause.IsPaused;
            _historyOwnership.OffersPause = () => _isQueuePlaybackRunning && !_historyPause.IsPaused && !CanResumeMobilePlayback;
            _playbackOwnership.RefreshTransport();
        }

        private MediaTransportState? HistoryTransport()
        {
            var owner = (object?)_historySelectionRequests.Current ?? _historyPlaybackRequests.Current ?? (object?)_historyOwnership;
            if (owner == null || (!IsStopEnabled && !IsPlayEnabled)) return null;
            var pause = _isQueuePlaybackRunning && !_historyPause.IsPaused && !CanResumeMobilePlayback;
            return new(owner, IsPlayEnabled && !pause, pause, IsStopEnabled, CanGoHistoryPrevious, CanGoHistoryNext);
        }

        private Task HandleHistoryCommand(MediaCommand command)
        {
            if (command == MediaCommand.Stop) return StopAsync();
            if (command == MediaCommand.Play)
                return IsPlayEnabled && (!_isQueuePlaybackRunning || _historyPause.IsPaused || CanResumeMobilePlayback)
                    ? PlayAsync() : Task.CompletedTask;
            if (command == MediaCommand.Pause && _isQueuePlaybackRunning)
            {
                PauseHistory();
            }
            if (command == MediaCommand.Next && CanGoHistoryNext) return SelectHistoryRecordingAsync(HistoryNavigation.Next);
            if (command == MediaCommand.Previous && CanGoHistoryPrevious) return SelectHistoryRecordingAsync(HistoryNavigation.Previous);
            return Task.CompletedTask;
        }

        private void PauseHistory()
        {
            _historySelectionRequests.RetireCurrent();
            _historyPause.Set(true);
            NotifyHistoryToolbarState();
        }

        private Task PlayAsync()
        {
            if (_isQueuePlaybackRunning)
            {
                if (!_historyPause.IsPaused && !CanResumeMobilePlayback)
                {
                    PauseHistory();
                    return Task.CompletedTask;
                }
                _historyPause.Set(false);
                NotifyHistoryToolbarState();
                if (!CanResumeMobilePlayback) return Task.CompletedTask;
            }
#if ANDROID || IOS
            if (CanResumeMobilePlayback)
            {
#if ANDROID
                SystemMediaService.PrepareAndroidPlaybackService();
                JoesScanner.Platforms.Android.Services.AndroidAudioEnvironment.RequestPlay();
#else
                JoesScanner.Platforms.iOS.Services.IosAudioEnvironment.RequestPlay();
#endif
                return Task.CompletedTask;
            }
#endif
            return SelectHistoryRecordingAsync(HistoryNavigation.Play);
        }

        private bool OwnsHistoryPage(PlaybackOwnership.Lease? lease) =>
            lease != null && ReferenceEquals(_historyOwnership, lease) && _playbackOwnership.IsCurrent(lease);

        private bool OwnsHistoryPlayback(HistoryPlayback playback) =>
            playback.Request.CanContinue && OwnsHistoryPage(playback.Lease) &&
            ReferenceEquals(_historyResults?.Snapshot, playback.Snapshot) &&
            _historyRecorder == playback.Snapshot.Access.Recorder;

        private Task PublishHistoryPlaybackAsync(HistoryPlayback playback, Action action) => RunOnMainThreadAsync(() =>
        {
            if (OwnsHistoryPlayback(playback))
                action();
        });

        private void OnHistoryCallsChanged(object? sender, NotifyCollectionChangedEventArgs change)
        {
            var lease = Volatile.Read(ref _historyOwnership);
            _ = RunOnMainThreadAsync(() =>
            {
                if (!OwnsHistoryPage(lease))
                    return;
                RefreshCommandStates();
                if (change.NewItems == null)
                    return;
                foreach (var item in change.NewItems)
                    if (item is CallItem { HasDetectedAddress: true } call)
                        AddAddressAlertIfNew(call);
            });
        }

        public Task OnPageClosedAsync()
        {
            var closing = Volatile.Read(ref _historyOwnership);
            return RunOnMainThreadAsync(() =>
            {
                if (!OwnsHistoryPage(closing))
                    return;
                _historyOwnership = null;
                try
                {
                    RetireHistorySearchRequests();
                    StopHistoryPlayback();
                }
                finally
                {
                    _playbackOwnership.LeaveHistory(closing!);
                }
            });
        }

        private bool _historyAudioEnabled = true;
        private int _historyPlaybackSpeedStep;
        public double? HistoryAudioSelection => _historyAudioEnabled ? _historyPlaybackSpeedStep : null;

        internal void LoadHistoryAudioOptions()
        {
            _historyAudioEnabled = AppStateStore.GetBool("history_audio_enabled", true);
            var speed = AppStateStore.GetDouble("history_playback_speed_step", 0);
            _historyPlaybackSpeedStep = double.IsFinite(speed) ? (int)Math.Clamp(Math.Round(speed), 0, 4) : 0;
        }

        public async Task ApplyHistoryAudioAsync(double? speed)
        {
            if (speed.HasValue && speed is not (0 or 1 or 2 or 3 or 4)) return;
            _historyAudioEnabled = speed.HasValue;
            if (speed.HasValue)
            {
                _historyPlaybackSpeedStep = (int)speed.Value;
                AppStateStore.SetDouble("history_playback_speed_step", _historyPlaybackSpeedStep);
            }
            AppStateStore.SetBool("history_audio_enabled", _historyAudioEnabled);
            if (!_historyAudioEnabled) await StopAsync();
            NotifyHistoryToolbarState();
        }

        private PlaybackPause _historyPause = new();
        public string HistoryPlayIcon => _isQueuePlaybackRunning && !_historyPause.IsPaused && !CanResumeMobilePlayback ? "mc_pause.png" : "mc_play.png";
        public string HistoryPlayDescription => HistoryPlayIcon == "mc_play.png" ? "Play" : "Pause";

        private Task StopAsync()
        {
            var lease = Volatile.Read(ref _historyOwnership);
            return RunOnMainThreadAsync(() =>
            {
                if (OwnsHistoryPage(lease))
                    StopHistoryPlayback();
            });
        }

        private void StopHistoryPlayback()
        {
            Interlocked.Increment(ref _historyStopRevision);
            _historySelectionRequests.RetireCurrent();
            _historyPlaybackRequests.RetireCurrent();
            if (_isPaging)
                RetireHistoryPageRequest();
            SetHistoryPlaybackStopped();
        }

        private void SetHistoryPlaybackStopped()
        {
            if (_activeCall != null)
                _activeCall.IsPlaying = false;
            _isQueuePlaybackRunning = false;
            _historyPause = new();
            _historyNativeStarted = false;
            _playbackOwnership.SetHistoryRecording(_historyOwnership, null);
            if (StatusText is HistoryPlayingStatus or HistoryPreparingStatus or "Paused" or "Playback interrupted")
                StatusText = _historySelectionRequests.HasManualSelection ? HistoryPreparingStatus :
                    _historyPageError ?? HistoryResultStatus();
            NotifyHistoryPlaybackState();
        }

        private bool _historyNativeStarted;
        private string CurrentHistoryStatus => _historyPause.IsPaused ? "Paused" :
            HistoryAudioBlocked || CanResumeMobilePlayback ? "Playback interrupted" :
            _historyNativeStarted ? HistoryPlayingStatus : HistoryPreparingStatus;

        private static bool HistoryAudioBlocked =>
#if ANDROID
            JoesScanner.Platforms.Android.Services.AndroidAudioEnvironment.IsBlocked;
#elif IOS
            JoesScanner.Platforms.iOS.Services.IosAudioEnvironment.IsBlocked;
#else
            false;
#endif

        private bool CanResumeMobilePlayback => _isQueuePlaybackRunning && MobilePlaybackRequiresPlay;
        public bool IsStopEnabled => _isPaging || _isQueuePlaybackRunning || _historySelectionRequests.HasManualSelection;
        public bool IsPlayEnabled => _historyAudioEnabled && (_isQueuePlaybackRunning || (!IsStopEnabled && CanNavigateHistory));
        public bool ShowHistoryPlayButton => !IsStopEnabled || CanResumeMobilePlayback;
        public bool ShowHistoryStopButton => IsStopEnabled;

        private void NotifyHistoryPlaybackState()
        {
            OnPropertyChanged(nameof(IsHistoryPlaybackRunning));
            NotifyHistoryToolbarState();
        }

        private void NotifyHistoryToolbarState()
        {
            if (_isQueuePlaybackRunning && !_isPaging && _historyPageError == null &&
                StatusText is HistoryPlayingStatus or HistoryPreparingStatus or "Paused" or "Playback interrupted")
                StatusText = CurrentHistoryStatus;
            _playbackOwnership.RefreshTransport();
            OnPropertyChanged(nameof(HistoryPlayIcon));
            OnPropertyChanged(nameof(HistoryPlayDescription));
            OnPropertyChanged(nameof(ShowHistoryPlayButton));
            OnPropertyChanged(nameof(ShowHistoryStopButton));
            RefreshCommandStates();
        }

        private int ActiveHistoryIndex => _activeCall == null ? -1 : Calls.IndexOf(_activeCall);
        private bool CanNavigateHistory => _historyAudioEnabled && !IsLoading && HasHistoryResults && OwnsHistoryPage(_historyOwnership);
        private bool CanGoHistoryPrevious => CanNavigateHistory &&
            (ActiveHistoryIndex < Calls.Count - 1 || _historyResults?.HasMore == true);
        private bool CanGoHistoryNext => CanNavigateHistory && ActiveHistoryIndex > 0;

        private CallItem? GetHistoryCard(int index) => index >= 0 && index < Calls.Count ? Calls[index] : null;

        private CallItem? AdjacentHistoryCard(CallItem anchor, int direction)
        {
            var index = Calls.IndexOf(anchor);
            return index < 0 ? null : GetHistoryCard(index + direction);
        }

        private HistorySelection? BeginHistorySelection(PlaybackOwnership.Lease lease, int stopRevision,
            HistoryNavigation navigation, CallItem? recording)
        {
            if (stopRevision != _historyStopRevision || !OwnsHistoryPage(lease) || !CanNavigateHistory ||
                _historyResults is not { } results)
                return null;

            var index = ActiveHistoryIndex;
            var target = navigation switch
            {
                HistoryNavigation.Recording => recording != null && Calls.Contains(recording) ? recording : null,
                HistoryNavigation.Play => !_isQueuePlaybackRunning ? GetHistoryCard(index >= 0 ? index : Calls.Count - 1) : null,
                HistoryNavigation.Previous => GetHistoryCard(index + 1),
                HistoryNavigation.Next => GetHistoryCard(index - 1),
                _ => null
            };
            var pageAnchor = navigation == HistoryNavigation.Previous && target == null && results.HasMore ? _activeCall : null;
            if (target == null && pageAnchor == null)
                return null;

            var request = _historySelectionRequests.Begin(manual: true, lease.Token);
            IDisposable? foreground = null;
            try
            {
#if ANDROID
                // Hold Android foreground eligibility from the user's action,
                // while audio preparation leaves the existing player alone.
                foreground = SystemMediaService.BeginAndroidStandalonePlayback();
#endif
                if (!_isQueuePlaybackRunning && !_isPaging)
                    StatusText = HistoryPreparingStatus;
                NotifyHistoryPlaybackState();
                return new(new(lease, results.Snapshot, request), target, pageAnchor,
                    pageAnchor == null ? null : ReadOlderHistoryPageAsync(), foreground);
            }
            catch
            {
                request.Dispose();
                foreground?.Dispose();
                throw;
            }
        }

        private async Task SelectHistoryRecordingAsync(HistoryNavigation navigation, CallItem? recording = null)
        {
            var stopRevision = Volatile.Read(ref _historyStopRevision);
            var lease = Volatile.Read(ref _historyOwnership);
            if (lease == null)
                return;
            var selection = await ReadHistoryUiAsync(() => BeginHistorySelection(lease, stopRevision, navigation, recording))
                .ConfigureAwait(false);
            if (selection == null)
                return;

            var preparation = selection.Playback;
            var token = preparation.Request.Token;
            PlaybackAudioLease? prepared = null;
            try
            {
                var target = selection.Target;
                if (selection.PendingPage is { } page)
                {
                    if (!await page.WaitAsync(token).ConfigureAwait(false))
                        return;
                    target = await ReadHistoryUiAsync(() =>
                    {
                        if (!OwnsHistoryPlayback(preparation))
                            return null;
                        var older = AdjacentHistoryCard(selection.PageAnchor!, 1);
                        if (older == null)
                            StatusText = "No older recording on this page.";
                        return older;
                    }).ConfigureAwait(false);
                }
                if (target == null)
                    return;

                prepared = await PrepareHistorySelectionAsync(preparation, target).ConfigureAwait(false);
                var traversal = await ReadHistoryUiAsync(() => CommitHistorySelection(preparation, target))
                    .ConfigureAwait(false);
                if (traversal != null)
                {
                    var first = prepared;
                    prepared = null;
                    await PlayHistoryQueueAsync(traversal, first).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                await PublishHistoryPlaybackAsync(preparation, () => ReportHistorySelectionFailure(ex)).ConfigureAwait(false);
            }
            finally
            {
                prepared?.Dispose();
                await RunOnMainThreadAsync(() =>
                {
                    var ownsPreparation = OwnsHistoryPlayback(preparation);
                    preparation.Request.Dispose();
                    selection.Foreground?.Dispose();
                    if (ownsPreparation)
                    {
                        if (StatusText == HistoryPreparingStatus)
                            StatusText = _historyPageError ?? HistoryResultStatus();
                        NotifyHistoryPlaybackState();
                    }
                }).ConfigureAwait(false);
            }
        }

        private HistoryTraversal? CommitHistorySelection(HistoryPlayback selection, CallItem target)
        {
            if (!OwnsHistoryPlayback(selection))
                return null;
            var index = Calls.IndexOf(target);
            if (index < 0)
                return null;

            // Preparation and authorization must succeed before retiring the
            // existing traversal, even when the target needs an older page.
            RequireHistoryRecordingAccess(selection.Snapshot, target);
            var recordings = ImmutableArray.CreateBuilder<CallItem>(index + 1);
            for (var position = index; position >= 0; position--)
                recordings.Add(Calls[position]);
            var prefetch = CaptureHistoryPrefetch(index);
#if ANDROID
            JoesScanner.Platforms.Android.Services.AndroidAudioEnvironment.RequestPlay();
#elif IOS
            JoesScanner.Platforms.iOS.Services.IosAudioEnvironment.RequestPlay();
#endif
            selection.Request.Dispose();
            var request = _historyPlaybackRequests.Begin(manual: true, selection.Lease.Token);
            if (_activeCall != null)
                _activeCall.IsPlaying = false;
            _historyPause = new();
            _historyNativeStarted = false;
            _isQueuePlaybackRunning = true;
            if (!_isPaging)
                StatusText = _historyPageError ?? CurrentHistoryStatus;
            NotifyHistoryPlaybackState();
            return new(new(selection.Lease, selection.Snapshot, request), recordings.MoveToImmutable(), prefetch);
        }

        private async Task<PlaybackAudioLease> PrepareHistorySelectionAsync(HistoryPlayback playback, CallItem call)
        {
            var token = playback.Request.Token;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            if (!await ReadHistoryUiAsync(() => OwnsHistoryPlayback(playback)).ConfigureAwait(false))
                throw new OperationCanceledException(token);

            var prepared = await AcquireHistoryRecordingAsync(playback.Snapshot, call, deadline.Token).ConfigureAwait(false);
            if (deadline.IsCancellationRequested)
            {
                prepared.Dispose();
                deadline.Token.ThrowIfCancellationRequested();
            }
            return prepared;
        }

        private async Task PlayHistoryQueueAsync(HistoryTraversal traversal, PlaybackAudioLease firstAudio)
        {
            var playback = traversal.Playback;
            var token = playback.Request.Token;
            var prefetch = traversal.OlderPrefetch;
            Action? onStarted = prefetch == null ? null : StartPrefetch;
            PlaybackAudioLease? prepared = firstAudio;
            try
            {
                // The display can reorder when archive pages arrive. Visit only
                // the cards captured at selection, including when a clip fails.
                foreach (var call in traversal.Recordings)
                {
                    token.ThrowIfCancellationRequested();
                    var audio = prepared;
                    prepared = null;
                    var outcome = await PlayHistoryRecordingAsync(playback, call, audio, onStarted).ConfigureAwait(false);
                    if (outcome is PlaybackOutcome.Canceled or PlaybackOutcome.Withheld)
                        break;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                await PublishHistoryPlaybackAsync(playback, () => ReportHistorySelectionFailure(ex)).ConfigureAwait(false);
            }
            finally
            {
                prepared?.Dispose();
                await RunOnMainThreadAsync(() =>
                {
                    try
                    {
                        if (OwnsHistoryPlayback(playback))
                            SetHistoryPlaybackStopped();
                    }
                    finally
                    {
                        playback.Request.Dispose();
                    }
                }).ConfigureAwait(false);
            }

            void StartPrefetch()
            {
                if (Interlocked.Exchange(ref prefetch, null) is { } page)
                    _ = PrefetchOlderHistoryPageAsync(playback, page);
            }
        }

        private async Task<PlaybackOutcome> PlayHistoryRecordingAsync(HistoryPlayback playback, CallItem call,
            PlaybackAudioLease? audio, Action? onStarted)
        {
            var owner = playback.Snapshot.Access.Operation;
            using var lifetime = playback.Snapshot.Access.Link(playback.Request.Token);
            var token = lifetime.Token;
            var completion = new PlaybackCompletion { Pause = _historyPause };
            completion.Bind(owner);
            completion.OnStarted(() =>
            {
                _ = PublishHistoryPlaybackAsync(playback, () =>
                {
                    if (!ReferenceEquals(_activeCall, call)) return;
                    _historyNativeStarted = true;
                    NotifyHistoryToolbarState();
                });
                onStarted?.Invoke();
            });
            Exception? failure = null;
            CallItem? previous = null;
            var published = false;
            try
            {
                var outcome = await PlaybackAttempt.RunAsync(async () =>
                {
                    audio ??= await PrepareHistorySelectionAsync(playback, call).ConfigureAwait(false);
                    var rate = await ReadHistoryUiAsync<double?>(() =>
                    {
                        if (!OwnsHistoryPlayback(playback) || !Calls.Contains(call))
                            return null;

                        RequireHistoryRecordingAccess(playback.Snapshot, call);
                        previous = _activeCall;
                        _activeCall = call;
                        _historyNativeStarted = false;
                        if (!_isPaging && _historyPageError == null) StatusText = CurrentHistoryStatus;
                        published = true;
                        call.IsPlaying = true;
                        OnPropertyChanged(nameof(ActiveCall));
                        ScrollToIndex(Calls.IndexOf(call), ScrollToPosition.Start);
                        RefreshCommandStates();
                        return GetPlaybackRate();
                    }).ConfigureAwait(false);
                    if (rate == null)
                        throw new OperationCanceledException(token);

                    await RunAuthorizedHistoryAudioAsync(playback.Snapshot, call, token, completion, authorizedToken =>
                        _playbackOwnership.RunNativeAsync(playback.Lease, authorizedToken, async nativeToken =>
                    {
                        RequireHistoryRecordingAccess(playback.Snapshot, call);
                        await PublishHistoryPlaybackAsync(playback, () =>
                            _playbackOwnership.SetHistoryRecording(playback.Lease, call)).ConfigureAwait(false);
                        nativeToken.ThrowIfCancellationRequested();
                        try
                        {
                            await _audioPlaybackService.PlayAsync(audio.Url, rate.Value, nativeToken, completion).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (!nativeToken.IsCancellationRequested && !completion.Confirmed &&
                            ex is not (OperationCanceledException or RecordingAccessException))
                        {
                            audio.Invalidate();
                            throw;
                        }
                    })).ConfigureAwait(false);
                }, token, ex => failure = ex, completion).ConfigureAwait(false);

                if (owner?.Token.IsCancellationRequested == true)
                    return PlaybackOutcome.Withheld;
                if (failure != null)
                {
                    await PublishHistoryPlaybackAsync(playback, () =>
                    {
                        if (published && ReferenceEquals(_activeCall, call))
                        {
                            call.IsPlaying = false;
                            _activeCall = previous;
                            OnPropertyChanged(nameof(ActiveCall));
                            RefreshCommandStates();
                        }
                        if (failure is RecordingAccessException or FirewallAuthenticationException)
                            StatusText = failure.Message;
                        else if (!_isPaging && _historyPageError == null)
                            StatusText = "Skipped an unavailable recording.";
                        AppLog.DebugWriteLine(() => $"History playback failed ({failure.GetType().Name}).");
                    }).ConfigureAwait(false);
                }
                return failure is RecordingAccessException or FirewallAuthenticationException ? PlaybackOutcome.Withheld : outcome;
            }
            finally
            {
                audio?.Dispose();
                await PublishHistoryPlaybackAsync(playback, () => call.IsPlaying = false).ConfigureAwait(false);
            }
        }

        private void ReportHistorySelectionFailure(Exception failure)
        {
            AppLog.DebugWriteLine(() => $"History recording could not be prepared ({failure.GetType().Name}).");
            StatusText = failure switch
            {
                RecordingAccessException or FirewallAuthenticationException => failure.Message,
                OperationCanceledException => "Recording preparation timed out. Try again.",
                _ => _isQueuePlaybackRunning ? "Recording unavailable. Playback continues." : "Recording unavailable. Try another."
            };
        }
    }
}
