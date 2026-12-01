using System.Collections.Specialized;
using JoesScanner.Models;
using JoesScanner.Services;
using Microsoft.Data.Sqlite;
using JoesScanner.ViewModels;

internal static class PresentedOrderTests
{
    private static readonly string[] Display = ["F", "E", "D", "C", "B", "A"];

    internal static async Task AllSelectionsAsync(string directory)
    {
        // Start with the reported case so a regression prints the offending starts.
        foreach (var selected in new[] { "C", "A", "B", "D", "E", "F" })
        {
            await PlaybackTestUiContext.RunAsync(async _ =>
            {
                var player = new HandoffAudio();
                var path = Path.Combine(directory, $"display-{selected}.sqlite");
                var live = new MainViewModel(new PlaybackOwnership(), player, path);
                await live.StartForTestAsync();
                var time = DateTimeOffset.UnixEpoch.AddYears(55);
                foreach (var (id, milliseconds) in new[] { ("D", 2), ("B", 5), ("F", 1), ("C", 4), ("A", 5), ("E", 3) })
                {
                    await live.AddForTestAsync(id, recordedAt: time.AddMilliseconds(milliseconds));
                    await live.MarkCompletedForTestAsync(id);
                }
                live.SeedTimelineForTest("A", "B", "C", "D", "E", "F");
                var changes = new List<string>();
                live.Calls.CollectionChanged += (_, args) => changes.Add(
                    args.Action == NotifyCollectionChangedAction.Add && args.NewStartingIndex == 0
                        ? live.Calls[0].BackendId : args.Action.ToString());
                var floor = live.PlaybackFloorForTest;
                using var db = new SqliteConnection($"Data Source={path}");
                await db.OpenAsync();
                using var readFloor = db.CreateCommand();
                readFloor.CommandText = "SELECT playback_floor FROM live_queue_servers";
                var durableFloor = readFloor.ExecuteScalar();
                var entered = LiveHistoryHandoffTests.Signal();
                var finish = LiveHistoryHandoffTests.Signal();
                player.Playing = (id, token) => id == selected && entered.TrySetResult()
                    ? finish.Task.WaitAsync(token) : Task.CompletedTask;
                var tap = live.PressVisibleCardForTestAsync(live.CardForTest(selected));
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await live.DeliverForTestAsync("G");
                await live.DeliverForTestAsync("H");
                LiveHistoryHandoffTests.Check(player.Started.SequenceEqual([selected]) && changes.Count == 0,
                    "Admissions must preserve both the manual native owner and the displayed cards.");
                finish.SetResult();
                await tap.WaitAsync(TimeSpan.FromSeconds(10));
                await live.ResumedQueue.WaitAsync(TimeSpan.FromSeconds(10));
                var expected = Display.Take(Array.IndexOf(Display, selected) + 1).Reverse().Concat(["G", "H"]).ToArray();
                LiveHistoryHandoffTests.Check(player.Started.SequenceEqual(expected) && player.Completed.SequenceEqual(expected),
                    $"Tap {selected}: expected {string.Join(", ", expected)}; native starts {string.Join(", ", player.Started)}.");
                LiveHistoryHandoffTests.Check(floor == live.PlaybackFloorForTest && Equals(durableFloor, readFloor.ExecuteScalar()) &&
                    live.ResumeRequests == 1 && changes.SequenceEqual(["G", "H"]) &&
                    live.Calls.Select(card => card.BackendId).SequenceEqual(new[] { "H", "G" }.Concat(Display)),
                    "Only the first native starts of G and H may prepend a card. Replay must preserve the automatic floor.");
                foreach (var id in expected)
                    LiveHistoryHandoffTests.Check(!await live.IsPendingForTestAsync(id), $"Unexpected pending recording {id}.");
                Console.WriteLine($"PASS Tap {selected} on F E D C B A: native starts {string.Join(" ", player.Started)}");
            });
        }
        await DisabledProjectionsAsync(Path.Combine(directory, "disabled-projections.sqlite"));
        await InterruptedProjectionAsync(Path.Combine(directory, "manual-interruption.sqlite"));
        await FailedSuccessorAsync(Path.Combine(directory, "manual-failure.sqlite"));
        await InterruptedHandoffAsync(Path.Combine(directory, "manual-handoff.sqlite"));
    }

