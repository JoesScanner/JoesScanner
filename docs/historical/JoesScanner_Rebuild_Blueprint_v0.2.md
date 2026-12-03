# JoesScanner Backend Rebuild
## Approved behavior contract, implementation architecture, and regression-test plan

**Draft:** 0.2  
**Date:** 2026-11-24  
**Status:** Revised contract for review. **Not blanket authorization to change code.** Phase 2 fresh-listening implementation is separately authorized; subsequent work requires approval.  
**Repository:** `https://github.com/JoesScanner/JoesScanner` (one GitHub repository)  
**Observed stable branch:** `master` at `b464093a3b6e680fc9c33104f47587e0576fbd1a`  
**Other reviewed code:** existing `codex/mobile-audio-improvements` branch (same repository, three committed changesets ahead of `master` when checked)  
**WordPress reference:** supplied `joes-scanner-auth(2).zip`, plugin version 2.7.3  

> **Nonnegotiable:** No work beyond an explicitly authorized phase, merge, reset, new worktree, deployment, or modification to production services without permission. Codex has now inventoried three local worktrees and the uncommitted primary Visual Studio checkout; preserve all of that work. Phase 1 (fresh-session contract and tests) is complete, and the Phase 2 listening-session prompt has been issued, but its implementation results have not yet been reported here.

### Revision 0.2 - approved changes since v0.1

- **Trunking Recorder developer confirmation:** Favorite Groups are currently **server-wide** and there is **no API** to read or modify them. Do not integrate with shared Trunking Recorder Favorite Groups in the initial rebuild.
- **Normal Mode Favorites:** JoesScanner stores each signed-in user's Favorites and Favorite Groups **on Joe's Scanner's own WordPress-backed API**, keyed to a permanent Joe's Scanner user ID, and syncs them across Windows/Android/iOS. Each device maintains a local cache with offline edits and conflict-safe reconciliation.
- **Local Only Mode Favorites:** Local Only is the **single master privacy control**. It prevents ALL JoesScanner-owned cloud/telemetry/account/directory/Favorites requests. Favorites are device-only while enabled; show a clear notice that they will not synchronize across devices. No separate cloud-Favorites or telemetry toggle is proposed.
- **Signed-out use:** Do not require a Joe's Scanner login just to monitor independent servers or use Favorites locally; cross-device sync is available only when signed in and Local Only is Off.
- **Phase sequencing:** The WordPress Favorites API and client synchronization must be delivered as a coordinated feature before calling cross-device Favorites complete. The previously authorized Phase 2 listening-session work is unchanged.

## 1. Goals and boundaries

The rebuilt app must retain the existing JoesScanner experience while replacing fragmented session, queue, audio, and server connection responsibilities with testable components. The highest priorities are uninterrupted monitoring, deterministic playback, reliable recovery, and independence of third-party servers from Joe's hosted infrastructure.

**In scope:** Windows, Android, iOS and Mac Catalyst MAUI application; Live/History behavior; multi-server connection management; playback scheduling; audio interruptions; WordPress-backed per-user Favorites with local offline cache and device-only Local Only fallback; existing account/subscription integrations; directory discovery; optional server submission through the WordPress plugin; migration and testing.

**Out of scope for the first simulator validation:** production publication, beta distribution packaging, changes to Trunking Recorder itself, speculative or unsupported Trunking Recorder API endpoints, and advanced third-party firewall credential brokerage. Trunking Recorder Favorite Group synchronization is deferred: the developer confirmed its Favorite Groups are server-wide and it exposes no Favorites read/write API. JoesScanner will use its own WordPress API, not a hypothetical recorder API.

**Presentation constraints:** Preserve the navy-led visual identity, existing call-card appearance, premium navy/gold/silver controls, expandable Settings **cards**, transcription prominence, and existing call-card customization. Avoid new navigation systems, an in-app 'Resume Audio' button, or unrelated redesign. Green, yellow, red status colors remain functional.

## 2. Authoritative data identities

| Identity | Definition | Why it matters |
|---|---|---|
| `ServerId` | Stable local identifier for one configured Trunking Recorder connection, independent of URL | Settings, cache, Favorites, queue ownership survive endpoint changes |
| `DirectoryId` | Nullable WordPress directory entry ID | Directory metadata and moderation are independent of local saved connection |
| `FavoritesOwnerId` | Permanent Joe's Scanner WordPress user ID when signed in; otherwise an explicitly local-only profile | Protects user-scoped Favorites from cross-account leakage |
| `FavoritesServerKey` | Stable account-scoped link to a recorder, using `DirectoryId` for listed servers or a persistent user-owned identifier for unlisted custom servers | Associates the same Favorites with the correct server across devices without treating a changeable URL as permanent identity |
| `CallId` | Original recorder call/recording ID, scoped to `ServerId` | Merge late updates and deduplicate without conflating calls from different servers |
| `ArrivalSequence` | Monotonically increasing sequence assigned when this client first accepts an eligible Live recording | Deterministic FIFO and grouping independent of faulty clock/timestamp metadata |
| `TalkgroupKey` | Server identity plus recorder system/site/receiver scope **where needed** and talkgroup ID | Prevent collisions between same-numbered talkgroups on unrelated systems |
| `AccountScope` | Identity needed for protected Joe-managed services or a third-party recorder account | Prevent cross-account authorization and cache leakage |

**Important topology correction:** Joe's Scanner is **one** central Trunking Recorder archive/server connection and one tab. Magic Valley and Treasure Valley radio systems, sites, receivers, P25 channels and analog sources are represented within that server's filter hierarchy, not as separate JoesScanner server connections. Other Joe-managed directory entries may be independent servers without Joe's subscription authentication. A directory listing does not by itself imply a Joe-managed credential requirement.

Do not use a server URL as the permanent identity of user data. For **unlisted custom servers**, cross-device Favorites require an explicit stable association or pairing path; don't silently assume two similar URLs on two devices identify the same user-owned server. Do not use recording timestamps to establish Live arrival order. Do not invent server-origin timestamp guarantees that the Trunking Recorder API does not provide.

## 3. Architectural ownership

