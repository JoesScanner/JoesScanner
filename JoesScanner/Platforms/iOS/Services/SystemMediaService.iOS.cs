#if IOS
using Foundation;
using JoesScanner.Models;
using JoesScanner.Platforms.iOS.Services;
using MediaPlayer;
using UIKit;

namespace JoesScanner.Services;

public partial class SystemMediaService
{
    private IDisposable? _iosMonitoringWatch;
    private readonly List<(MPRemoteCommand Command, NSObject Target)> _iosRemoteTargets = [];
    private NowPlayingMetadata _iosMetadata = new();
    private bool _iosPublished;
    private readonly MonitoringTransportOwnership _iosTransport = new();
    private long _iosMonitoringRunId;
    private MPMediaItemArtwork? _iosArtwork;

    private partial void PlatformSetHandlers(Func<Task> onPlay, Func<Task> onStop, Func<Task> onPause, Func<Task>? onNext, Func<Task>? onPrevious)
        => MainThread.BeginInvokeOnMainThread(() =>
        {
            var center = MPRemoteCommandCenter.Shared;
            foreach (var (command, target) in _iosRemoteTargets)
            {
                command.RemoveTarget(target);
                target.Dispose();
            }
            _iosRemoteTargets.Clear();

            Register(center.PlayCommand, InvokePlayAsync);
            Register(center.PauseCommand, onPause);
            Register(center.TogglePlayPauseCommand, () => _playbackOwnership.OffersPause ? onPause() : onPlay());
            Register(center.StopCommand, InvokeStopAsync, stopsMonitoring: true);
            if (onNext != null)
                Register(center.NextTrackCommand, InvokeNextAsync);
            if (onPrevious != null)
                Register(center.PreviousTrackCommand, InvokePreviousAsync);
            _playbackOwnership.TransportChanged -= RefreshIosTransport;
            _playbackOwnership.TransportChanged += RefreshIosTransport;
            SetRemoteCommands(false);
        });

    private void Register(MPRemoteCommand command, Func<Task> handler, bool stopsMonitoring = false)
    {
        var target = command.AddTarget(_ =>
        {
            var publication = _iosTransport.Capture();
            if (publication == null || (publication.RunId == 0 && _playbackOwnership.Current.IsLive))
                return MPRemoteCommandHandlerStatus.NoActionableNowPlayingItem;

            var owner = _playbackOwnership.Current;
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                if (_playbackOwnership.IsCurrent(owner) && (_iosTransport.CanDispatch(publication, _iosMonitoringRunId, stopsMonitoring) ||
                    (!owner.IsLive && ReferenceEquals(publication, _iosTransport.Capture()))))
                    await handler();
            });
            return MPRemoteCommandHandlerStatus.Success;
        });
        if (target != null)
            _iosRemoteTargets.Add((command, target));
    }

    private partial Task PlatformStartSessionAsync(bool audioEnabled, long monitoringRunId) =>
        MainThread.InvokeOnMainThreadAsync(() =>
        {
            _ = _settings.MobileAudio;
            _iosMonitoringWatch ??= IosAudioEnvironment.Watch(_settings, monitoring: true);
            _iosMonitoringRunId = monitoringRunId;
        });

    private partial Task PlatformStopSessionAsync(long monitoringRunId) => MainThread.InvokeOnMainThreadAsync(() =>
    {
        if (_iosMonitoringRunId != monitoringRunId)
            return;
        _iosMonitoringRunId = 0;
        _iosMonitoringWatch?.Dispose();
        _iosMonitoringWatch = null;
        _iosMetadata = new();
        ClearIosNowPlaying();
    });

    // Settings are snapshotted at the next activation boundary.
    private partial Task PlatformRefreshAudioSessionAsync(bool audioEnabled, string reason) => Task.CompletedTask;

    private partial void PlatformUpdateNowPlaying(NowPlayingMetadata metadata, bool audioEnabled)
    {
        _iosMetadata = metadata;
        if (_iosPublished && string.IsNullOrEmpty(metadata.Title))
            ClearIosNowPlaying();
    }

    private partial Task PlatformSetClipPlaybackStateAsync(bool isPlaying, bool audioEnabled, string reason)
        => MainThread.InvokeOnMainThreadAsync(() =>
        {
            if (_settings.MobileAudio.Mode != MobileAudioMode.Exclusive ||
                (!isPlaying && (!_iosPublished || !(_playbackOwnership.UserPaused || _playbackOwnership.OffersPause))) || (isPlaying && IosAudioEnvironment.ActiveMode != MobileAudioMode.Exclusive))
            {
                ClearIosNowPlaying();
                return;
            }

            if (_iosArtwork == null && UIImage.FromBundle("logo_button") is { } image)
                _iosArtwork = new MPMediaItemArtwork(image.Size, _ => image);

            var center = MPNowPlayingInfoCenter.DefaultCenter;
            center.NowPlaying = new MPNowPlayingInfo
            {
                Title = string.IsNullOrWhiteSpace(_iosMetadata.Title) ? "Joe's Scanner" : _iosMetadata.Title,
                Artist = _iosMetadata.Artist,
                AlbumTitle = _iosMetadata.Album,
                Composer = _iosMetadata.Composer,
                Genre = _iosMetadata.Genre,
                Artwork = _iosArtwork,
                PlaybackRate = isPlaying ? 1 : 0,
                IsLiveStream = false
            };
            _iosPublished = true;
            _iosTransport.Publish(_iosMonitoringRunId);
            SetRemoteCommands(_iosMonitoringWatch != null || !_playbackOwnership.Current.IsLive);
        });

    private void RefreshIosTransport()
    {
        if (_iosPublished)
            SetRemoteCommands(_iosMonitoringWatch != null || !_playbackOwnership.Current.IsLive);
    }

    private void SetRemoteCommands(bool enabled)
    {
        foreach (var (command, _) in _iosRemoteTargets)
            command.Enabled = enabled;
        if (enabled)
        {
            var center = MPRemoteCommandCenter.Shared;
            center.PlayCommand.Enabled = !_playbackOwnership.OffersPause;
            center.PauseCommand.Enabled = _playbackOwnership.OffersPause;
        }
    }

    private void ClearIosNowPlaying()
    {
        if (!_iosPublished)
            return;

        _iosPublished = false;
        _iosTransport.Clear();
        SetRemoteCommands(false);
        MPNowPlayingInfoCenter.DefaultCenter.NowPlaying = null!; // MediaPlayer clears metadata with nil.
    }

    private partial void PlatformClear() => MainThread.BeginInvokeOnMainThread(() =>
    {
        _iosMetadata = new();
        ClearIosNowPlaying();
    });
}
#endif
