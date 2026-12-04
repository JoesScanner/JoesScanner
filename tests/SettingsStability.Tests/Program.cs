using System.Text.Json;
using System.Xml.Linq;
using JoesScanner.Helpers;
using JoesScanner.Models;
using JoesScanner.Services;

PublishedWindowsPreferencesTests.Run();
var filters = FilterService.Instance;
RepeatedCallsDoNotInvalidateTheCatalog();
SystemFilterTests.Run();
FilterRowPresentation();
await DiscoveryContinuesWhileStorageIsBlocked();
await FirstOpenReusesOnlyMatchingSuccessfulPreparation();
await FilterProfileSchemaTests.RunAsync();

static void FilterRowPresentation()
{
    using var xaml = typeof(FilterProfileSchemaTests).Assembly.GetManifestResourceStream("SettingsPage.xaml")!;
    var page = XDocument.Load(xaml);
    XNamespace maui = "http://schemas.microsoft.com/dotnet/2021/maui";
    XNamespace controls = "clr-namespace:JoesScanner.Views.Controls";
    XNamespace names = "http://schemas.microsoft.com/winfx/2009/xaml";
    foreach (var name in new[] { "NotificationsChevron", "OvernightChevron", "AudioChevronLabel", "AddressDetectionChevronLabel", "BluetoothChevronLabel" })
    {
        var arrow = page.Descendants(maui + "Label").Single(e => (string?)e.Attribute(names + "Name") == name);
        Check((string?)arrow.Attribute("Text") == "\u25B6" && (string?)arrow.Attribute("Style") == "{StaticResource SettingsCardChevronStyle}",
            $"Collapsed {name} must use the established Settings card arrow.");
    }
    var list = page.Descendants(controls + "FilterRowsView").Single(x => (string?)x.Attribute("ItemsSource") == "{Binding FilterRules}");
    Check(list.Ancestors(maui + "ScrollView").Count() == 1 && list.Attribute("HeightRequest") == null,
        "The Settings page owns vertical scrolling and the filter list has no viewport height limit.");
    var rule = new FilterRule { Level = FilterLevel.Talkgroup, SystemLabel = "ICAWIN", SystemKey = "label:icawin",
        Talkgroup = "Ada Fire 10", GroupKey = "id:1409" };
    Check(rule.DisplayKey == "ICAWIN \u203A Ada Fire 10" && rule.GroupKey == "id:1409",
        "Display the recorder label alone and retain its independent identity.");
    rule.Talkgroup = "Dispatch (North)";
    Check(rule.DisplayKey == "ICAWIN \u203A Dispatch (North)", "Preserve parentheses supplied by the recorder.");
    foreach (var (system, label, id, expected) in new[] {
        ("Sac Co", "AIR SMF BH 1 (2901)", "2901", "AIR SMF BH 1"),
        ("Sac Co", "AIR SMF FIRE (3013)", "3013", "AIR SMF FIRE"),
        ("Sac Co", "C COMM1 (3239)", "3239", "C COMM1"),
        ("ICAWIN", "Ada Fire 10 (1409)", "1409", "Ada Fire 10"),
        ("ICAWIN", "Ada EMS Dsp|Ada FD1/EMS (1500|1400)", "1500|1400", "Ada EMS Dsp|Ada FD1/EMS"),
        ("ICAWIN", "Dispatch (2)", "1409", "Dispatch (2)") })
    {
        var catalogRule = new FilterRule { Level = FilterLevel.Talkgroup, SystemLabel = system,
            SystemKey = "label:" + system, GroupKey = "id:" + id, Talkgroup = label };
        Check(catalogRule.DisplayKey == $"{system} \u203A {expected}" && catalogRule.Talkgroup == label &&
            catalogRule.GroupKey == "id:" + id, $"Catalog presentation changed the name or identity of {label}.");
    }
    const int catalogSize = 10_000;
    const double viewport = 480;
    var extent = FilterRowLayout.Extent(catalogSize);
    Check(extent == 319996 && FilterRowLayout.Extent(1) == 28, "Preserve row height and spacing through the final row.");
    int covered = 0;
    for (double top = 0; top < extent; top += viewport)
    {
        var (first, end) = FilterRowLayout.VisibleRange(catalogSize, top, viewport);
        Check(first <= covered && end - first <= 17, "Cover every row with bounded native views.");
        covered = end;
    }
    Check(covered == catalogSize && FilterRowLayout.VisibleRange(catalogSize, extent + viewport, viewport)
        == (catalogSize, catalogSize), "Reach the last row and scroll past the filter section.");
    foreach (var action in new[] { "Mute", "Disable" })
    {
        var button = list.Descendants(controls + "FilterActionButton").Single(x => (string?)x.Attribute("Text") == $"{{Binding {action}ButtonText}}");
        Check((string?)button.Attribute("BackgroundColor") == $"{{Binding {action}ButtonBackgroundColor}}" &&
            (string?)button.Attribute("TextColor") == $"{{Binding {action}ButtonTextColor}}",
            $"{action} must reflect the effective filter state in the native button.");
    }

    Check(!list.Descendants().Attributes().Any(a => a.Value.Contains("StateDescription", StringComparison.Ordinal)),
        "Filter rows should present their state through the action buttons.");
    Console.WriteLine("PASS Filter buttons show effective colors without separate state captions");
}