| Component (proposed boundary, not mandated class name) | Sole responsibility | Must not own |
|---|---|---|
| Listening Session Controller | Global Running/Stopped state, AutoPlay, user Stop, fresh-session generation, History handoff coordination | One server's transport details or individual call-card layouts |
| Server Connection Manager | One independently cancellable connection state and retry loop per enabled server, status, credentials scoped to its origin | Global Stop logic, UI call lists, audio player |
| Trunking Recorder Adapter | HTTP/WebSocket ingestion and History API translation, capability detection and verified recovery endpoints | Playback order or user preferences |
| Canonical Call Store | One Live call object per `(ServerId, CallId)`, first client arrival sequence, merge late fields and audio URL | Directly invoking playback or moving UI scroll |
| Playback Scheduler | Select eligible next Live item, Favorites priority, grouping, fairness, backlog rules | Native playback controls and network transport |
| Playback Controller + Audio Owner | Serializes Play/Stop/manual seek/Previous/Next/Jump/History ownership; switches prepared playback atomically | Deciding call-card visual order |
| Platform Audio Adapter | Prepare and play one clip, report completion/interruption/route changes, audio focus, native background media integration | Network retry and entitlement business logic |
| Local Persistence & Diagnostics | Profiles, **offline Favorites cache**, pending sync edits, credentials, settings, bounded logs/cache, migration/backup | Deciding cloud visibility or subscription entitlements |
| Favorites Sync Gateway & WordPress API | Authenticated per-user Favorites/Group CRUD, change tokens, account-scoped server associations, safe retry/reconciliation and explicit Local Only enforcement | Shared Trunking Recorder Favorite Group mutation or public Favorites exposure |
| Account, Directory & Privacy Gateway | Account entitlement checks, permissioned directory requests, privacy/network policy, submission linkage | Per-call scheduling or audio output |
| View models | Bind state and forward user intents to controllers; maintain scroll and card layout | Owning long-running transport loops and parallel playback state machines |

All asynchronous operations carry a run/session generation and cancellation token. Late results from a stopped or replaced session must be ignored. A single native audio owner arbitrates Live, History, and explicit manual playback.

## 4. Monitoring session and lifecycle (SES)

1. **Stopped:** No scanner transports; no automatic playback. Old cards remain visible after explicit Stop for manual review. Manual tap while stopped plays only the chosen call, without connecting a server.
2. **Running:** Enabled servers connect independently. A server failure never turns the whole session Stopped. Idle periods, including overnight silence, do not terminate monitoring.
3. **AutoPlay Off:** A new process launch does not connect any scanner servers. User Play starts a Running session and continuous queue traversal, even though AutoPlay remains Off.
4. **AutoPlay On:** Fresh process launch starts Running at current Live edge if an eligible server can connect. No previous-session queued calls automatically play.
5. **Explicit Stop:** Disconnect every server, cancel retries and preloading, stop audio and clear queue, but keep visible Live cards/transcriptions for review. Stop then Play clears old Live cards and starts at Live.
6. **Fresh process launch:** Live list is empty, old playback positions are not restored; saved configuration, profiles, Favorites and authentication state remain. An unexpected process restart still follows AutoPlay only.
7. **Background behavior:** Home, switching apps and screen lock retain the listening session as far as each OS permits. Deliberately closing the app is treated as Stop where the OS gives an actionable signal. Do not promise indefinite iOS execution while suspended through lengthy silence.
8. **History handoff:** History owns the audio player exclusively. On return to Live, preserve the previous Running/Stopped session state but jump to current Live edge, without playing the intervening backlog.
9. **Overnight option:** User-opt-in screen-awake foreground mode, optionally only on external power (power-only default On when enabled), optional low-light mode and adjustable dimming with restoration of original device brightness/idle policy on Stop, background transition, or unplug. Unplugging never stops the scanner. Do not fabricate silent audio solely to evade iOS background limitations.

## 5. Independent server connections (SRV)

- Server Connections is authoritative. The user can enable, disable, reorder, add, and remove individual connections without resetting unaffected servers.
- **Combined** Live view is default. Separate view: Windows responsive side-by-side server panels; mobile horizontal tabs/swipe. Tabs correspond to true connections, not site/receiver subdivisions inside an archive.
- Automatic audio source is separately configurable: **All Enabled Servers** (default) or **Selected Server/Favorites Only**. All enabled transports remain active irrespective of display or audio-source selection.
- When Selected Server/Favorites Only is active, changing views finishes the current recording, skips accumulated backlog and starts from the new source's Live edge. When All Enabled Servers is active, changing views never alters automatic audio.
- A server deliberately disabled mid-session disconnects only that server, stops its retries, and excludes its pending automatic audio; existing cards stay in Combined until they age out. Re-enabling starts at current Live edge, not recovery of the deliberately disabled period.
- **Removing a server:** Confirmation, remove saved connection and credentials, preserve Favorites by default. Offer an unchecked **Also delete saved Favorites** option. Existing session cards can remain. No effect on other servers.
- Only **manual custom** connections have editable endpoints. Directory-managed entries retain directory-controlled addresses; Joe's official archive uses its managed domain. An edited custom endpoint reconnects only that server, with its ID, filters and Favorites intact. Do not require recorder-installation identity verification for user-edited custom URLs. Protect credentials from being sent to a different origin without explicit confirmation or reentry.
- Status per server: Green = usable monitoring; Yellow = degraded/reconnecting; Red = unavailable for 2 continuous minutes or confirmed action-needed error; Gray = user-disabled. Setup Required/authentication needed is distinct from a retry failure. Silence alone never implies an outage. Show status on a visible server tab/card, not permanently across off-screen tabs. Combined view may provide a compact aggregate indicator.
- Connectivity alerts are optional and Off by default. Brief Yellow episodes are visual only. If enabled, Red triggers at most one alert per unresolved failure. Authentication failure needing intervention can report promptly; no retry/notification flood.
- Retries use backoff and are independently cancellable. An intermittent or flapping mobile connection does **not** trigger a playback Jump merely because elapsed disconnected time exceeds a threshold.

## 6. Call ingestion, cards and transcriptions (ING/UI)

- One canonical record per `(ServerId, CallId)` for the current Live session. Deduplicate transport/recovery observations. Preserve initial client `ArrivalSequence` once assigned.
- Subsequent server messages may add/correct metadata, transcription, or audio URL, including after playback finishes. Update the same card, with no duplicate playback, no automatic reorder and no forced scroll.
- **Audio On:** An eligible recording enters the scheduler only when its audio can be prepared. Missing/unavailable audio is bypassed immediately, without hanging the queue; it can rejoin later in the same traversal on a playback boundary. Do not retry failed mid-play audio in an automatic loop.
- **Audio Off:** Process new Live cards immediately and silently, without auto-downloading audio or waiting for duration. Switching Audio On plays only future unprocessed Live calls. Explicit manual selections can still play audibly without changing the toggle.
- Mute and Disable act **only on automatic Live audio** under the user's final clarification. Neither hides Live cards, restricts History, or prevents explicit manual selection. If a talkgroup is muted/disabled while it is playing automatically, stop that clip immediately and advance. Future eligible calls honor the updated rules; skipped ones are not auto-replayed after reenable.
- Full transcription always visible, with no arbitrary truncation or Show More. Initial arrival (including Pending -> Available) has no animation. If previously visible transcription text changes, apply a brief subtle blue highlight (about 1 second), respecting reduced-motion settings. No permanent Updated label.
- Transcription states: Pending; Unavailable if server can establish that; otherwise actual text. Do not infer permanent unavailability solely from an initially empty response.
- Preserve the reader's visual anchor when transcription height changes, cards arrive, or lists are pruned. No forced scroll or focus theft. **New Calls** indicator counts unseen new calls in the current view and scrolls to newest without changing playback. It is separate from playback backlog and Jump to Live.
- Shared Live display limit: **500 cards** across enabled servers, with one canonical copy and virtualized per-view projections. Do not discard active audio or queue-needed items solely to enforce visual retention. Stop preserves cards; new Play/new process clears them. No permanent local transcription archive; History remains source of older records.
- Currently playing card remains visually pinned at top as designed. Do not insert separate waiting-call previews above it or cause cards to flash/jump as traffic arrives.

