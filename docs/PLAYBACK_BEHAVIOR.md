# Playback ordering and ownership

This is the canonical ordering contract for Live and History.

## Automatic Live playback

SQLite admits each recording under its recorder, endpoint, account and recording ID. The first admission assigns a durable arrival sequence. The journal tracks pending audio independently of the visible cards. Readiness, entitlement, the selected audio source, talkgroup filters, grouping, Favorites priority and recovery boundaries determine which pending recording may play next. The waiting indicator counts eligible ready recordings.

ING-06 applies when Audio Off is selected in the middle of a clip as well as when a listening run starts silently. Pending automatic recordings within the current recorder and account playback boundaries reach terminal silent dispositions, including recordings without audio references. New silent arrivals are processed individually. This transition requires no later recorder poll, download, elapsed recording duration or player callback. ING-07 establishes an ordered boundary when Audio On resumes.

During ordinary automatic listening, the first native start presents a recording at the top of the Live timeline. During explicit manual review or with Audio Off, eligible arrivals appear immediately. Turning Audio Off also presents retained eligible observations from the current recorder sessions. Existing cards retain their relative order. A native end confirms completion in the journal. Completion alone leaves the display in place. A metadata correction updates the existing card. A completed or skipped journal entry retains its disposition across later observations, grouping changes and payload compaction.

```mermaid
flowchart TD
    Receive[Recorder observation or revision] --> Journal[Deduplicate and update the durable journal]
    Journal --> Monitor[Update monitoring, notifications and applicable alerts]
    Journal -->|Audio Off or manual review, eligible admission| Prepend
    Journal --> Ready{Eligible pending audio?}
    Ready -->|Yes| Scheduler[Automatic scheduler]
    Scheduler -->|Automatic playback owns audio| Player[Prepare and authorize one recording]
    Player --> Start[Native playback starts]
    Start -->|First start this session| Prepend[Prepend one card]
    Start --> End[Confirmed native end]
    End --> Commit[Commit this pending recording as completed]
    Commit --> Scheduler
```

## System and talkgroup filtering

A recording is owned by its recorder profile, archive and authorized account. Its recording ID identifies the transmission. Its filter membership is the recorder profile, system and talkgroup. Protected and credentialed archive discoveries and system rules are account scoped. Receiver, site and transmitting radio describe the capture. Moving between them never changes a talkgroup's membership.

Use the recorder's system ID and target ID independently. Without an ID, use a normalized label in that component's namespace. A label matching one known stable identity can follow enrichment. A duplicate label cannot merge two stable IDs. A recording without system evidence has no system rule. Favorites and grouping retain their own established membership policies. Their choice of candidate is still subject to the Live filter.

| Effective state | Automatic and traversal successors | Explicit Live tap | Live presentation and alerts |
| --- | --- | --- | --- |
| Normal | Eligible | Eligible | Present once at admission during manual review or Audio Off, otherwise at native start. Normal alert preferences apply. |
| Muted | Skip | Eligible | Show admitted cards with a mute indicator. Eligible address and transmission alerts still apply. |
| Disabled | Skip | Skip | Remove existing cards from every Live projection and suppress new cards and alerts. |

A talkgroup's explicit state overrides its system. Toggling off an effective restriction writes Normal for that row, including when the restriction was inherited. The catalog identifies explicit, inherited, migrated and default states. Disabling a row removes matching cards in place and retires pending audio. Re-enabling applies to future eligible recordings. Late metadata updates must not republish an excluded card. A captured manual sequence skips an excluded entry and proceeds from its cursor. The other cards keep their relative positions.

A muted arrival appears immediately for explicit review. On an edit, retained pending observations that become muted appear in arrival order. Sync reads the selected recorder’s receiver, site and talkgroup lookups. The editor combines system and target identities from that catalog with locally observed calls. Filter preferences are saved on this device. History remains an independent archive and can be searched and played subject to its own filters, access and entitlement. This supersedes the earlier description that both Disable and Mute retained cards for explicit Live review.

