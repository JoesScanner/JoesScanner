#if IOS
using System.Diagnostics;
using AVFoundation;
using CoreFoundation;
using CoreMedia;
using Foundation;
using JoesScanner.Platforms.iOS.Services;
using JoesScanner.Models;

namespace JoesScanner.Services;

public partial class AudioPlaybackService
{
    private readonly SemaphoreSlim _iosClipGate = new(1);
    private enum IosSegmentResult { Completed, Suspended, Stalled }

    private async Task PlayOnIosAsync(PreparedAudio prepared, double rate, CancellationToken token, PlaybackCompletion completion)
    {
        // A local source lets the player prepare and seek without holding audio
        // priority during network acquisition or AVPlayer stream buffering.
        AppLog.DebugWriteLine("iOS recording preparing.");
        try
        {
            var url = new Uri(prepared.Url, UriKind.Absolute);
            await _iosClipGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await MainThread.InvokeOnMainThreadAsync(() => PlayIosClipOnMainThreadAsync(prepared, url, rate, token, completion));
                AppLog.DebugWriteLine("iOS recording completed.");
            }
            finally
            {
                _iosClipGate.Release();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            AppLog.DebugWriteLine("iOS recording stopped.");
            throw;
        }
        catch (Exception ex)
        {
            AppLog.DebugWriteLine(() => $"iOS recording failed ({ex.GetType().Name}).");
            throw;
        }
    }

    private async Task PlayIosClipOnMainThreadAsync(PreparedAudio prepared, Uri url, double rate, CancellationToken token,
        PlaybackCompletion completion)
    {
        using var source = url.IsFile ? NSUrl.FromFilename(url.LocalPath) : NSUrl.FromString(url.AbsoluteUri);
        if (source == null)
            throw new InvalidOperationException("iOS could not open the recording source.");

        var recording = new IosRecordingState();
        var bookmark = new MobilePausePosition();
        using var intent = completion.Pause.Observe(bookmark.OnPauseChanged);
        var interrupted = false;
        while (!completion.Confirmed)
        {
            await completion.Pause.WaitAsync(token);
            await IosAudioEnvironment.WaitUntilPlayableAsync(token);
            completion.ValidateAccess(token);
            var generation = IosAudioEnvironment.MediaGeneration;
            using var item = new AVPlayerItem(source);
            using var player = new AVPlayer(item);
            using var observers = new IosPlayerObservers(player, item, completion, token);
            if (!await PrepareIosPlayerAsync(observers, generation, token))
                continue;

            var continuation = IosAudioEnvironment.TrackDuckingContinuation(
                () => !token.IsCancellationRequested && observers.OwnsPlayback(player));
            while (generation == IosAudioEnvironment.MediaGeneration && !observers.RestartIfInterrupted())
            {
                await completion.Pause.WaitAsync(token);
                await IosAudioEnvironment.WaitForReleaseAsync(token);
                await IosAudioEnvironment.WaitUntilPlayableAsync(token, observers.Terminal);
                if (observers.Finished.IsCompletedSuccessfully)
                    return;
                if (generation != IosAudioEnvironment.MediaGeneration || observers.RestartIfInterrupted())
                    break;
                if (observers.ProcessFailure())
                    break;

                if (interrupted)
                {
                    recording.Restart();
                    if (bookmark.ResumeSeconds is { } pausedAt) recording.Observe(pausedAt);
                    interrupted = false;
                }
                if (recording.SeekTarget(player.CurrentTime.Seconds) is { } seconds)
                {
                    var sought = await SeekForIosRecoveryAsync(player, seconds, token);
                    if (generation != IosAudioEnvironment.MediaGeneration)
                        break;
                    if (!sought || recording.SeekTarget(player.CurrentTime.Seconds) != null)
                    {
                        // A fresh item starts at zero even if the old player
                        // could not seek or report a useful position.
                        if (bookmark.ResumeSeconds.HasValue)
                            throw new IOException("Could not restore the paused recording position.");
                        recording.Restart();
                        break;
                    }
                    if (IosAudioEnvironment.IsBlocked)
                        continue;
                }

                if (completion.Pause.IsPaused) continue;
                completion.ValidateAccess(token);
                var selected = recording.SelectedMode(_settings.MobileAudio.Mode);
                var mode = recording.ModeForActivation(selected);
                var activationStarted = Stopwatch.GetTimestamp();
                var lease = continuation.StartClip(selected, mode, out var handoffOutputs);
                if (lease == 0)
                    continue;
                if (completion.Pause.IsPaused || observers.RestartIfInterrupted())
                {
                    IosAudioEnvironment.ReleaseClip(lease);
                    break;
                }
                recording.Activated(mode);

                var result = await PlayIosSegmentAsync(prepared, player, observers, recording, rate, generation, lease,
                    mode, activationStarted, continuation, handoffOutputs, token, bookmark);
                if (result == IosSegmentResult.Completed)
                    return;
                if (result == IosSegmentResult.Stalled)
                {
                    if (!recording.TryRecoverFromStall())
                        throw new TimeoutException("iOS audio stalled. Press Play to retry this recording.");
                    // Rebuild the player and seek from the last audible position.
                    // No session priority is held during the retry delay.
                    await Task.Delay(TimeSpan.FromSeconds(1), token);
                    break;
                }
            }
            if (observers.RestartIfInterrupted())
            {
                interrupted = true;
            }
        }
    }

