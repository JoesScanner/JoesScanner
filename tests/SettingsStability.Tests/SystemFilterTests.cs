using JoesScanner.Models;
using JoesScanner.Services;
using System.Text.Json;

internal static class SystemFilterTests
{
    internal static void Run()
    {
        var service = new FilterService();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        const string first = "https://north.example", second = "https://south.example";
        (Guid,string,string)[] profiles = [(a,first,"north-test"),(b,second,"south-test")];
        var archives = new Dictionary<Guid,string>{{a,"archive-a"},{b,"archive-b"}};
        void Configure(FilterService s, string selected) => s.ConfigureRecorderScopes(profiles,selected,archives,new HashSet<Guid>{a,b});
        Configure(service,first);
        CallItem Card(Guid server,string? sys,string? tg,string rx,string site,string system = "County",string name = "Dispatch") =>
            new(rx,site,name) { ServerId = server, CardMetadata = new() { SystemId = sys, TalkgroupId = tg, System = system, Talkgroup = name, Receiver = rx, Site = site } };
        var same = Card(a,"1","7","rx-a","east");
        var otherRx = Card(a,"1","7","rx-b","west");
        var otherSystem = Card(a,"2","7","rx-a","east");
        var otherGroup = Card(a,"1","8","rx-a","east");
        var otherServer = Card(b,"1","7","rx-a","east");
        var fallback = Card(a,null,null,"rx-a","east","Mountain","Weather");
        foreach (var c in new[]{same,otherRx,otherSystem,otherGroup,otherServer,fallback}) service.EnsureRulesForCall(c);
        FilterRule Row(string sys,string group) {
            var row = service.GetCatalogSnapshot().Single(r => r.SystemKey == sys && r.GroupKey == group);
            return new(){CatalogScope=row.Scope,SystemKey=sys,GroupKey=group};
        }
        void Expect(CallItem c, TrafficFilterState state) {
            var d = service.Evaluate(c);
            if (d.State != state || d.CanAutoplay != (state == TrafficFilterState.Normal) ||
                d.IsMuted != (state == TrafficFilterState.Muted) || d.CanPlay(true) != (state != TrafficFilterState.Disabled) ||
                d.CanPresent != d.CanPlay(true) || d.CanAlert != d.CanPresent) throw new Exception($"Incorrect decision {c}: {d}");
        }
        var leaf = Row("id:1","id:7");
        var parent = Row("id:1","");
        service.ToggleDisable(parent);
        Expect(otherRx, TrafficFilterState.Disabled);
        service.ToggleMute(leaf);
        Expect(same,TrafficFilterState.Muted);
        service.ToggleMute(leaf);
        Expect(otherRx,TrafficFilterState.Normal);
        Expect(otherGroup,TrafficFilterState.Disabled);
        Expect(otherSystem,TrafficFilterState.Normal);
        Expect(otherServer,TrafficFilterState.Normal);
        service.ToggleDisable(leaf);
        Expect(otherRx,TrafficFilterState.Disabled);
        service.ToggleDisable(leaf);
        Expect(otherRx,TrafficFilterState.Normal);
        service.ToggleMute(Row("label:MOUNTAIN","label:WEATHER"));
        var enriched = Card(a,"3","9","new receiver","different site","Mountain","Weather");
        service.EnsureRulesForCall(enriched);
        Expect(enriched,TrafficFilterState.Muted);
        Expect(fallback,TrafficFilterState.Muted);
        var renamed = enriched with { CardMetadata = enriched.CardMetadata with { System = "Corrected", Talkgroup = "Corrected" } };
        service.EnsureRulesForCall(renamed);
        Expect(renamed,TrafficFilterState.Muted);
        var missingSystem = Card(a, null, "7", "rx-b", "west", system: "");
        service.EnsureRulesForCall(missingSystem);
        service.ToggleMute(Row("", "id:7"));
        Expect(missingSystem, TrafficFilterState.Muted);
        Expect(same, TrafficFilterState.Normal);
        var snapshot = service.GetActiveStateRecords();
        var restarted = new FilterService();
        Configure(restarted,second);
        if (restarted.Evaluate(otherGroup).CanPresent || !restarted.Evaluate(same).CanAutoplay) throw new Exception("Restart or selected recorder changed effective settings");
        archives[a] = "archive-another-account";
        Configure(service,first);
        Expect(otherGroup,TrafficFilterState.Normal);
        archives[a] = "archive-a";
        Configure(service,first);
        service.ApplyStateRecords(JsonSerializer.Deserialize<FilterRuleStateRecord[]>(JsonSerializer.Serialize(snapshot))!,true);
        Expect(otherGroup,TrafficFilterState.Disabled);
        var legacy = new FilterRuleStateRecord { Level=FilterLevel.Talkgroup, Receiver="rx-a",Site="east",Talkgroup="Dispatch",IsDisabled=true };
        service.ApplyStateRecords([legacy],true);
        Expect(same,TrafficFilterState.Normal);
        if (service.UnmappedLegacyRules != 1) throw new Exception("Ambiguous legacy rule was lost");
        var mapped = new FilterRuleStateRecord { Level=FilterLevel.Talkgroup,Receiver="rx-z",Site="site-z",Talkgroup="Rescue",IsMuted=true };
        var rescue = Card(a,"10","11","rx-z","site-z","Regional","Rescue");
        service.EnsureRulesForCall(rescue);
        service.ApplyStateRecords([mapped],false);
        Expect(rescue,TrafficFilterState.Muted);
        service.EnsureRulesForCall(Card(a,"10","11","rx-y","west","Regional","Rescue"));
        Expect(rescue,TrafficFilterState.Normal);
        var stored = new FilterRuleStateRecord { Receiver="rx-z", Site="site-z", Talkgroup="Rescue", Level=FilterLevel.Talkgroup, IsMuted=true };
        AppStateStore.SetString("filter_state_v2::stored-legacy",JsonSerializer.Serialize(new[]{stored}));
        var oldFavorite = FavoriteTalkgroupIdentity.From(fallback.CardMetadata)!;
        var numeric = enriched with { CardMetadata = enriched.CardMetadata with { SiteId = "17", Site = "east", Receiver = "rx-a" } };
        service.EnsureRulesForCall(numeric);
        var upgraded = FavoriteTalkgroupIdentity.From(numeric.CardMetadata)!;
        if (service.ResolveFavorite(a, oldFavorite) != upgraded || service.ResolveFavorite(b, oldFavorite) == upgraded)
            throw new Exception("The unique recorder-scoped Favorite did not follow the numeric IDs.");
        if (service.ResolveFavoriteAlias(a, oldFavorite) != upgraded || service.ResolveFavoriteAlias(b, oldFavorite) != null ||
            service.ResolveFavoriteAlias(a, oldFavorite with { Receiver = "label:UNRELATED" }) != null)
            throw new Exception("Alias retirement requires the scoped, co-observed receiver and numeric tuple.");
        var unrelatedSite = numeric with { CardMetadata = numeric.CardMetadata with { Site = "far", SiteId = "29", Receiver = "other" } };
        service.EnsureRulesForCall(unrelatedSite);
        if (service.ResolveFavoriteAlias(a, oldFavorite with { Site = "label:FAR" }) != null)
            throw new Exception("Independent site and receiver evidence cannot prove a single matching tuple.");
        var collision = Card(a,"4","9","rx-a","east","Mountain","Weather");
        service.EnsureRulesForCall(collision);
        if (service.ResolveFavoriteAlias(a, oldFavorite) != null || service.ResolveFavorite(a, oldFavorite) == upgraded || service.ResolveFavorite(a, oldFavorite).System != oldFavorite.System)
            throw new Exception("A shared system label must retire the tentative Favorite match.");
        var migrated = new FilterService();
        migrated.ConfigureRecorderScopes([(a,first,"stored-legacy")],first);
        migrated.EnsureRulesForCall(rescue);
        if (!migrated.Evaluate(rescue).IsMuted || migrated.UnmappedLegacyRules != 0) throw new Exception("Persisted v2 rule was not migrated");
        migrated.ApplyStateRecords(migrated.GetActiveStateRecords(),true);
        var secondOpen = new FilterService();
        secondOpen.ConfigureRecorderScopes([(a,first,"stored-legacy")],first);
        secondOpen.EnsureRulesForCall(rescue);
        if (!secondOpen.Evaluate(rescue).IsMuted || secondOpen.GetActiveStateRecords().Count != 1 ||
            !AppStateStore.GetString("filter_state_v2::stored-legacy","").Contains("Rescue"))
            throw new Exception("Migration lost the original data or changed the outcome after restart");
        Console.WriteLine("PASS System-scoped identity, all three decisions, inherited overrides, enrichment, recorder/account isolation, restart, profile round trip and ambiguous migration");
        foreach (var n in new[]{101,501,1001,5001})
        {
            service.SetServerUrl($"https://catalog-{n}.example");
            service.SeedFromObservedTriples(Enumerable.Range(1,n).Select(i=>new ObservedTriple { SystemId="9",SystemLabel="City",
                TalkgroupId=i.ToString(),TalkgroupLabel=$"Group {i:D4}"}).ToArray());
            service.ToggleDisable(Row("id:9","id:"+n));
            var m = new CallCardMetadata{SystemId="9",TalkgroupId=n.ToString()};
            if (service.Evaluate(null,m,$"https://catalog-{n}.example").CanPresent || !service.Evaluate(null,m with {TalkgroupId="1"},$"https://catalog-{n}.example").CanPresent ||
                service.GetCatalogSnapshot().Count != n+1) throw new Exception("Catalog edit changed the wrong identity");
            Console.WriteLine($"PASS All {n} talkgroups reachable, last disabled independently");
        }
    }
}