    private static Task DisabledProjectionsAsync(string path) => PlaybackTestUiContext.RunAsync(async _ =>
    {
        var north = Guid.NewGuid();
        var south = Guid.NewGuid();
        var player = new HandoffAudio();
        var live = new MainViewModel(new PlaybackOwnership(),player,path);
        live.ConfigureAudioSourceRecordersForTest(north,south);
        await live.StartForTestAsync();
        foreach (var (id,group,server) in new[]{("first","1",north),("remove","7",north),("other","7",south),("top","1",north)})
        {
            await live.AddForTestAsync(id,serverId:server,talkgroup:group,previouslyPlayed:true);
            await live.MarkCompletedForTestAsync(id,server);
        }
        var display = new LiveCallDisplay(live.Calls,favorite: c => c.CardMetadata?.TalkgroupId == "7");
        display.SetServers([north,south]);
        display.Observe();
        var pane = display.ForServer(north);
        var entered = LiveHistoryHandoffTests.Signal();
        var finish = LiveHistoryHandoffTests.Signal();
        player.Playing = (id,t) => id=="first" && entered.TrySetResult() ? finish.Task.WaitAsync(t) : Task.CompletedTask;
        var tap = live.PressVisibleCardForTestAsync(live.CardForTest("first",north));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await live.AddForTestAsync("pending-disabled",serverId:north,talkgroup:"7");
        await live.AddForTestAsync("pending-normal",serverId:south,talkgroup:"7");
        var removed = live.CardForTest("remove",north);
        await live.ApplyGroupForTestAsync("7",true);
        await live.ApplyGroupForTestAsync("7",false);
        LiveHistoryHandoffTests.Check(!await live.IsPendingForTestAsync("pending-disabled",north) &&
            display.CombinedCards.Select(c=>c.BackendId).SequenceEqual(["top","other","first"]) &&
            pane.Select(c=>c.BackendId).SequenceEqual(["top","first"]) &&
            display.Favorites.Select(c=>c.BackendId).SequenceEqual(["other"]) && !removed.IsMutedByFilter,
            "Disable must remove the exact scoped identities from every projection and preserve survivor order after Enable.");
        finish.SetResult();
        await tap.WaitAsync(TimeSpan.FromSeconds(10));
        await live.ResumedQueue.WaitAsync(TimeSpan.FromSeconds(10));
        LiveHistoryHandoffTests.Check(player.Started.SequenceEqual(["first","other","top","pending-normal"]),
            $"A removed entry or excluded pending recording replayed: {string.Join(", ",player.Started)}");
        display.Detach();
        Console.WriteLine("PASS Disable during traversal removes Combined, recorder and Favorites cards; Enable preserves exact starts first, other, top, pending-normal");
    });

    private static Task InterruptedProjectionAsync(string path) => PlaybackTestUiContext.RunAsync(async ui =>
    {
        var north = Guid.NewGuid();
        var south = Guid.NewGuid();
        var player = new HandoffAudio();
        var favorites = new FavoriteTalkgroupSnapshot([new(south, "id:SYS", "", "id:PRIORITY")]);
        var live = new MainViewModel(new PlaybackOwnership(), player, path, favorites);
        live.ConfigureAudioSourceRecordersForTest(north, south);
        await live.StartForTestAsync();
        live.TrackInterruptionsForTest(TimeProvider.System);
        live.AudioIdentityForTest = card => (card.ServerId == north ? "north/" : "south/") + card.BackendId;

        foreach (var (server, id) in new[] { (north, "shared"), (south, "shared"), (north, "above") })
        {
            await live.AddForTestAsync(id, serverId: server, previouslyPlayed: true);
            await live.MarkCompletedForTestAsync(id, server);
        }
        live.VisibleServerForTest = north;
        var entered = LiveHistoryHandoffTests.Signal();
        var end = LiveHistoryHandoffTests.Signal();
        player.Playing = (id, token) => id == "north/shared" && entered.TrySetResult() ? end.Task.WaitAsync(token) : Task.CompletedTask;
        var pass = live.PressVisibleCardForTestAsync(live.CardForTest("shared", north));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await live.PressSystemPauseForTestAsync();
        await live.SignalInterruptionForTestAsync(LiveInterruptionSource.NativeAudio, true, beganAt: DateTimeOffset.UtcNow.AddHours(-1));
        var addOrdinary = live.AddForTestAsync("ordinary", serverId: north);
        var addPriority = live.AddForTestAsync("priority", serverId: south, talkgroup: "priority");
        await Task.WhenAll(addOrdinary, addPriority);
        live.VisibleServerForTest = south;
        var updated = live.CardForTest("above", north);
        var snapshot = updated.LiveState!.Read();
        updated.LiveState.Observe(snapshot with { Metadata = snapshot.Metadata with { DurationSeconds = 100 } }, 0);
        updated.ApplyLiveUpdate();
        end.SetResult();
        await ui.WaitForStateAsync(() => !live.ManualNativeRequestActiveForTest, TimeSpan.FromSeconds(5));
        await live.PressSystemPlayForTestAsync();
        LiveHistoryHandoffTests.Check(!pass.IsCompleted && player.Started.SequenceEqual(["north/shared"]) &&
            updated.CardMetadata?.DurationSeconds == 100 && !live.HasInterruptCheckpointForTest,
            "Pause and platform interruption between captured cards must retain the cursor through view and metadata changes.");
        await live.SignalInterruptionForTestAsync(LiveInterruptionSource.NativeAudio, false);
        await pass.WaitAsync(TimeSpan.FromSeconds(5));
        await live.ResumedQueue.WaitAsync(TimeSpan.FromSeconds(5));
        string[] expected = ["north/shared", "north/above", "south/priority", "north/ordinary"];
        LiveHistoryHandoffTests.Check(player.Started.SequenceEqual(expected) && player.Completed.SequenceEqual(expected),
            "The north pass must finish after resume before automatic Favorites priority can reorder the multi-recorder burst.");
        Console.WriteLine($"PASS Separate recorder, pause, interruption and priority handoff: {string.Join(" ", player.Started)}");
    });

