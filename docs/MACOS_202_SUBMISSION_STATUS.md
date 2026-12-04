# macOS 2.0.2 build 202 submission decision

The owner authorized direct App Review subject to verification. The privacy review identified a required public policy correction. The shared label has not been published in this increment and there is no macOS App Review receipt. The existing upload receipt records package processing only.

## Privacy evidence

* The Auth 2.7.8 Favorites store keys records by account and item. It retains user-defined names and labels, recorder and talkgroup associations, revisions and deletion markers for synchronization. The approved shared-label additions are linked User ID and linked Other User Content for App Functionality. Local Only keeps Favorites on the device.
* The public policy describes technical telemetry, feature usage, billing and website submissions. It does not explain the account-linked content sent by in-app Favorites sync. The directory submission client can also send a server name, shareable address and operator-supplied map anchor under an account grant. The map anchor describes a server. Device location collection cannot be inferred from it. Explain both collection paths and how users manage their records. Confirm deletion-marker retention before promising a deletion timeline.
* The telemetry client sends connection, launch and monitoring events. The server retains event payloads and session and device records. Auth admin history aggregates device counts, session counts, total session time and last activity by account, with username and email. This supports linked Product Interaction and diagnostic disclosures. Reliability, support and access control are App Functionality. Confirm whether staff use the account report to measure audience or evaluate behavior before selecting Analytics and specifying the identifiers used for that purpose.
* Linked Email Address and Device ID are supported. Hashing the install ID preserves the session link. Session records also retain IP, user agent, version, device properties and recorder address. Classify these by actual use. Default pruning settings are 90 days for events and 30 days for sessions. Live settings and retention periods for other tables were not established.
* The native authentication flow consumes a server entitlement. Web purchases are handled by SureCart and its payment providers. No native receipt or order-history transmission was identified. The entitlement check alone does not support a Purchase History declaration. Reviewed native dependencies showed no advertising SDK. No cross-company advertising linkage or broker transfer was identified in this review. External operator exports and partner reuse remain to be confirmed.
* The repository iOS privacy manifest lists required-reason system APIs. It has no collected-data inventory. This source file alone does not establish the aggregate manifest contents of the processed Mac package. Reconcile the packaged manifests separately before deciding whether any application change is needed.

Sources include TelemetryService.cs, ServerDirectoryClient.cs, the Auth plugin includes/favorites.php, tracking.php, rest.php, directory-store.php and admin.php. Compare the [published policy](https://joesscanner.com/account/privacy-policy/), [Apple privacy definitions](https://developer.apple.com/app-store/app-privacy-details/) and [review guideline 5.1.1](https://developer.apple.com/app-store/review/guidelines/#privacy).

## Store and acceptance evidence

The accepted preparation report verified record 6758413482, build 202, cleared export compliance, four native screenshots, English (U.S.) description, support URL and reviewer notes. The assigned credentials returned active Premium and an authenticated Favorites result. Playback under the assigned reviewer account and the automatic release setting still need final verification. Last observed states were macOS Prepare for Submission and iOS Waiting for Review. No new store status or receipt is asserted here.

The owner accepts direct review without TestFlight. Apple-delivered launch, playback, native upgrade, saved credential retention and Intel runtime remain unverified. Eight native library debug-symbol files are outstanding. See [the four-platform release procedure](STORE_RELEASE_CHECKLIST.md).

## Change control

The release evidence concerns PRIV, AUTH, FAV and SRV responsibilities. This documentation-only change affects no program flowchart, transition, application behavior or executable regression assertion. The accepted procedure commit updates the release checklist and regression matrix. Source inspection and comparison against the live policy support the privacy findings. No runtime test was run in this privacy gate. Website deployment and application changes require separate authorization.
