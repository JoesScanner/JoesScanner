#if WINDOWS
using Windows.Foundation;
using Windows.Media;
using Windows.Media.Playback;

namespace JoesScanner.Services;

public partial class SystemMediaService
{
    // The command session outlives individual audio players, including silent intervals.
    private MediaPlayer? _transportPlayer;
    private MediaTransportState? _publishedTransport;
    private TypedEventHandler<SystemMediaTransportControls, SystemMediaTransportControlsButtonPressedEventArgs>? _buttonHandler;
    private NowPlayingMetadata _metadata = new();

    private partial void PlatformSetHandlers(Func<Task> onPlay, Func<Task> onStop, Func<Task> onPause,
        Func<Task>? onNext, Func<Task>? onPrevious)
    {
        _playbackOwnership.Changed -= RefreshWindowsTransport;
        _playbackOwnership.TransportChanged -= RefreshWindowsTransport;
        _playbackOwnership.Changed += RefreshWindowsTransport;
        _playbackOwnership.TransportChanged += RefreshWindowsTransport;
        RefreshWindowsTransport();
    }

    private void RefreshWindowsTransport()
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(RefreshWindowsTransport);
            return;
        }

        var state = _playbackOwnership.Transport;
        if (Equals(state, _publishedTransport)) return;
        try
        {
            _publishedTransport = null;
            if (_transportPlayer != null && _buttonHandler != null)
                _transportPlayer.SystemMediaTransportControls.ButtonPressed -= _buttonHandler;
            _buttonHandler = null;
            if (state == null)
            {
                CloseWindowsTransport();
                return;
            }

            if (_transportPlayer == null)
            {
                _transportPlayer = new MediaPlayer();
                _transportPlayer.CommandManager.IsEnabled = false;
            }
            var controls = _transportPlayer.SystemMediaTransportControls;
            var lease = _playbackOwnership.Current;
            _buttonHandler = (_, args) =>
            {
                var command = args.Button switch
                {
                    SystemMediaTransportControlsButton.Play => MediaCommand.Play,
                    SystemMediaTransportControlsButton.Pause => MediaCommand.Pause,
                    SystemMediaTransportControlsButton.Stop => MediaCommand.Stop,
                    SystemMediaTransportControlsButton.Previous => MediaCommand.Previous,
                    SystemMediaTransportControlsButton.Next => MediaCommand.Next,
                    _ => (MediaCommand?)null
                };
                if (command is { } action)
                    MainThread.BeginInvokeOnMainThread(async () =>
                    {
                        if (!ReferenceEquals(state, _publishedTransport) || !_playbackOwnership.IsCurrent(lease) ||
                            !state.CanDispatch(_playbackOwnership.Transport, action)) return;
                        try
                        {
                            switch (action)
                            {
                                case MediaCommand.Play: await InvokePlayAsync(); break;
                                case MediaCommand.Pause: if (_onPause != null) await _onPause(); break;
                                case MediaCommand.Stop: await InvokeStopAsync(); break;
                                case MediaCommand.Previous: await InvokePreviousAsync(); break;
                                case MediaCommand.Next: await InvokeNextAsync(); break;
                            }
                        }
                        catch (Exception ex) { AppLog.DebugWriteLine(() => $"Windows media command failed ({ex.GetType().Name})."); }
                    });
            };
            controls.ButtonPressed += _buttonHandler;
            controls.IsPlayEnabled = state.Play;
            controls.IsPauseEnabled = state.Pause;
            controls.IsStopEnabled = state.Stop;
            controls.IsPreviousEnabled = state.Previous;
            controls.IsNextEnabled = state.Next;
            controls.PlaybackStatus = state.Pause ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
            UpdateWindowsMetadata(controls);
            _publishedTransport = state;
            controls.IsEnabled = true;
        }
        catch (Exception ex)
        {
            CloseWindowsTransport();
            AppLog.DebugWriteLine(() => $"Windows system controls unavailable ({ex.GetType().Name}).");
        }
    }

    private void CloseWindowsTransport()
    {
        _publishedTransport = null;
        _metadata = new();
        _buttonHandler = null;
        if (_transportPlayer is not { } player) return;
        try { NativePlayerCleanup.Release(ref _transportPlayer, player, () => player.SystemMediaTransportControls.IsEnabled = false); }
        catch (Exception ex) { AppLog.DebugWriteLine(() => $"Windows control cleanup failed ({ex.GetType().Name})."); }
    }

    private void UpdateWindowsMetadata(SystemMediaTransportControls controls)
    {
        var display = controls.DisplayUpdater;
        display.Type = MediaPlaybackType.Music;
        display.MusicProperties.Title = string.IsNullOrWhiteSpace(_metadata.Title) ? "Joe's Scanner" : _metadata.Title;
        display.MusicProperties.Artist = _metadata.Artist ?? string.Empty;
        display.Update();
    }

    private partial void PlatformUpdateNowPlaying(NowPlayingMetadata metadata, bool audioEnabled) =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _metadata = metadata;
            if (_transportPlayer != null)
            {
                try { UpdateWindowsMetadata(_transportPlayer.SystemMediaTransportControls); }
                catch (Exception ex) { AppLog.DebugWriteLine(() => $"Windows metadata unavailable ({ex.GetType().Name})."); }
            }
        });

    private partial Task PlatformStartSessionAsync(bool audioEnabled, long monitoringRunId) => MainThread.InvokeOnMainThreadAsync(RefreshWindowsTransport);
    private partial Task PlatformStopSessionAsync(long monitoringRunId) => MainThread.InvokeOnMainThreadAsync(RefreshWindowsTransport);
    private partial Task PlatformRefreshAudioSessionAsync(bool audioEnabled, string reason) => Task.CompletedTask;
    private partial Task PlatformSetClipPlaybackStateAsync(bool isPlaying, bool audioEnabled, string reason) => Task.CompletedTask;
    private partial void PlatformClear() => MainThread.BeginInvokeOnMainThread(RefreshWindowsTransport);
}
#endif