## 7. Automatic Live queue (QUE)

**Ordering baseline:** Locally assigned arrival sequence, not call timestamps. The current playing clip is never preempted merely because a new favorite or group becomes eligible.

**Default scheduler settings:**

| Rule | Default | User-configurable? |
|---|---:|---|
| Group Calls by Talkgroup | On | On/Off |
| Prioritize Favorite Talkgroups | On | On/Off |
| Scheduler lookahead | 20 eligible waiting calls | No, internal |
| Consecutive calls from the same talkgroup | 3 | Integer 1-10 |
| Consecutive favorite calls before giving a nonfavorite opportunity | 3 | No, internal |
| Backlog warning threshold | 80 eligible READY waiting calls | Yes, independent |
| Automatic Jump threshold | 100 eligible READY waiting calls | Yes, independent |
| Verified playback lag threshold | 5 minutes | Immediately, Never, presets 1-60 min, custom up to 1,440 min |

**Scheduling rules:**
1. At each recording boundary, inspect up to the first 20 already eligible waiting calls. No fixed waiting window in seconds and **never wait to accumulate a group**.
2. If grouping Off, use strict FIFO. In this mode do not apply Favorites reordering.
3. If grouping On, group only same scoped `TalkgroupKey`, not all calls from a server. Keep relative arrival order within each group.
4. Give eligible favorites priority within the lookahead, but after three consecutive favorite calls, select the oldest eligible nonfavorite in the window when present. Continue favorite priority afterward.
5. When another eligible talkgroup is waiting, do not play more than the configured consecutive limit from the same talkgroup before yielding to another eligible group. If none is waiting, continue normally.
6. Avoid permanent starvation through bounded lookahead, oldest-first tie breakers, and explicit consecutive caps. Use deterministic, testable selectors rather than mutating the canonical arrival list.
7. Manual replay, History, Mute/Disable and user-initiated Jump have precedence over automatic scheduler choices as documented below.

**Unavailable/recovered audio:** For calls A, B, C, D, E, if B and C were unavailable when evaluated, D starts, and B and C become ready before D finishes, the expected subsequent order is D -> B -> C -> E, at a playback boundary. Do not interrupt D; do not replay B/C more than once. Recovered calls must retain original arrival relationships as far as the current traversal permits.

**Backlog:** Count only waiting, READY, automatically eligible calls, excluding the active recording, skipped/unavailable audio, and processed silent calls. Warn once per backlog episode and rearm after count falls below threshold. A pending automatic 100-call Jump finishes the active clip, then skips **all** backlog up to current Live edge, including new arrivals. A manual action cancels that pending automatic Jump. Intentional manual replay exempts automatic Jump while preserving a visible count/warning.

**Verified lag rather than outage age:** Repeated cellular dropouts are not grounds to reset playback. If the system can reliably establish the queue has fallen more than the configured lag threshold behind Live, apply a per-affected-server recovery decision. Never act on a single bad/future/past call timestamp. Prefer a verified server ingestion time/position if available; otherwise demand corroborated queue and recovery evidence. When lag cannot be established, continue recovery. Separate 80/100-call protections remain. Neither one server's lag nor a short reconnection affects other servers' clips.

## 8. Explicit manual playback and audio ownership (MAN)

- In Running, tapping any visible call (including already completed, muted, disabled, or with global Audio Off) starts traversal from that call toward Live in **strict original arrival order**, restricted to the view in which the selection was made. Only the manually selected clip overrides Mute/Disable; subsequent automatic advancement honors those filters. At Live edge, revert to the normal grouped automatic scheduler.
- In Stopped, manual tap plays **only** that recording and remains Stopped. Tapping active recording restarts it from beginning.
- Previous/Next are explicit selections, follow the active visible list (Combined, server tab, Favorites tab, or current History results) and may select muted/disabled items. Their subsequent automatic progression respects filter rules.
- New manual selection should be prepared successfully **before** interrupting existing audio. Missing/unavailable candidate leaves current clip and traversal unchanged. If several selections are tapped rapidly, newest valid request wins; obsolete downloads or callback completions cannot seize audio afterward.
- Manual Jump to Live is immediate: stop current Live clip, skip backlog, move to current Live edge. Distinguish this from the UI-only **New Calls** scroll indicator.
- With All Enabled Servers audio source, switching tabs does not change an ongoing manual replay started in another view. With Selected Server Only, finish current clip, end that manual traversal and start fresh at new selected server/Favorites Live edge. An explicit tap on another tab starts a new intentional manual traversal after successful preparation.
- History has exclusive audio ownership; Live cannot run a parallel native player. On leaving History, preserve global session state and skip to Live.
- A completed clip is committed once. Timeout, cancellation, preparation failure and transport interruption must be represented by distinct outcomes; none can cause double advancement.

## 9. Audio interruptions and platform lifecycle (AUD/MOB)

- Phone call or temporary OS audio interruption: pause playback while preserving the listening session and queue. If interrupted for less than the configured duration threshold (default 5 minutes), **restart the interrupted recording from the beginning**, then continue traversal. If longer, go to current Live edge. This audio interruption **duration** is distinct from server reconnection **verified playback lag**.
- Bluetooth/headphone disconnect: obey the saved route-loss option (continue through speaker or pause until user presses the existing Play control). No unsolicited automatic resume after a user-selected pause or explicit Stop. Keep scanner monitoring where permitted.
- One native audio owner across Live, History, and manual playback; enforce lifecycle/focus changes through platform abstractions rather than disparate UI handlers. No new Resume Audio button.
- Android: user-initiated foreground media service and notification for background listening as permitted; pressing Home/locking screen does not mean Stop. Deliberate close should stop where detectable; validate on real devices and Android versions.
- iOS: use supported audio-session mechanisms and foreground screen-awake option. iOS process suspension after long silence can prevent live WebSocket monitoring; recover available calls on return, and do not claim guaranteed indefinite iOS background execution.
- Up to two future audio clips may be prefetched while one plays. Prefetch never chooses playback order, runs when Audio Off, or blocks manual selections. Cancel on Stop and significant queue transitions.

