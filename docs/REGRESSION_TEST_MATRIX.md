# Playback regression and release checks

Use Blueprint §18 for the full feature acceptance inventory. This table maps the incident-sensitive subset to runnable code and product observations. An enabled test is a coverage location. Record its actual result for the candidate under test.

| ID | Executable coverage in tests/CallCardOptions.Tests | Required functional observation |
| --- | --- | --- |
| ING-06 | IntelligentLivePlaybackTests.SilentArrivalsAsync, PresentedOrderTests | While a clip is playing with pending audio, turn Audio Off. Admit 100 unique recordings, including unavailable references. Compare journal identities, terminal dispositions, Waiting, media requests, native starts and actual rendered cards. The ready and missing-audio backlog must also retire. |
| ING-07 | IntelligentLivePlaybackTests.SilentArrivalsAsync, FreshLiveSessionContractTests | Turn Audio On in the same run. Only the first eligible post-boundary recording starts. Late updates and stale completions cannot revive silent calls. |
| MAN-03 | IntelligentLivePlaybackTests.SilentArrivalsAsync, PresentedOrderTests | Select a specific visible card while Audio Off, receive another call during playback and observe one native start. The saved toggle stays Off and the current view continues progressing. |
| QUE-11 | IntelligentLivePlaybackTests.LateAudioAsync, ManualPreparationFailureAsync and PresentedOrderTests.FailedSuccessorAsync | Cause a preparation failure with a valid successor. Verify the failed candidate does not loop and the successor actually completes. |
| UI-04 and QUE-11 | IntelligentLivePlaybackTests.RetainedDisplayAndFailedPreparationAsync; DurableLiveQueueTests.MigrationAndOverflowAsync | Present 700, retain 500, bypass one failed preparation and actually complete the eligible offscreen successor. Confirm a second scheduler wake does not retry the failed reference. |
| MAN, QUE | LiveHistoryHandoffTests, PresentedOrderTests and FavoritesManualTraversalTests | Current owner and request are the only ones that can advance. Deliver a previous completion after replacement and check the new cursor and persisted result. |
| SRV, AUTH, PRIV, FAV | Scoped queue tests, Favorites tests and WordPress integration gate | Require recorder/account isolation, no ambiguous label merges, preserved memberships and tombstones, and Local Only behavior. |

Run `dotnet run --project tests/CallCardOptions.Tests -c Release` with the pinned SDK. Run native viewport scenarios in an interactive desktop session. Verify the full release gate on Windows, physical Android, iOS and Mac Catalyst with representative traffic. Report unavailable devices, fixture limitations and owner acceptance separately. For server-facing changes the [WordPress acceptance gate](../tests/WordPressFavorites.Integration/README.md) is mandatory.

For a silent-mode reproduction, record which Live view is selected, whether the reader was at the Live edge, the app identity/version and whether audio and monitoring were initially active. Capture identifiers of visible cards before and after the transition. For a detached reader, verify the anchor and New Calls instead. Check for actual media downloads independently of the absence of sound.

