# Architecture and contract index

The [November 24 Master Blueprint](historical/JoesScanner_Rebuild_Blueprint_v0.2.md) supplies the feature inventory, component boundaries (§3) and original acceptance IDs (§18). Its scope and approval limits still matter. Read the decisions below with the [current playback contract](PLAYBACK_BEHAVIOR.md), [fresh-session contract](FRESH_LIVE_SESSION_CONTRACT.md), [hosted entitlement contract](HOSTED_ENTITLEMENT.md), [state transitions and flowcharts](STATE_TRANSITIONS.md), [regression matrix](REGRESSION_TEST_MATRIX.md), and [change-control rules](CHANGE_CONTROL.md). These documents apply to all four targets.

## Source recovery and supersession

| Source | Provenance and disposition |
| --- | --- |
| Blueprint v0.2 | Byte-preserved from the owner's Desktop file dated Nov 24 in its header. It identifies approved decisions and proposals separately. A historical reference to plugin 2.7.3 does not identify today's deployed version. |
| [Original rebuild playback contract](historical/playback-rebuild-behavior.md) and [controller assertions](historical/LiveQueueTests.cs.txt) | Recovered from the untracked specification and tests in the original playback-rebuild worktree based on b464093. These are historical copies. The old controller is still in that worktree. The current branch first versioned its own contract at b42b8fe and runs different production components. Do not reintroduce the obsolete controller or count its archived tests as executed. |
| Nov 21 Call Queue Flowchart drafts 1–3, Master Playback System Design draft 1, master playback and recording-processing charts | Original artifacts not located in the examined worktrees, repository history or project files. The diagrams in this branch are editable reconstructions. No original draft numbers or author approval are attributed to them. |
| ING, QUE, MAN, UI | Retain the original IDs from §18. SES and SRV govern lifecycle and recorder membership. HIST, AUD and MOB govern exclusive ownership and interruption. CACHE, AUTH, PRIV, DIR, FAV, NOTIF, LOG and PERS remain applicable outside the playback correction. |
| Disable and Mute | The December owner instructions supersede §6 and MAN statements allowing disabled cards. Disabled excludes existing and incoming cards, alerts, automatic and explicit playback in every Live projection. Mute leaves cards visible, permits explicit selection and suppresses automatic audio. Independent History entitlement still applies. See 32e6d97 and subsequent filter corrections. |
| Card placement and traversal | Source-time reordering and the older active-card placement in the rebuild draft have been superseded. A normal automatic first native start prepends once. During review or Audio Off admissions prepend once. Replay, completion and enrichment retain the existing slot. Capture the tapped card and displayed cards toward index zero in the active projection. A running Audio Off tap is one-shot. With Audio On a committed manual pass can continue while monitoring is stopped. See 3bf07ca, cb02348 and the later explicit owner instructions. |
| Reading, transport and interruptions | Preserve per-view anchors and New Calls (04a0b50), native pin and transcript correction treatment (492a9fe), visual Jump independent of audio availability (631b7c5), and existing unified controls (94ed813). Respect current documented pause/resume position and the saved interruption threshold. |
| Privacy and Favorites | Retain all user/account/recorder boundaries, Local Only isolation, stable group membership, revisions, deletion tombstones and unambiguous legacy reconciliation. Site or receiver changes do not move a filter rule across systems. Reconciliation must never merge ambiguous labels across recorder or system identities. See Blueprint §§10,13–14 and the WordPress integration gate. |

A source commit identifies when a behavior was documented. It cannot on its own authorize changing the design. If two applicable decisions remain incompatible, record their wording and source and seek an owner decision before implementing the affected behavior.

The November project conversation also contains an attachment with the Blueprint's name. Subsequent project discussions cite the November 21 chart titles, including the processing return loop. Those references establish provenance but do not recover the original drawings. The preserved Blueprint, rebuild playback contract and historical test source have SHA-256 digests `9b2bf578fe1b1b4e96c3adbf5b8b072ed84a80e00dde0064bc6bde6abbdafb06`, `cebdd5ec3f8ef8039ea138228db9be86c897fef458126ac2a24a4b81be99ebcd` and `dcba6eaf3c45c134927127ed6a9b99049fdc85f161a42dec3a2ac097defed7f5`, respectively. [November Blueprint discussion](https://chatgpt.com/g/g-p-69210aa25d3c81919e4cbd41e6c9e6e5-joesscanner/c/6afdf1ea-9d60-83e8-9037-e4824caab1af)

## Talkgroup Filters presentation

The owner-approved Settings layout shows the original talkgroup label, including characters provided by the recorder. Keep the group key available for matching and synchronization without appending it to the label. The page owns vertical scrolling. The expanded section occupies the full catalog extent and recycles visible rows. Retain the existing Mute, Disable, Sync and horizontal text controls.

## Responsibility boundaries

| Component | Owns | Must keep independent |
| --- | --- | --- |
| Settings and listening lifecycle | Saved AutoPlay, user session intent, active recorder generations, fresh Play and explicit Stop | A toggle, empty queue or player interruption cannot disconnect a listening run |
| Recorder transport and durable journal | Admission, deduplication, metadata revisions, recovery window and per-account recording disposition | A native end, UI layout or available audio reference cannot be a condition for silent admission |
| Filter and entitlement services | Recorder/system/target rules, scoped authorization and rechecks before playback | Duplicate labels cannot confer access or merge Favorites |
| Automatic scheduler | Select one eligible ready pending call under the saved source, grouping and priority rules | Cannot preempt a manual cursor, own a second native player or use the visible card limit as a queue limit |
| Playback ownership and platform player | One Live or History lease, one current clip, current request generation and completion outcome | A delayed start, duplicate end or cancellation cannot commit a different clip |
| Display and per-view reader | Present eligible cards once, retain stable slots and an intentional reading anchor | No audio requests, entitlement changes, journal advancement or connection lifecycle |
| Favorites store and sync | Permanent user and recorder associations, offline changes and conflict-safe revisions | Local Only permits independent recorder access and device-local Favorites only |

The owner-approved main Live queue control decision in [Playback behavior](PLAYBACK_BEHAVIOR.md#main-live-queue-control) applies to Master Blueprint 1.0. The monitoring lifecycle and explicit queue pause own the toolbar action.

For native Mac authentication, keep the Keychain service, account mapping and item accessibility stable across updates. A missing-entitlement status requires a build authorized for the original access group. Diagnostics may identify the Keychain operation and numeric status. Credentials and item contents must stay out of logs.

## Settings cards and first server setup

All Settings card headers use the established right triangle when collapsed and down triangle when expanded, with SettingsCardChevronStyle. This includes Notifications and Overnight monitoring.

The Master Blueprint 1.0 server initialization requirement is to preselect the existing official Joe’s Scanner managed directory entry for a new or unconfigured installation. This selection is an editor default. Validation, explicit save, authorization, subscription and connection enablement retain their existing behavior. Local Only uses custom setup. Opening Settings during an upgrade preserves configured endpoints, ordering, enablement and user preferences. Use the published directory selection, including its existing built-in fallback and suspension rules.
