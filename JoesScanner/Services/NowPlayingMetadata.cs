namespace JoesScanner.Services
{
    // Snapshot of the fields that can appear in Bluetooth and lock screen media metadata.
    // Not all devices display all fields.
    public sealed class NowPlayingMetadata
    {
        internal static NowPlayingMetadata FromRecording(JoesScanner.Models.CallItem item, ISettingsService settings)
        {
            const string appName = "Joes Scanner";

            var artistToken = BluetoothLabelMapping.NormalizeToken(settings.BluetoothLabelArtist, BluetoothLabelMapping.TokenAppName);
            var titleToken = BluetoothLabelMapping.NormalizeToken(settings.BluetoothLabelTitle, BluetoothLabelMapping.TokenTranscription);
            var albumToken = BluetoothLabelMapping.NormalizeToken(settings.BluetoothLabelAlbum, BluetoothLabelMapping.TokenTalkgroup);
            var composerToken = BluetoothLabelMapping.NormalizeToken(settings.BluetoothLabelComposer, BluetoothLabelMapping.TokenSite);
            var genreToken = BluetoothLabelMapping.NormalizeToken(settings.BluetoothLabelGenre, BluetoothLabelMapping.TokenReceiver);

            return new NowPlayingMetadata
            {
                Artist = BluetoothLabelMapping.Resolve(item, artistToken, appName),
                Title = BluetoothLabelMapping.Resolve(item, titleToken, appName),
                Album = BluetoothLabelMapping.Resolve(item, albumToken, appName),
                Composer = BluetoothLabelMapping.Resolve(item, composerToken, appName),
                Genre = BluetoothLabelMapping.Resolve(item, genreToken, appName)
            };
        }

        public string Artist { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Album { get; set; } = string.Empty;
        public string Composer { get; set; } = string.Empty;
        public string Genre { get; set; } = string.Empty;
    }
}
