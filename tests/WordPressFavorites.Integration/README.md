# WordPress Favorites and server directory integration

From the repository root, run this suite on a workstation with a local Linux-container Docker Engine, Docker Compose v2, Python 3.10+, and the .NET SDK in `global.json`.

```powershell
python tests/WordPressFavorites.Integration/run.py --check
python tests/WordPressFavorites.Integration/run.py
```

The runner creates a unique Compose project and mounts the repository plugin read-only. WordPress, the Apache authorization bridge, MariaDB, and a Caddy HTTPS proxy are real services. WordPress and MariaDB use an internal network. The proxy exposes only loopback ports 18443 for HTTPS and 18080 for the plaintext rejection test. Different ports can be selected with `--https-port` and `--http-port`. The Python and .NET clients trust the temporary CA for these requests. The runner cleans up its project and volumes on exit.

The schema test activates the plugin and exercises upgrades from modeled `1.5.8` and `1.5.9` database schemas to `1.5.10`. It checks Favorites table repair and retention, directory IDs and ownership, and historical URLs from legacy audit entries.

The authenticated tests use synthetic free WordPress accounts. They cover username and email, passwords containing quotes and backslashes, user isolation, 207 Favorites across multiple pages, concurrent revisions, retrying the same mutation, tombstones, invalid and oversized requests, lockout after 20 failed attempts, and storage and diagnostic log redaction. The legacy tests exercise WordPress login, the admin Settings page, retained SureCart options, and the legacy endpoint with SureCart absent or disabled. Active subscription and billing verification require a separate SureCart development tenant.

The client test runs `FavoritesService` and `FavoritesRepository` against that HTTPS endpoint using two temporary SQLite databases. It covers groups, changes on both devices, conflicts and resolution, stale deletes, account switching, Local Only, resuming sync, and an independent loopback recorder. The regular `ServerAuthentication.Tests` command uses mocked endpoint responses for its Favorites cases.

The directory checks exercise the shortcodes, administrator forms, and REST endpoints over HTTPS with synthetic WordPress accounts. They cover owner and recipient access, visibility, approval and rejection, staged edits, removal, suspension, address validation, and credential origin binding. The test-only WordPress mail catcher stores synthetic verification codes in the disposable database without sending mail. The suite checks code expiry and reuse, rate limits, directory-only sessions, and preservation of existing WordPress account credentials and roles.

## Windows app smoke test

On a disposable Windows development profile configured to trust the fixture CA, run the suite with `--hold` to keep WordPress available. It prints the localhost URL and the temporary fixture path. With the test app stopped, set `auth_server_base_url` in the disposable app's `joesscanner.db` `app_settings` table to that HTTPS URL. Configure any recorder used for this check as a synthetic recorder.

1. Launch the Debug app in Normal Mode. Open Settings, then Favorites, and sign in with the synthetic Alpha account. Confirm the groups from the automated run appear.
2. Add a named group. Run the client integration command below, then confirm its group appears in the Windows account after the next sync.
3. Turn on Local Only Mode in the test app and add another group. Verify the device-only notice. Return to Normal Mode and verify the group synchronizes.

```powershell
dotnet run --project tests/ServerAuthentication.Tests/ServerAuthentication.Tests.csproj -- --wordpress-favorites "<temporary fixture path>"
```

Close the test app before ending the held run. The fixture uses its own TLS CA and keeps the machine trust store outside the automated procedure.

## Server-facing release gate

Release 2.0.2 and each subsequent release that changes server-facing functionality require a recorded WordPress integration run. Record the deployed plugin version, candidate package and app commits, recorder version when available, platform and Release configuration. For each case record the expected result, actual result, pass, fail or untested status and the evidence location. A failure or untested required case keeps this gate open.

