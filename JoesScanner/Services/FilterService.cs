using System.Text.Json;
using JoesScanner.Helpers;
using JoesScanner.Models;

namespace JoesScanner.Services;

internal enum TrafficFilterState { Normal, Muted, Disabled }

internal readonly record struct TrafficFilterDecision(TrafficFilterState State)
{
    public bool IsMuted => State == TrafficFilterState.Muted;
    public bool CanPresent => State != TrafficFilterState.Disabled;
    public bool CanAlert => CanPresent;
    public bool CanAutoplay => State == TrafficFilterState.Normal;
    public bool CanPlay(bool explicitSelection) => explicitSelection ? CanPresent : CanAutoplay;
}

internal readonly record struct FilterCatalogRow(string Scope, string SystemKey, string GroupKey,
    string System, string Talkgroup, TrafficFilterDecision Decision, string Source);

internal sealed class FilterService
{
    internal static FilterService Instance { get; } = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Catalog> _catalogs = [];
    private readonly Dictionary<Guid, Scope> _recorders = [];
    private readonly Dictionary<string, Scope> _endpoints = new(StringComparer.Ordinal);
    private Scope _selected = new("", "", "");
    private readonly HashSet<Scope> _dirty = [];
    private bool _writing;
    public event EventHandler? RulesChanged;
    public event EventHandler? CatalogChanged;

    private sealed record Scope(string Profile, string Archive, string Rules);
    internal readonly record struct Key(string System, string Group);
    private sealed record Entry(string System, string Group, string SystemLabel, string GroupLabel, string Receiver, string Site,
        string? FavoriteSiteId = null, string? FavoriteSiteLabel = null, string? FavoriteReceiver = null);
    private sealed record Saved(FilterRuleStateRecord[] Rules, FilterRuleStateRecord[] Legacy);
    private sealed class Catalog
    {
        public HashSet<Entry> Entries { get; } = [];
        public Dictionary<Key, TrafficFilterState> Rules { get; } = [];
        public FilterRuleStateRecord[] Legacy = [];
        public Dictionary<Key, TrafficFilterState>? Migrated;
        public Dictionary<(string Parent, string Label), HashSet<string>> Ids { get; } = [];
        public Dictionary<(string System, string Label), HashSet<string>> SiteIds { get; } = [];
        public Func<CallCardMetadata, bool>? AutomaticFilter;
        public int Unmapped;
        public Dictionary<Key, TrafficFilterState>? ResolvedRules;
        public Dictionary<Key, TrafficFilterState> CurrentRules()
        {
            if (ResolvedRules != null) return ResolvedRules;
            var resolved = new Dictionary<Key, TrafficFilterState>();
            foreach (var pair in Rules) resolved[Resolve(pair.Key)] = pair.Value;
            // An explicit stable-ID edit takes precedence over an older label-only preference.
            foreach (var pair in Rules)
                if (pair.Key == Resolve(pair.Key)) resolved[pair.Key] = pair.Value;
            return ResolvedRules = resolved;
        }
        public bool Add(Entry row)
        {
            if (!Entries.Add(row)) return false;
            Index("", row.SystemLabel, row.System);
            Index(row.System, row.GroupLabel, row.Group);
            Index(Component(null, row.SystemLabel), row.GroupLabel, row.Group);
            if (row.FavoriteSiteId is { Length: > 0 } site && row.FavoriteSiteLabel is { Length: > 0 } siteLabel)
            {
                if (!SiteIds.TryGetValue((row.System, siteLabel), out var ids))
                    SiteIds[(row.System, siteLabel)] = ids = [];
                ids.Add(site);
            }
            AutomaticFilter = null;
            ResolvedRules = null;
            Migrated = null;
            return true;
        }
        private void Index(string parent, string name, string id)
        {
            var label = Component(null, name);
            if (label.Length == 0 || !id.StartsWith("id:", StringComparison.Ordinal)) return;
            if (!Ids.TryGetValue((parent, label), out var matches)) Ids[(parent, label)] = matches = [];
            matches.Add(id);
        }
        public string Resolve(string parent, string key) =>
            Ids.TryGetValue((parent, key), out var matches) && matches.Count == 1 ? matches.First() : key;
        public Key Resolve(Key key)
        {
            var system = Resolve("", key.System);
            return new(system, Resolve(system, key.Group));
        }
    }

