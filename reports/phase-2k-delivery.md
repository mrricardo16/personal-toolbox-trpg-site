# Phase 2K Delivery Report — Combat Terminal-State Projection and Lifecycle UI

- **Date**: 2026-12-01
- **Branch**: `delivery/phase-2k`
- **Baseline**: `b59921e2be76ff2b1bea0310c48035342236ea25`
- **Validation Status**: **Final local gate passed** (independent executable results below)

## Summary of Implemented Changes

### Server (`multiplayer/server/src/Trpg.Multiplayer.Api/Gameplay/`)
- `GameContracts.cs`: Added optional nullable `string? EndReason = null` at the end of positional `CombatSnapshot` (backward-compatible, camelCase JSON `endReason`).
- `GameProjection.cs`:
  - Added `ProjectEndReason(CombatSession)` projecting exact allowlisted canonical reasons (`investigators_defeated`, `opposition_defeated`, `combat_ended_before_resolution`) only when `session.Active == false`; active sessions and unknown/missing values project `null`.
  - Updated `BuildCombat` and `BuildHostObserverCombat` so inactive sessions project `CurrentActorParticipantId = null`, every `participant.Current = false`, `Pending = null`, and `ViewerActions = null` while preserving underlying participant `Active` flags, owner `Health`, owner `LastExchange`/`LastDamage`, Host observer privacy suppression (`LastCheck`, `LastExchange`, `LastDamage`, `Stats`, `ViewerActions` all `null`), and non-Host non-participant `Combat = null`.
  - No changes to `GameCoordinator`, `CombatSessionState`, `GameApi`, DI, continuation, Start journal, or public route surface (remains strictly five combat routes).

### Client (`multiplayer/client/src/`)
- `contracts/rooms.ts`: Added `CombatEndReason` union type and optional `endReason?: CombatEndReason | null` on `CombatSnapshot`.
- `components/LobbyView.vue`:
  - Added `combatOutcomeLabel` mapping `investigators_defeated`, `opposition_defeated`, and `combat_ended_before_resolution` to human-readable labels with safe fallback `Combat ended`.
  - Rendered `[data-testid="combat-outcome"]` only when `!gameSnapshot.combat.active`.
  - Suppressed `CURRENT`, `WAITING`, and all combat action controls (`combat-target`, `combat-attack`, `combat-pass`, `combat-response-*`) when `!gameSnapshot.combat.active`, and guarded combat intent handlers against inactive combat.
  - Preserved Phase 2J Start recovery/retry handling, Host-only Start panel availability on inactive combat, non-Host hiding of Start controls, and automatic reset when a fresh active combat snapshot arrives.

### Tests
- `multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Gameplay/CombatLifecycleProjectionTests.cs`: Added direct projection tests for active suppression, allowlisted terminal reasons, unknown/missing reason fallback, non-derivation from participant flags, participant/Host-observer/unrelated-member views, privacy invariants, and camelCase wire output.
- `multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Realtime/SignalRGameDeliveryTests.cs`:
  - Extended `PlayerCombatContinuation_RespondFightBackDefeatsNpcAndWrapsOnce` with active/ended `EndReason`, cleared `CurrentActorParticipantId`/participant `Current`/`ViewerActions`, and HTTP/live-SignalR/HTTP-GET/SignalR-attach parity with zero extra mutations, publications, or dice calls.
  - Extended `PlayerCombatContinuation_LastInvestigatorDiesAtRoundWrap` (including pending-damage precedence and simultaneous defeat) with live SignalR pre-final (`Active=true, EndReason=null`) and terminal (`Active=false, EndReason="investigators_defeated"`) assertions, unrelated observer `Combat=null`, and HTTP/live/GET/attach parity with zero extra mutations or dice calls.
  - Added `CombatTermination_NonParticipatingHostReceivesIdenticalTerminalObserverProjectionAcrossSignalRHttpAndReconnect` verifying terminal Host observer privacy and parity across live SignalR, HTTP GET, and reconnect.
- `multiplayer/client/src/components/HomeView.test.ts`: Added Vue tests covering all allowlisted outcomes + missing/unknown fallback, active vs inactive rendering, malformed inactive snapshot hiding all combat actions/pending/current actor, Host Start panel reappearing after combat ends, non-Host hiding Start, and fresh active snapshot clearing terminal UI.

## Parent Verification Checklist (completed locally)
- `dotnet build` / `dotnet test` / `dotnet format --verify-no-changes`
- `npm test` / `npm run build` in `multiplayer/client`
- Single Player offline regression & formal HTML integrity checks (untouched by this phase)
- UTF-8 / diff / scope audit and Git commit/push decision

## Independent final verification (2026-12-01)

Reviewed the actual production diff and the new direct projection, real SignalR and Vue regression tests. The only production changes are GameContracts.cs, GameProjection.cs, rooms.ts and LobbyView.vue. EndReason is allowlisted only on inactive sessions; no inference from participant flags, no new state mutation, no change to Start retry, no additional public combat route. Owner and nonparticipating Host terminal projections retain their prior privacy boundaries; unrelated non-Host viewers receive no Combat projection. Existing simultaneous-defeat and pending-damage precedence is covered by extended real SignalR tests, including exact revision, canonical-state identity and no extra dice calls during read/reattach. The frontend hides stale action affordances on inactive snapshots and restores the existing Host Start panel without automatic submission.

- Restore and npm ci: PASS (182 packages; existing glob deprecation warning, no dependency changes).
- Server build: PASS, 0 warnings/errors; full suite 581/581, 0 failed/skipped; format PASS.
- Client: 59/59 across six files; production build PASS, 50 modules.
- Single Player: 37/37 workflow offline scripts + legacy alias; JS syntax 69/69.
- Combat damage fixture twice: SHA-256 LF-normalized 0036133BF2BF1F37CBEF7DC7707832C258DE869870B46C17ADCA748FE905CEE7.
- Formal HTML twice: 662681 bytes; SHA-256 LF-normalized 0A635D94CDD7284B35433092C834D92BCAD44961C14E30DBD565AB48B7E14D4D; verify PASS both times; one output.
- Original HTML and fixture checkout bytes restored and verified; protected paths diff count 0.
- 12 changed paths strict UTF-8 and replacement character scan PASS; original 595b 44-file manifest SHA-256 CE25D5FDDCCC5418091A06F671D98BBA82A0B97854D765E0713C70CA5C6B8DFD unchanged.
- Evidence logs: %LOCALAPPDATA%/trpg-phase2k-runs/20261201-120807-implement.jsonl.tests.txt and 20261201-134137-protected.txt.

All local delivery gates passed. No credentialed real API or manual browser E2E test was performed. Remote CI is not claimed until verified. Phase 2K does not introduce public End, AI/scenario progression, new rules or persistence. Delivery is one normal fast-forward commit only while remote main remains the baseline.