1. Use read-only production requests to verify plugin diagnostics, the server directory, hosted authorization and recorder lookup responses. Compare the receiver, site, grouped system and talkgroup identities from the recorder with the WordPress lookup cache. Compare both observed-triples routes and an older supported client's contract. Keep credentials and reporter attribution out of evidence.
2. On isolated WordPress staging, run the suite above with the deployed plugin and each proposed plugin revision. Exercise an existing synthetic account and a second account, directory-backed and independent server keys, two-device Favorites round trips, revisions, deletion, older-client reads, and preserved associations after restart or upgrade. Verify that historical discovery rows and label-only Favorites retain their meaning. Check active entitlement on an authorized fixture when the change affects hosted access.
3. From each supported Release application exercise the actual Settings Sync and Live views with representative hosted and independent recorders. Include Local Only, disallowed hosted access, duplicate labels, identical target IDs on two recorders, and more than 100 catalog entries. Apply a filter and confirm actual native playback, all Live views, persistence and Favorites membership.
4. Use synthetic identities for write tests. Exercise any schema migration against an isolated copy and compare the pre- and post-migration rows and associations. Record the results for the released client and the candidate. Release acceptance requires owner review of the completed evidence.

### Production compatibility evidence

| Required check | Evidence required for acceptance |
|---|---|
| Deployed source | Hash every file under the live plugin directory and compare paths and bytes with the deployment package, its manifest and the repository commit. Record extra or missing files and any line-ending normalization separately. Record the plugin header and live diagnostic version. |
| Request side effects | Review the deployed handler and its dependencies before each production request. Keep synchronization, login or entitlement refresh that updates state, Favorites writes and migration rehearsals in isolated staging. Record method, route, sanitized parameters, status, response shape, counts and UTC observation time. Omit tokens, credentials, reporter attribution and customer records. |
| Hosted and independent discovery | Use the authorized hosted profile where available. Report the public subscriber proxy, the actual hosted recorder at its approved LAN address and an independent recorder as distinct paths. Compare receiver, site, grouped system and talkgroup catalogs, option counts, aggregate options, and exact recorder identifiers with the WordPress lookup cache. Record redirect, challenge and entitlement outcomes separately. |
| Actual live reception | For each supported Release platform, start listening and record newly presented calls from both real recorder types. Capture the listening boundary, anonymized or counted arrivals, visible cards, matching system and target IDs, Audio Off, native starts, explicit selection and concurrent intake. Exercise the three Live views, mute, disable, restoration, recorder isolation and Local Only. Document whether the run used physical hardware, simulator or emulator. |
| Observed associations | Compare both public GETs on the same recorder and inspect deployed GET and POST delegation. In staging, send payloads from the released reporter, candidate and an older client. Follow a call with distinct system and target IDs through history, the serialized DTO, database key, upsert and returned JSON. Include same target on two systems, different targets sharing a label, reused site or receiver, corrected shorter and equal-length labels, stale replay, UTC wire timestamps and reader compatibility. A match on display text alone cannot establish canonical identity. |
| Favorites and older clients | Start with Favorites saved by a released client, covering directory and independent associations, ID-based and label-only metadata. Upgrade and run a real two-device WordPress round trip. Compare item IDs, server links, owners, groups, revisions, tombstones and conflicts before and after. Exercise label changes, later availability of an ID, different receivers or sites, Local Only and reconnection. Exercise restricted, active and expired hosted account cases with the approved test accounts. |
| Existing data and migration | Test the deployed schema and proposed revision against isolated synthetic legacy rows, pre-existing overlapping v2 keys and Favorites. Compare exact keys, counts, timestamps and attribution privately before and after each migration, including a second run. Preserve ambiguous mappings for review. Record which historical data cannot uniquely establish an ID. |
| Reporting and release decision | Record platform, exact build/configuration, expected behavior, actual behavior, pass/fail/untested and supporting evidence for every case. Keep server-side and on-device results distinct. Record blocked checks and their prerequisites. Retain the original staging guards and use synthetic fixtures for writes. Release sign-off requires the mandatory checks and explicit owner authorization. |
