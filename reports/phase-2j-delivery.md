# Phase 2J Delivery Report — Server-Authoritative Combat Start

Date: 2026-12-01
Candidate workspace: `E:\personal-toolbox-trpg-phase2j-delivery` (`delivery/phase-2j`)
Baseline HEAD: `a215481ad1effe23a981aff225b00e37d35e3f47`
Read-only migration source: `C:\Users\Administrator\.codex\worktrees\595b\personal-toolbox-trpg-site` (detached `752d5999fdfee614f95ddc1e0fdefae7e231e903`, untouched)

## 1. Implementation Summary

Phase 2J delivers the Server-Authoritative Combat Start vertical slice with all confirmed P1–P5 defects resolved, exposing **exactly five** public combat routes:

- `POST /api/rooms/{roomId}/game/combat/melee-attack`
- `POST /api/rooms/{roomId}/game/combat/respond`
- `POST /api/rooms/{roomId}/game/combat/pass`
- `GET /api/rooms/{roomId}/game/combat/encounters` (Host-only allowlist: `encounterId` + `label` only)
- `POST /api/rooms/{roomId}/game/combat/start` (Host-only strict 16 KiB JSON, `UnmappedMemberHandling.Disallow`)

No End, Damage, ResolveDamage, or NPC public routes were added. Single Player `src/`, `build/`, `outputs/`, Multiplayer fixtures, `.github/workflows`, and package dependency files were not modified. No `git add`/`commit`/`push`/`merge` was performed.

## 2. P1–P5 Resolutions

- **P1 (Exact canonical checkpoint & projection binding)**: `CombatEncounterStartCoordinator` verifies exact canonical state (`ReferenceEquals`, `RoomId`, `CombatId`, `Revision`, `Combat`) before publish retry, after publish retry, before projection, and after projection, regardless of `PublicationConfirmed`. If canonical state advanced or a different combat started, the operation transitions to `AdvancedTerminal` and returns `409 stale_game_revision` with `currentGameRevision` (never adopting newer/unrelated state, replaying, republishing, or mutating). Completed exact replays return the cached Host snapshot within the 15-minute retention window; the client's `shouldAcceptGameSnapshot` monotonic revision guard rejects older snapshots.
- **P2 (Terminal consistency failure & checkpoint ordering)**: `NpcCombatContinuation.ContinueAsync` executes `ValidateBeginResult` **before** calling `checkpoint` and validates `CommittedCombatTransitionException.State` before propagating without calling the publication-confirmed checkpoint. `CombatEncounterStartCoordinator` marks known invariant exceptions and postcondition failures as `ConsistencyFailureTerminal` (keeping prior committed canonical state intact with no rollback); `GameApi` logs server-side and returns safe `500 {"code":"combat_consistency_failure"}`. Subsequent identical requests immediately return `500 combat_consistency_failure` with zero retry, continuation, or republication. Maximum 3 continuation attempts apply only to recoverable transient pre-commit failures (with canonical state verified unchanged) or valid typed `CommittedCombatTransitionException` post-commit publication failures.
- **P3 (Bounded operation store, compact tombstones, synchronized leases)**: `CombatStartOperationStore` synchronizes all access, lease tracking (`IsActive`), transitions, and expiry sweeps under `lock (sync)`. Active leases can never be expired, mutated, or evicted by another room. Retention is 15 minutes and capacity is 256 records (single-process in-memory; does not survive process restart). After 15 minutes in an open room, `Completed` and `NoCommitTerminal` records are safely reclaimed while uncertain committed/advanced records compact into tombstones (`Expired` / `ConsistencyFailureTerminal` with heavy state/snapshot refs cleared). Reusing an expired key returns `410 request_recovery_expired` for the same host+fingerprint and `409 request_id_conflict` for changed host or fingerprint, never recreating `Prepared` or calling Start again. Inactive records for closed/missing rooms are safely reclaimed. Capacity exhaustion with no safe eviction candidate fails closed with `503 request_store_full`. `NoCommitTerminal` preserves `TerminalCurrentGameRevision` readback.
- **P4 (Actual UI initialization & incomplete roster handling)**: `LobbyView.vue` `initializeGame` sends validated combat-ready investigator defaults (`spotHidden: 60`, `dex: 60`, `fighting_brawl: 50`, `dodge: 30`, `str: 55`, `siz: 55`; `health: { currentHp: 12, maxHp: 12, con: 60 }`), which pair with `CharacterState`'s existing default server `CombatLoadout` (`unarmed`, `1d3`, `addsDamageBonus: true`, `FixedArmor: 0`). Against built-in `warehouse-ambush` (`Cultist`, DEX 90), the full flow executes `initialize -> catalog -> Start -> NPC-first Begin -> owner respond` without test-only seeding or late Start stat repair. Legacy/incomplete rosters missing combat stats remain strictly rejected with `409 invalid_roster`.
- **P5 (Phase 2I A+B preservation)**: Canonical investigator `Kind = Side = "investigator"` is preserved; `OppositionCharacterIds` was not restored; no PvP or runtime NPC Pass was added; `a215481` pending-damage consumption, idempotent consumed-result readback, and simultaneous-defeat `investigators_defeated` precedence remain untouched. `PlayerCombatIntentCoordinator` retains 3 dependencies and `CombatContinuationCoordinator` retains 2 dependencies.

