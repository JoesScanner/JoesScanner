#if ANDROID
using System;
using global::Android.App;
using global::Android.Content;
using global::Android.Graphics.Drawables;
using global::Android.Media;
using global::Android.Media.Session;
using global::Android.OS;
using JoesScanner.Services;

namespace JoesScanner.Platforms.Android.Services
{
    public static class AndroidMediaCenter
    {
        public const string NotificationChannelId = "joesscanner_playback";
        private const int StandaloneNotificationId = 41001;
        internal const string ExtraMonitoringRun = "app.joesscanner.media_run";
        internal static int NotificationIdForRun(long runId) =>
            runId == 0 ? StandaloneNotificationId : StandaloneNotificationId + 1 + (int)(runId & 0x3fffffff);

        private static MediaSession? _session;
        private static long _monitoringRunId;
        private static string _title = "Joe's Scanner";
        private static string _subtitle = "Disconnected";
        private static bool _isConnected;
        private static bool _isPlaying;

        private static Func<Task>? _onPlay;
        private static Func<Task>? _onPause;
        private static Func<Task>? _onStop;
        private static Func<Task>? _onNext;
        private static Func<Task>? _onPrevious;

        public static void SetHandlers(
            Func<Task> onPlay,
            Func<Task> onStop, Func<Task> onPause,
            Func<Task>? onNext = null,
            Func<Task>? onPrevious = null)
        {
            _onPlay = onPlay;
            _onStop = onStop;
            _onPause = onPause;
            _onNext = onNext;
            _onPrevious = onPrevious;
        }

        public static void EnsureInitialized(Context context)
        {
            if (_session != null)
                return;

            _session = new MediaSession(context, "JoesScannerMediaSession");
            _session.SetFlags(MediaSessionFlags.HandlesMediaButtons | MediaSessionFlags.HandlesTransportControls);
            _session.SetCallback(new SessionCallback(_monitoringRunId));
            _session.Active = true;

            EnsureChannel(context);
            SetPlaybackState(context, false);
        }

        internal static void BeginMonitoringRun(Context context, long runId)
        {
            Clear(context);
            _monitoringRunId = runId;
            _subtitle = runId > 0 ? "Starting monitoring" : "Recording";
        }

        internal static void EndMonitoringRun(Context context, long runId)
        {
            if (_monitoringRunId != runId)
                return;

            Clear(context);
            _monitoringRunId = 0;
        }

        public static void SetConnected(Context context, bool isConnected)
        {
            EnsureInitialized(context);

            _isConnected = isConnected;

            if (!_isConnected)
            {
                _isPlaying = false;
                _title = "Joe's Scanner";
                _subtitle = "Disconnected";
            }
            else
            {
                if (string.IsNullOrWhiteSpace(_subtitle) || _subtitle == "Disconnected")
                    _subtitle = "Connected";
            }

            UpdateNotification(context);
        }

        public static void UpdateNowPlaying(Context context, string title, string subtitle)
        {
            EnsureInitialized(context);

            _title = string.IsNullOrWhiteSpace(title) ? "Joe's Scanner" : title;
            _subtitle = string.IsNullOrWhiteSpace(subtitle)
                ? (_isConnected ? "Connected" : "Disconnected")
                : subtitle;

            var meta = new NowPlayingMetadata
            {
                Title = _title,
                Artist = _subtitle
            };

            UpdateNowPlaying(context, meta);
        }

        public static void UpdateNowPlaying(Context context, NowPlayingMetadata metadata)
        {
            EnsureInitialized(context);

            metadata ??= new NowPlayingMetadata();

            _title = string.IsNullOrWhiteSpace(metadata.Title) ? "Joe's Scanner" : metadata.Title;
            _subtitle = string.IsNullOrWhiteSpace(metadata.Artist)
                ? (_isConnected ? "Connected" : "Disconnected")
                : metadata.Artist;

            try
            {
                var meta = new MediaMetadata.Builder();
                meta.PutString(MediaMetadata.MetadataKeyTitle, _title);
                meta.PutString(MediaMetadata.MetadataKeyArtist, _subtitle);
                if (!string.IsNullOrWhiteSpace(metadata.Album))
                    meta.PutString(MediaMetadata.MetadataKeyAlbum, metadata.Album);

                if (!string.IsNullOrWhiteSpace(metadata.Composer))
                    meta.PutString(MediaMetadata.MetadataKeyComposer, metadata.Composer);

                if (!string.IsNullOrWhiteSpace(metadata.Genre))
                    meta.PutString(MediaMetadata.MetadataKeyGenre, metadata.Genre);

                _session?.SetMetadata(meta.Build());
            }
            catch
            {
            }

            UpdateNotification(context);
        }

