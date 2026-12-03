using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using JoesScanner.Helpers;

namespace JoesScanner.Services;

// Syncs observed Receiver/Site/Talkgroup associations to/from the WordPress Auth API.
// Always enabled (no rate limiting). Identity is still required by the server (device_id and/or session_token).
public sealed class AuthObservedTriplesSyncService : IAuthObservedTriplesSyncService, IDisposable
{

    private readonly ISettingsService _settings;
    private readonly IDatabasePathProvider _dbPathProvider;
    private readonly HttpClient _httpClient;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public AuthObservedTriplesSyncService(ISettingsService settings, IDatabasePathProvider dbPathProvider, HttpClient httpClient)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _dbPathProvider = dbPathProvider ?? throw new ArgumentNullException(nameof(dbPathProvider));
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));

        _httpClient.Timeout = TimeSpan.FromSeconds(10);
    }

    public void Dispose()
    {
        // HttpClient lifetime managed by DI.
    }


    private static string TelemetryQueryString(ISettingsService settings, string sessionToken)
    {
        var appVersion = AppInfo.Current.VersionString ?? string.Empty;
        var appBuild = AppInfo.Current.BuildString ?? string.Empty;
        var platform = DeviceInfo.Platform.ToString();
        var type = DeviceInfo.Idiom.ToString();
        var model = DeviceInfoHelper.CombineManufacturerAndModel(DeviceInfo.Manufacturer, DeviceInfo.Model);
        var osVersion = DeviceInfo.VersionString ?? string.Empty;

        var deviceId = settings.DeviceInstallId ?? string.Empty;

        var pairs = new List<(string k, string v)>
        {
            ("device_platform", platform),
            ("device_type", type),
            ("device_model", model),
            ("app_version", appVersion),
            ("app_build", appBuild),
            ("os_version", osVersion),
            ("device_id", deviceId),
            ("session_token", sessionToken)
        };

        var sb = new StringBuilder();
        for (var i = 0; i < pairs.Count; i++)
        {
            var (k, v) = pairs[i];
            if (i > 0) sb.Append('&');
            sb.Append(Uri.EscapeDataString(k));
            sb.Append('=');
            sb.Append(Uri.EscapeDataString(v ?? string.Empty));
        }
        return sb.ToString();
    }

    private static string GetLastReportUtcKey(string serverKey) => "observed_report_last_utc|" + (serverKey ?? string.Empty);
    private static string GetLastCutoffUtcKey(string serverKey) => "observed_report_cutoff_utc|" + (serverKey ?? string.Empty);

    private static string CanonicalizeIdentityPart(string? primary, string? fallback)
    {
        var value = string.IsNullOrWhiteSpace(primary) ? fallback : primary;
        value = (value ?? string.Empty).Trim();
        if (value.Length == 0)
            return string.Empty;

        return string.Join(" ", value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
    }

    public async Task<IReadOnlyList<ObservedTriple>?> TryFetchSeedAsync(HistoryRecorderAccess access, CancellationToken cancellationToken)
    {
        if (!access.AllowsSharedCatalog || access.Retired)
            return null;
        var serverKey = access.Recorder.Endpoint;
        using var owner = access.Link(cancellationToken);
        using var network = CancellationTokenSource.CreateLinkedTokenSource(owner.Token, PrivacyNetworkPolicy.For(_settings).Generation);
        cancellationToken = network.Token;
        if (cancellationToken.IsCancellationRequested || string.IsNullOrWhiteSpace(serverKey))
            return null;

        try
        {
            var session = WordPressSession.Capture(_settings);
            var baseUri = session.Endpoint("observed-triples-v2");
            var qs = TelemetryQueryString(_settings, session.Token);
            var full = baseUri + "?server_key=" + Uri.EscapeDataString(serverKey) + "&limit=5000&" + qs;

            AppLog.Add(() => $"AuthObserved: seed GET start. server={serverKey}");

            if (access.Retired || !session.IsCurrent)

                return null;

            using var resp = await _httpClient.GetAsync(full, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                AppLog.Add(() => $"AuthObserved: seed GET failed. status={(int)resp.StatusCode}");
                return null;
            }

            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (access.Retired || !session.IsCurrent || string.IsNullOrWhiteSpace(body))
                return null;

            var dto = JsonSerializer.Deserialize<ObservedTriplesResponseDto>(body, JsonOptions);
            if (dto == null || !dto.Ok || dto.Items == null || dto.Items.Count == 0)
                return null;

            var items = new List<ObservedTriple>(dto.Items.Count);
            foreach (var it in dto.Items)
            {
                if (it == null)
                    continue;

                var rxV = (it.ReceiverValue ?? string.Empty).Trim();
                var siteV = (it.SiteValue ?? string.Empty).Trim();
                var tgV = (it.TalkgroupValue ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(rxV) || string.IsNullOrWhiteSpace(siteV) || string.IsNullOrWhiteSpace(tgV))
                    continue;

                items.Add(new ObservedTriple
                {
                    SystemId = it.SystemId,
                    TalkgroupId = it.TargetId,
                    ReceiverValue = rxV,
                    ReceiverLabel = string.IsNullOrWhiteSpace(it.ReceiverLabel) ? rxV : it.ReceiverLabel.Trim(),
                    SiteValue = siteV,
                    SiteLabel = string.IsNullOrWhiteSpace(it.SiteLabel) ? siteV : it.SiteLabel.Trim(),
                    TalkgroupValue = tgV,
                    TalkgroupLabel = string.IsNullOrWhiteSpace(it.TalkgroupLabel) ? tgV : it.TalkgroupLabel.Trim(),
                    SeenCount = it.SeenCount,
                    LastSeenUtc = DateParseHelper.TryParseUtc(it.LastSeenUtcRaw ?? string.Empty) ?? DateTime.MinValue
                });
            }

            AppLog.Add(() => $"AuthObserved: seed GET ok. server={serverKey} items={items.Count}");
            return access.Retired || !session.IsCurrent || items.Count == 0 ? null : items;
        }
        catch
        {
            return null;
        }
    }

    public async Task TryReportAsync(HistoryRecorderAccess access, bool force, CancellationToken cancellationToken)
    {
        if (!access.AllowsSharedCatalog || access.Retired)
            return;
        var serverKey = access.Recorder.Endpoint;
        using var owner = access.Link(cancellationToken);
        using var network = CancellationTokenSource.CreateLinkedTokenSource(owner.Token, PrivacyNetworkPolicy.For(_settings).Generation);
        cancellationToken = network.Token;
        var session = WordPressSession.Capture(_settings);
        var identity = DirectoryRecorderPolicy.For(_settings).CaptureHostedAccount(_settings, session.AccountVersion);
        if (cancellationToken.IsCancellationRequested || string.IsNullOrWhiteSpace(serverKey))
            return;

        // When force is requested (manual sync), backfill the full local history so a server with
        // existing local history can immediately populate the observed triples table.
        // Otherwise, we default to deltas since the last cutoff, with a conservative 7 day fallback.
        var lastCutoffRaw = AppStateStore.GetString(GetLastCutoffUtcKey(access.MetadataKey), string.Empty);
        var sinceUtc = force
            ? DateTime.MinValue
            : (DateParseHelper.TryParseUtc(lastCutoffRaw) ?? DateTime.UtcNow.AddDays(-7));

        // Pull local deltas from the calls table.
        List<ObservedTripleReportItem> delta;
        DateTime? maxLastSeen;
        try
        {
            (delta, maxLastSeen) = await QueryObservedDeltaAsync(access.MetadataKey, sinceUtc, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Add(() => $"AuthObserved: report query failed. server={serverKey} ex={ex.GetType().Name}");
            return;
        }

        if (delta.Count == 0)
        {
            AppLog.Add(() => $"AuthObserved: report skipped (no delta). server={serverKey} since={sinceUtc:O}");
            // Still mark attempt time so we don't spam every connect.
            if (session.IsCurrent)
                UpdateReportCursor(access, identity, null, cancellationToken);
            return;
        }


        var payload = new ObservedTriplesReportRequestDto
        {
            ServerKey = serverKey,
            DeviceId = _settings.DeviceInstallId ?? string.Empty,
            SessionToken = session.Token,
            ForceTouch = force,
            Items = delta
        };

        var endpoint = session.Endpoint("observed-triples-v2");

        try
        {
            AppLog.Add(() => $"AuthObserved: report POST start. server={serverKey} items={delta.Count} since={sinceUtc:O}");

            var json = JsonSerializer.Serialize(payload, JsonOptions);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            if (access.Retired || !session.IsCurrent)
                return;
            using var resp = await _httpClient.PostAsync(endpoint, content, cancellationToken).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                AppLog.Add(() => $"AuthObserved: report POST failed. status={(int)resp.StatusCode}");
                return;
            }

            AppLog.Add(() => $"AuthObserved: report POST ok. server={serverKey} items={delta.Count}");

            if (session.IsCurrent)
                UpdateReportCursor(access, identity, maxLastSeen, cancellationToken);
        }
        catch (Exception ex)
        {
            AppLog.Add(() => $"AuthObserved: report POST exception. server={serverKey} ex={ex.GetType().Name}");
        }
    }

    public async Task<IReadOnlyList<ObservedTriple>?> TrySyncExchangeAsync(HistoryRecorderAccess access, bool force, CancellationToken cancellationToken)
    {
        if (!access.AllowsSharedCatalog || access.Retired)
            return null;
        var serverKey = access.Recorder.Endpoint;
        using var owner = access.Link(cancellationToken);
        using var network = CancellationTokenSource.CreateLinkedTokenSource(owner.Token, PrivacyNetworkPolicy.For(_settings).Generation);
        cancellationToken = network.Token;
        var session = WordPressSession.Capture(_settings);
        var identity = DirectoryRecorderPolicy.For(_settings).CaptureHostedAccount(_settings, session.AccountVersion);
        if (cancellationToken.IsCancellationRequested || string.IsNullOrWhiteSpace(serverKey))
            return null;

        var lastCutoffRaw = AppStateStore.GetString(GetLastCutoffUtcKey(access.MetadataKey), string.Empty);
        var sinceUtc = force
            ? DateTime.MinValue
            : (DateParseHelper.TryParseUtc(lastCutoffRaw) ?? DateTime.UtcNow.AddDays(-7));

        List<ObservedTripleReportItem> delta;
        DateTime? maxLastSeen;
        try
        {
            (delta, maxLastSeen) = await QueryObservedDeltaAsync(access.MetadataKey, sinceUtc, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Add(() => $"AuthObserved: exchange query failed. server={serverKey} ex={ex.GetType().Name}");
            return null;
        }


        var payload = new ObservedTriplesReportRequestDto
        {
            ServerKey = serverKey,
            DeviceId = _settings.DeviceInstallId ?? string.Empty,
            SessionToken = session.Token,
            ForceTouch = force,
            Items = delta
        };

        var endpoint = session.Endpoint("observed-triples-v2");

        try
        {
            AppLog.Add(() => $"AuthObserved: exchange POST start. server={serverKey} items={delta.Count} since={sinceUtc:O}");

            var json = JsonSerializer.Serialize(payload, JsonOptions);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            if (access.Retired || !session.IsCurrent)
                return null;
            using var resp = await _httpClient.PostAsync(endpoint, content, cancellationToken).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                AppLog.Add(() => $"AuthObserved: exchange POST failed. status={(int)resp.StatusCode}");
                return null;
            }

            var body = string.Empty;
            try { body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false); } catch { }
            if (access.Retired || !session.IsCurrent || string.IsNullOrWhiteSpace(body))
                return null;


            var dto = JsonSerializer.Deserialize<ObservedTriplesExchangeResponseDto>(body, JsonOptions);
            if (dto == null || !dto.Ok || dto.Items == null)
                return null;

            var mergedMap = new Dictionary<string, ObservedTriple>(StringComparer.OrdinalIgnoreCase);

            static string MakeKey(string a, string b, string c) => (a ?? string.Empty) + "\n" + (b ?? string.Empty) + "\n" + (c ?? string.Empty);

foreach (var it in dto.Items)
{
    if (it == null)
        continue;

    var rxV = (it.ReceiverValue ?? string.Empty).Trim();
    var siteV = (it.SiteValue ?? string.Empty).Trim();
    var tgV = (it.TalkgroupValue ?? string.Empty).Trim();
    if (string.IsNullOrWhiteSpace(rxV) || string.IsNullOrWhiteSpace(siteV) || string.IsNullOrWhiteSpace(tgV))
        continue;

    var rxL = string.IsNullOrWhiteSpace(it.ReceiverLabel) ? rxV : it.ReceiverLabel.Trim();
    var siteL = string.IsNullOrWhiteSpace(it.SiteLabel) ? siteV : it.SiteLabel.Trim();
    var tgL = string.IsNullOrWhiteSpace(it.TalkgroupLabel) ? tgV : it.TalkgroupLabel.Trim();

    var seen = it.SeenCount;
    var last = DateParseHelper.TryParseUtc(it.LastSeenUtcRaw ?? string.Empty) ?? DateTime.MinValue;

    var key = MakeKey(rxV, siteV, tgV);
    if (!mergedMap.TryGetValue(key, out var existing))
    {
        mergedMap[key] = new ObservedTriple
        {
            SystemId = it.SystemId,
            TalkgroupId = it.TargetId,
            ReceiverValue = rxV,
            ReceiverLabel = rxL,
            SiteValue = siteV,
            SiteLabel = siteL,
            TalkgroupValue = tgV,
            TalkgroupLabel = tgL,
            SeenCount = seen,
            LastSeenUtc = last
        };
        continue;
    }

    existing.SeenCount = Math.Max(existing.SeenCount, seen);
    if (last > existing.LastSeenUtc)
    {
        existing.LastSeenUtc = last;
        existing.ReceiverLabel = rxL;
        existing.SiteLabel = siteL;
        existing.TalkgroupLabel = tgL;
    }
}

var merged = mergedMap.Values
    .OrderBy(x => x.ReceiverLabel ?? x.ReceiverValue ?? string.Empty, StringComparer.OrdinalIgnoreCase)
    .ThenBy(x => x.SiteLabel ?? x.SiteValue ?? string.Empty, StringComparer.OrdinalIgnoreCase)
    .ThenBy(x => x.TalkgroupLabel ?? x.TalkgroupValue ?? string.Empty, StringComparer.OrdinalIgnoreCase)
    .ToList();

if (session.IsCurrent)
                UpdateReportCursor(access, identity, maxLastSeen, cancellationToken);

AppLog.Add(() => $"AuthObserved: exchange merged ok. server={serverKey} merged={merged.Count}");
return access.Retired || !session.IsCurrent || merged.Count == 0 ? null : merged;

        }
        catch (Exception ex)
        {
            AppLog.Add(() => $"AuthObserved: exchange POST exception. server={serverKey} ex={ex.GetType().Name}");
            return null;
        }
    }

    private static void UpdateReportCursor(HistoryRecorderAccess access, RecorderOperation identity,
        DateTime? cutoff, CancellationToken token)
    {
        var key = access.MetadataKey;
        AppStateStore.TryWrite(transaction =>
        {
            AppStateStore.Write(transaction, GetLastReportUtcKey(key), DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            if (cutoff is { } timestamp)
            {
                var cutoffKey = GetLastCutoffUtcKey(key);
                var previous = DateParseHelper.TryParseUtc(AppStateStore.Read(transaction, cutoffKey) ?? string.Empty);
                if (!previous.HasValue || timestamp > previous.Value)
                    AppStateStore.Write(transaction, cutoffKey, timestamp.ToString("O", CultureInfo.InvariantCulture));
            }
        }, commit => access.TryPublish(identity, () =>
        {
            token.ThrowIfCancellationRequested();
            commit();
        }));
    }

    public async Task<IReadOnlyList<ObservedTriple>> GetLocalObservedAsync(HistoryRecorderAccess access, DateTime sinceUtc, CancellationToken cancellationToken)
    {
        using var owner = access.Link(cancellationToken);
        cancellationToken = owner.Token;
        var serverKey = access.MetadataKey;
        cancellationToken.ThrowIfCancellationRequested();

        // Use the same selection logic as reporting. Keep it fast and bounded.
        var items = new List<ObservedTriple>();

        await using var conn = new SqliteConnection($"Data Source={_dbPathProvider.DbPath}");
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
SELECT
  COALESCE(NULLIF(voice_receiver, ''), NULLIF(source_label, ''), NULLIF(system_label, ''), '') AS receiver_value,
  COALESCE(NULLIF(site_id, ''), NULLIF(site_label, ''), '') AS site_value,
  COALESCE(NULLIF(site_label, ''), NULLIF(site_id, ''), '') AS site_label,
  COALESCE(NULLIF(target_id, ''), NULLIF(target_label, ''), '') AS talkgroup_value,
  COALESCE(NULLIF(target_label, ''), NULLIF(target_id, ''), '') AS talkgroup_label,
  COUNT(1) AS seen_count,
  MAX(received_at_utc) AS last_seen_utc, system_id, system_label, target_id
FROM calls
WHERE server_key = $server_key
  AND received_at_utc > $since_utc
  AND COALESCE(NULLIF(target_id,''), NULLIF(target_label,''), '') <> ''
GROUP BY receiver_value, site_value, talkgroup_value, system_id, system_label, target_id, talkgroup_label
ORDER BY last_seen_utc DESC;";
        cmd.Parameters.AddWithValue("$server_key", serverKey);
        cmd.Parameters.AddWithValue("$since_utc", sinceUtc.ToString("O", CultureInfo.InvariantCulture));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var receiverValueRaw = reader.GetString(0).Trim();
            var siteValueRaw = reader.GetString(1).Trim();
            var siteLabelRaw = reader.GetString(2).Trim();
            var talkgroupValueRaw = reader.GetString(3).Trim();
            var talkgroupLabelRaw = reader.GetString(4).Trim();
            var seenCount = reader.GetInt32(5);
            var lastSeenRaw = reader.IsDBNull(6) ? string.Empty : reader.GetString(6);

            var receiverCanonical = CanonicalizeIdentityPart(receiverValueRaw, receiverValueRaw);
            var siteCanonical = CanonicalizeIdentityPart(siteLabelRaw, siteValueRaw);
            var talkgroupCanonical = CanonicalizeIdentityPart(talkgroupLabelRaw, talkgroupValueRaw);
            if (string.IsNullOrWhiteSpace(talkgroupCanonical))
                continue;

            var lastSeenUtc = DateParseHelper.TryParseUtc(lastSeenRaw) ?? DateTime.UtcNow;

            items.Add(new ObservedTriple
            {
                SystemId = reader.IsDBNull(7) ? null : reader.GetString(7),
                SystemLabel = reader.IsDBNull(8) ? null : reader.GetString(8),
                TalkgroupId = reader.IsDBNull(9) ? null : reader.GetString(9),
                ReceiverValue = receiverCanonical,
                ReceiverLabel = receiverCanonical,
                SiteValue = siteCanonical,
                SiteLabel = siteCanonical,
                TalkgroupValue = talkgroupCanonical,
                TalkgroupLabel = talkgroupCanonical,
                SeenCount = seenCount,
                LastSeenUtc = lastSeenUtc
            });
        }

        cancellationToken.ThrowIfCancellationRequested();
        return items;
    }

    private async Task<(List<ObservedTripleReportItem> Items, DateTime? MaxLastSeenUtc)> QueryObservedDeltaAsync(string serverKey, DateTime sinceUtc, CancellationToken cancellationToken)
    {
        var items = new List<ObservedTripleReportItem>();
        DateTime? maxLastSeen = null;

        await using var conn = new SqliteConnection($"Data Source={_dbPathProvider.DbPath}");
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);

        using var cmd = conn.CreateCommand();
        // Some backends do not populate voice_receiver or site_label consistently.
        // For observed triples we need a stable Receiver/Site/Talkgroup association for filtering.
        // We use sensible fallbacks so we can still report meaningful triples rather than sending none.
        cmd.CommandText = @"
