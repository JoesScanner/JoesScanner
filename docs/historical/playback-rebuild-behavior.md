# JoesScanner playback behavior

This specification governs the rebuild on `codex/playback-rebuild`. Playback and display order are separate.

## Listening Sessions
- AutoPlay determines whether a listening session starts automatically.
- Pressing Play starts a continuous listening session, even when AutoPlay is disabled.
- A Running queue remains Running while waiting for new calls.
- Stop ends the session.
- Stop followed by Play begins fresh at Live.
- App restart never resumes the previous playback backlog.

## Call Order
- Recordings play in local arrival order, never recorder timestamp order.
- New calls accumulate without interrupting active playback.
- No duplicates.
- Display order and playback order are independent.

## Manual Selection
- If Running, tapping a call plays it from the beginning and continues through newer calls toward Live.
- If Stopped, tapping a call plays only that recording.
- Tapping the currently playing call restarts it.
- A selected call must be prepared successfully before interrupting existing audio.
- If audio is unavailable or preparation fails, preserve the existing playback and queue position.
- Rapid taps must never allow stale selections to take ownership.
- Intentional backward selection may replay previously completed recordings.

## Audio On/Off
- Audio Off does not stop monitoring or queue processing.
- Automatic calls are processed instantly without downloading or silently playing audio.
- Explicit taps, Previous, and Next may play audio even when Audio is Off.
- Audio Off does not prevent manual playback.
- Turning Audio On does not replay calls already processed.
- Turning Audio Off during active automatic audio stops the audio and continues queue processing.

## Unavailable Audio
- Bypass unavailable recordings immediately.
- Recovered recordings remain eligible within the same playback traversal.
- At the next playback boundary, recovered recordings play in original arrival order.
- Never interrupt active playback merely because audio became available.
- A fresh session, Jump, or manual seek can invalidate earlier recovery eligibility.

## Navigation
- Previous moves toward older calls.
- Next moves toward newer calls.
- Both follow manual-selection behavior.
- Manual Jump to Live immediately skips the backlog and returns to current traffic.

## Display
- The active recording stays at the top.
- Do not insert a waiting call card above the active recording.
- Do not show a preview of the newest waiting call above the active recording.
- Completed cards remain visible within existing display limits.
- Timestamp corrections may reorder displayed cards but must not trigger playback.
- The Waiting indicator represents the real eligible backlog.

## Backlog Management
- Configurable warning, enabled at 80 waiting calls by default.
- Configurable automatic Jump, enabled at 100 waiting calls by default.
- Exclude the active recording and unavailable audio from the eligible backlog count.
- Finish the active recording before an automatic Jump.
- Jump all the way to the current Live edge, including calls arriving while the active recording finishes.
- Explicit user actions cancel a scheduled automatic Jump.
- Keep the existing grouped, card-based Settings layout.

## History
- History owns audio while active.
- Returning from History skips the Live backlog and goes to the current Live edge.
- If Live was Running before History, return to Running at Live.
- If Live was Stopped, remain Stopped.

## Failures
- Audio failure during playback ends that attempt and advances to the next eligible call.
- No repeated automatic retries of failed audio.
- Failed calls remain available for authorized manual replay or History.

## Restart And Interruptions
- The active playback traversal does not survive an application restart.
- Recording identity and confirmed outcomes will be persisted in a later phase.
- Temporary interruptions will eventually use a configurable Return to Live threshold.
- Play after a route pause resumes that session; Play after explicit Stop starts fresh.

## User Interface
- Do not add a Resume Audio button.
- Preserve all existing call-card options.
- Preserve grouped Settings cards.
- Do not redesign Settings.

## Phase 1 boundary

Phase 1 uses an in-memory Live queue. Durable recording identities and outcomes, new mobile audio modes, advanced interruption recovery, and HTTP catch-up belong to later phases. Keep the existing Trunking Recorder APIs.

When a newer manual request fails, the current playback and position stay in place. Older preparing requests cannot take over. At each playback boundary, recovered and ordinary eligible calls share the same arrival order. History return and Jump exclude everything admitted through the boundary. A backlog warning re-arms once the eligible count falls below its configured threshold.