```mermaid
flowchart TD
    observation[Recording metadata] --> identity[Recorder + System + Talkgroup]
    identity --> evaluate{Effective filter}
    evaluate -->|Disabled| exclude[Remove Live cards and skip pending audio]
    evaluate -->|Muted| mute[Present muted card and allow explicit review]
    evaluate -->|Normal| pending[Eligible hidden pending queue]
    pending -->|Audio Off or manual review| timeline
    pending --> automatic[Automatic owner]
    mute --> manual[Explicit manual owner]
    manual --> native[Native start]
    automatic --> native
    native --> timeline[Prepend once or retain existing position]
```

### Saved rules and migration

Version 3 uses separate storage keys for canonical rules and account-scoped discovery. Version 2 data is retained. The application uses local recording evidence containing actual system metadata to match a historical receiver/site/talkgroup path. Shared v2 discovery triples without system evidence cannot establish membership. Receiver and site rules can map to observed leaves within one evidenced system. A receiver rule spanning multiple systems remains unresolved. They cannot establish a system-wide default. A mapping requires agreement across the observed paths for that leaf and an unambiguous canonical destination for each path. New evidence can withdraw a derived mapping. Explicit v3 settings take precedence. Unresolved legacy rules remain in saved profiles and the editor reports them. New profiles include explicit Normal overrides and retained legacy entries. Opening Settings restores the selected profile name and keeps the current edited rules. Explicitly applying a profile loads its saved snapshot. Saving an account-specific copy preserves the legacy profile.

## Manual Live playback

The view supplies the actual ordered card collection for Combined, the selected recorder panel or Favorites. At the tap, capture the selected identity and the identities above it, walking toward index zero. Retain their card objects for audio acquisition and late metadata. The capture fixes membership and relative order even when arrivals, view switches or card eviction occur.

Prepare and authorize the selected recording before replacing the current request. A newer selection retires an older preparation. A failed replacement preparation leaves the current playback owner in control. Once accepted, a **single manual request** owns the player and the gaps between its entries. Each confirmed clip, unavailable recording or ineligible entry advances the cursor one position. Recheck recorder and account ownership, entitlement and filters at playback. An explicit tap may play a muted card. A removed Favorite can be skipped and a newly added Favorite can join a future capture.

With Audio On, review continues to the top, including when monitoring is stopped. With Audio Off or the automatic queue paused, the explicit selection plays one recording and preserves the prior listening state. Manual review preserves the saved Audio and AutoPlay settings and the listening state. At exhaustion, a running, audio-enabled session hands off once to eligible pending playback. An interrupted automatic recording that still has a pending disposition remains subject to the existing recovery policy. A confirmed manual end can complete that particular pending recording. Reviewing a completed card leaves its durable state and the automatic playback floor intact.

For a display of **F, E, D, C, B, A**, tapping **C** plays **C, D, E, F**. If **G** and **H** arrive during C and are next in the automatic order, the full sequence is **C, D, E, F, G, H**. G and H appear as they arrive. The captured C-through-F sequence keeps its order, and playing G and H later leaves their cards in place.

```mermaid
stateDiagram-v2
    [*] --> Automatic
    Automatic --> Manual: Prepared Live selection
    Manual --> Manual: Next captured card, or replacement selection
    Manual --> Paused: Pause or platform interruption
    Paused --> Manual: Resume same recording or cursor
    Manual --> Automatic: Exhausted and listening with Audio On
    Manual --> Idle: Review ended while stopped or with Audio Off
    Manual --> Automatic: Explicit Jump to Live
    Automatic --> History: Open History
    Manual --> History: Open History, retire manual request
    History --> Automatic: Return to running Live at its listening edge
    History --> Idle: Return while stopped
    Manual --> Idle: Explicit Stop
    Idle --> Manual: Prepared Live selection
```

## Live transport