## 10. Favorites (FAV)

**Authoritative design:** In Normal Mode, for an authenticated Joe's Scanner user, the **Joe's Scanner WordPress-backed Favorites service** is authoritative across devices. Each device keeps a local working cache for instant playback decisions and offline access. In Local Only Mode, Favorites remain **device-local** and no Favorites network request is made. Signed-out users can use local Favorites without a Joe's Scanner account, but their Favorites do not synchronize across devices until they sign in and opt into Normal Mode.

- **Trunking Recorder limitation (developer-confirmed):** Favorite Groups are **server-wide**, per-user settings are only on the developer's backlog, and there is **no API** to read or modify Favorites. Do not attempt to import or write shared Trunking Recorder Favorites in the initial implementation. A future recorder integration requires a real, documented per-user API and separate approval.
- **User ownership and data shape:** Store Favorites under the permanent Joe's Scanner WordPress user ID, organized by stable server association plus the actual system/site/receiver/talkgroup identity needed to avoid collisions. Support named Favorite Groups/categories per user. Never store account secrets or private scanner credentials in Favorites API records.
- **Cross-device synchronization:** Signing in with the same account in Normal Mode pulls that account's Favorites on Windows/Android/iOS. Local edits immediately update the app, are durably queued when offline, and are synchronized after connectivity resumes. Use explicit record revisions or change tokens and deletion tombstones so stale clients cannot silently overwrite newer edits or resurrect deleted Favorites. Rate-limit retries, securely scope cached/queued changes, and reject any attempt to read/write another account's records.
- **Local Only:** One master toggle controls all Joe-managed cloud services, including Favorites sync and telemetry. On enabling, cancel in-flight sync and pending uploads; keep the local cache accessible. Display a concise notice: **Favorites are saved on this device only and will not sync to other devices while Local Only Mode is enabled.** Switching back to Normal Mode never blindly replaces either the local or cloud collection; reconcile divergent edits before considering sync complete. No separate Favorites cloud toggle is provided.
- **Signed-out/account-switch behavior:** Local Favorites must remain usable without signing in. Account changes must never expose another account's cloud Favorites or upload one account's pending edits to another. If unsigned local Favorites are later associated with an account, use a safe, non-destructive merge/association process instead of silently discarding them.
- **Server linkage:** Saved directory servers can use their stable directory ID as an account-scoped match. Custom servers need a persistent user-owned Favorites server key and an explicit method to recognize/relink the same server on another device. Do not use a raw URL as permanent identity or silently merge unrelated servers by a matching display name.
- **Playback and UI:** Local effective membership drives Favorites view, automatic playback priority, and favorite-transmission notifications; Favorite never overrides Mute or Disable. The Favorites tab aggregates matching calls from all enabled servers, with one native player and queue. Disabled-server Favorites remain stored but inactive.
- **Removal:** Removing a local server preserves Favorites unless **Also delete saved Favorites** is checked. Permanent server endpoint changes preserve local Favorites. Any cloud deletion must be authorized, explicitly scoped to the correct user/server, and handled through sync tombstones rather than a device-local deletion accidentally deleting another server's data.

**Delivery gate:** JoesScanner's WordPress Favorites endpoints and account-scoped sync tests are required before the Normal Mode cross-device Favorites feature can be considered complete. A temporary local-cache implementation may be used internally while developing the feature, but device-only Favorites must not be presented as the final Normal Mode architecture.

## 11. History (HIST)

- Search **exactly one server** at a time, defaulting to active server tab or last-used History server. Users must select **at least one** of Site, Receiver, or Talkgroup before Search is available.
- Support **multiple talkgroups from the same server** in one search. No cross-server talkgroup selection, requests or result merging. When switching servers restore its own saved filters, clear incompatible selections, and do **not** run a search automatically. Persist filters across process restarts.
- Trunking Recorder officially supports multiple-talkgroup searching in principle, but the precise `/calljson` multi-ID request encoding for the target beta must be confirmed before implementation. Do not simulate by merging incomplete independent searches.
- Keep Standard/hosted last-24-hour and Premium full-history restrictions; independently configured third-party servers follow their own permissions and must not be gated by Joe's entitlement.
- Display newest-first. Sequential playback from the selected call moves **oldest to newest** (chronological FIFO), using current search results. Previous moves older; Next moves newer.
- Initial results: up to **250 recordings**; Load More: **100** per request. Current client `/calljson` request size is internally capped at 200; implement safe internal paging to reach 250. Never conflate new-page ordering with Live arrival ordering.
- On sequential History playback, fetch additional 100-call pages automatically before running out; when not playing, fetch only on Load More. Deduplicate, preserve visual anchor, cancel older searches when filters change, do not interrupt active audio when a page arrives.
- When final matching recording plays, stop naturally **in History**. Don't return to Live, repeat or play unrelated calls. On deliberate return to Live, jump to current Live edge and restore prior session Running/Stopped state.
- History is independent of Live Mute/Disable and of the Live 500-card display window.

## 12. Audio cache (CACHE)

- Default temporary audio cache maximum: **100 MB**, configurable at 25, 50, 100, 250, 500 MB or 1 GB.
- Show current usage and provide **Clear Audio Cache** in existing expandable Audio Settings card. Clearing protects the currently playing clip and immediate protected prepares; never touches explicitly downloaded user files.
- The cache is temporary, bounded and independent of permanent downloads. Prefer deleting oldest completed unprotected clips. Cached clips may be replayed manually when a server is offline. A cache miss may re-download when server and entitlement permit.
- Access to temporarily cached Joe-managed protected recordings requires current valid entitlement or allowed outage grace, even if the bytes are local. Signing out or confirmed revocation prevents protected cache playback; non-Joe servers remain independent. Explicitly downloaded user files are not deleted.
- Low storage triggers automatic cleanup; critical storage suspends prefetch; recovery resumes it. Record significant events in **basic/default diagnostics**. Logging/storage failures must not crash monitoring.

## 13. Account, entitlement and credential isolation (AUTH)

