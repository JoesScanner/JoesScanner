using JoesScanner.Services;
using JoesScanner.ViewModels;

internal static partial class IntelligentLivePlaybackTests
{
    private static readonly TimeSpan FavoritesTimeout = TimeSpan.FromSeconds(10);

    private static async Task RunFavoritesTraversalAsync(string directory)
    {
        var previous = AppPaths.DatabaseDirectory;
        AppPaths.DatabaseDirectory = directory;
        try
        {
            await FavoritesDisplayOrderAsync(Path.Combine(directory, "favorites-arrival.db"));
            await FavoritesCompletedAndViewAsync(Path.Combine(directory, "favorites-completed.db"));
            await FavoritesFiltersAndLateAudioAsync(Path.Combine(directory, "favorites-filters.db"));
            await FavoritesMembershipChangesAsync(Path.Combine(directory, "favorites-membership.db"));
            await FavoritesSelectionRequestsAsync(Path.Combine(directory, "favorites-requests.db"));
            await FavoritesBoundaryCanceledAsync(Path.Combine(directory, "favorites-stop.db"), stop: true);
            await FavoritesBoundaryCanceledAsync(Path.Combine(directory, "favorites-jump.db"), stop: false);
            await FavoritesOneShotAsync(Path.Combine(directory, "favorites-one-shot.db"));
            await FavoritesSourceChangeAsync(Path.Combine(directory, "favorites-source-change.db"));
        }
        finally
        {
            AppPaths.DatabaseDirectory = previous;
        }
    }

    private static async Task<MainViewModel> OpenFavoritesAsync(string path, HandoffAudio player,
        params (Guid Server, string Talkgroup)[] members)
    {
        var live = new MainViewModel(new PlaybackOwnership(), player, path);
        live.ConfigureAudioSourceRecordersForTest(ServerA, ServerB);
        await live.SetAudioFavoritesForTestAsync(members);
        live.UseFavoritesViewForTest(live.IsFavoriteForTest);
        await live.StartForTestAsync();
        return live;
    }

    private static async Task FavoritesDisplayOrderAsync(string path)
    {
        var player = new HandoffAudio();
        var live = await OpenFavoritesAsync(path, player, (ServerA, "101"), (ServerB, "202"));
        live.AudioIdentityForTest = card => (card.ServerId == ServerA ? "A/" : "B/") + card.BackendId;
        live.PlaybackSpeedStep = 1;
        live.PlaybackOptionsForTest = Defaults with { WarningThreshold = 2, JumpThreshold = 3 };
        await live.AddForTestAsync("same-id", serverId: ServerA, talkgroup: "101", recordedAt: Now.AddMinutes(5), previouslyPlayed: true);
        await live.AddForTestAsync("ordinary-old", serverId: ServerB, talkgroup: "101", recordedAt: Now);
        await live.AddForTestAsync("same-id", serverId: ServerB, talkgroup: "202", recordedAt: Now.AddMinutes(-5), previouslyPlayed: true);
        await live.AddForTestAsync("ordinary-newer", serverId: ServerA, talkgroup: "303");

        var entered = LiveHistoryHandoffTests.Signal();
        var finish = LiveHistoryHandoffTests.Signal();
        player.Playing = (id, token) =>
        {
            if (id != "A/same-id")
                return Task.CompletedTask;
            entered.TrySetResult();
            return finish.Task.WaitAsync(token);
        };
        var tap = live.PressVisibleCardForTestAsync(live.CardForTest("same-id", ServerA));
        await entered.Task.WaitAsync(FavoritesTimeout);
        await live.ReadBacklogForTestAsync();
        Check(live.BacklogWarningForTest && !live.BacklogJumpForTest && player.Started.SequenceEqual(["A/same-id"]),
            "Favorites replay must show the backlog warning without starting an automatic Jump.");
        finish.SetResult();
        await tap.WaitAsync(FavoritesTimeout);
        await live.ResumedQueue.WaitAsync(FavoritesTimeout);

        Check(player.Completed.SequenceEqual(["A/same-id", "B/same-id", "B/ordinary-old", "A/ordinary-newer"]),
            "Recorder-scoped Favorites must play in displayed order before either pending ordinary call.");
        Check(player.Rates.SequenceEqual([1.25, 1, 1.25, 1]),
            "Favorites catch-up speed must only consider later Favorites. The ordinary tail is separate.");
        Check(!await live.IsPendingForTestAsync("ordinary-old", ServerB) &&
            !await live.IsPendingForTestAsync("same-id", ServerA) && !await live.IsPendingForTestAsync("same-id", ServerB),
            "Both ordinary recordings must stay eligible after the manual pass and complete independently.");
        Check(!live.AutoPlayForTest && live.OpenedTransportsForTest == 2,
            "Manual replay must preserve AutoPlay and both recorder transports.");
        Console.WriteLine("PASS Favorites traverse displayed recorder-scoped identities and hand off to all eligible pending audio");
    }

