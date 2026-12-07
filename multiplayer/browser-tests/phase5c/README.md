# Phase 5C Browser Acceptance Runner

Standalone, reproducible browser acceptance harness for the integrated Phase 5 multiplayer AI Keeper experience (`delivery/phase-5-integration`).

- Does **not** modify production server/client code, existing tests, lockfiles, or `E:/automated-testing/`.
- Requires no new dependencies and performs **zero** outbound model provider API calls.
- Launches only task-owned loopback Kestrel + Vite processes on dynamically allocated free `127.0.0.1` ports with temporary SQLite files, and terminates only its own child PIDs on exit.
- Refuses to capture screenshots if `RecoveryProofCard`, recovery proof inputs, or API key inputs are visible/populated; redacts tokens, credentials, recovery proofs, and private background sentinels from stdout and `summary.json`.

## Prerequisites

- Node.js (with existing `multiplayer/client/node_modules` installed)
- .NET 8 SDK (`dotnet`) and pre-built `multiplayer/server` binaries/NuGet cache
- Existing Playwright module at `E:/automated-testing/node_modules/playwright`
- Installed Chrome at `C:/Program Files/Google/Chrome/Application/chrome.exe`

## Commands (run from repository root)

### Full acceptance (Production Smoke + Deterministic AI Fixture Lane)

```powershell
node multiplayer/browser-tests/phase5c/run-phase5c-acceptance.mjs `
  --playwright-path "E:/automated-testing/node_modules/playwright" `
  --chrome-path "C:/Program Files/Google/Chrome/Application/chrome.exe" `
  --lane all
```

### Production smoke lane only (no AI credentials)

```powershell
node multiplayer/browser-tests/phase5c/run-phase5c-acceptance.mjs `
  --playwright-path "E:/automated-testing/node_modules/playwright" `
  --chrome-path "C:/Program Files/Google/Chrome/Application/chrome.exe" `
  --lane production
```

### Deterministic AI fixture lane only (disposable isolated server copy outside repo)

```powershell
node multiplayer/browser-tests/phase5c/run-phase5c-acceptance.mjs `
  --playwright-path "E:/automated-testing/node_modules/playwright" `
  --chrome-path "C:/Program Files/Google/Chrome/Application/chrome.exe" `
  --lane fixture
```

### Optional flags

- `--out-dir "<path>"`: write `summary.json` and safe screenshots to a specific directory (defaults to `%LOCALAPPDATA%/trpg-phase5c-runs/<timestamp>`).
- `--headed`: show Chrome windows during execution.
- `--fixture-delay-ms <ms>`: adjust synthetic completion delay (default `1200` ms) used to observe pending state on Host and Member browsers.
- `--keep-temp`: preserve the temporary SQLite file and isolated server copy outside the repo after exit for debugging.

## Covered Scenarios

### Lane 1: Production Smoke (`production`, no AI credentials)
1. 3 isolated browser contexts (Host, Alice, Bob): create/join room and SignalR live roster (`3 / 3 人`, `已连接`).
2. Built-in scenario catalog (`clocktower-bell-case` v1): non-host read-only check, Host pins scenario, zero server-private keeper secrets in DOM.
3. Ready sync, valid CoC 7e character sheet submission (480 point-buy + auto-allocate), Host-only `initialize-from-sheets` start into `钟楼门厅`.
4. Private data isolation: own-only HP visibility, zero cross-player background leak, Alice executes `inspect-logbook` and only Alice sees her private attempt/clue.
5. Public declarations: Host submits via `Ctrl+Enter`, duplicate submission lock + hint, raw action text hidden from other players, Alice submits second declaration, non-host has no generate button and receives HTTP `403` on direct `POST /generate`, Host sees disabled generate button + missing-key guidance.
6. Refresh/reconnect: Alice reloads page and restores session, SignalR connection, pinned scene, and `2 人已提交` batch state.
7. Mobile 390px layout check (`390x844`): verifies no horizontal overflow (`scrollWidth <= innerWidth + 1`).
8. Host room closure returns all 3 browsers to `HomeView`; asserts zero uncaught `pageerror`.

### Lane 2: Deterministic AI Fixture (`fixture`, isolated copy outside repo)
- Copies `multiplayer/server/src/Trpg.Multiplayer.Api` (excluding `bin/`, `obj/`, `.git`) into a disposable temp folder outside the repository and overrides **only** `IAiCompletionGateway` with `Phase5CDeterministicFixtureGateway` (zero outbound HTTP/DNS/socket calls; retains real HTTP, SignalR, `AiNarrativeContextBuilder`, `AiNarrativeProposalValidator`, `AiNarrativeRuntimeOrchestrator`, and SQLite checkpointing).
1. 3-player pinned-scenario setup + private investigation state + synthetic credential saved via `HostAiConfigPanel`.
2. Round 1 generation with pending state observed on both Host and Member, synced `序号 1` + `最新` badge across all 3 browsers.
3. Scene travel to `一楼电报室` (`telegraph-room`), deterministic `503 narrative_unavailable` failure (no auto-retry, sequence unchanged), deterministic `502 narrative_rejected` via real proposal validator, then manual retry producing Round 2 (`序号 2`, chronological `[1, 2]`, `最新` moved to `#2`).
4. Room isolation: 4th isolated browser context creates Room B (`序号 0`), receives `403` on Room A narrative GET, generates its own narrative without affecting Room A.
5. Sanitized context & privacy audit (JSONL booleans/counts only): verifies `publicScenario`, `briefing`, scene transition (`tower-foyer` -> `telegraph-room`), `recentPublicNarrative` progression, `Investigator N` aliases only, and zero credential/private marker leakage.
6. Checkpoint save -> restart owned fixture Kestrel against same temporary SQLite -> Host and Members resume with rotated recovery proofs -> restored scene & 2-entry history -> re-save synthetic key -> Round 3 advances to `序号 3` and feeds `[1, 2]` restored history into AI context.
7. Host room closure and zero uncaught `pageerror`.

## Known Limitations

- Real external LLM provider calls (DeepSeek / OpenAI-compatible live network endpoints, latency, rate limits, and prompt quality) are intentionally out of scope and remain unverified by this offline deterministic harness.
- The fixture lane requires `dotnet build` of the disposable server source copy against the local NuGet cache; if local NuGet packages are unavailable, the fixture lane reports `UNAVAILABLE` (nonzero exit) without faking PASS while the production lane remains independently runnable via `--lane production`.
- Multi-device WAN networking and long-session (>32 entries eviction) soak tests are outside this acceptance scope.