- One Joe's Scanner account identity, implemented by existing WordPress user records and user IDs, shared with SureCart subscription status, directory ownership, and **per-user cloud Favorites**. User-facing language never says 'WordPress account'.
- Only a server requiring Joe-managed subscription/firewall credentials is dependent on Joe's login. Other listed Joe-managed servers can be public or use independent server credentials. Third-party and custom servers continue working even if every Joe-managed online service is down.
- Per-server credentials are strongly origin-scoped, stored with protected platform storage where available; never forwarded to unrelated origins/redirects, a changed account, public directory, or logs. Reuse secure-credential work in the existing development branch after audit; do not regress to SQLite plaintext credentials.
- Normal subscription verification approximately **every 30 minutes**, with single-flight checks to avoid duplicate startup/connection/History requests.
- Temporary auth-server outage: for previously verified subscribers, up to **24 hours from the last successful verification**, constrained by known subscription validity/expiration and server-side credential lifetimes. Confirmed expiration/revocation takes effect immediately. No grace for first-time/unverified access or a known invalid entitlement. A local cache cannot bypass a server-side firewall that refuses authorization; plugin/backend behavior needs coordinated design and tests.
- Upgrades/downgrades/renewals update entitlement and History availability without restarting app or unrelated server sessions. Signing out stops only Joe-dependent services; independent servers continue; re-auth starts the affected server at Live.
- A directory entry indicating 'authentication required' may be saved as **Setup Required** before user supplies credentials; don't continuously retry missing credentials as if it were network failure.

## 14. Privacy & Network (PRIV)

- **One master setting: Local Only Mode**, in its own expandable Privacy & Network card. Default **Off** with no first-run prompt or required login; accessible when signed out and switchable without restarting. Do not introduce separate cloud Favorites or telemetry on/off settings in the rebuilt UI. Existing legacy telemetry preferences require a privacy-preserving migration plan; do not silently re-enable telemetry for someone who previously disabled it.
- 'Local' means **locally saved configuration and independent operation**, **not** LAN restriction. Manual third-party servers anywhere on the internet remain usable by IP or domain; locally cached Favorites, filters, logging, History and playback operate against eligible independent servers.
- **Local Only On:** At a **central network policy boundary**, block all app-initiated Joe-managed online requests, including telemetry, directory lookup, subscription/account checks, communications, server submissions, Favorites synchronization, and queued uploads. Cancel pending/background requests when the setting is switched On. Joe-managed protected services requiring those online checks may be unavailable; unaffected third-party scanner connections must continue.
- **Normal Mode (default):** Joe-managed services and telemetry may operate according to the disclosed product policy. Signed-in users synchronize Favorites using the Joe's Scanner WordPress API. Signed-out users still use local Favorites and independent scanner servers; sign-in is required only for cloud Favorites and other account-dependent features.
- **Device-only Favorites notice:** While Local Only is enabled show: **Favorites are saved on this device only and will not sync with other devices.** No cloud or telemetry request may happen merely to render this notice or display locally cached Favorites. On returning to Normal Mode, reconcile offline edits safely; never overwrite the user's other devices blindly.
- **Share prompt:** A newly saved custom server may prompt for optional directory submission only in Normal Mode. Local Only suppresses the prompt, account request, and any submission; local server setup stays fully usable.
- Respect scanner authentication and user-controlled third-party integrations without silently introducing unrelated cloud requests. Full audit of all network clients is mandatory. Device/OS networking outside the app is out of scope.

## 15. Directory, submissions and website plugin (DIR)

- Public directory searchable by name/area/description, default alphabetical, no automatic geographic location lookup. Users select true Trunking Recorder server entries, not sub-sites under Joe's central archive.
- Source classes: Joe subscription-protected official archive; other listed Joe-managed/public servers; future approved community entries; private/restricted owner entries; manual custom connections. Auth requirement, directory 'Official' badge, uploader and admin ownership are separate attributes.
- Adding an entry saves local config immediately even if auth credentials are not ready. Cache permitted directory data to support offline lookup; directory outage never blocks saved independent server connections. A refreshed directory must not silently delete local configuration/Favorites.
- When user saves **a new manually configured server** and sharing is permitted, optionally ask: **Public** (can submit from app), **Private/Restricted** (open website, prefilled with nonsecret server address), **Keep Local** (no account, no email). Local save is always immediate and independent of sharing workflow.
- Every submission intended for Joe cloud directory storage requires a verified Joe's Scanner email identity. Existing authenticated/verified account can submit/manage without another code. Otherwise use time-limited one-time email verification, rate limited and short-lived; create or reuse a single WordPress account under verified email, associate listing with permanent WP user ID, not mutable email string. Existing subscriptions/passwords/roles preserved. Normal password reset offered. Passwordless directory verification must not silently grant administrator privileges.
- Public submissions, including from app, **must receive administrator approval before publication**. Private owner-only listing can be stored after verification without review. Restricted/shared listings require applicable review before becoming discoverable by others. Locally saved server remains usable even if pending or rejected.
- Every public/shared submission declares independently whether server account/password auth and firewall-level auth are required; do **not** upload actual scanner or firewall secrets with a directory submission or website query string. Existing Joe-managed firewall credential issuance is a separate privileged mechanism; do not generalize it to arbitrary third-party secrets by default.
- Website **My Servers** page allows verified owners to view/edit/change permitted visibility/remove their own listings. Administrator can review/approve/reject/request changes/edit/suspend/remove with audit trail. Owner removal takes effect without review.
- A previously approved public URL/auth/visibility/audience change is **staged** for approval; existing approved version remains in effect until approved. Minor descriptive edits can publish immediately. Approved directory endpoint changes update locally saved managed endpoint but require credential confirmation before forwarding credentials to a different origin.
- **Remove Listing:** no longer discoverable, locally saved connections unaffected, record no longer active; ordinary removal may be resubmitted.
- **Suspend for Security:** retained as a suspended record/tombstone, blocked from duplicate publication/re-submission by normalized/current and known historical address; cannot be reinstated by owner. Existing directory-based clients that learn of suspension warn and block automatic reconnect. Existing custom manual configurations remain user-controlled. Avoid SSRF when validating user-supplied URLs.
- Existing plugin ZIP v2.7.3 already contains server-directory submissions, WordPress ownership fields, pending/approved/rejected/disabled statuses, admin moderation and approved directory endpoint. Extension should be incremental and must not jeopardize existing auth/subscription flows. `API_Plugin` is present in the user's **local** primary checkout but Git-ignored; Codex confirmed local v2.7.3 source matches the local plugin ZIP. Keep future plugin changes within the **same repository** when explicitly authorized, after checking which files can safely be tracked. Extend that plugin with **authenticated per-user Favorites CRUD and synchronization endpoints** without modifying production until isolated tests pass.

## 16. Notifications, diagnostics and persistent settings (NOTIF/LOG/PERS)