## 3. Changed and Added Files

### Server Production (`multiplayer/server/src/Trpg.Multiplayer.Api/`)
- `Program.cs` (modified: DI registrations for `ICombatEncounterCatalog`, `CombatStartOperationStore`, `ICombatEncounterStartCoordinator`)
- `GameApi.cs` (modified: `GET encounters`, `POST start`, strict 16 KiB JSON, Host auth + gate recheck, safe 500 server logging)
- `Gameplay/CombatEncounterCatalog.cs` (copied from source by parent, retained)
- `Gameplay/CommittedCombatTransitionException.cs` (copied from source by parent, retained)
- `Gameplay/CombatStartOperationStore.cs` (fixed for P1/P2/P3)
- `Gameplay/CombatEncounterStartCoordinator.cs` (fixed for P1/P2/P3)
- `Gameplay/CombatSessionState.cs` (modified: `EncounterId = "internal"` on `CombatSession`)
- `Gameplay/GameContracts.cs` (modified: `EncounterId` on `StartCombatCommand`, `EncounterId`/`CombatId` on `CombatSnapshot`, `CombatAlreadyActive` on `GameErrorCode`; no `OppositionCharacterIds`)
- `Gameplay/IGameCoordinator.cs` (modified: `ContinueAsync` checkpoint overload)
- `Gameplay/NpcCombatContinuation.cs` (modified: P2 postcondition-first checkpointing + `CommittedCombatTransitionException` validation; P5 `Side != "investigator"` preserved)
- `Gameplay/GameCoordinator.cs` (modified: Host flag in `GetProjectionAsync`, `CommittedCombatTransitionException` wrapping on Start/NpcBegin publish, duplicate-safe character lookup, `command.EncounterId`; P5 invariants preserved)
- `Gameplay/GameProjection.cs` (modified: Host observer projection + `EncounterId`/`CombatId`)
- `Realtime/SignalRGameRealtimeNotifier.cs` (modified: optional `IRoomStore` for Host-aware live and reconnect snapshots)

### Server Tests (`multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/`)
- `Gameplay/CombatEncounterCatalogTests.cs` (copied from source by parent, retained)
- `Gameplay/CombatStartOperationStoreTests.cs` (reconciled & expanded for P3: compact tombstones, conflict on changed fingerprint/host, closed-room reclamation, cross-room active lease protection, capacity overflow fail-closed, stale revision readback)
- `Gameplay/CombatEncounterStartCoordinatorTests.cs` (new: P1 confirmed-publish + projection-failure exact resume / advanced-state / different-combat / cached replay; P2 invalid Begin terminal consistency failure + 2 retries, valid/malformed `CommittedCombatTransitionException`, max 3 recoverable attempts; P3 expired tombstone + conflict + stale readback)
- `Gameplay/CombatStartProjectionAndCanonicalTests.cs` (new: canonical member-owner preservation, `investigator` kind/side, equal-DEX tie-break order, 16-vs-17 participant cap, Host observer vs non-Host non-participant projection privacy)
- `Gameplay/CombatContinuationCoordinatorTests.cs` (modified: P2 checkpoint-after-validation and `CommittedCombatTransitionException` validation tests)
- `Gameplay/GameApiTests.cs` (modified: catalog/Start/replay/conflict/already-active, P4 actual UI initialize payload end-to-end NPC-first + owner respond + Host bypass forbidden, legacy incomplete roster `invalid_roster`, Start/Begin publication recovery, pre-commit retry, non-Host/unknown-field/16 KiB chunked body rejection, competing Starts, HTTP-level P2 invalid Begin terminal 500)
- `Realtime/SignalRGameDeliveryTests.cs` (modified: `IRoomStore` wiring in `CommitTrackingGameRealtimeNotifier` + Host observer identical projection across HTTP POST Start, HTTP GET, live SignalR broadcast, and SignalR attach/reconnect)

