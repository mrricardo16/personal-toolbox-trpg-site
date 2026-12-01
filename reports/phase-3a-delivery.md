# Phase 3A Delivery Report — Narrow Server-Authoritative Investigation & Private Clue Discovery

- **Date**: 2026-12-01
- **Branch**: `delivery/phase-3a`
- **Baseline**: `391c11067152bf435b990c99caef2752246bb018` (Phase 2K remote CI passed)
- **Validation Status**: **Final independent local gate passed** (actual parent execution results below; remote CI not claimed yet).

## Summary of Implemented Changes

### Server (`multiplayer/server/src/Trpg.Multiplayer.Api/`)
- `Gameplay/InvestigationState.cs` (new):
  - Defines server-owned demo scene `warehouse-office`, public action `search-desk` (`Search the desk`, `spotHidden`, `hard`, `0` bonus/penalty), and server-private clue `shipping-note` (`Shipping Note`: `A shipment note points to a late-night delivery.`).
  - Defines immutable, bounded canonical `InvestigationState` (max 16 attempts globally, max 1 attempt per `PlayerId`, defensive collection copies), internal typed `InvestigationAttemptRecord` and `DiscoveredClueRecord`, internal command/result/error types, and `InvestigationCommitInvariantException`.
  - Shared `InvestigationDefinition.TryGetEligibleTarget` rejects dead, unconscious, dying, `HP <= 0`, or missing/invalid skill (`1..100`).
- `Gameplay/MultiplayerGameState.cs`:
  - Appends optional trailing `InvestigationState? investigation = null` (defaulting to `InvestigationState.Empty`) and exposes `public InvestigationState Investigation { get; }`.
- `Gameplay/IGameCoordinator.cs` & `Program.cs`:
  - Adds internal `IInternalInvestigationCoordinator` (leaving `IGameCoordinator` and existing test doubles unchanged) and registers singleton alias forwarding to existing `GameCoordinator` (same lock and `IGameStateStore`).
- `Gameplay/GameContracts.cs` & `Gameplay/GameProjection.cs`:
  - Adds public `InvestigationActionSnapshot`, `InvestigationAttemptResultSnapshot`, `InvestigationClueSnapshot`, `InvestigationSnapshot`, and optional trailing `GameSnapshot.Investigation = null`.
  - `GameProjection.Build` projects viewer-specific investigation state only when the viewer owns a character (`null` otherwise, even for Host), never emits undiscovered clue metadata or JSON null clue placeholders, hides `AvailableActions` during active combat while preserving learned `LastAttempt` and `DiscoveredClues`, and performs zero mutation/RNG.
- `Gameplay/GameCoordinator.cs`:
  - Implements `IInternalInvestigationCoordinator.SearchAsync` under `WithRoomLockAsync` and `stateStore.TryReplace`: validates membership, ownership (no Host bypass), authored action, revision, active combat, eligibility, duplicate attempt, and global 16-attempt capacity before a single `IDiceRoller.RollPercentile(0, 0)` + `ICheckResolutionEngine.Resolve(...)`.
  - Commits private attempt and optional discovered clue in one `revision + 1` CAS without overwriting shared `LastCheck`. Fails closed with `InvestigationCommitInvariantException` on post-RNG CAS failure.
  - Preserves `Investigation` across all 8 existing `GameCoordinator` replacement `MultiplayerGameState` paths (`StartCombatCore`, `BeginOpposedExchangeCore`, `CommitCombatDamage`, `RepairCombatAfterDamage`, `ReplaceCombatState`, `ResolveCheckCore`, `ApplyDamageCore`, `CommitHealthStabilization`).
- `GameApi.cs`:
  - Maps single new mutation route `POST /api/rooms/{roomId:guid}/game/investigation/search` (keeping strictly five `/game/combat/*` routes and leaving `POST /check` unchanged).
  - Enforces bearer session and open-room membership before media-type/body read, parses strict 16 KiB bounded JSON (chunked-safe, rejecting non-object JSON, duplicate keys, unmapped fields, and string-encoded numbers) accepting only `expectedGameRevision`, `characterId`, and `actionId`.
  - Rechecks session/membership inside `RoomMutationDeliveryGate`, maps errors to fixed safe codes without exception details, publishes once via `PublishGameSnapshotAsync` (no `CheckResolved` broadcast), returns safe `500 investigation_consistency_failure` on post-RNG CAS failure, and returns safe `503 investigation_publication_failed` on post-commit notification failure for GET recovery.

### Client (`multiplayer/client/src/`)
- `contracts/rooms.ts`: Adds optional `investigation?: InvestigationSnapshot | null` on `GameSnapshot`, investigation snapshot interfaces, and `SearchInvestigationRequest`.
- `api/client.ts`: Allowlists structured investigation error codes (`investigation_already_attempted`, `investigation_capacity_reached`, `investigation_consistency_failure`, `investigation_publication_failed`) while preserving existing error sanitization.
- `api/rooms.ts`: Adds `RoomsApi.searchInvestigation` serializing strictly `{ expectedGameRevision, characterId, actionId }`.
- `components/LobbyView.vue`: Renders server-projected investigation actions, private attempt summary, and discovered clues with zero client inference or direct reveal; refreshes once via `getGame` without auto-retry on `409 stale_game_revision`, transport failure, or `5xx`; keeps Phase 2J Start retry and Phase 2K ended combat UI intact.