**Notifications:** Off by default for transmission and connection alerts. Where OS permits, transmission notifications operate mainly when app is backgrounded/locked, scoped to all calls, selected talkgroups or Favorites as chosen. User can choose silent/audible. Group same `(ServerId, TalkgroupKey)` notifications arriving in a **60-second fixed window** (setting Group Notifications by Talkgroup, On by default), with count updates and anti-flood logic. Suppress stale recovered-call floods; preserve normal call cards and queue regardless of notification settings. Remote push requiring server infrastructure is a separate future integration and may not work in Local Only.

**Diagnostics:** Basic operational log always On; Detailed log Off by default and user-selectable in existing Log card. Rotate at **7 days** and **25 MB total**; remove oldest entries first. Record storage/cache, connection/auth, queue/audio failures and migration recovery. Redact passwords, tokens, sensitive URLs and submitted email verification codes. Manual export only; no automatic log uploads. Logging must never block monitoring.

**Migration:** Fully automatic, best effort, backup before destructive migration, recover unaffected settings, reset only corrupted subsets where possible. If unrecoverably inconsistent, preserve backup and create a valid fresh current-schema database; show a concise nonblocking notice that the user may need to reconnect servers or reenter credentials. Application startup and operation take priority over perfect data preservation. No migration wizard or repeated failure loops. Do not delete existing user downloads.

**Repository:** One `JoesScanner/JoesScanner` repository, one primary local checkout; feature branches in the same repository as approved. Keep stable `master` unchanged until explicitly authorized. Inventory uncommitted work in user's real Visual Studio checkout before making changes. Never merge/reset/force-push/worktree without permission. Treat existing committed audio improvements as **candidates to reuse**, not indiscriminately as approved design.

## 17. Source audit and known gaps

Reviewed GitHub `master` and existing committed `codex/mobile-audio-improvements` branch. Key code references:

- `JoesScanner/ViewModels/MainViewModel.cs`: queue, session, audio and Live UI responsibilities combined; `MaxCallsToKeep = 100` on `master`.
- `JoesScanner/Services/PlaybackCoordinator.cs`: current implementation primarily checks whether playback may begin; not an authoritative scheduler/state machine.
- `JoesScanner/Services/CallStreamService.cs`: single selected `ServerUrl` transport, late-update handling, and WebSocket/poll fallback.
- `JoesScanner/ViewModels/HistoryViewModel.cs` and `Services/CallHistoryService.cs`: current single talkgroup selection; `CallHistoryService` clamps request length to 200.
- `JoesScanner/Services/SettingsService.cs` and `Services/DbBootstrapper.cs`: per-server table groundwork, but `master` still stores credential values in ordinary settings records keyed to URL.
- `JoesScanner/Services/SubscriptionService.cs`: existing offline cached entitlement mechanism differs from approved 24-hour grace requirement.
- `JoesScanner/Services/FilterService.cs`: `ShouldHide` currently hides Disabled calls, contrary to newer approved playback-only semantics.
- `JoesScanner/Services/TelemetryService.cs`: hosted-server telemetry forced-on path, contrary to the one master Local Only requirement.
- `JoesScanner/Platforms/Android/Services/AudioForegroundService.cs`, `Platforms/iOS/Services/SystemMediaService.iOS.cs`: native audio/background infrastructure already exists and should be audited/reused where appropriate.
- Development branch adds protected credentials, interruption recovery, playback ownership, iOS/Android audio work and several regression suites, but may contain behavior now superseded by this contract, notably durable old-session replay and UI Resume controls.
- Supplied `joes-scanner-auth(2).zip`, version 2.7.3: `includes/server-directory.php`, `rest.php`, `database.php`, `admin.php` implement substantial directory infrastructure; email-code self-service, private/restricted visibility and staged owner edits remain to be built.

**Unverified implementation details, not invitations to invent features:** (a) Exact Trunking Recorder beta multi-talkgroup `/calljson` request encoding; (b) server-side reliable ingestion timestamps/sequence for lag estimation; (c) account-scoped linkage of unlisted custom servers across devices; (d) authenticating/protecting a 24-hour grace against firewall-credential rotation; (e) real-device iOS background/suspension behavior; (f) safe migration of an existing telemetry-off preference to the new single-toggle privacy policy. **Known, not unknown:** Trunking Recorder Favorite Groups are server-wide and have no Favorites read/write API, confirmed by its developer. Local worktrees and `API_Plugin` were inventoried by Codex. Implement only after investigation or via conservative fallback specified above.

## 18. Acceptance tests and traceability

Tests should use deterministic fake clocks, fake audio preparing/players, fake server streams and independent account scopes. Verify **event sequences** and final state rather than only method return values. Tests are specifications, not claims of current passing behavior.

### Session and server connection tests

| ID | Scenario | Expected result |
|---|---|---|
| SES-01 | First launch with AutoPlay Off | Empty Live, no scanner transport, Stopped |
| SES-02 | First launch with AutoPlay On | Empty Live, eligible enabled servers start at current Live edge |
| SES-03 | User Play with AutoPlay Off | Running and continuous eligible queue without changing AutoPlay pref |
| SES-04 | Explicit Stop after 200 cards | Disconnect all, queue emptied, cards readable and manually playable |
| SES-05 | Play after Stop | Previous cards cleared, new Live edge and new queue generation |
| SES-06 | Process killed and relaunched | Previous queue never automatically restored; obey AutoPlay pref |
| SES-07 | One server disabled mid-session | Only its transport stopped; old cards retained; other server continues |
| SES-08 | Disabled server reenabled | Connect at current Live edge; no disabled-period backfill |
| SES-09 | User changes custom address while listening | Reconnect just that server, preserve ServerId/Favorites/filters |
| SES-10 | Directory endpoint changes origin | Credentials withheld pending confirmation; other servers continue |
| SES-11 | Selected-source tab switch | Finish clip; skip selected-source backlog and change at new Live edge |
| SES-12 | All-enabled tab switch | No effect on current audio or manual replay scope |
| SES-13 | Server red after 2 continuous minutes | Optional single alert; no retry notification flood |
| SES-14 | Frequent short cellular disconnects | Yellow/recovery behavior; do not auto-Jump by outage age alone |
| SES-15 | User closes app versus Home/Lock | Close stops when detectable; Home/Lock preserve Running where supported |

### Ingestion and queue tests