- Previous and Next select adjacent cards in the currently visible projection, including Favorites. A prepared selection starts a new pass using that view.
- An accepted Jump to Live returns the active Combined, Favorites, or Separate view to its newest visible position and resumes visual follow even when the selected audio source has no eligible recording (or the visible list is empty). This visual action is independent of the audio-target search and resets only that view's New Calls count. With eligible audio, Jump retains its existing playback boundary and backlog-skipping behavior; admissions after the boundary remain eligible. Authorized History still has access to older recordings. The separate New Calls control never changes audio or queue state.

### Live reading

- Visual Live-follow starts at the actual top of each list. Scrolling the first card partly out of view is enough to leave the edge. While reading, the display preserves a retained card and its viewport offset where native layout permits. Transcript growth or correction keeps the same recording card, and transcript-only updates leave playback alone.
- A layout-driven scroll after a prepend cannot establish reader intent. A following viewport returns to the newest presented card even if native layout finishes after the initial scroll adjustment. A deliberate scroll away retains the reader's anchor.
- Combined, Favorites and each recorder panel retain their own reading position and **New Calls** count. Count newly presented cards while reading if the card is still in that projection. Metadata updates and Favorite edits can change the displayed content independently of that count.
- **New Calls** scrolls just its own list to the newest card and clears its count, as does deliberately scrolling back to the edge. Monitoring, audio playback and the durable queue continue at their current positions.
- **Waiting** counts eligible ready automatic audio and excludes the active recording. **Jump to Live** still applies the audio and queue boundary described above. Stop retires deferred scroll work while retaining displayed cards, and a fresh listening session resets the reading positions and counts.
- Replay preserves each existing card's slot in Combined, recorder and Favorites views. A reader who has scrolled away keeps their anchor as new cards are presented.
- A meaningful Live transcript revised after its initial text receives a 650 ms blue tint in the transcript area. Reduced motion uses a steady tint for the same interval. An equivalent or stale observation gives no feedback. Recycling a card, switching views or leaving Live retires pending feedback.

Run the native smoke test in an interactive Windows session with `dotnet run --project tests/WindowsLiveReading.Smoke -c Debug`. The unpackaged fixture uses synthetic cards and measures the real CollectionView anchor through card prepends, active-card changes and transcript corrections.

## Listening sessions

- A clean launch and explicit Stop followed by Play start fresh. A fresh listening session excludes prior playback backlog, retains recording identities and History access, and leaves unfinished HTTP reconciliation available.
- Audio Off continues monitoring and receiving call information. Turning audio on reserves a Live edge so older and muted-period arrivals do not autoplay. New arrivals after the reserved edge remain eligible.
- An explicit History pause retires older selection preparations. A slow replacement cannot start over the paused recording.
- On Windows, system commands follow the current playback owner. Monitoring accepts Pause between recordings. A disconnected manual pass accepts Pause, Play and Stop under its own playback request.
- Mobile players retain an intentional pause position across native interruption and recreation. Resuming checks the recording authorization and restores the position before audio starts.
- Pause retains the monitoring run, admission and the native recording position. Play resumes that position, including a pause requested between calls. History owns an independent pause and audio-speed selection. Jump to Live explicitly releases the Live pause at the requested boundary.
- Explicit Stop retires the monitoring run and its playback, transport, and recovery requests. Delayed callbacks from that run cannot start playback or monitoring.

## AutoPlay

- AutoPlay is a saved preference for automatic startup. Enabling audio and opening or changing Settings leave it as configured.
- A user-driven listening run, manual Live selection, or an address alert can drive playback for the current run without changing AutoPlay. An address alert on a presented card uses its displayed position. An alert outside the projection selects that recording, then hands off under the same listening rules.
- A newly arrived call alone starts playback only when AutoPlay or the current run's playback intent authorizes it.

Live controls are Previous, Play/Pause, Stop, Next, Jump to Live and Audio Options. Play while stopped opens a fresh monitoring session. Pause between calls keeps new admissions pending. Stop retires the run. Audio Off keeps the established muted-period Live-edge behavior.

## History