    private static async Task FavoritesCompletedAndViewAsync(string path)
    {
        var player = new HandoffAudio();
        var live = await OpenFavoritesAsync(path, player, (ServerA, "1"), (ServerB, "2"));
        await live.AddForTestAsync("selected", talkgroup: "1", previouslyPlayed: true);
        await live.AddForTestAsync("completed-shown", serverId: ServerB, talkgroup: "2", previouslyPlayed: true);
        await live.AddForTestAsync("completed-offscreen", serverId: ServerB, talkgroup: "2", visible: false);
        await live.AddForTestAsync("completed-ordinary", talkgroup: "3");
        await live.AddForTestAsync("pending-tail", talkgroup: "1");
        await live.MarkCompletedForTestAsync("completed-shown", ServerB);
        await live.MarkCompletedForTestAsync("completed-offscreen", ServerB);
        await live.MarkCompletedForTestAsync("completed-ordinary");

        var entered = LiveHistoryHandoffTests.Signal();
        var finish = LiveHistoryHandoffTests.Signal();
        player.Playing = (id, token) =>
        {
            if (id != "selected")
                return Task.CompletedTask;
            entered.TrySetResult();
            return finish.Task.WaitAsync(token);
        };
        var tap = live.PressVisibleCardForTestAsync(live.CardForTest("selected"));
        await entered.Task.WaitAsync(FavoritesTimeout);
        live.EvictCardForTest(live.CardForTest("completed-shown", ServerB));
        live.UseFavoritesViewForTest(null);
        live.VisibleServerForTest = ServerA;
        Check(player.Started.SequenceEqual(["selected"]) && !tap.IsCompleted,
            "Changing the displayed view must leave the native selection alone.");
        finish.SetResult();
        await tap.WaitAsync(FavoritesTimeout);
        await live.ResumedQueue.WaitAsync(FavoritesTimeout);
        Check(player.Completed.SequenceEqual(["selected", "completed-shown", "pending-tail"]),
            "Replay only completed Favorites captured in the originating view, even after changing views or eviction.");
        Check(!await live.IsPendingForTestAsync("completed-shown", ServerB) && !live.Calls.Contains(live.CardForTest("completed-shown", ServerB)),
            "Replaying a completed row must preserve its terminal disposition.");
        Console.WriteLine("PASS Favorites replay captured completed cards with compacted payloads after changing the displayed recorder");
    }