### Client Production & Tests (`multiplayer/client/src/`)
- `api/client.ts` (modified: allowlist `request_in_progress` structured code)
- `api/rooms.ts` (modified: `getCombatEncounters`, `startCombat`)
- `contracts/rooms.ts` (modified: `CombatEncounterPickerItem`, `StartCombatRequest`, `encounterId`/`combatId` on `CombatSnapshot`)
- `components/LobbyView.vue` (modified: P4 combat-ready default `initializeGame` stats, Host-only encounter picker + ordered investigator selection + Start/Retry/409/410/500 handling)
- `api/client.test.ts` (modified: `request_in_progress` + `getCombatEncounters`/`startCombat` contract tests)
- `components/HomeView.test.ts` (modified: route-allowlist update, P4 exact `initializeGame` payload test, Host picker/ordered selection, `invalid_roster` release, `stale_game_revision` refresh, `request_in_progress` exact retry after active SignalR snapshot, 500/410 terminal handling)
- `state/gameSnapshot.test.ts` (modified: P1 older cached Start replay snapshot rejected by client revision guard)

### Docs & Reports
- `docs/superpowers/specs/2026-11-25-phase-2j-combat-start-design.md` (new)
- `docs/superpowers/plans/2026-11-25-phase-2j-combat-start-plan.md` (new)
- `docs/CURRENT_STATE.md` (updated)
- `docs/HANDOFF.md` (updated)
- `reports/phase-2j-delivery.md` (new)

## 4. Verification Status & Parent Commands

**Build and test execution status: NOT RUN by implementation agent (terminal execution is disabled in this session and owned by parent). No test pass is claimed.**

Recommended parent verification commands (run inside `E:\personal-toolbox-trpg-phase2j-delivery`):

```powershell
dotnet restore multiplayer/server/Trpg.Multiplayer.slnx --nologo
dotnet build multiplayer/server/Trpg.Multiplayer.slnx --no-restore --nologo -v:minimal
dotnet test multiplayer/server/Trpg.Multiplayer.slnx --no-restore --filter "FullyQualifiedName~CombatEncounterCatalogTests|FullyQualifiedName~CombatStartOperationStoreTests|FullyQualifiedName~CombatEncounterStartCoordinatorTests|FullyQualifiedName~CombatStartProjectionAndCanonicalTests|FullyQualifiedName~CombatContinuationCoordinatorTests|FullyQualifiedName~CombatStart" --nologo -v:minimal
dotnet test multiplayer/server/Trpg.Multiplayer.slnx --no-restore --nologo -v:minimal
dotnet format multiplayer/server/Trpg.Multiplayer.slnx --verify-no-changes --no-restore --verbosity minimal
```

Client verification (run inside `E:\personal-toolbox-trpg-phase2j-delivery\multiplayer\client`):

```powershell
npm test -- --run
npm run build
```

Existing `npm audit` findings from the Phase 2I baseline (`12` vulnerabilities: `6` moderate, `6` high) are preserved unchanged because no client dependencies or lockfiles were altered.

## 5. Known Boundaries & Limitations

- Single-process in-memory state and operation journal (`MaximumOperations = 256`, `Retention = 15 minutes`): a server process restart clears both canonical in-memory state and idempotency/tombstone records; cross-process durable idempotency requires a shared transactional store in a future phase.
- Completed exact replays and confirmed `NoCommitTerminal` entries expire after 15 minutes (bounded retention, not eternal durable idempotency).
- Legacy or externally initialized rosters lacking required combat stats (`dex`, `fighting_brawl`, `dodge`, `str`, `siz`) or `CombatLoadout` are intentionally rejected with `409 invalid_roster` rather than mutated at Combat Start.
- Protected Single Player checks (37 offline + legacy alias, 69 JS syntax, conformance 19/10/21/19/48, exporter/formal HTML SHA verification) remain parent-owned; none of those protected files were touched.

## 6. Parent Verification — 2026-12-01

