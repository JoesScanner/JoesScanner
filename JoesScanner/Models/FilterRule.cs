namespace JoesScanner.Models
{
    public enum FilterLevel
    {
        Receiver,
        Site,
        Talkgroup,
        System
    }

    // Represents a single filter row (Receiver, Site, or Talkgroup).
    // Level determines how the rule is applied.
    public class FilterRule : BindableObject
    {
        internal string SystemKey { get; init; } = "";
        internal string GroupKey { get; init; } = "";
        internal string CatalogScope { get; init; } = "";
        public string SystemLabel { get; init; } = "";
        public string StateDescription { get; set; } = "";
        internal void UpdateState(bool muted, bool disabled, string description)
        {
            IsMuted = muted;
            IsDisabled = disabled;
            if (StateDescription == description) return;
            StateDescription = description;
            OnPropertyChanged(nameof(StateDescription));
        }

        private FilterLevel _level;
        private string _receiver = string.Empty;
        private string _site = string.Empty;
        private string _talkgroup = string.Empty;
        private bool _isMuted;
        private bool _isDisabled;
        private DateTime _lastSeenUtc;

        // Filter level that determines if the rule applies at receiver, site, or talkgroup level.
        public FilterLevel Level
        {
            get => _level;
            set
            {
                if (_level == value)
                    return;

                _level = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayKey));
            }
        }

        // Receiver label used for matching, for example VoiceReceiver or Source.
        public string Receiver
        {
            get => _receiver;
            set
            {
                var v = value ?? string.Empty;
                if (_receiver == v)
                    return;

                _receiver = v;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayKey));
            }
        }

        // Site or system name used for matching.
        public string Site
        {
            get => _site;
            set
            {
                var v = value ?? string.Empty;
                if (_site == v)
                    return;

                _site = v;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayKey));
            }
        }

        // Talkgroup label or ID used for matching.
        public string Talkgroup
        {
            get => _talkgroup;
            set
            {
                var v = value ?? string.Empty;
                if (_talkgroup == v)
                    return;

                _talkgroup = v;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayKey));
            }
        }

        // When true, audio for calls matching this rule is muted but calls may still be displayed.
        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                if (_isMuted == value)
                    return;

                _isMuted = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(MuteButtonText));
                OnPropertyChanged(nameof(MuteButtonBackgroundColor));
                OnPropertyChanged(nameof(MuteButtonBorderColor));
                OnPropertyChanged(nameof(MuteButtonTextColor));
            }
        }

        // When true, calls that match this rule are neither shown nor heard.
        public bool IsDisabled
        {
            get => _isDisabled;
            set
            {
                if (_isDisabled == value)
                    return;

                _isDisabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisableButtonText));
                OnPropertyChanged(nameof(DisableButtonBackgroundColor));
                OnPropertyChanged(nameof(DisableButtonBorderColor));
                OnPropertyChanged(nameof(DisableButtonTextColor));
            }
        }


        public string MuteButtonText => IsMuted ? "Unmute" : "Mute";

        public string MuteButtonBackgroundColor => IsMuted ? "#1d4ed8" : "White";

        public string MuteButtonBorderColor => IsMuted ? "#93c5fd" : "#cbd5e1";

        public string MuteButtonTextColor => IsMuted ? "White" : "Black";

        public string DisableButtonText => IsDisabled ? "Enable" : "Disable";

        public string DisableButtonBackgroundColor => IsDisabled ? "#dc2626" : "White";

        public string DisableButtonBorderColor => IsDisabled ? "#fca5a5" : "#cbd5e1";

        public string DisableButtonTextColor => IsDisabled ? "White" : "Black";

        // Last time this rule matched traffic, stored as UTC.
        // Used for informational purposes and potential future cleanup.
        public DateTime LastSeenUtc
        {
            get => _lastSeenUtc;
            set
            {
                if (_lastSeenUtc == value)
                    return;

                _lastSeenUtc = value;
                OnPropertyChanged();
            }
        }

        // Display text for the filters table:
        //   Receiver
        //   Receiver > Site
        //   Receiver > Site > Talkgroup
        private static string WithId(string label, string key) =>
            key.StartsWith("id:", StringComparison.Ordinal) && !key.AsSpan(3).Equals(label, StringComparison.OrdinalIgnoreCase)
                ? $"{label} ({key[3..]})" : label;

        private string DisplayTalkgroup()
        {
            if (!GroupKey.StartsWith("id:", StringComparison.Ordinal))
                return Talkgroup;

            var id = GroupKey[3..];
            if (id.Length == 0 || !id.Split('|').All(part => part.Length > 0 && part.All(char.IsAsciiDigit)))
                return Talkgroup;

            var suffix = $" ({id})";
            return Talkgroup.Length > suffix.Length && Talkgroup.EndsWith(suffix, StringComparison.Ordinal)
                ? Talkgroup[..^suffix.Length] : Talkgroup;
        }

        public string DisplayKey
        {
            get
            {
                if (SystemKey.Length != 0)
                {
                    var system = WithId(SystemLabel, SystemKey);
                    return Level == FilterLevel.System ? system : $"{system} › {DisplayTalkgroup()}";
                }
                return Level switch
                {
                    FilterLevel.Receiver => Receiver,
                    FilterLevel.Site => string.IsNullOrWhiteSpace(Receiver)
                        ? Site
                        : $"{Receiver} > {Site}",
                    FilterLevel.Talkgroup => $"{Receiver} > {Site} > {Talkgroup}",
                    _ => Receiver
                };
            }
        }
    }
}
