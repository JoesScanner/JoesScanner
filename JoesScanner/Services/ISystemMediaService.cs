namespace JoesScanner.Services
{
    // System media integration surface (Bluetooth controls, lock screen controls, now playing info).
    // This is intentionally thin. Shared code provides handlers and metadata.
    public interface ISystemMediaService
    {
        // Called by the app to register the actions the OS can invoke.
        // Semantics for this app:
        // - Play = Connect
        // - Pause = Suspend playback; Stop = Disconnect
        // - Next and Previous = queue navigation
        void SetHandlers(
            Func<Task> onPlay,
            Func<Task> onStop, Func<Task> onPause,
            Func<Task>? onNext = null,
            Func<Task>? onPrevious = null);

        // Start any platform specific session or foreground component that should exist while connected.
        Task StartSessionAsync(bool audioEnabled, long monitoringRunId);

        // Stop and tear down platform specific session or foreground component.
        Task StopSessionAsync(long monitoringRunId);

        // Update the OS visible now playing card.
        void UpdateNowPlaying(string title, string subtitle, bool audioEnabled);

        // Update the OS visible now playing metadata (Bluetooth controls, lock screen, car UI).
        void UpdateNowPlaying(NowPlayingMetadata metadata, bool audioEnabled);

        // Reapply platform audio-session policy after setting changes or system events.
        Task RefreshAudioSessionAsync(bool audioEnabled, string reason);

        // Notify the platform media layer when a clip actually starts or stops playing.
        Task SetClipPlaybackStateAsync(bool isPlaying, bool audioEnabled, string reason);


        // Clear metadata and reset state.
        void Clear();
    }
}