| ID | Scenario | Expected result |
|---|---|---|
| ING-01 | Same backend ID from different servers | Distinct calls and independent metadata/auth |
| ING-02 | Live, polling and recovery report same call | One card, one queue admission, original arrival sequence retained |
| ING-03 | Recording first arrives without audio URL, then gains it | Existing card becomes eligible once; no permanent unplayable row |
| ING-04 | Transcription arrives after playback completed | Same card updates; no restart/reorder/forced scroll |
| ING-05 | Existing transcript corrected twice | Updated text only, subtle blue highlight only for corrections |
| ING-06 | Audio Off, 100 incoming recordings | Cards populate immediately; no audio downloading/waits |
| ING-07 | Audio On after silent processing | Previously processed audio not replayed; future eligible audio plays |
| QUE-01 | Grouping Off with interleaved servers | Strict local-arrival FIFO |
| QUE-02 | Grouping On, two matching TGs within 20 | Same scoped talkgroup grouped; no server-wide grouping |
| QUE-03 | Two unrelated sites share TG number | Never grouped as same talkgroup when scope differs |
| QUE-04 | Three-call talkgroup limit with another waiting | Yield after 3; continue same group if no other eligible calls |
| QUE-05 | Five favorite calls plus regular calls | After 3 favorites, oldest eligible regular receives turn |
| QUE-06 | Continuous favorites and one old regular | Regular eventually plays; no starvation |
| QUE-07 | Favorite arrives while clip playing | Current clip finishes; scheduler reevaluates at boundary |
| QUE-08 | Only one eligible recording | Start immediately, no wait for grouping window |
| QUE-09 | Two speculative preloads and changed priority | Scheduler still selects correctly, stale preloads do not block |
| QUE-10 | Missing B,C; D plays; B,C recover | D -> B -> C -> E, no duplicate or interruption |
| QUE-11 | Audio preparation fails mid-queue | Skip and continue; no endless retry loop |
| QUE-12 | 80 READY waiting calls | One warning per backlog episode |
| QUE-13 | 100 READY waiting during active clip | Finish clip; skip all backlog, including post-trigger arrivals |
| QUE-14 | One invalid timestamp far future/past | No lag-triggered Jump |
| QUE-15 | Repeated bad cellular coverage, queue current | No lag-triggered Jump |
| QUE-16 | Corroborated lag > 5 min on one server | Affected server recovery to Live without disrupting others |
| QUE-17 | Lag indeterminate | Preserve traversal, rely on count-based protections |

### Manual playback, interruptions and UI tests

| ID | Scenario | Expected result |
|---|---|---|
| MAN-01 | Tap older call Running | Start selected call, then advance chronologically in active view |
| MAN-02 | Tap muted/disabled call | Selected plays; following muted/disabled calls skipped automatically |
| MAN-03 | Manual tap with global Audio Off | Intentional audio plays; automatic future calls remain silent |
| MAN-04 | Manual tap while Stopped | Play only selected clip, remain Stopped |
| MAN-05 | Tap active clip | Restart from beginning |
| MAN-06 | Select unavailable target while another clip plays | Existing clip continues, traversal unchanged |
| MAN-07 | Tap A, B, C rapidly | Only newest successfully prepared selection owns audio |
| MAN-08 | Prev/Next in individual server tab | Navigate only that server's visible list |
| MAN-09 | Prev/Next in Favorites tab | Navigate favorites matching active view |
| MAN-10 | Manual replay with >100 eligible backlog | Warning visible; no automatic Jump until traversal catches Live |
| MAN-11 | Explicit Jump to Live | Immediate interruption, backlog skipped; user-visible cards scroll to Live |
| MOB-01 | Phone call interrupts clip at 12/30 sec for 2 min | Resume by replaying clip from 0, not from 12 sec |
| MOB-02 | Phone interruption exceeds 5 min | Resume at Live, not old clip |
| MOB-03 | Bluetooth disconnect with pause preference | Requires existing Play; does not create new Resume UI |
| MOB-04 | History takes audio while Live Running | Exclusive player; Live keeps observing; returns at fresh Live edge |
| UI-01 | Transcription update adds many lines while scrolling | Preserve read anchor, no involuntary reposition |
| UI-02 | New Calls indicator tapped | Scroll only, playback position and backlog untouched |
| UI-03 | Combined and two individual views | Same canonical data, only one active clip pinned appropriately |
| UI-04 | 700 new call cards over time | 500 displayed, old completed cards evicted, queue state unaffected |
| UI-05 | Stop then review cards | Call cards stay readable without server connections |

### History, Favorites and authentication tests

| ID | Scenario | Expected result |
|---|---|---|
| HIST-01 | Search without site, receiver or TG | Search unavailable |
| HIST-02 | Select two TGs from one server | Single-server native multi-TG search result set |
| HIST-03 | Attempt TGs spanning two servers | Prevent at UI/service boundary |
| HIST-04 | Switch History server | Restore per-server saved filters, no automatic search |
| HIST-05 | 250 initial records when API caps a request at 200 | Additional page fetched safely to return up to 250 |
| HIST-06 | Manual Load More | Exactly next 100, no duplicates or scroll jump |
| HIST-07 | Sequential playback reaches page boundary | Next 100 fetched automatically, audio uninterrupted |
| HIST-08 | History list newest-first | Selected clip's progression is oldest -> newest |
| HIST-09 | Final History recording completes | Stay in History; no replay or automatic Live switch |
| HIST-10 | Disabled/muted TG appears in History | Search and manual playback allowed |
| FAV-01 | Favorite enabled and eligible | Priority within 20-call lookahead |
| FAV-02 | Favorite muted/disabled | No automatic audio override |
| FAV-03 | Signed-in user adds Favorites on Windows, then opens Android/iOS | Same account Favorites and groups synchronize via Joe's API; no Trunking Recorder Favorites API required |
| FAV-04 | Server endpoint edits or transient outage | Stable server link retains cached/cloud Favorites; no false merges |
| FAV-05 | Same account changes Favorites offline on two devices | Revisions/conflicts handled without lost edits or deleted Favorite resurrection |
| FAV-06 | User changes Joe's Scanner account | Favorites/queued edits of prior account never exposed or uploaded under new account |
| FAV-07 | Signed-out user adds Favorites | Device-local use immediately, no forced login; safe future account association |
| FAV-08 | Local Only enabled during active/queued sync | Sync/upload canceled and no Joe's API calls; favorites remain usable locally with device-only notice |
| FAV-09 | Local Only disabled after offline changes | Reconciliation begins only now, with no blind overwrite of remote changes |
| FAV-10 | Custom server configured on another device | Explicit stable association required; raw URL/display name alone cannot falsely join favorites |
| FAV-11 | Delete favorite on one device while another has stale cache | Deletion tombstone prevents resurrection on next sync |
| FAV-12 | Attempt to access another user's cloud favorites | WordPress API rejects cross-account read/write |
| AUTH-01 | Joe auth service fails during verified subscription | 24-hour bounded grace where backend supports it |
| AUTH-02 | Confirmed revocation or expiry | Protected server/cache blocked immediately |
| AUTH-03 | New unverified user offline | No protected access, independent servers still function |
| AUTH-04 | Sign out while listening to three server types | Only Joe-dependent server affected |
| AUTH-05 | Standard -> Premium during monitoring | History entitlement updates without Live queue reset |
| AUTH-06 | Same ID or credentials on two origins | Never cross-forward credentials/authorization |
| AUTH-07 | Cache contains protected audio after logout | Manual playback blocked absent entitlement |

