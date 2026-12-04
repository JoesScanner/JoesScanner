# Recording and playback progression

These diagrams reconstruct the current approved design from the Blueprint and later decisions. They are not the lost November 21 source diagrams.

```mermaid
flowchart TD
  Init[Initialize settings, privacy, identity and durable stores] --> Intent{AutoPlay or explicit Play?}
  Intent -->|Yes| Run[Fresh monitoring run and enabled recorder scopes]
  Run --> QueueControl{Explicit queue pause?}
  QueueControl -->|Yes| Resume[Show Play and resume on tap]
  QueueControl -->|No| Pause[Show Pause and pause on tap]
  Init -->|Stopped| Start[Show Play and start on tap]
  Start --> Run
  Run --> Stream[Connect and receive or reconcile a gap]
  Stream --> Admit[Deduplicate by recorder, account and recording ID]
  Admit --> Revise[Update canonical record and existing card]
  Admit --> Filter{Live filter decision}
  Filter -->|Disabled| Exclude[Exclude from all Live projections and automatic audio]
  Filter -->|Muted| Show[Present once, retain position on subsequent updates]
  Filter -->|Normal and Audio Off| Silent[Set terminal silent disposition without media I/O]
  Silent --> Show
  Filter -->|Normal and Audio On| Pending[Pending until eligible and ready]
  Pending -->|Manual review in progress| Show
  Pending --> Scheduler[Single automatic scheduler]
  Scheduler --> Lease[Verify owner, eligibility and authorization]
  Lease --> Player[One native player]
  Player -->|First native start| Show
  Player -->|Current confirmed end| Commit[Commit this recording once]
  Commit --> Scheduler
  Player -->|Unavailable preparation| Defer[Bypass failed candidate and continue]
  Defer --> Scheduler
  Stream -->|Disconnect| Retry[Retry only the current enabled recorder]
  Retry --> Stream
```

```mermaid
stateDiagram-v2
  [*] --> Stopped
  Stopped --> Listening: fresh Play or AutoPlay
  Listening --> Silent: Audio Off retires automatic audio
  Silent --> ManualOne: explicit eligible selection
  ManualOne --> Silent: end or failed attempt
  Silent --> Listening: Audio On establishes live edge
  Listening --> ManualPass: prepared visible selection
  ManualPass --> ManualPass: next captured card toward top
  ManualPass --> Listening: exhaustion with eligible running owner
  Listening --> Paused: user or platform interruption
  Paused --> Listening: authorized resume or interruption boundary
  Listening --> History: transfer exclusive audio lease
  History --> Listening: return to running Live at edge
  History --> Stopped: return to stopped Live
  Listening --> Stopped: explicit Stop
  Silent --> Stopped: explicit Stop
```

| Transition or event | Required outcome |
| --- | --- |
| Main Live tap while running, Audio On or Off | Pause the queue and retain the run and connections. |
| Main Live tap while explicitly paused, Audio On or Off | Resume the retained queue with the saved Audio preference. |
| Fresh launch or Stop → Play | Create a new monitoring generation. Keep durable identities and History, exclude prior backlog, and reject stale callbacks. |
| Recorder disconnected → reconnected | Preserve other enabled recorders. Reconcile the authorized gap without duplicating admissions or restarting an explicitly stopped run. |
| Audible → Audio Off | Keep connections and ingestion. Silently retire pending automatic work in active scopes, including missing audio. Present retained eligible calls. Waiting reflects eligible pending audio, excluding active audio. |
| Arrival while silent | Admit each distinct ID once. Immediately reach terminal silent disposition regardless of duration, URL or player. Apply filters and prepend eligible cards in all applicable projections. |
| Silent → Audio On | Reserve an arrival boundary. Only future eligible arrivals may start automatic audio. |
| Manual tap while silent or paused | Play one authorized selected call. Preserve Audio, AutoPlay, listening state and incoming presentation. |
| Manual tap with Audio On | After successful preparation, retain exclusive ownership across the captured displayed sequence. New admissions stay outside the capture. Failures advance to the next eligible successor. |
| End, duplicate end, stale start, cancellation or failure | Commit only a valid confirmed end for the current identity. Cancelled or superseded callbacks have no authority. A failed preparation must leave later eligible work schedulable. |
| Render, trim or scroll | Cap each retained Live display at 500. Keep durable progression independent of eviction. A user reading older calls retains the anchor and gets New Calls. A following reader sees the newest presented card. |
| Enter History, route interruption or explicit Stop | Transfer or retire the proper owner. Preserve authorized monitoring through History and interruptions. Stop retires monitoring, pending transport and playback callbacks. |
| Favorite edit, merge or sign-out | Preserve membership, labels, revisions, deletions and account scope. Sync only when authorized. Changes in Favorites membership apply to the proper view without reordering an existing card. |

### Initial server editor selection (Master Blueprint 1.0)

```mermaid
flowchart TD
    A[Open server editor] --> B{Editing existing connection?}
    B -->|Yes| C[Keep saved endpoint and managed or custom identity]
    B -->|No| D{No configured connections and Local Only off?}
    D -->|No| E[Existing custom add workflow]
    D -->|Yes| F{Official managed endpoint available?}
    F -->|Yes| G[Select existing Joe's Scanner entry]
    F -->|No| E
    G --> H[Existing validation and save workflow]
    E --> H
    C --> H
```