    private static async Task<bool> SeekForIosRecoveryAsync(AVPlayer player, double seconds, CancellationToken token)
    {
        try
        {
            return await player.SeekAsync(CMTime.FromSeconds(seconds, 600)).WaitAsync(TimeSpan.FromSeconds(10), token);
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private static async Task<bool> PrepareIosPlayerAsync(IosPlayerObservers observers, int generation, CancellationToken token)
    {
        using var readyTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        readyTimeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            while (!observers.Ready.IsCompleted && !observers.Failure.IsCompleted &&
                   generation == IosAudioEnvironment.MediaGeneration)
            {
                await Task.WhenAny(observers.Ready, observers.Failure, IosAudioEnvironment.Changed)
                    .WaitAsync(readyTimeout.Token);
            }
        }
        catch (OperationCanceledException ex) when (readyTimeout.IsCancellationRequested && !token.IsCancellationRequested)
        {
            throw new TimeoutException("iOS audio preparation timed out.", ex);
        }

        return generation == IosAudioEnvironment.MediaGeneration && !observers.ProcessFailure();
    }

    private async Task<IosSegmentResult> PlayIosSegmentAsync(PreparedAudio prepared, AVPlayer player, IosPlayerObservers observers,
        IosRecordingState recording, double rate, int generation, long lease, MobileAudioMode mode, long activationStarted,
        IosDuckingContinuation continuation, IosHandoffOutputs? handoffOutputs, CancellationToken token, MobilePausePosition bookmark)
    {
        var route = IosAudioEnvironment.RouteGeneration;
        var suspended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var volumeCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task? volume = null;
        NSObject? timeObserver = null;
        bool stopped = false;
        bool playIssued = false;
        bool duckingWindowExpired = false;
        string stopReason = "failed";
        var handoff = handoffOutputs != null
            ? IosAudioEnvironment.ObserveDuckingHandoff(lease, handoffOutputs, player.CurrentTime.Seconds,
                () => !stopped && !token.IsCancellationRequested && observers.OwnsPlayback(player))
            : null;

        void StopSegment()
        {
            if (stopped)
                return;
            stopped = true;
            volumeCts.Cancel();
            try
            {
                if (generation == IosAudioEnvironment.MediaGeneration)
                {
                    if (playIssued)
                    {
                        recording.Observe(player.CurrentTime.Seconds);
                        bookmark.Observe(player.CurrentTime.Seconds);
                    }
                    player.Pause();
                }
            }
            finally
            {
                if (mode == MobileAudioMode.MixAndDuck)
                    recording.EndDuckedSegment(Stopwatch.GetElapsedTime(activationStarted), duckingWindowExpired);
                IosAudioEnvironment.ReleaseClip(lease);
            }
        }

        void OnAudioStateChanged()
        {
            if (observers.RestartIfInterrupted() || IosAudioEnvironment.IsBlocked || generation != IosAudioEnvironment.MediaGeneration ||
                route != IosAudioEnvironment.RouteGeneration)
            {
                stopReason = "audio session or route changed";
                try { StopSegment(); }
                finally { suspended.TrySetResult(); }
            }
        }

        void InspectNativePlayer()
        {
            if (observers.UserPaused || !playIssued || stopped || token.IsCancellationRequested ||
                observers.Finished.IsCompleted || observers.Failure.IsCompleted)
                return;

            var seconds = player.CurrentTime.Seconds;
            recording.Observe(seconds);
            var status = player.TimeControlStatus;
            var paused = status == AVPlayerTimeControlStatus.Paused;
            var duration = paused ? player.CurrentItem?.Duration.Seconds ?? 0 : 0;
            if (IosPlaybackProgress.ShouldReportNativePause(handoff, paused, status == AVPlayerTimeControlStatus.Playing,
                    seconds, duration, Stopwatch.GetElapsedTime(activationStarted)))
                IosAudioEnvironment.HandleUnreportedPause(lease);
        }

        using var transport = observers.Pause.Observe(paused =>
        {
            if (!paused || stopped) return;
            StopSegment();
            suspended.TrySetResult();
        });
        IosAudioEnvironment.PlaybackStateChanged += OnAudioStateChanged;
        IosAudioEnvironment.ReconcilePlayerState += InspectNativePlayer;
        try
        {
            token.ThrowIfCancellationRequested();
            if (observers.Finished.IsCompletedSuccessfully)
            {
                stopReason = "completed";
                return IosSegmentResult.Completed;
            }
            if (stopped || IosAudioEnvironment.IsBlocked)
            {
                stopReason = "audio session blocked";
                return IosSegmentResult.Suspended;
            }

            Task? duckingDeadline = null;
            if (mode == MobileAudioMode.MixAndDuck)
            {
                var remaining = recording.DuckingRemaining(Stopwatch.GetElapsedTime(activationStarted));
                if (remaining <= TimeSpan.Zero)
                {
                    duckingWindowExpired = true;
                    stopReason = "ducking window expired";
                    return IosSegmentResult.Suspended;
                }
                duckingDeadline = Task.Delay(remaining, volumeCts.Token);
            }

            using var rateObserver = player.AddObserver("timeControlStatus", NSKeyValueObservingOptions.New, _ =>
            {
                if (player.TimeControlStatus == AVPlayerTimeControlStatus.Playing)
                    observers.NotifyStarted(token);
                DispatchQueue.MainQueue.DispatchAsync(InspectNativePlayer);
            });
            timeObserver = player.AddPeriodicTimeObserver(CMTime.FromSeconds(0.25, 600), DispatchQueue.MainQueue, time =>
            {
                if (!stopped && !token.IsCancellationRequested && generation == IosAudioEnvironment.MediaGeneration)
                {
                    recording.Observe(time.Seconds);
                    bookmark.Observe(time.Seconds);
                }
            });
            var progress = new IosPlaybackProgress(player.CurrentTime.Seconds);
            var elapsed = Stopwatch.StartNew();
            playIssued = true;
            observers.Started();
            observers.ValidateAccess(token);
            player.PlayImmediatelyAtRate((float)rate);
            bookmark.Started();
            AppLog.DebugWriteLine(() => $"iOS recording segment started (lease={lease}, mode={mode}).");
            await _systemMediaService.SetClipPlaybackStateAsync(true, true, "IosClipStarted");
            if (prepared.StaticFilterEnabled || (prepared.ToneFilterEnabled && prepared.ToneDuckSegments.Count > 0))
                volume = ApplyDynamicVolumeAppleAsync(prepared, player, volumeCts.Token);

            var duration = TryGetAppleDurationMs(player) / 1000d;
            var limit = TimeSpan.FromSeconds(Math.Clamp((duration / rate * 2) + 120, 180, 10800));
            var terminal = duckingDeadline == null
                ? Task.WhenAny(observers.Terminal, suspended.Task)
                : Task.WhenAny(observers.Terminal, suspended.Task, duckingDeadline);
            while (!terminal.IsCompleted)
            {
                await Task.WhenAny(terminal, Task.Delay(250, volumeCts.Token));
                token.ThrowIfCancellationRequested();
                if (terminal.IsCompleted)
                    break;

                if (observers.UserPaused)
                {
                    StopSegment();
                    return IosSegmentResult.Suspended;
                }
                var seconds = player.CurrentTime.Seconds;
                recording.Observe(seconds);
                if (handoff?.NeedsSample == true)
                {
                    InspectNativePlayer();
                    if (stopped)
                        break;
                }
                var waiting = player.TimeControlStatus == AVPlayerTimeControlStatus.WaitingToPlayAtSpecifiedRate;
                if (progress.IsStalled(seconds, waiting, elapsed.Elapsed) &&
                    (handoff == null || handoff.AllowsStallRecovery(waiting, Stopwatch.GetElapsedTime(activationStarted))) &&
                    observers.TryRetireStalledItem())
                {
                    stopReason = "stalled";
                    return IosSegmentResult.Stalled;
                }
                if (elapsed.Elapsed >= limit)
                    throw new TimeoutException("iOS audio playback timed out.");
            }
            token.ThrowIfCancellationRequested();

            // Only AVPlayer's end-of-item notification advances the queue. An
            // interruption, route change or device reset leaves this item selected.
            if (observers.Finished.IsCompletedSuccessfully)
            {
                stopReason = "completed";
                return IosSegmentResult.Completed;
            }
            if (generation == IosAudioEnvironment.MediaGeneration)
                observers.ProcessFailure();
            if (!stopped && duckingDeadline?.IsCompletedSuccessfully == true)
            {
                // Pause and deactivate before continuing the same item in plain mix.
                duckingWindowExpired = true;
                stopReason = "ducking window expired";
                continuation.DuckingExpired(lease);
            }
            return IosSegmentResult.Suspended;
        }
        finally
        {
            IosAudioEnvironment.PlaybackStateChanged -= OnAudioStateChanged;
            IosAudioEnvironment.ReconcilePlayerState -= InspectNativePlayer;
            try { StopSegment(); }
            finally
            {
                AppLog.DebugWriteLine(() => $"iOS recording segment ended (lease={lease}, reason={(token.IsCancellationRequested ? "stopped" : stopReason)}).");
                if (timeObserver != null)
                {
                    player.RemoveTimeObserver(timeObserver);
                    timeObserver.Dispose();
                }
                await _systemMediaService.SetClipPlaybackStateAsync(false, true, "IosClipIdle");
                if (volume != null)
                    await volume;
            }
        }
    }

    private sealed class IosPlayerObservers : IDisposable
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<NSError?> _failure = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly MobileRecordingAttempt _attempt;
        private readonly PlaybackCompletion _completion;
        private readonly AVPlayer _player;
        private readonly AVPlayerItem _item;
        private int _restartRevision;
        private readonly IDisposable _status;
        private readonly NSObject _end;
        private readonly NSObject _failed;
        internal Task Ready => _ready.Task;
        internal Task Finished => _finished.Task;
        internal Task<NSError?> Failure => _failure.Task;
        internal Task Terminal { get; }

        internal IosPlayerObservers(AVPlayer player, AVPlayerItem item, PlaybackCompletion completion, CancellationToken token)
        {
            _player = player;
            _item = item;
            _completion = completion;
            _attempt = new(completion);
            Terminal = Task.WhenAny(Finished, Failure);
            var center = NSNotificationCenter.DefaultCenter;
            _end = center.AddObserver(AVPlayerItem.DidPlayToEndTimeNotification, _ => DispatchQueue.MainQueue.DispatchAsync(() =>
            {
                if (!RestartIfInterrupted() && _attempt.Confirm(token))
                    _finished.TrySetResult();
            }), item);
            _failed = center.AddObserver(AVPlayerItem.ItemFailedToPlayToEndTimeNotification, e =>
                Fail(e.UserInfo?[AVPlayerItem.ItemFailedToPlayToEndTimeErrorKey] as NSError ?? item.Error), item);
            _status = item.AddObserver("status", NSKeyValueObservingOptions.Initial | NSKeyValueObservingOptions.New, _ =>
            {
                if (item.Status == AVPlayerItemStatus.ReadyToPlay)
                    _ready.TrySetResult();
                else if (item.Status == AVPlayerItemStatus.Failed)
                    Fail(item.Error);
            });
        }

        internal bool OwnsPlayback(AVPlayer player) =>
            ReferenceEquals(player, _player) && player.CurrentItem?.Handle == _item.Handle &&
            _attempt.HasStarted && !_completion.IsFinished;

        internal void Started()
        {
            if (!_attempt.HasStarted)
                _restartRevision = IosAudioEnvironment.RecordingRestartRevision;
            _attempt.Start();
        }

        internal bool RestartIfInterrupted()
        {
            if (_restartRevision != IosAudioEnvironment.RecordingRestartRevision)
                _attempt.Interrupt();
            return _attempt.WasInterrupted;
        }

        internal PlaybackPause Pause => _completion.Pause;
        internal bool UserPaused => Pause.IsPaused;
        internal void ValidateAccess(CancellationToken token) => _completion.ValidateAccess(token);
        internal void NotifyStarted(CancellationToken token) => _completion.NotifyStarted(token);

        internal bool TryRetireStalledItem() => _attempt.Reject();

        private void Fail(NSError? error)
        {
            if (_attempt.Reject())
                _failure.TrySetResult(error);
        }

        internal bool ProcessFailure()
        {
            if (!Failure.IsCompletedSuccessfully)
                return false;

            var error = Failure.Result;
            if (error?.Code == (nint)(long)AVError.MediaServicesWereReset)
            {
                IosAudioEnvironment.HandleMediaServicesReset();
                return true;
            }
            throw new InvalidOperationException($"iOS audio playback failed ({error?.Code}).");
        }

        public void Dispose()
        {
            _attempt.Dispose();
            _status.Dispose();
            NSNotificationCenter.DefaultCenter.RemoveObserver(_end);
            NSNotificationCenter.DefaultCenter.RemoveObserver(_failed);
            _end.Dispose();
            _failed.Dispose();
        }
    }
}
#endif