    private static Task InterruptedHandoffAsync(string path) => PlaybackTestUiContext.RunAsync(async ui =>
    {
        var audio = new HandoffAudio();
        var live = new MainViewModel(new PlaybackOwnership(), audio, path);
        await live.StartForTestAsync();
        live.TrackInterruptionsForTest(TimeProvider.System);
        await live.AddForTestAsync("top", previouslyPlayed: true);
        await live.MarkCompletedForTestAsync("top");
        var entered = LiveHistoryHandoffTests.Signal();
        var finish = LiveHistoryHandoffTests.Signal();
        audio.Playing = (id, token) => id == "top" && entered.TrySetResult() ? finish.Task.WaitAsync(token) : Task.CompletedTask;
        var manual = live.PressVisibleCardForTestAsync(live.CardForTest("top"));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await live.DeliverForTestAsync("pending");
        await live.SignalInterruptionForTestAsync(LiveInterruptionSource.Background, true);
        finish.SetResult();
        await ui.WaitForStateAsync(() => !live.ManualNativeRequestActiveForTest, TimeSpan.FromSeconds(5));
        LiveHistoryHandoffTests.Check(!manual.IsCompleted && audio.Started.SequenceEqual(["top"]),
            "A blocked handoff must retain ownership after the last native end.");
        await live.SignalInterruptionForTestAsync(LiveInterruptionSource.Background, false);
        await manual.WaitAsync(TimeSpan.FromSeconds(5));
        await live.ResumedQueue.WaitAsync(TimeSpan.FromSeconds(5));
        LiveHistoryHandoffTests.Check(live.ResumeRequests == 1 && audio.Started.SequenceEqual(["top", "pending"]),
            "Unblocking must wake the single pending handoff without requiring another arrival.");
        Console.WriteLine("PASS A platform interruption at the last manual end hands off exactly once");
    });

    private static Task FailedSuccessorAsync(string path) => PlaybackTestUiContext.RunAsync(async _ =>
    {
        var player = new HandoffAudio();
        var live = new MainViewModel(new PlaybackOwnership(), player, path);
        await live.StartForTestAsync();
        foreach (var id in new[] { "first", "missing", "muted", "revoked", "last" })
        {
            await live.AddForTestAsync(id, previouslyPlayed: true);
            await live.MarkCompletedForTestAsync(id);
        }
        var timeline = live.Calls.ToArray();
        live.MutedForTest = "muted";
        live.PrepareForTest = (id, _) =>
        {
            if (id == "missing")
            {
                // Account ownership changes after the capture and before this later entry.
                live.CardForTest("revoked").RecordingAccess = new(RecordingOrigin.Live, false, "replacement");
                throw new IOException("Fixture audio is unavailable.");
            }
            return Task.CompletedTask;
        };
        var posts = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        var previousPost = MainThread.PostForTest;
        MainThread.PostForTest = posts.Enqueue;
        try
        {
            await live.PressVisibleCardForTestAsync(live.CardForTest("first")).WaitAsync(TimeSpan.FromSeconds(10));
            await live.ResumedQueue.WaitAsync(TimeSpan.FromSeconds(5));
            while (posts.TryDequeue(out var post)) post();
            LiveHistoryHandoffTests.Check(player.Started.SequenceEqual(["first", "last"]) && player.Completed.SequenceEqual(player.Started) &&
                live.ActiveLiveCard == null && live.Calls.SequenceEqual(timeline),
                "An unavailable, muted or revoked successor must be skipped once, including when all UI posts arrive after playback.");
        }
        finally { MainThread.PostForTest = previousPost; }
        Console.WriteLine("PASS Manual starts first, last through failed preparation, mute, revoked identity and delayed UI delivery");
    });
}