- Initial independent gate: production API compiled; test project failed with four CS0117 errors (`RoomStatus.Open`); client 48/48 passed and production build passed.
- Corrected only the four invalid test fixture statuses to `RoomStatus.Lobby`, the existing active-room enum value. First complete server run: 564/565 passed; the sole failure was the obsolete Phase 2I three-route allowlist.
- Updated the allowlist to exactly the five authorized Phase 2J combat routes, asserting GET for encounters and POST for the other four. Forbidden end/damage/resolve-damage checks remain in place.
- Final independent `dotnet build multiplayer/server/Trpg.Multiplayer.slnx --no-restore --nologo -v:minimal`: exit 0, 0 warnings, 0 errors.
- Final independent `dotnet test multiplayer/server/Trpg.Multiplayer.slnx --no-build --no-restore --nologo -v:minimal --logger "console;verbosity=minimal"`: 565 passed, 0 failed, 0 skipped, exit 0.
- `dotnet format multiplayer/server/Trpg.Multiplayer.slnx --verify-no-changes --no-restore --verbosity minimal`: exit 0.
- `git diff --check HEAD`: exit 0; 32 changed paths, no protected changes. Original 595b manifest: 44 changed paths, SHA-256 `CE25D5FDDCCC5418091A06F671D98BBA82A0B97854D765E0713C70CA5C6B8DFD`, unchanged from preflight.
- Evidence logs in `%LOCALAPPDATA%\trpg-phase2j-runs\`: `20261201-094101-implement.jsonl.tests.txt`, `20261201-104131-regression.txt`, `20261201-104234-regression.txt`.
- At this earlier checkpoint, multiplayer build and regression gate passed; final audit and protected verification were still pending. See section 7 for the final results.

## 7. Final Independent Audit and Delivery Gate — 2026-12-01

The final review inspected the actual Start coordinator, operation store, continuation, canonical GameCoordinator, strict HTTP routes, host observer projection, real-time delivery, Vue initialization and retry code, and their regression tests. The parent corrected four additional edge cases before delivery:

- P1: continuation checkpoint must equal the exact next canonical state (revision + 1, same room/combat, exact state-store reference); final outcome must be the validated checkpoint, not a newly adopted state.
- P2: untyped Start failure retries only if canonical state is still the exact pre-Start reference; otherwise terminal consistency failure, without replay. Invalid success/error shape and unbound committed results fail closed. Explicit typed valid post-commit publication failures remain recoverable.
- P3: retained request identity/fingerprint precedes catalog lookup. Even changing the encounter to an unknown ID returns conflict; new unknown encounter produces a bounded no-commit 404.
- P4/client recovery: allowlist the structured `combat_consistency_failure` code; clear only known terminal 500, preserve exact request for unknown 500 and network failure. Added regression cases without relaxing existing tests.
- P5: exactly five routes and correct HTTP methods; no `OppositionCharacterIds`, no new public End/Damage/ResolveDamage/NPC route, no runtime NPC Pass; baseline simultaneous-defeat and damage consumption regression included in full suite. Host-only auth rechecked inside room delivery gate; observer projection tested through HTTP, SignalR and reconnect.

Final independent executable evidence (candidate workspace):
- .NET restore passed earlier; build exit 0, 0 warnings/errors; full server suite 568 passed, 0 failed/skipped; format exit 0.
- Client tests 51/51 in 6 files; production build exit 0, 50 modules. Earlier npm ci passed; dependency manifests unchanged.
- Conformance fixture counts: check 19, HP 10, stabilization 21, opposed 19, damage 48; full .NET regression passed.
- All 37 workflow-listed Single Player offline scripts passed in order; legacy alias separately passed; JS syntax 69/69. Credentialed real API tests excluded.
- Damage exporter twice: LF-normalized SHA-256 `0036133BF2BF1F37CBEF7DC7707832C258DE869870B46C17ADCA748FE905CEE7` both runs.
- Formal HTML built and verified twice (662681 bytes each LF), SHA-256 `0A635D94CDD7284B35433092C834D92BCAD44961C14E30DBD565AB48B7E14D4D` both runs. Restored original checkout bytes for HTML and fixture; exact raw SHA matched prior state, no protected diff/untracked assets.
- Scope 32 changed paths; strict UTF-8 decode and U+FFFD scan 32/32; original 595b HEAD `752d5999fdfee614f95ddc1e0fdefae7e231e903`, 44-file manifest `CE25D5FDDCCC5418091A06F671D98BBA82A0B97854D765E0713C70CA5C6B8DFD` unchanged.
- Durable logs: `%LOCALAPPDATA%\trpg-phase2j-runs\20261201-111336-protected.txt` and `20261201-111635-final-regression.txt`.

All local delivery gates passed; authorized delivery is a normal non-force fast-forward only if remote main remains the baseline. No remote CI or credentialed real API success is claimed here. In-memory recovery retains the documented 256-record / 15-minute boundary and process restart limitation.
