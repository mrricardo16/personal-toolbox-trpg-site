# Phase 2J — Server-Authoritative Combat Start Implementation & Verification Plan

Date: 2026-12-01
Branch: `delivery/phase-2j` (baseline `a215481ad1effe23a981aff225b00e37d35e3f47`)

## Implementation Steps (Completed in Candidate Working Tree)

1. **Operation Store & Recovery Hardening (P3)**:
   - Reworked `CombatStartOperationStore.cs` with lock-synchronized active leases (`IsActive`), compact tombstones (`Expired`, `ConsistencyFailureTerminal`, `AdvancedTerminal`), safe reclamation of `Completed`/`NoCommitTerminal` past 15-minute retention and inactive closed-room records, fail-closed `RequestStoreFull` at capacity 256, and `TerminalCurrentGameRevision` readback.
2. **Start Coordinator & Continuation Invariant Hardening (P1, P2)**:
   - Reworked `CombatEncounterStartCoordinator.cs` to validate exact canonical state (`ReferenceEquals`, `RoomId`, `CombatId`, `Revision`, `Combat`) on every unfinished resume and projection completion, bind `CompletedSnapshot` to the validated checkpoint, mark advanced states `AdvancedTerminal` (`409 stale_game_revision`), and mark invariant failures `ConsistencyFailureTerminal` (`500 combat_consistency_failure`).
   - Updated `IGameCoordinator.cs` and `NpcCombatContinuation.cs` to validate `ValidateBeginResult` before invoking `checkpoint` and before propagating `CommittedCombatTransitionException`, while preserving `participant.Side != "investigator"` (P5).
3. **Shared Server Hunks (P5-Safe)**:
   - Migrated Start-only hunks into `CombatSessionState.cs`, `GameContracts.cs` (no `OppositionCharacterIds`), `GameCoordinator.cs` (no `OppositionCharacterIds`, preserved round-wrap/pending-damage/simultaneous-defeat), `GameProjection.cs`, `SignalRGameRealtimeNotifier.cs`, `GameApi.cs` (exact 5 public combat routes, 16 KiB strict JSON, Host auth + recheck), and `Program.cs`.
4. **Vue Client & P4 Initialization**:
   - Updated `api/client.ts`, `api/rooms.ts`, `contracts/rooms.ts`, and `components/LobbyView.vue` with combat-ready default investigator stats (`spotHidden`, `dex`, `fighting_brawl`, `dodge`, `str`, `siz`), Host encounter picker, ordered investigator selection, exact Start request retry on uncertain errors, terminal release on known 4xx or structured 500 `combat_consistency_failure`, exact retry on unknown 500/transport failures, and refresh on 409 stale / 410 recovery expired.
5. **Regression Tests (P1–P5)**:
   - Reconciled `CombatStartOperationStoreTests.cs` and added `CombatEncounterStartCoordinatorTests.cs`, `CombatStartProjectionAndCanonicalTests.cs`, plus API, continuation, SignalR Host-observer parity, and Vue client tests.

## Parent Verification Gate (Executed)

The parent ran the build/test/format checks inside `E:\personal-toolbox-trpg-phase2j-delivery`:

1. `dotnet restore multiplayer/server/Trpg.Multiplayer.slnx --nologo`
2. `dotnet build multiplayer/server/Trpg.Multiplayer.slnx --no-restore --nologo -v:minimal`
3. Focused server tests:
   - `dotnet test multiplayer/server/Trpg.Multiplayer.slnx --no-restore --filter "FullyQualifiedName~CombatEncounterCatalogTests|FullyQualifiedName~CombatStartOperationStoreTests|FullyQualifiedName~CombatEncounterStartCoordinatorTests|FullyQualifiedName~CombatStartProjectionAndCanonicalTests|FullyQualifiedName~CombatContinuationCoordinatorTests|FullyQualifiedName~CombatStart" --nologo -v:minimal`
4. Full server suite & format:
   - `dotnet test multiplayer/server/Trpg.Multiplayer.slnx --no-restore --nologo -v:minimal`
   - `dotnet format multiplayer/server/Trpg.Multiplayer.slnx --verify-no-changes --no-restore --verbosity minimal`
5. Client tests & build (in `multiplayer/client`):
   - `npm test -- --run`
   - `npm run build`
6. Protected scope / SP / conformance / HTML checks (parent-owned; Single Player `src/`, `build/`, `outputs/`, fixtures, and `.github/workflows` are unchanged).

Final independent gate: server 568/568, client 51/51, both builds and format passed; 37/37 offline scripts plus legacy alias, 69/69 JS syntax, deterministic damage fixture and formal HTML double-build, protected scope and source manifest all passed. The final audit added regressions for unknown encounter fingerprint conflicts, untyped pre-/post-commit Start errors, and unknown HTTP/transport failures. See `reports/phase-2j-delivery.md` for evidence.