    private static async Task FavoritesFiltersAndLateAudioAsync(string path)
    {
        var player = new HandoffAudio();
        var live = await OpenFavoritesAsync(path, player, (ServerA, "1"), (ServerA, "selected-muted"), (ServerA, "muted"), (ServerA, "disabled"));
        await live.AddForTestAsync("selected-muted", talkgroup: "selected-muted", previouslyPlayed: true);
        await live.AddForTestAsync("muted", talkgroup: "muted");
        await live.AddForTestAsync("disabled", talkgroup: "disabled");
        await live.AddForTestAsync("unavailable", talkgroup: "1", audio: false);
        await live.AddForTestAsync("late", talkgroup: "1", audio: false);
        await live.AddForTestAsync("failed-prepare", talkgroup: "1");
        await live.AddForTestAsync("final", talkgroup: "1");
        live.MutedForTest = "selected-muted";
        live.HiddenForTest = "disabled";
        live.PrepareForTest = (id, _) => id == "failed-prepare"
            ? Task.FromException(new IOException("Synthetic unavailable recording."))
            : Task.CompletedTask;

        var entered = LiveHistoryHandoffTests.Signal();
        var finish = LiveHistoryHandoffTests.Signal();
        player.Playing = (id, token) =>
        {
            if (id != "selected-muted")
                return Task.CompletedTask;
            entered.TrySetResult();
            return finish.Task.WaitAsync(token);
        };
        var tap = live.PressVisibleCardForTestAsync(live.CardForTest("selected-muted"));
        await entered.Task.WaitAsync(FavoritesTimeout);
        live.MutedForTest = "muted";
        await live.AddForTestAsync("late", talkgroup: "1", visible: false);
        finish.SetResult();
        await tap.WaitAsync(FavoritesTimeout);
        await live.ResumedQueue.WaitAsync(FavoritesTimeout);
        await live.AddForTestAsync("unavailable", talkgroup: "1", visible: false);
        await live.StartQueueForTestAsync().WaitAsync(FavoritesTimeout);

        Check(player.Started.SequenceEqual(["selected-muted", "late", "final", "unavailable"]) && player.Completed.SequenceEqual(player.Started),
            "Only the explicit selection can bypass filtering. In-order late audio plays once and failed or missing audio cannot stall.");
        Check(!await live.IsPendingForTestAsync("muted") && !await live.IsPendingForTestAsync("disabled") &&
            !await live.IsPendingForTestAsync("unavailable"), "Filtered candidates are skipped. A subsequent audio repair stays eligible.");
        Console.WriteLine("PASS Favorites respect Mute and Disable, bypass unavailable audio, and admit late audio ahead of the cursor");
    }

    private static async Task FavoritesMembershipChangesAsync(string path)
    {
        var player = new HandoffAudio();
        var live = await OpenFavoritesAsync(path, player, (ServerA, "1"), (ServerA, "2"), (ServerB, "4"));
        await live.AddForTestAsync("now-playing", talkgroup: "1", previouslyPlayed: true);
        await live.AddForTestAsync("removed", talkgroup: "2", previouslyPlayed: true);
        await live.MarkCompletedForTestAsync("removed");
        await live.AddForTestAsync("added-completed", talkgroup: "3");
        await live.MarkCompletedForTestAsync("added-completed");
        await live.AddForTestAsync("added-pending", talkgroup: "3");
        await live.AddForTestAsync("retained", serverId: ServerB, talkgroup: "4", previouslyPlayed: true);
        await live.MarkCompletedForTestAsync("retained", ServerB);

        var entered = LiveHistoryHandoffTests.Signal();
        var finish = LiveHistoryHandoffTests.Signal();
        player.Playing = (id, token) =>
        {
            if (id != "now-playing")
                return Task.CompletedTask;
            entered.TrySetResult();
            return finish.Task.WaitAsync(token);
        };
        var tap = live.PressVisibleCardForTestAsync(live.CardForTest("now-playing"));
        await entered.Task.WaitAsync(FavoritesTimeout);
        await live.SetAudioFavoritesForTestAsync((ServerA, "3"), (ServerB, "4"));
        Check(!tap.IsCompleted && player.Started.SequenceEqual(["now-playing"]),
            "Removing the current Favorite must leave its audio alone.");
        finish.SetResult();
        await tap.WaitAsync(FavoritesTimeout);
        await live.ResumedQueue.WaitAsync(FavoritesTimeout);
        Check(player.Started.SequenceEqual(["now-playing", "retained", "added-pending"]) && player.Completed.SequenceEqual(player.Started) &&
            !await live.IsPendingForTestAsync("removed"), "The next boundary must use current membership without adding completed cards from outside the capture.");
        Console.WriteLine("PASS Membership changes affect the next Favorites choice without interrupting the clip or expanding completed replay");
    }