### Tests Added
- `multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Gameplay/InvestigationTests.cs`: Direct canonical deterministic hard-pass vs regular-fail, single RNG/revision, exact `SourceCheckId`, generic `/check` non-bypass, per-player allowance isolation, stale/duplicate/concurrent pre-RNG checks, unauthorized/Host-bypass/ineligible/active-combat/unknown-action rejections, 16-attempt global capacity without eviction, post-RNG CAS failure invariant, preservation across check/damage/First Aid/combat and cross-room isolation, plus API integration coverage (strict JSON smuggling, duplicate keys, chunked >16 KiB, privacy, post-commit notification 503 + GET recovery, post-RNG CAS 500, and 5-combat-route invariant).
- `multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Realtime/SignalRGameDeliveryTests.cs`: Real SignalR parity across HTTP POST, live SignalR, HTTP GET, and reconnect `AttachSession` for owner vs other member vs non-owner Host, zero `CheckResolved` broadcast, and zero extra RNG/publications on reads and retries.
- `multiplayer/client/src/api/client.test.ts` & `multiplayer/client/src/components/HomeView.test.ts`: Strict 3-field request serialization, error code allowlisting, action/result/clue rendering, non-owner hiding, and single-GET refresh without auto-retry on stale/5xx/transport errors.

## Parent Verification Gate (completed locally)
- `dotnet build`, `dotnet test`, and `dotnet format --verify-no-changes` in `multiplayer/server`
- `npm test` and `npm run build` in `multiplayer/client`
- Protected Single Player regression, JS syntax, formal HTML integrity, UTF-8/diff/scope audit, and Git commit/push decision

## Independent final audit and regression evidence — 2026-12-01

The parent inspected the actual production diff, canonical investigation model and all eight existing state-replacement paths, the strict request reader and authorization gate, viewer-specific projections, client recovery, and real SignalR regressions. No new combat route, rules, public clue-write endpoint, or dependency changes were introduced. Generic checks cannot discover clues; private investigation results are not assigned to shared LastCheck, and no investigation CheckResolved event is broadcast.

Corrected four implementation issues:
- CS9202: moved span-based parsing into a synchronous helper called by the bounded async body reader. Strict duplicate/unmapped/member/type/size checks retained; .NET 8/C# 12 unchanged.
- CS1729: corrected the new test fixture to the actual three-argument CreateRoomCommand.
- First full server run 592/593: the existing combat-wide source assertion rejected Guid.Empty in unrelated investigation input validation. Extracted investigation logic to GameCoordinator.Investigation.cs, a partial of the same singleton, keeping all existing tests and shared locks/state store intact. No existing assertion removed or weakened.
- The initial CAS-failure implementation could roll again on a subsequent request. Added one operational marker per room before RNG, cleared only on confirmed CAS success, retained for false/throw outcomes, reclaimed when the game is removed. Direct and HTTP retry tests prove no extra RNG, canonical mutation, or publication on failure; parameterized false/throw coverage. This exceptional path conservatively disables investigation for the entire game, but not other game mutations. The marker is process-local and not a second knowledge store; the canonical projection may still show an action on this fault path, and the server rejects it. No cross-process recovery or repair endpoint is introduced.

Final executable evidence:
- Restore / npm ci PASS (existing glob warning, dependency manifests untouched).
- Server build 0 errors/warnings; 594/594 passed, 0 failed/skipped; format PASS.
- Client 69/69 in 6 files and production build PASS (50 modules); final fixes server-only.
- 37/37 Single Player workflow offline scripts plus legacy alias, 69/69 JS syntax.
- Damage fixture twice (48 cases), LF SHA-256 0036133BF2BF1F37CBEF7DC7707832C258DE869870B46C17ADCA748FE905CEE7.
- Formal HTML twice (662681 bytes), verifier PASS; LF SHA-256 0A635D94CDD7284B35433092C834D92BCAD44961C14E30DBD565AB48B7E14D4D.
- Original checkout bytes restored for HTML and fixture; protected changes 0. Original 595b manifest 44 paths, SHA-256 CE25D5FDDCCC5418091A06F671D98BBA82A0B97854D765E0713C70CA5C6B8DFD unchanged.
- Logs under %LOCALAPPDATA%/trpg-phase3a-runs/: 20261201-150558-implement.jsonl.tests.txt (initial client gate), 20261201-160545-regression.txt, 20261201-160732-regression.txt, 20261201-160841-regression.txt, 20261201-161123-final-regression.txt, and 20261201-160921-protected.txt.

Local gate passed. No manual browser E2E or credentialed real API test was performed. Remote CI remains to be verified; authorized delivery is a normal fast-forward only if main remains the baseline. No next-phase work authorized by this delivery.