        public static void SetPlaybackState(Context context, bool isPlaying)
        {
            EnsureInitialized(context);

            _isPlaying = isPlaying;

            var state = isPlaying ? PlaybackStateCode.Playing
                : (_isConnected || _monitoringRunId < 0) ? PlaybackStateCode.Paused : PlaybackStateCode.Stopped;

            var actions =
                PlaybackState.ActionPlay |
                PlaybackState.ActionStop | PlaybackState.ActionPause |
                PlaybackState.ActionPlayPause;

            if (_isConnected || _monitoringRunId < 0)
                actions |= PlaybackState.ActionSkipToNext | PlaybackState.ActionSkipToPrevious;

            var psBuilder = new PlaybackState.Builder();
            psBuilder.SetState(state, PlaybackState.PlaybackPositionUnknown, 1.0f);
            psBuilder.SetActions(actions);
            var ps = psBuilder.Build();
            _session?.SetPlaybackState(ps);

            UpdateNotification(context);
        }

        internal static void HandleAction(long runId, string? action)
        {
            if (runId != _monitoringRunId || (runId == 0 ? _session == null : !SystemMediaService.AndroidForeground.IsCurrent(runId)))
                return;

            try
            {
                switch (action)
                {
                    case MediaActionReceiver.ActionPlay:
                        _ = _onPlay?.Invoke();
                        break;

                    case MediaActionReceiver.ActionPause:
                        _ = _onPause?.Invoke();
                        break;
                    case MediaActionReceiver.ActionStop:
                        _ = _onStop?.Invoke();
                        break;

                    case MediaActionReceiver.ActionNext:
                        _ = _onNext?.Invoke();
                        break;

                    case MediaActionReceiver.ActionPrevious:
                        _ = _onPrevious?.Invoke();
                        break;
                }
            }
            catch
            {
            }
        }

        public static Notification BuildNotification(Context context)
        {
            EnsureInitialized(context);

            var packageName = context.PackageName;
            if (string.IsNullOrWhiteSpace(packageName))
                packageName = context.ApplicationContext?.PackageName ?? string.Empty;

            Intent? openIntent = null;
            if (!string.IsNullOrWhiteSpace(packageName))
                openIntent = context.PackageManager?.GetLaunchIntentForPackage(packageName);

            PendingIntent? contentPending = null;

            if (openIntent != null)
            {
                openIntent.AddFlags(ActivityFlags.SingleTop);
                contentPending = PendingIntent.GetActivity(
                    context,
                    0,
                    openIntent,
                    GetPendingIntentFlags());
            }

            var playPending = BuildActionPendingIntent(context, _isPlaying ? MediaActionReceiver.ActionPause : MediaActionReceiver.ActionPlay, 1);
            var stopPending = BuildActionPendingIntent(context, MediaActionReceiver.ActionStop, 2);
            var nextPending = BuildActionPendingIntent(context, MediaActionReceiver.ActionNext, 3);
            var prevPending = BuildActionPendingIntent(context, MediaActionReceiver.ActionPrevious, 4);

            Notification.Builder builder;

            if (OperatingSystem.IsAndroidVersionAtLeast(26))
                builder = new Notification.Builder(context, NotificationChannelId);
            else
                builder = new Notification.Builder(context);

            builder
                .SetSmallIcon(global::Android.Resource.Drawable.IcMediaPlay)
                .SetContentTitle(_title)
                .SetContentText(_subtitle)
                .SetOnlyAlertOnce(true)
                .SetOngoing(_isConnected || _monitoringRunId != 0);

            if (contentPending != null)
                builder.SetContentIntent(contentPending);

            var playLabel = new global::Java.Lang.String(_isPlaying ? "Pause" : "Play");
var stopLabel = new global::Java.Lang.String("Stop");
var prevLabel = new global::Java.Lang.String("Prev");
var nextLabel = new global::Java.Lang.String("Next");

if (OperatingSystem.IsAndroidVersionAtLeast(23))
{
    var playIcon = Icon.CreateWithResource(context, _isPlaying ? global::Android.Resource.Drawable.IcMediaPause : global::Android.Resource.Drawable.IcMediaPlay);
    var stopIcon = Icon.CreateWithResource(context, global::Android.Resource.Drawable.IcDelete);
    var prevIcon = Icon.CreateWithResource(context, global::Android.Resource.Drawable.IcMediaPrevious);
    var nextIcon = Icon.CreateWithResource(context, global::Android.Resource.Drawable.IcMediaNext);

    builder.AddAction(new Notification.Action.Builder(playIcon, playLabel, playPending).Build());
    builder.AddAction(new Notification.Action.Builder(stopIcon, stopLabel, stopPending).Build());

    if (_isConnected || _monitoringRunId < 0)
    {
        builder.AddAction(new Notification.Action.Builder(prevIcon, prevLabel, prevPending).Build());
        builder.AddAction(new Notification.Action.Builder(nextIcon, nextLabel, nextPending).Build());
    }
}
else
{
    // Pre-23 devices do not support Icon-based actions.
    builder.AddAction(new Notification.Action.Builder(_isPlaying ? global::Android.Resource.Drawable.IcMediaPause : global::Android.Resource.Drawable.IcMediaPlay, playLabel, playPending).Build());
    builder.AddAction(new Notification.Action.Builder(global::Android.Resource.Drawable.IcDelete, stopLabel, stopPending).Build());

    if (_isConnected || _monitoringRunId < 0)
    {
        builder.AddAction(new Notification.Action.Builder(global::Android.Resource.Drawable.IcMediaPrevious, prevLabel, prevPending).Build());
        builder.AddAction(new Notification.Action.Builder(global::Android.Resource.Drawable.IcMediaNext, nextLabel, nextPending).Build());
    }
}

var style = new Notification.MediaStyle();
if (_session != null)
    style.SetMediaSession(_session.SessionToken);

style.SetShowActionsInCompactView(0, 1);
            builder.SetStyle(style);

            return builder.Build();
        }