    private static string Component(string? id, string? label) => FavoriteTalkgroupIdentity.Identity(id, label);
    private static string Endpoint(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsoluteUri.TrimEnd('/') : "";
    private Scope ForEndpoint(string? url)
    {
        var endpoint = Endpoint(url);
        var profile = ServerKeyHelper.Normalize(url);
        return _endpoints.GetValueOrDefault(endpoint) ?? new(profile, "unconfigured:" + endpoint, profile);
    }
    internal string ScopeKey(string? url) { lock (_gate) return ForEndpoint(url).Rules; }
    internal string LegacyProfileKey(string rulesKey)
    {
        lock (_gate) return _recorders.Values.FirstOrDefault(s => s.Rules == rulesKey)?.Profile ?? rulesKey;
    }
    internal void ConfigureRecorderScopes(IEnumerable<(Guid Id, string Endpoint, string Key)> scopes, string selected,
        IReadOnlyDictionary<Guid,string>? discoveryScopes = null, IReadOnlySet<Guid>? protectedRecorders = null)
    {
        lock (_gate)
        {
            _endpoints.Clear();
            _recorders.Clear();
            foreach (var item in scopes)
            {
                var archive = discoveryScopes == null ? item.Endpoint : discoveryScopes.GetValueOrDefault(item.Id) ?? "unavailable:" + item.Id;
                var scope = new Scope(item.Key, archive, protectedRecorders?.Contains(item.Id) == true ? item.Key + ":" + archive : item.Key);
                _endpoints[Endpoint(item.Endpoint)] = _recorders[item.Id] = scope;
            }
            _selected = ForEndpoint(selected);
        }
        Notify();
    }
    public void SetServerUrl(string url)
    {
        lock (_gate)
        {
            var scope = ForEndpoint(url);
            if (scope == _selected) return;
            _selected = scope;
        }
        Notify();
    }
    private void Notify() { RulesChanged?.Invoke(this, EventArgs.Empty); CatalogChanged?.Invoke(this, EventArgs.Empty); }
    private Scope? ForRecorder(Guid? id, string? endpoint) => id.HasValue ? _recorders.GetValueOrDefault(id.Value) :
        Endpoint(endpoint).Length != 0 ? ForEndpoint(endpoint) : null;
    private static T? Read<T>(string key)
    {
        var json = AppStateStore.GetString(key, "");
        return string.IsNullOrWhiteSpace(json) ? default : JsonSerializer.Deserialize<T>(json);
    }
    private Catalog Get(Scope scope)
    {
        if (_catalogs.TryGetValue(scope.Archive, out var catalog)) return catalog;
        catalog = new();
        foreach (var row in Read<Entry[]>("filter_catalog_v3::" + scope.Archive) ?? []) catalog.Add(row);
        var other = _catalogs.Values.FirstOrDefault(c => _ruleOwners.GetValueOrDefault(c) == scope.Rules);
        var saved = other == null ? Read<Saved>("filter_rules_v3::" + scope.Rules) : Snapshot(other);
        catalog.Legacy = saved?.Legacy ?? Read<FilterRuleStateRecord[]>("filter_state_v2::" + scope.Profile) ?? [];
        foreach (var rec in saved?.Rules ?? []) catalog.Rules[new(rec.SystemKey, rec.GroupKey)] = State(rec);
        _ruleOwners[catalog] = scope.Rules;
        return _catalogs[scope.Archive] = catalog;
    }
    private readonly Dictionary<Catalog,string> _ruleOwners = [];
    private static Saved Snapshot(Catalog c) => new(c.Rules.Select(pair => new FilterRuleStateRecord {
        Version = 3, SystemKey = pair.Key.System, GroupKey = pair.Key.Group,
        Level = pair.Key.Group.Length == 0 ? FilterLevel.System : FilterLevel.Talkgroup,
        IsMuted = pair.Value == TrafficFilterState.Muted, IsDisabled = pair.Value == TrafficFilterState.Disabled
    }).ToArray(), c.Legacy);
    private void QueueSave(Scope scope)
    {
        _dirty.Add(scope);
        if (_writing) return;
        _writing = true;
        _ = Task.Run(WriteCatalogs);
    }
    private void WriteCatalogs()
    {
        while (true)
        {
            Scope scope;
            Entry[] entries;
            lock (_gate)
            {
                if (_dirty.Count == 0) { _writing = false; return; }
                scope = _dirty.First();
                _dirty.Remove(scope);
                entries = Get(scope).Entries.ToArray();
            }
            try { AppStateStore.SetString("filter_catalog_v3::" + scope.Archive, JsonSerializer.Serialize(entries)); }
            catch (Exception ex) { AppLog.Add(() => $"Filter catalog write failed ({ex.GetType().Name})."); }
        }
    }
    private void SaveRules(Scope scope, Catalog catalog)
    {
        catalog.AutomaticFilter = null;
        catalog.ResolvedRules = null;
        var saved = Snapshot(catalog);
        AppStateStore.SetString("filter_rules_v3::" + scope.Rules, JsonSerializer.Serialize(saved));
        foreach (var other in _ruleOwners.Where(p => p.Value == scope.Rules && p.Key != catalog).Select(p => p.Key))
        {
            other.Rules.Clear();
            foreach (var pair in catalog.Rules) other.Rules.Add(pair.Key, pair.Value);
            other.Legacy = catalog.Legacy;
            other.AutomaticFilter = null;
            other.ResolvedRules = null;
            other.Migrated = null;
        }
    }
    private static Entry? Row(CallCardMetadata? m, string? receiver, string? site)
    {
        if (m == null) return null;
        var system = Component(m.SystemId, m.System);
        var group = Component(m.TalkgroupId, m.Talkgroup);
        if (group.Length == 0) return null;
        return new(system, group, m.System ?? m.SystemId ?? "", m.Talkgroup ?? m.TalkgroupId ?? "", receiver ?? "", site ?? "",
            string.IsNullOrWhiteSpace(m.SiteId) ? null : Component(m.SiteId, null),
            string.IsNullOrWhiteSpace(m.Site) ? null : Component(null, m.Site), Component(null, m.Receiver));
    }
    internal FavoriteTalkgroupIdentity ResolveFavorite(Guid recorder, FavoriteTalkgroupIdentity identity)
    {
        lock (_gate)
        {
            if (!_recorders.TryGetValue(recorder, out var scope) || identity.System.Length == 0)
                return identity;
            var catalog = Get(scope);
            var key = catalog.Resolve(new(identity.System, identity.Talkgroup));
            var site = identity.Site;
            if (catalog.SiteIds.TryGetValue((key.System, site), out var matches) && matches.Count == 1)
                site = matches.First();
            return identity with { System = key.System, Talkgroup = key.Group, Site = site };
        }
    }

    internal FavoriteTalkgroupIdentity? ResolveFavoriteAlias(Guid recorder, FavoriteTalkgroupIdentity identity)
    {
        if (identity.System.Length == 0 || identity.Talkgroup.Length == 0 ||
            !(identity.System.StartsWith("label:", StringComparison.Ordinal) ||
              identity.Site.StartsWith("label:", StringComparison.Ordinal) ||
              identity.Talkgroup.StartsWith("label:", StringComparison.Ordinal)))
            return null;

        lock (_gate)
        {
            if (!_recorders.TryGetValue(recorder, out var scope))
                return null;
            var resolved = ResolveFavorite(recorder, identity);
            if (resolved == identity || !resolved.System.StartsWith("id:", StringComparison.Ordinal) ||
                !resolved.Talkgroup.StartsWith("id:", StringComparison.Ordinal) ||
                (Get(scope).SiteIds.TryGetValue((resolved.System, identity.Site), out var sites) && sites.Count > 1))
                return null;

            // Require one actual recorder observation tying the aliases to the same
            // system, site, receiver and target. Independent label indexes alone
            // could otherwise join a site from one call to a target from another.
            bool witnessed = Get(scope).Entries.Any(row =>
                row.System == resolved.System && row.Group == resolved.Talkgroup &&
                (row.FavoriteReceiver ?? Component(null, row.Receiver)) == identity.Receiver &&
                (row.FavoriteSiteId ?? row.FavoriteSiteLabel ?? Component(null, row.Site)) == resolved.Site &&
                (identity.System == resolved.System || Component(null, row.SystemLabel) == identity.System) &&
                (identity.Site == resolved.Site || row.FavoriteSiteLabel == identity.Site) &&
                (identity.Talkgroup == resolved.Talkgroup || Component(null, row.GroupLabel) == identity.Talkgroup));
            return witnessed ? resolved : null;
        }
    }

    public void EnsureRulesForCall(CallItem call, string? expectedDiscoveryKey = null)
    {
        if (Row(call.CardMetadata, call.ReceiverName, call.SystemName) is not { } row) return;
        bool affects;
        lock (_gate)
        {
            if (ForRecorder(call.ServerId, call.RecordingServer) is not { } scope || expectedDiscoveryKey != null && scope.Archive != expectedDiscoveryKey) return;
            var c = Get(scope);
            if (!c.Add(row)) return;
            QueueSave(scope);
            affects = c.Legacy.Length > 0 || c.Rules.Count > 0;
        }
        if (affects) RulesChanged?.Invoke(this, EventArgs.Empty);
        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }
    public void SeedFromObservedTriples(IReadOnlyList<ObservedTriple> triples, string? expectedServerUrl = null,
        string? expectedDiscoveryKey = null, Func<Action,bool>? publish = null)
    {
        bool changed = false;
        void Apply()
        {
            lock (_gate)
            {
                if (expectedDiscoveryKey != null && expectedDiscoveryKey != _selected.Archive ||
                    expectedServerUrl != null && ForEndpoint(expectedServerUrl) != _selected) return;
                var c = Get(_selected);
                foreach (var t in triples)
                    if (Row(new() { SystemId = t.SystemId, System = t.SystemLabel, TalkgroupId = t.TalkgroupId, Talkgroup = t.TalkgroupLabel },
                        t.ReceiverLabel, t.SiteLabel) is { } row) changed |= c.Add(row);
                if (changed) QueueSave(_selected);
            }
        }
        if (publish == null) Apply(); else publish(Apply);
        if (changed) Notify();
    }

    private static TrafficFilterState State(FilterRuleStateRecord r) => r.IsDisabled ? TrafficFilterState.Disabled :
        r.IsMuted ? TrafficFilterState.Muted : TrafficFilterState.Normal;

    // Derive only agreed leaf settings. Re-evaluate the evidence when another receiver or system is discovered.
    private static Dictionary<Key,TrafficFilterState> Migrate(Catalog c)
    {
        if (c.Migrated != null) return c.Migrated;
        var mapped = new Dictionary<Key,TrafficFilterState>();
        c.Unmapped = c.Legacy.Length;
        if (c.Legacy.Length > 0)
        {
            static string Norm(string? value) => (value ?? "").Trim().ToUpperInvariant();
            // Only a recording with system and capture evidence can establish a legacy path.
            var paths = c.Entries.Where(row => row.System.Length > 0 && (row.Receiver.Length > 0 || row.Site.Length > 0))
                .ToLookup(r => (Norm(r.Receiver), Norm(r.Site), Norm(r.GroupLabel)));
            var rules = c.Legacy.ToLookup(r => (r.Level, Norm(r.Receiver), Norm(r.Site), Norm(r.Talkgroup)));
            var votes = new Dictionary<Key, List<FilterRuleStateRecord?>>();
            var systems = new Dictionary<FilterRuleStateRecord, HashSet<string>>();
            var unresolved = c.Legacy.ToHashSet();
            var used = new HashSet<FilterRuleStateRecord>();
            var ambiguous = new HashSet<FilterRuleStateRecord>();
            foreach (var path in paths)
            {
                var keys = path.Select(r => c.Resolve(new(r.System, r.Group))).Distinct().ToArray();
                var (rx, site, group) = path.Key;
                var candidates = rules[(FilterLevel.Talkgroup, rx, site, group)];
                if (!candidates.Any()) candidates = rules[(FilterLevel.Site, rx, site, "")];
                if (!candidates.Any()) candidates = rules[(FilterLevel.Receiver, rx, "", "")];
                var matches = candidates.ToArray();
                var rule = matches.Length == 1 ? matches[0] : null;
                foreach (var key in keys)
                {
                    if (rule != null)
                    {
                        if (!systems.TryGetValue(rule, out var set)) systems[rule] = set = [];
                        set.Add(key.System);
                        if (keys.Length != 1) ambiguous.Add(rule);
                    }
                    if (!votes.TryGetValue(key, out var list)) votes[key] = list = [];
                    list.Add(rule);
                }
            }
            foreach (var (key, list) in votes)
            {
                var first = list[0];
                var matches = list.OfType<FilterRuleStateRecord>().ToArray();
                if (first == null || matches.Length != list.Count || matches.Any(r =>
                    State(r) != State(first) || systems[r].Count != 1 || ambiguous.Contains(r)))
                    continue;
                mapped[key] = State(first);
                used.UnionWith(matches);
            }
            foreach (var (key, list) in votes)
                if (!mapped.ContainsKey(key)) used.ExceptWith(list.OfType<FilterRuleStateRecord>());
            unresolved.ExceptWith(used);
            c.Unmapped = unresolved.Count;
        }
        return c.Migrated = mapped;
    }

    private static (TrafficFilterDecision Decision, string Source) Decide(Catalog c, Key key)
    {
        var resolved = c.Resolve(key);
        if (c.CurrentRules().TryGetValue(resolved, out var state)) return (new(state), "Explicit");
        if (resolved.Group.Length != 0)
        {
            var parent = Decide(c,new(resolved.System,""));
            if (parent.Source == "Explicit") return (parent.Decision,"Inherited");
            if (Migrate(c).TryGetValue(resolved, out state)) return (new(state),"Migrated");
        }
        return (new(TrafficFilterState.Normal),"Default");
    }
    internal TrafficFilterDecision Evaluate(Guid? recorder, CallCardMetadata? m, string? endpoint = null)
    {
        if (m == null) return default;
        var key = new Key(Component(m.SystemId,m.System), Component(m.TalkgroupId,m.Talkgroup));
        if (key.System.Length == 0 && key.Group.Length == 0) return default;
        lock (_gate) return ForRecorder(recorder, endpoint) is { } scope ? Decide(Get(scope),key).Decision : default;
    }
    internal TrafficFilterDecision Evaluate(CallItem card) => Evaluate(card.ServerId, card.CardMetadata, card.RecordingServer);

    // Freeze the edit before the ordered SQLite operation waits for its connection.
    // A rapid Enable must not undo an earlier exclusion of an already-pending recording.
    internal Func<CallCardMetadata, bool> CaptureAutomaticFilter(Guid? recorder, string? endpoint = null)
    {
        lock (_gate)
        {
            if (ForRecorder(recorder, endpoint) is not { } scope) return _ => false;
            var c = Get(scope);
            if (c.AutomaticFilter != null) return c.AutomaticFilter;
            var rules = c.CurrentRules();
            var migrated = Migrate(c);
            if (rules.Count == 0 && migrated.Count == 0) return _ => false;
            var aliases = c.Ids.Where(p => p.Value.Count == 1).ToDictionary(p => p.Key, p => p.Value.First());
            return c.AutomaticFilter = m =>
            {
                var raw = Component(m.SystemId, m.System);
                var system = aliases.GetValueOrDefault(("", raw), raw);
                var group = Component(m.TalkgroupId, m.Talkgroup);
                var key = new Key(system, aliases.GetValueOrDefault((system, group), group));
                return rules.GetValueOrDefault(key, rules.GetValueOrDefault(new(system,""), migrated.GetValueOrDefault(key))) != TrafficFilterState.Normal;
            };
        }
    }

    public IReadOnlyList<FilterCatalogRow> GetCatalogSnapshot()
    {
        List<FilterCatalogRow> rows = [];
        lock (_gate)
        {
            var c = Get(_selected);
            foreach (var group in c.Entries.GroupBy(r => c.Resolve(new(r.System,r.Group))))
            {
                var row = group.Last();
                var d = Decide(c,group.Key);
                var systemLabel = row.SystemLabel.Length == 0 ? "Unspecified system" : row.SystemLabel;
                rows.Add(new(_selected.Archive, group.Key.System, group.Key.Group, systemLabel, row.GroupLabel, d.Decision, d.Source));
            }
            foreach (var row in rows.Where(r => r.SystemKey.Length > 0).DistinctBy(r => r.SystemKey).ToArray())
            {
                var d = Decide(c,new(row.SystemKey,""));
                rows.Add(new(row.Scope,row.SystemKey,"",row.System,"",d.Decision,d.Source));
            }
        }
        var systems = rows.Where(r => r.GroupKey.Length == 0).ToDictionary(r => r.SystemKey, r => r.System);
        return rows.OrderBy(r => systems.GetValueOrDefault(r.SystemKey, r.System),StringComparer.OrdinalIgnoreCase).ThenBy(r => r.SystemKey,StringComparer.Ordinal)
            .ThenBy(r => r.Talkgroup,StringComparer.OrdinalIgnoreCase).ThenBy(r => r.GroupKey,StringComparer.Ordinal).ToArray();
    }
    internal int UnmappedLegacyRules { get { lock (_gate) { var c = Get(_selected); Migrate(c); return c.Unmapped; } } }
    public List<FilterRuleStateRecord> GetActiveStateRecords()
    {
        lock (_gate) { var saved = Snapshot(Get(_selected)); return [..saved.Rules,..saved.Legacy]; }
    }
    public void ApplyStateRecords(IEnumerable<FilterRuleStateRecord> records, bool resetOthers)
    {
        lock (_gate)
        {
            var c = Get(_selected);
            var legacy = resetOthers ? new List<FilterRuleStateRecord>() : c.Legacy.ToList();
            if (resetOthers) c.Rules.Clear();
            foreach (var r in records)
            {
                if (r.Version == 3 && (r.SystemKey.Length > 0 || r.GroupKey.Length > 0)) c.Rules[new(r.SystemKey,r.GroupKey)] = State(r);
                else if (r.Version == 0)
                {
                    if (!resetOthers) legacy.RemoveAll(old => old.Level == r.Level &&
                        string.Equals(old.Receiver, r.Receiver, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(old.Site, r.Site, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(old.Talkgroup, r.Talkgroup, StringComparison.OrdinalIgnoreCase));
                    legacy.Add(r);
                }
            }
            c.Legacy = legacy.ToArray();
            c.Migrated = null;
            SaveRules(_selected,c);
        }
        Notify();
    }
    public void ToggleMute(FilterRule row) => Toggle(row,TrafficFilterState.Muted);
    public void ToggleDisable(FilterRule row) => Toggle(row,TrafficFilterState.Disabled);
    public void ClearRule(FilterRule row) => Toggle(row,TrafficFilterState.Normal);
    private void Toggle(FilterRule row, TrafficFilterState requested)
    {
        lock (_gate)
        {
            if (row.CatalogScope != _selected.Archive || (row.SystemKey.Length == 0 && row.GroupKey.Length == 0)) return;
            var c = Get(_selected);
            var key = new Key(row.SystemKey,row.GroupKey);
            c.Rules[key] = Decide(c,key).Decision.State == requested ? TrafficFilterState.Normal : requested;
            SaveRules(_selected,c);
        }
        Notify();
    }
}