### Directory, privacy, storage and upgrade tests

| ID | Scenario | Expected result |
|---|---|---|
| PRIV-01 | First launch | No forced privacy decision; Settings accessible without login |
| PRIV-02 | Turn Local Only On while monitoring third-party server | Joe online requests stop, third-party session continues |
| PRIV-03 | User-managed remote server by public IP/domain in Local Only | Allowed; no LAN-only filtering |
| PRIV-04 | New custom server in Local Only | No submission prompt, account request, or phone-home |
| PRIV-05 | Joe-managed hosted path in Local Only | No forced-on telemetry/auth/directory/Favorites exception |
| PRIV-06 | Local Only mode is enabled in-app | Device-only Favorites notice visible, existing third-party stream intact |
| PRIV-07 | Legacy installation previously disabled telemetry | Migration respects prior privacy intent; never silently starts previously disabled telemetry |
| DIR-01 | Save custom server and dismiss share | Immediate local use, no email/account |
| DIR-02 | Public submission from app | Verify email/account, queue for admin approval; local use immediate |
| DIR-03 | Existing authenticated account submits | No additional email code required |
| DIR-04 | Private listing with verified email | Owner-only cloud entry, no public approval needed |
| DIR-05 | Substantive owner edit to approved entry | Old public version remains until new revision approved |
| DIR-06 | Owner removes listing | Immediately hidden, local client connections retained |
| DIR-07 | Admin suspends a URL and user re-submits | Block duplicate from bypassing suspension |
| DIR-08 | Listing redirects to internal IP or secrets included | Safe rejection/redaction; no SSRF or secret publication |
| CACHE-01 | Cache reaches 100 MB | Evict oldest unused audio without interrupting clip |
| CACHE-02 | User presses Clear Cache during audio | Playing clip protected; user downloads untouched |
| CACHE-03 | Cached audio and offline scanner | Manual playback succeeds if authorization permits |
| CACHE-04 | Low disk space | Default log warning; cleanup and suspension of prefetch |
| LOG-01 | 8 days and >25 MB of basic logs | Oldest pruned to 7-day/25-MB policy |
| LOG-02 | Token/password appear in exception | Never logged in plaintext |
| PERS-01 | Upgrade with valid legacy DB | Preserve all migratable settings, filters, servers |
| PERS-02 | Corrupt credential subset | Recover others, require reentry for affected server |
| PERS-03 | Migration interrupted mid-transaction | No partial schema and no endless retry loop |
| PERS-04 | Unrecoverable DB corruption | Preserve backup, launch usable fresh current schema, notify user |
| PERS-05 | Existing protected credentials from feature branch | Migrate safely, never expose raw SQLite secrets |

**Evidence standard:** Automated test pass does not constitute proof of Windows/Android/iOS runtime behavior. Explicit emulator/simulator smoke tests and subsequent physical-device checks are required for lockscreen/audio-focus/background behavior.

## 19. Implementation increments and gates

| Increment | Work | Exit gate |
|---|---|---|
| 0. Baseline inventory (read-only) | In user's **existing primary checkout**, record branch, HEAD, `git status`, uncommitted file list, relevant build configuration, plugin folder, and relationship to committed mobile-audio changes | Zero modifications; user reviews inventory and chooses protected base |
| 1. Contracts and tests | Specify immutable call/server IDs, session and player states, transport abstractions, fake clock/player, seed acceptance scenarios | Deterministic tests express approved core behavior |
| 2. Minimal end-to-end listening path | One server, fresh Live start, one call ingested, prepare/play/advance, Stop, manual replay | Windows build plus core tests; no old UI change |
| 3. Multi-server and scheduling | Independent connections, canonical call index, grouped/favorite scheduler, recovery and fairness; local effective Favorites cache with account/server scope | All SES/SRV/ING/QUE/MAN tests |
| 4. Native audio and cache | Android/iOS/Windows audio ownership, interruptions, bounded prefetch and cache, overnight controls | Platform builds, simulator tests, physical-device limitations documented |
| 5. History and local features | One-server multi-TG search, paging, Favorites UI and local cache, filtering, new-call indicator, transcription updating | HIST/UI tests and local Favorites behavior; cross-device FAV tests remain gated on WordPress sync |
| 6. Account, privacy, persistence | Singleflight auth, 24-hour bounded grace, **one** Local Only network gate, safe credentials, diagnostics and migration, cache/sync isolation | AUTH/PRIV/PERS/LOG tests; independent-server outage drill |
| 7. WordPress Favorites API and directory integration | Authenticated per-user Favorites/Groups sync and conflicts, plus owner server submissions, verified Joe accounts, approval/suspension, directory caching and discovery | All cloud FAV and DIR tests plus isolated WordPress test environment; no production edits |
| 8. Full validation | Windows, Android emulator, iOS simulator, then physical-device smoke scenarios | No critical blocking regressions before discussing release distribution |

Each increment: small focused commits, relevant automated tests, build evidence, changed file list, risks/known gaps and no merge to stable branch without permission. Branching within one repository is allowed, but do **not** create another local worktree. Tests and app must use the actual primary checkout, not a different checkout accidentally opened in Visual Studio.

## 20. Pre-implementation hold points

1. **Review and approve this behavior contract** as-is or with explicit amendments.
2. **Completed:** Codex inventoried three worktrees and the local `API_Plugin` source read-only. Revalidate `git status` immediately before each future phase; protect all uncommitted work and the Phase 1 test files.
3. **Approved integration direction:** Use the primary `C:\Users\nate\source\repos\JoesScanner` checkout and existing `codex/mobile-audio-improvements` branch. Treat other worktrees as read-only references. No reset, merge, destructive cleanup or force-push without permission.
4. Identify and protect all existing functionality not explicitly being removed. Keep call-card UI, Settings cards, download workflow, system media controls, address detection and existing integration points in a preservation checklist.
5. Investigate open external API questions and server-side entitlement prerequisites. Conservative fallbacks above are binding until verified.
6. **Phase 1 completed:** Fresh Live session contract and regression tests added; one known failing History-return-while-Running contract case. **Phase 2 was authorized separately** to fix fresh-session entry points. Collect and review its results before Phase 3. Later increments require their own scoped Codex prompts and approval. **Do not issue a blanket 'rewrite the app' instruction.**

**Draft v0.2 end.**