- History displays results newest-first by the full timestamp supplied by the recorder, to the available .NET tick precision. Equal instants use recorder identity and ordinal backend recording ID as a deterministic tie-breaker. Whole-second source timestamps stay at whole seconds. A committed selection captures the selected card and the currently loaded newer cards. Playback visits that fixed sequence oldest to newest, skips unavailable audio, and stops naturally at its newest recording.
- When playback starts from one of the oldest 25 loaded results and the search has more results, prefetch one page of up to 100 older recordings. Audio preparation and playback proceed independently of that request. Prefetched cards join the displayed list with its existing scroll anchor and become available for explicit selection. They never enter the active playback sequence, even if their timestamps place them between already loaded cards.
- Load More, Previous at the older boundary, and prefetch share the same pending request and search snapshot. A temporary failure leaves the page available for explicit retry. Archive changes require a new search. While Load More is pending, the History toolbar offers Stop, including when playback is idle. Stop cancels the page request and retains the loaded cards and scroll position. Load More can retry the same page. Interrupted mobile playback still offers its resume control. A replacement search or exit from History retires its pending requests.
- History takes an exclusive player lease and captures its own chronological sequence. Returning to a running Live session reserves the existing Live-edge boundary and resumes eligible arrivals. Returning to a stopped session leaves automatic playback idle. History keeps its own controls and layout.
- History shares the Live toolbar artwork and Audio Options menu. Its Stop cancels playback and pending pagination. Off retains the last selected History speed and leaves Live monitoring active. Previous, Next and direct selection continue to use chronological History results.
- Verify recording entitlement before playback, including replays and protected recovery results.

## Audio and filters

- Apply the Live filter decision at admission, preparation and native entry. A disabled recording is excluded from all Live surfaces.
- Preserve the speed controls, including backlog catch-up and normal speed at Live.
- Preserve Mix normally, Mix and duck, and Exclusive on mobile. Brief ducking is limited to three seconds. Release native player resources, session or focus leases, and temporary playback files at the appropriate boundary.
- Honor the configured Pause or Continue behavior on wired or Bluetooth route disconnection. A route configured to pause requires explicit resume.

## Interruptions

- During a manual sequence, an interruption retains the recording or next cursor position and suspends automatic recovery jumps. During automatic playback, a short platform interruption can resume the existing listening position. At the configured threshold, automatic playback returns to Live. The default is five minutes. Immediately, Never, presets, and custom durations of 1–1,440 minutes are supported. The threshold is inclusive.
- Silence by itself does not start interruption recovery. Explicit Stop and a fresh listening session override interruption recovery. An automatic jump preserves work admitted after its reserved boundary.

## SQLite and recovery

- Maintain SQLite v5 arrival order, deduplicate by server/account/recording ID, and keep account and entitlement checks in every eligible playback path.
- A fresh-session boundary decides what may autoplay. The automatic playback floor records where pending playback is allowed to start after explicit Live-edge actions and audio changes. The in-memory manual cursor indexes its captured display sequence. Native playback ownership and pending/completed/skipped dispositions remain independent.
- A fresh session or jump can suppress old recovery results from autoplay while durable HTTP reconciliation retains its own window and checkpoint. Keep that window across retries and app restarts. SQLite-only pending recordings can still receive late metadata and audio updates.
- Preserve the disposition of migrated queues. Legacy rows without arrival data have a deterministic migration order. Their original local arrival order cannot be reconstructed.

## Backlog and display limits

The defaults log a warning at 80 eligible ready waiting calls and arm automatic Jump at 100. A manual traversal suppresses automatic Jump while active. Explicit Jump and Stop can still retire the traversal. The shared 500-card display limit leaves durable playback records available.

## Main Live queue control

Owner-approved clarification for Master Blueprint 1.0, December 3, 2026.

| Monitoring queue | Audio On | Audio Off |
| --- | --- | --- |
| Running | Pause | Pause |
| Explicitly paused | Play | Play |
| Stopped | Play | Play |

The icon and accessible name identify the queue action. Pause retains the session and connections. Play resumes an explicitly paused queue or starts a fresh run after Stop. Each action preserves Audio. Idle periods, temporary recorder loss, preparation failure, platform interruption and standalone manual playback retain the underlying queue state. Native media transport continues to follow its playback owner.

