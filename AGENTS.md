# JoesScanner Development Instructions

## Project
- JoesScanner is a .NET 11 MAUI application targeting Windows, Android, iOS, and Mac Catalyst.
- Use the SDK specified in global.json.
- Main project: JoesScanner/JoesScanner.csproj.

## Development Rules
- Inspect relevant code and dependencies before making changes.
- Obtain explicit owner approval before adding user-facing information, controls or indicators, or changing a layout. Preserve approved presentation when changing underlying behavior.
- Make focused changes addressing the requested issue.
- Preserve existing functionality and compatibility.
- Avoid unrelated refactoring or architectural changes.
- Do not overwrite or discard uncommitted user changes.
- Use feature branches for development. Keep master stable.
- Never push, merge, deploy, or publish without approval.
- Do not modify production services or databases without approval.
- Do not install dependencies or perform database migrations without approval.
- Never expose credentials, API keys, or personal information.

## Application Behavior
- Server Connections determines which servers are active.
- Multiple server connections are supported.
- Disabling the last connection must stop monitoring.
- Preserve hosted subscription history restrictions.
- Preserve full history access for custom servers.
- Protect queue advancement, playback, filtering, and history functionality.
- Do not change established behavior without explicit requirements.

## Testing
- Windows Debug build:
  dotnet build JoesScanner/JoesScanner.csproj -f net11.0-windows10.0.19041.0 -c Debug
- Run relevant available tests after code changes.
- For every Store release, follow the installed-package and resource gates in docs/STORE_RELEASE_CHECKLIST.md. Require screenshots of the exact candidate on clean install and in-place upgrade, record owner visual acceptance and verify the delivered update before closing a production incident.
- For 2.0.2 and future releases that change server-facing functionality, require the WordPress integration gate in tests/WordPressFavorites.Integration/README.md before release acceptance.
- Investigate build errors introduced by changes.
- Report outstanding warnings and testing limitations.
- Never claim runtime behavior was tested when only compilation succeeded.

## Communication
- Accept natural-language feature descriptions and bug reports.
- Minimize required keyboard, mouse, and manual file operations.
- For complex tasks, briefly explain the intended approach.
- Ask for clarification only when necessary.
- Report changed files, testing results, and remaining risks.
- Do not claim an issue is resolved without supporting evidence.

## Architectural contract and change control

Read docs/ARCHITECTURE.md and the applicable Blueprint, behavioral contract, flowchart and transition rows before every application change. Follow docs/CHANGE_CONTROL.md for every increment, including emergency and platform work. Identify affected requirement IDs and transitions. Preserve approved behavior outside the authorized scope. Fix departures from the design in code. Report conflicts and obtain owner approval for intentional behavioral changes before implementation.

Never add competing schedulers, duplicate state ownership or redundant user controls without authorization. Never weaken or remove regression assertions to obtain a pass. Include affected specifications, diagrams, implementation and regression tests in the same changeset. Run applicable regression tests, report the evidence class and distinguish simulator, physical-device and owner acceptance. A disagreement between implementation and authoritative design keeps the increment open. Explicit owner approval is required to push, merge, deploy, submit or publish.

Every execution report must answer the five reporting questions in docs/CHANGE_CONTROL.md, including investigations that end without an application change.