        public static void UpdateNotification(Context context)
        {
            // The foreground service publishes the first notification on promotion.
            if (_monitoringRunId != 0 && !SystemMediaService.AndroidForeground.CanUpdateNotification(_monitoringRunId))
                return;
            EnsureInitialized(context);

            var nm = (NotificationManager?)context.GetSystemService(Context.NotificationService);
            if (nm == null)
                return;

            nm.Notify(NotificationIdForRun(_monitoringRunId), BuildNotification(context));
        }

        public static void Clear(Context context)
        {
            _isConnected = false;
            _isPlaying = false;
            _title = "Joe's Scanner";
            _subtitle = "Disconnected";
            var nm = (NotificationManager?)context.GetSystemService(Context.NotificationService);
            nm?.Cancel(NotificationIdForRun(_monitoringRunId));

            if (_session != null)
            {
                try
                {
                    _session.Active = false;
                    _session.Release();
                }
                catch
                {
                }
                _session = null;
            }
        }

        
private static PendingIntentFlags GetPendingIntentFlags()
{
    var flags = PendingIntentFlags.UpdateCurrent;
    if (OperatingSystem.IsAndroidVersionAtLeast(23))
        flags |= PendingIntentFlags.Immutable;
    return flags;
}

private static void EnsureChannel(Context context)
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(26))
                return;

            var nm = (NotificationManager?)context.GetSystemService(Context.NotificationService);
            if (nm == null)
                return;

            var existing = nm.GetNotificationChannel(NotificationChannelId);
            if (existing != null)
                return;

            var channel = new NotificationChannel(
                NotificationChannelId,
                "Joe's Scanner Playback",
                NotificationImportance.Low);

            channel.Description = "Playback controls and now playing information";
            nm.CreateNotificationChannel(channel);
        }

        private static PendingIntent BuildActionPendingIntent(Context context, string action, int requestCode)
        {
            var intent = new Intent(context, typeof(MediaActionReceiver));
            intent.SetAction(action);
            // Extras alone do not distinguish PendingIntents. Bind the identity
            // as well as the payload to the run which published this notification.
            intent.SetData(global::Android.Net.Uri.Parse($"joesscanner://monitoring/{_monitoringRunId}"));
            intent.PutExtra(ExtraMonitoringRun, _monitoringRunId);

            return PendingIntent.GetBroadcast(
                context,
                requestCode,
                intent,
                GetPendingIntentFlags())!;
        }

        private sealed class SessionCallback(long runId) : MediaSession.Callback
        {
            public override void OnPlay()
            {
                HandleAction(runId, MediaActionReceiver.ActionPlay);
            }

            public override void OnStop()
            {
                HandleAction(runId, MediaActionReceiver.ActionStop);
            }

            public override void OnPause()
            {
                HandleAction(runId, MediaActionReceiver.ActionPause);
            }

            public override void OnSkipToNext()
            {
                HandleAction(runId, MediaActionReceiver.ActionNext);
            }

            public override void OnSkipToPrevious()
            {
                HandleAction(runId, MediaActionReceiver.ActionPrevious);
            }
        }
    }
}
#endif