    private static async Task FavoritesSelectionRequestsAsync(string path)
    {
        var player = new HandoffAudio();
        var live = await OpenFavoritesAsync(path, player, (ServerA, "1"));
        foreach (var id in new[] { "playing", "fail", "obsolete", "newest", "tail" })
        {
            await live.AddForTestAsync(id, talkgroup: "1", previouslyPlayed: true);
            await live.MarkCompletedForTestAsync(id);
        }
        var entered = LiveHistoryHandoffTests.Signal();
        var holdCurrent = LiveHistoryHandoffTests.Signal();
        var preparingOld = LiveHistoryHandoffTests.Signal();
        var obsoleteReply = LiveHistoryHandoffTests.Signal();
        player.Playing = (id, token) =>
        {
            if (id != "playing")
                return Task.CompletedTask;
            entered.TrySetResult();
            return holdCurrent.Task.WaitAsync(token);
        };
        live.PrepareForTest = async (id, _) =>
        {
            if (id == "fail")
                throw new IOException("Synthetic missing Favorite.");
            if (id == "obsolete")
            {
                preparingOld.TrySetResult();
                await obsoleteReply.Task;
            }
        };
        var original = live.PressVisibleCardForTestAsync(live.CardForTest("playing"));
        await entered.Task.WaitAsync(FavoritesTimeout);
        await live.PressVisibleCardForTestAsync(live.CardForTest("fail")).WaitAsync(FavoritesTimeout);
        Check(player.Started.SequenceEqual(["playing"]) && !original.IsCompleted,
            "A failed Favorite preparation must preserve the active clip and its traversal.");

        var obsolete = live.PressVisibleCardForTestAsync(live.CardForTest("obsolete"));
        await preparingOld.Task.WaitAsync(FavoritesTimeout);
        await live.PressVisibleCardForTestAsync(live.CardForTest("newest")).WaitAsync(FavoritesTimeout);
        obsoleteReply.SetResult();
        await Task.WhenAll(original, obsolete, live.ResumedQueue).WaitAsync(FavoritesTimeout);
        Check(player.Started.SequenceEqual(["playing", "newest", "tail"]) && player.Completed.SequenceEqual(["newest", "tail"]),
            "Only the latest successful selection can replace Favorites playback or determine the first native start.");
        Console.WriteLine("PASS Failed and superseded Favorites preparations preserve the right native owner and traversal");
    }

    private static async Task FavoritesBoundaryCanceledAsync(string path, bool stop)
    {
        var player = new HandoffAudio();
        var live = await OpenFavoritesAsync(path, player, (ServerA, "1"));
        await live.AddForTestAsync("selected", talkgroup: "1", previouslyPlayed: true);
        await live.AddForTestAsync("retired-favorite", talkgroup: "1", previouslyPlayed: true);
        await live.MarkCompletedForTestAsync("retired-favorite");
        await live.AddForTestAsync("newest-ordinary", talkgroup: "2");
        var preparing = LiveHistoryHandoffTests.Signal();
        var release = LiveHistoryHandoffTests.Signal();
        live.PrepareForTest = async (id, _) =>
        {
            if (id == "retired-favorite")
            {
                preparing.TrySetResult();
                await release.Task;
            }
        };
        var oldTraversal = live.PressVisibleCardForTestAsync(live.CardForTest("selected"));
        await preparing.Task.WaitAsync(FavoritesTimeout);

        if (stop)
            await live.StopForTestAsync().WaitAsync(FavoritesTimeout);
        else
            await live.JumpForTestAsync().WaitAsync(FavoritesTimeout);
        release.SetResult();
        await oldTraversal.WaitAsync(FavoritesTimeout);
        await live.ResumedQueue.WaitAsync(FavoritesTimeout);
        Check(player.Completed.SequenceEqual(stop ? new[] { "selected" } : ["selected", "newest-ordinary"]),
            "The retired durable Favorites read must stay fenced after the Stop or Jump action.");
        if (stop)
            await live.PressPlayStopForTestAsync().WaitAsync(FavoritesTimeout);
        await live.AddForTestAsync("fresh", talkgroup: "2");
        await live.StartQueueForTestAsync().WaitAsync(FavoritesTimeout);
        await live.ResumedQueue.WaitAsync(FavoritesTimeout);
        Check(player.Completed.LastOrDefault() == "fresh" && !player.Started.Contains("retired-favorite"),
            "Later arrivals must resume in the regular queue without reviving the retired Favorites pass.");
        Console.WriteLine(stop
            ? "PASS Stop fences the old Favorites read and fresh Play starts at Live"
            : "PASS Jump to Live fences a delayed Favorites read and switches to normal audio");
    }

