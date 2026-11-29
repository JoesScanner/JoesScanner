namespace JoesScanner.Services
{
    // Cross platform entry point. Platform partial implementations do the real work.
    public partial class SystemMediaService : ISystemMediaService
    {
        private readonly ISettingsService _settings;
        private readonly PlaybackOwnership _playbackOwnership;
        private bool _liveAudioEnabled;
        private Func<Task>? _onPlay;
        private Func<Task>? _onStop;
#if WINDOWS
        private Func<Task>? _onPause;
#endif
        private Func<Task>? _onNext;
        private Func<Task>? _onPrevious;

        public SystemMediaService(ISettingsService settings, PlaybackOwnership playbackOwnership)
        {
            _settings = settings;
            _playbackOwnership = playbackOwnership;
            playbackOwnership.MetadataChanged += RefreshOwnerMetadata;
            playbackOwnership.Changed += RefreshOwnerMetadata;
        }

        public void SetHandlers(Func<Task> onPlay, Func<Task> onStop, Func<Task> onPause, Func<Task>? onNext = null, Func<Task>? onPrevious = null)
        {
            Func<Task> Route(MediaCommand command, Func<Task> live)
            {
                return () =>
                {
                    var lease = _playbackOwnership.Current;
                    return MainThread.InvokeOnMainThreadAsync(() =>
                        !_playbackOwnership.IsCurrent(lease) ? Task.CompletedTask :
                        lease.IsLive ? live() : lease.Control?.Invoke(command) ?? Task.CompletedTask);
                };
            }
            onPlay = Route(MediaCommand.Play, onPlay);
            onPause = Route(MediaCommand.Pause, onPause);
            onStop = Route(MediaCommand.Stop, onStop);
            if (onNext != null) onNext = Route(MediaCommand.Next, onNext);
            if (onPrevious != null) onPrevious = Route(MediaCommand.Previous, onPrevious);
            _onPlay = onPlay;
            _onStop = onStop;
#if WINDOWS
            _onPause = onPause;
#endif
            _onNext = onNext;
            _onPrevious = onPrevious;

            PlatformSetHandlers(onPlay, onStop, onPause, onNext, onPrevious);
        }

        public Task StartSessionAsync(bool audioEnabled, long monitoringRunId)
        {
            _liveAudioEnabled = audioEnabled;
            return PlatformStartSessionAsync(audioEnabled, monitoringRunId);
        }

        public Task StopSessionAsync(long monitoringRunId)
        {
            return PlatformStopSessionAsync(monitoringRunId);
        }

        public void UpdateNowPlaying(string title, string subtitle, bool audioEnabled)
        {
            var meta = new NowPlayingMetadata
            {
                Title = title ?? string.Empty,
                Artist = subtitle ?? string.Empty
            };

            UpdateNowPlaying(meta, audioEnabled);
        }

        public void UpdateNowPlaying(NowPlayingMetadata metadata, bool audioEnabled)
        {
            var owner = _playbackOwnership.Live;
            if (owner == null) return;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (_playbackOwnership.IsCurrent(owner))
                    PlatformUpdateNowPlaying(metadata, audioEnabled);
            });
        }

        private void RefreshOwnerMetadata()
        {
            // Ownership and the History selection change on the UI dispatcher.
            var recording = _playbackOwnership.HistoryRecording;
            PlatformUpdateNowPlaying(recording == null ? new NowPlayingMetadata() :
                NowPlayingMetadata.FromRecording(recording, _settings), _liveAudioEnabled);
        }

        public Task RefreshAudioSessionAsync(bool audioEnabled, string reason)
        {
            _liveAudioEnabled = audioEnabled;
            return PlatformRefreshAudioSessionAsync(audioEnabled, reason ?? string.Empty);
        }

        public Task SetClipPlaybackStateAsync(bool isPlaying, bool audioEnabled, string reason)
        {
            // History can play while monitoring stays connected, but it
            // doesn't publish a clip through Live's remote command handlers.
            if (isPlaying && _playbackOwnership.Current.IsLive && !_playbackOwnership.CanPublishLivePlayback)
                return Task.CompletedTask;
            return PlatformSetClipPlaybackStateAsync(isPlaying, audioEnabled, reason ?? string.Empty);
        }


        public void Clear()
        {
            PlatformClear();
        }

        internal async Task InvokePlayAsync()
        {
            var handler = _onPlay;
            if (handler == null)
                return;

            try
            {
                await handler();
            }
            catch
            {
            }
        }

        internal async Task InvokeStopAsync()
        {
            var handler = _onStop;
            if (handler == null)
                return;

            try
            {
                await handler();
            }
            catch
            {
            }
        }

        internal async Task InvokeNextAsync()
        {
            var handler = _onNext;
            if (handler == null)
                return;

            try
            {
                await handler();
            }
            catch
            {
            }
        }

        internal async Task InvokePreviousAsync()
        {
            var handler = _onPrevious;
            if (handler == null)
                return;

            try
            {
                await handler();
            }
            catch
            {
            }
        }

        // Platform hooks
        private partial void PlatformSetHandlers(Func<Task> onPlay, Func<Task> onStop, Func<Task> onPause, Func<Task>? onNext, Func<Task>? onPrevious);
        private partial Task PlatformStartSessionAsync(bool audioEnabled, long monitoringRunId);
        private partial Task PlatformStopSessionAsync(long monitoringRunId);
        private partial void PlatformUpdateNowPlaying(NowPlayingMetadata metadata, bool audioEnabled);
        private partial Task PlatformRefreshAudioSessionAsync(bool audioEnabled, string reason);
        private partial Task PlatformSetClipPlaybackStateAsync(bool isPlaying, bool audioEnabled, string reason);

        private partial void PlatformClear();
    }
}