SELECT
  COALESCE(NULLIF(voice_receiver, ''), NULLIF(source_label, ''), NULLIF(system_label, ''), '') AS receiver_value,
  COALESCE(NULLIF(site_id, ''), NULLIF(site_label, ''), '') AS site_value,
  COALESCE(NULLIF(site_label, ''), NULLIF(site_id, ''), '') AS site_label,
  COALESCE(NULLIF(target_id, ''), NULLIF(target_label, ''), '') AS talkgroup_value,
  COALESCE(NULLIF(target_label, ''), NULLIF(target_id, ''), '') AS talkgroup_label,
  COUNT(1) AS seen_count,
  MAX(received_at_utc) AS last_seen_utc, system_id, target_id
FROM calls
WHERE server_key = $server_key
  AND received_at_utc > $since_utc
  AND COALESCE(NULLIF(voice_receiver, ''), NULLIF(source_label, ''), NULLIF(system_label, ''), '') <> ''
  AND COALESCE(NULLIF(site_id, ''), NULLIF(site_label, ''), '') <> ''
  AND COALESCE(NULLIF(target_id,''), NULLIF(target_label,''), '') <> ''
GROUP BY receiver_value, site_value, talkgroup_value, system_id, target_id
ORDER BY last_seen_utc DESC
LIMIT 5000;";
        cmd.Parameters.AddWithValue("$server_key", serverKey);
        cmd.Parameters.AddWithValue("$since_utc", sinceUtc.ToString("O", CultureInfo.InvariantCulture));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var receiverValueRaw = reader.GetString(0).Trim();
            var siteValueRaw = reader.GetString(1).Trim();
            var siteLabelRaw = reader.GetString(2).Trim();
            var talkgroupValueRaw = reader.GetString(3).Trim();
            var talkgroupLabelRaw = reader.GetString(4).Trim();
            var seenCount = reader.GetInt32(5);
            var lastSeenRaw = reader.IsDBNull(6) ? string.Empty : reader.GetString(6);

            var receiverCanonical = CanonicalizeIdentityPart(receiverValueRaw, receiverValueRaw);
            var siteCanonical = CanonicalizeIdentityPart(siteLabelRaw, siteValueRaw);
            var talkgroupCanonical = CanonicalizeIdentityPart(talkgroupLabelRaw, talkgroupValueRaw);
            if (string.IsNullOrWhiteSpace(receiverCanonical) || string.IsNullOrWhiteSpace(siteCanonical) || string.IsNullOrWhiteSpace(talkgroupCanonical))
                continue;

            var systemId = reader.IsDBNull(7) ? string.Empty : reader.GetString(7).Trim();
            var targetId = reader.IsDBNull(8) ? string.Empty : reader.GetString(8).Trim();
            // Recorder lookup IDs use a numeric target followed by "-" and the complete system ID.
            // Keep unsupported or underspecified source data on the historical label contract.
            var hasLookupId = targetId.Length > 0 && targetId.All(char.IsAsciiDigit) &&
                systemId.Length > 0 && !systemId.Any(char.IsControl) && targetId.Length + 1 + systemId.Length <= 128;

            var lastSeenUtc = DateParseHelper.TryParseUtc(lastSeenRaw) ?? DateTime.UtcNow;
            if (!maxLastSeen.HasValue || lastSeenUtc > maxLastSeen.Value)
                maxLastSeen = lastSeenUtc;

            items.Add(new ObservedTripleReportItem
            {
                ReceiverValue = receiverCanonical,
                ReceiverLabel = receiverCanonical,
                SiteValue = hasLookupId ? siteValueRaw : siteCanonical,
                SiteLabel = siteCanonical,
                SystemId = hasLookupId ? systemId : null,
                TargetId = hasLookupId ? targetId : null,
                TalkgroupValue = hasLookupId ? targetId + "-" + systemId : talkgroupCanonical,
                TalkgroupLabel = talkgroupCanonical,
                SeenCountDelta = seenCount,
                LastSeenUtc = lastSeenUtc
            });
        }

        return (items, maxLastSeen);
    }

    private sealed class ObservedTriplesResponseDto
    {
        [JsonPropertyName("ok")] public bool Ok { get; set; }
        [JsonPropertyName("items")] public List<ObservedTriplesItemDto>? Items { get; set; }
    }

    private sealed class ObservedTriplesExchangeResponseDto
    {
        [JsonPropertyName("ok")] public bool Ok { get; set; }
        [JsonPropertyName("inserted")] public int Inserted { get; set; }
        [JsonPropertyName("updated")] public int Updated { get; set; }
        [JsonPropertyName("server_last_reported_at_utc")] public string? ServerLastReportUtc { get; set; }
        [JsonPropertyName("items")] public List<ObservedTriplesItemDto>? Items { get; set; }
    }

    private sealed class ObservedTriplesItemDto
    {
        [JsonPropertyName("system_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? SystemId { get; set; }
        [JsonPropertyName("target_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? TargetId { get; set; }
        [JsonPropertyName("receiver_value")] public string? ReceiverValue { get; set; }
        [JsonPropertyName("receiver_label")] public string? ReceiverLabel { get; set; }
        [JsonPropertyName("site_value")] public string? SiteValue { get; set; }
        [JsonPropertyName("site_label")] public string? SiteLabel { get; set; }
        [JsonPropertyName("talkgroup_value")] public string? TalkgroupValue { get; set; }
        [JsonPropertyName("talkgroup_label")] public string? TalkgroupLabel { get; set; }
        [JsonPropertyName("seen_count")] public int SeenCount { get; set; }
        // The WordPress API may return UTC timestamps in either ISO 8601 (recommended)
        // or legacy "yyyy-MM-dd HH:mm:ss" format. Parse manually to avoid hard failures.
        [JsonPropertyName("last_seen_utc")] public string? LastSeenUtcRaw { get; set; }
    }

    private sealed class ObservedTriplesReportRequestDto
    {
        [JsonPropertyName("server_key")] public string ServerKey { get; set; } = string.Empty;
        [JsonPropertyName("device_id")] public string DeviceId { get; set; } = string.Empty;
        [JsonPropertyName("session_token")] public string SessionToken { get; set; } = string.Empty;
        // When true, the server may bypass per-device rate limiting for this request.
        // Used only for user-initiated manual sync.
        [JsonPropertyName("force_touch")] public bool ForceTouch { get; set; }
        [JsonPropertyName("items")] public List<ObservedTripleReportItem> Items { get; set; } = new();
    }

    private sealed class ObservedTripleReportItem
    {
        [JsonPropertyName("system_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? SystemId { get; set; }
        [JsonPropertyName("target_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? TargetId { get; set; }
        [JsonPropertyName("receiver_value")] public string ReceiverValue { get; set; } = string.Empty;
        [JsonPropertyName("receiver_label")] public string ReceiverLabel { get; set; } = string.Empty;
        [JsonPropertyName("site_value")] public string SiteValue { get; set; } = string.Empty;
        [JsonPropertyName("site_label")] public string SiteLabel { get; set; } = string.Empty;
        [JsonPropertyName("talkgroup_value")] public string TalkgroupValue { get; set; } = string.Empty;
        [JsonPropertyName("talkgroup_label")] public string TalkgroupLabel { get; set; } = string.Empty;
        [JsonPropertyName("seen_count_delta")] public int SeenCountDelta { get; set; }
        [JsonPropertyName("last_seen_utc")] public DateTime LastSeenUtc { get; set; }
    }
}
