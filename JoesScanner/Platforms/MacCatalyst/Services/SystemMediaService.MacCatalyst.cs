#if MACCATALYST
namespace JoesScanner.Services
{
    // Minimal MacCatalyst implementation to satisfy the shared partial hooks.
    // If you later want Now Playing integration on macOS, we can add it here.
    public partial class SystemMediaService
    {
        private partial void PlatformSetHandlers(Func<Task> onPlay, Func<Task> onStop, Func<Task> onPause, Func<Task>? onNext, Func<Task>? onPrevious)
        {
        }

        private partial Task PlatformStartSessionAsync(bool audioEnabled, long monitoringRunId)
        {
            return Task.CompletedTask;
        }

        private partial Task PlatformStopSessionAsync(long monitoringRunId)
        {
            return Task.CompletedTask;
        }

        private partial void PlatformUpdateNowPlaying(NowPlayingMetadata metadata, bool audioEnabled)
        {
        }

        private partial Task PlatformRefreshAudioSessionAsync(bool audioEnabled, string reason)
        {
            return Task.CompletedTask;
        }

        private partial Task PlatformSetClipPlaybackStateAsync(bool isPlaying, bool audioEnabled, string reason)
        {
            return Task.CompletedTask;
        }

        private partial void PlatformClear()
        {
        }
    }
}
#endif