static async Task FirstOpenReusesOnlyMatchingSuccessfulPreparation()
{
    var preparation = new SettingsStartupPreparation<int>();
    var readCount = 0;
    var pending = new TaskCompletionSource<int>();
    Task<int> StartRead(string _)
    {
        readCount++;
        return pending.Task;
    }

    var warmup = preparation.GetOrStart("https://first.test", StartRead);
    var firstOpen = preparation.GetOrStart("https://FIRST.test", StartRead);
    Check(ReferenceEquals(warmup, firstOpen) && readCount == 1, "Opening Settings started a duplicate local read.");
    pending.SetResult(1);
    Check(await firstOpen == 1 && ReferenceEquals(warmup, preparation.GetOrStart("https://first.test", StartRead)),
        "The completed preparation was not reused.");

    pending = new TaskCompletionSource<int>();
    var otherServer = preparation.GetOrStart("https://second.test", StartRead);
    preparation.Release(warmup);
    Check(ReferenceEquals(otherServer, preparation.GetOrStart("https://second.test", StartRead)),
        "Releasing old data removed the newer preparation.");
    pending.SetCanceled();
    Check(otherServer.IsCanceled && readCount == 2, "The changed server incorrectly reused prepared data.");
    var retry = preparation.GetOrStart("https://second.test", _ => Task.FromResult(2));
    Check(await retry == 2 && !ReferenceEquals(otherServer, retry), "A canceled preparation prevented a retry.");
    preparation.Release(retry);
    Check(await preparation.GetOrStart("https://second.test", _ => Task.FromResult(3)) == 3,
        "Consumed startup data was kept past its first use.");
    Console.WriteLine("PASS First Settings open shares preparation, isolates server changes and retries cancellation");
}

void RepeatedCallsDoNotInvalidateTheCatalog()
{
    filters.SetServerUrl("https://metadata.test");
    var catalogChanges = 0;
    var ruleChanges = 0;
    EventHandler catalogChanged = (_, _) => catalogChanges++;
    EventHandler rulesChanged = (_, _) => ruleChanges++;
    filters.CatalogChanged += catalogChanged;
    filters.RulesChanged += rulesChanged;
    try
    {
        var call = new CallItem("Receiver", "Site", "Talkgroup"){ RecordingServer="https://metadata.test" };
        filters.EnsureRulesForCall(call);
        for (var i = 0; i < 10_000; i++)
            filters.EnsureRulesForCall(call);

        Check(catalogChanges == 1, "Repeated calls triggered another catalog publication.");
        Check(ruleChanges == 0, "Discovery without configured filters caused live queue invalidation.");
        Check(filters.GetCatalogSnapshot().Count == 2, "Expected system and talkgroup rows.");
        Console.WriteLine("PASS Repeated live calls only update discovery metadata");
    }
    finally
    {
        filters.CatalogChanged -= catalogChanged;
        filters.RulesChanged -= rulesChanged;
    }
}

async Task DiscoveryContinuesWhileStorageIsBlocked()
{
    const string origin = "https://blocked-storage.test";
    const string discoveryKey = "filter_catalog_v3::unconfigured:" + origin;
    filters.SetServerUrl(origin);
    using var release = new ManualResetEventSlim();
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    AppStateStore.BeforeWrite = key =>
    {
        if (key != discoveryKey)
            return;

        entered.TrySetResult();
        release.Wait();
    };

    try
    {
        filters.EnsureRulesForCall(new CallItem("Receiver", "Site", "Talkgroup 1"){ RecordingServer=origin });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Run(() =>
        {
            for (var i = 2; i <= 1_000; i++)
                filters.EnsureRulesForCall(new CallItem("Receiver", "Site", $"Talkgroup {i}"){ RecordingServer=origin });

            filters.SetServerUrl("https://other.test");
            Check(filters.GetCatalogSnapshot().Count == 0, "Discovery leaked to another server.");
            filters.SeedFromObservedTriples(
                [new ObservedTriple { ReceiverLabel = "Old", SiteLabel = "Site", TalkgroupLabel = "Talkgroup" }], origin);
            Check(filters.GetCatalogSnapshot().Count == 0, "A late seed was applied after changing servers.");
            filters.SetServerUrl(origin);
            Check(filters.GetCatalogSnapshot().Count == 1_001, "Switching back lost pending discovery.");
        }).WaitAsync(TimeSpan.FromSeconds(5));
    }
    finally
    {
        AppStateStore.BeforeWrite = null;
        release.Set();
    }

    Check(SpinWait.SpinUntil(() =>
    {
        var json = AppStateStore.GetString(discoveryKey, "[]");
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetArrayLength() == 1_000;
    }, TimeSpan.FromSeconds(5)), "Latest discovery snapshot did not persist after storage resumed.");
    filters.SetServerUrl("https://other.test");
    filters.SetServerUrl(origin);
    Check(filters.GetCatalogSnapshot().Count == 1_001, "Persisted discovery could not be reopened.");
    Console.WriteLine("PASS Discovery and server isolation while storage is blocked");
}

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}