    private static async Task FavoritesOneShotAsync(string path)
    {
        var player = new HandoffAudio();
        var live = await OpenFavoritesAsync(path, player, (ServerA, "1"));
        await live.SetAudioForTestAsync(false);
        await live.AddForTestAsync("first", talkgroup: "1", previouslyPlayed: true);
        await live.AddForTestAsync("second", talkgroup: "1", previouslyPlayed: true);
        var entered = LiveHistoryHandoffTests.Signal();
        var finish = LiveHistoryHandoffTests.Signal();
        player.Playing = (id, token) => id == "first" && entered.TrySetResult() ? finish.Task.WaitAsync(token) : Task.CompletedTask;
        var tap = live.PressVisibleCardForTestAsync(live.CardForTest("first"));
        await entered.Task.WaitAsync(FavoritesTimeout);
        await live.PressSystemPauseForTestAsync();
        await live.PressSystemPlayForTestAsync();
        finish.SetResult();
        await tap.WaitAsync(FavoritesTimeout);
        Check(player.Started.SequenceEqual(["first"]) && player.Completed.SequenceEqual(["first"]) && !live.IsAudioEnabledForTest,
            "Running Favorites with Audio Off must play just the explicit selection.");
        await live.StopForTestAsync();
        await live.PressVisibleCardForTestAsync(live.CardForTest("second")).WaitAsync(FavoritesTimeout);
        Check(player.Completed.SequenceEqual(["first", "second"]) && live.OpenedTransportsForTest == 2 &&
            !live.IsAudioEnabledForTest && !live.AutoPlayForTest, "Stopped Favorites must stay one-shot with both settings and transports unchanged.");
        Console.WriteLine("PASS Favorites taps stay one-shot with Audio Off, running or stopped");
    }

    private static Task FavoritesSourceChangeAsync(string path) => PlaybackTestUiContext.RunAsync(async ui =>
    {
        var player = new HandoffAudio();
        var live = await OpenFavoritesAsync(path, player, (ServerA, "1"), (ServerB, "2"));
        live.ChooseLiveAudioSource(LiveAudioSource.Favorites);
        live.PlaybackOptionsForTest = Defaults with { SourceMode = LiveAudioSourceMode.SelectedOnly };
        await live.WaitForSourceForTestAsync();
        await live.ResumedQueue;
        foreach (var (id, recorder, group) in new[] { ("selected", ServerA, "1"), ("above", ServerB, "2") })
        {
            await live.AddForTestAsync(id, serverId: recorder, talkgroup: group, previouslyPlayed: true);
            await live.MarkCompletedForTestAsync(id, recorder);
        }
        var preparing = LiveHistoryHandoffTests.Signal();
        var finish = LiveHistoryHandoffTests.Signal();
        live.PrepareForTest = async (id, token) =>
        {
            if (id == "above")
            {
                preparing.TrySetResult();
                await finish.Task.WaitAsync(token);
            }
        };
        var floor = live.PlaybackFloorForTest;
        var selection = live.PressVisibleCardForTestAsync(live.CardForTest("selected"));
        await preparing.Task.WaitAsync(FavoritesTimeout);
        live.ChooseLiveAudioSource(LiveAudioSource.Recorder(ServerB));
        await live.WaitForSourceForTestAsync();
        await live.AddForTestAsync("new-source", serverId: ServerB, talkgroup: "3");
        Check(player.Started.SequenceEqual(["selected"]) && !selection.IsCompleted,
            "Changing the automatic source must preserve manual ownership during successor preparation.");
        finish.SetResult();
        await selection.WaitAsync(FavoritesTimeout);
        await live.ResumedQueue.WaitAsync(FavoritesTimeout);
        Check(player.Started.SequenceEqual(["selected", "above", "new-source"]) && live.PlaybackFloorForTest == floor,
            "The captured pass must finish before the new automatic source is heard.");
        Console.WriteLine("PASS Automatic source changes preserve the manual cursor through preparation");
    });
}
