# Phase 3B Delivery Report — Shared Scene Progression & Cross-Scene Private Knowledge Retention

- **Date**: 2026-12-01
- **Branch**: `delivery/phase-3b`
- **Baseline**: `29b8a1deb658d82586b7ed0e9fc55697c9cd8d34` (Phase 3A CI passed)
- **Validation Status**: **Parent verification gate pending** (direct file edits only; no build, test, format, or Git commands executed in this pass).

## Summary of Implemented Changes

### Server (`multiplayer/server/src/Trpg.Multiplayer.Api/`)
- `Gameplay/InvestigationState.cs`:
  - Added immutable two-node authored graph `warehouse-office -> loading-bay` via public one-way exit `to-loading-bay` (`Move to Loading Bay`), preserving `search-desk` / `shipping-note` and adding `loading-bay` action `search-crates` (`Search the crates`, `spotHidden`, `hard`, `0` bonus/penalty) with server-private clue `crate-marking` (`Crate Marking`: `A crate bears a chalk mark identifying the next shipment.`).
  - Preserved `InvestigationDefinition.SceneId` (`warehouse-office`), `InvestigationDefinition.MaxAttempts` (`16` per scene), and 2-argument `InvestigationState` constructor compatibility while adding `MaxTotalAttempts = 32`.
  - Enforced recognized scene/action validation, unique `(PlayerId, ActionId)` and `(PlayerId, SceneId)` (one attempt per player per scene including failure), per-scene cap `16`, total cap `32`, immutable attempt retention in `WithScene`, and health-only travel eligibility (`IsCharacterHealthyForInvestigation`) without requiring any skill value.
  - Added `InvestigationTravelCommand`, `InvestigationTravelErrorCode`, and `InvestigationTravelResult`.
- `Gameplay/IGameCoordinator.cs` & `Gameplay/GameCoordinator.Investigation.cs`:
  - Added `TravelAsync` to `IInternalInvestigationCoordinator` (leaving `Program.cs` alias and `GameCoordinator.cs` untouched).
  - Updated `SearchInvestigationCore` to validate current-scene authored action after revision checks (so concurrent stale searches return `StaleGameRevision` pre-RNG while current-revision prior actions return `InvalidIntent`), enforce per-scene and total caps, and preserve the room fault marker across travel/new revisions.
  - Implemented `TravelInvestigationCore` under the existing room lock and `IGameStateStore.TryReplace` CAS: enforces exact ownership (no Host bypass), positive revision, current authored exit, inactive combat, and healthy character without skill requirements; performs zero RNG/check/`LastCheck`/knowledge mutation; never clears `investigationFaultedRooms`; increments `Revision` by `+1` changing only `Investigation.SceneId`; returns safe known-state conflict (`StaleGameRevision` / `StateConflict`) on CAS `false` and throws `InvestigationCommitInvariantException` on unknown commit failure.
- `Gameplay/GameContracts.cs` & `Gameplay/GameProjection.cs`:
  - Added `InvestigationExitSnapshot` (`ExitId`, `Label`, `CharacterId`, optional public `DestinationSceneId`) and optional trailing `AvailableExits` on `InvestigationSnapshot`.
  - Updated `GameProjection.BuildInvestigation` to return `null` for non-owners (including non-owner Host), project current-scene `AvailableActions` only when eligible/unattempted/under cap outside combat, independently project `AvailableExits` to healthy owners outside combat regardless of clue/attempt/cap state, aggregate own `DiscoveredClues` in commit order across both scenes, and project own latest `LastAttempt`.
- `GameApi.cs`:
  - Refactored the C# 12 synchronous span JSON parser into narrow generic `ReadBoundedInvestigationRequestAsync<TRequest>` / `ParseInvestigationRequest<TRequest>` retaining 16 KiB chunked-safe bounds and duplicate/unmapped/non-object/strict-number rejection.
  - Mapped `POST /api/rooms/{roomId:guid}/game/investigation/travel` accepting strictly `{ expectedGameRevision, characterId, exitId }` with pre-body and inside-gate bearer/member auth, safe error codes (`400 invalid_intent`, `409 stale_game_revision` / `investigation_state_conflict`, `500 investigation_consistency_failure`, `503 investigation_publication_failed`), and single `PublishGameSnapshotAsync` publication (never `CheckResolved`). Kept strictly five `/game/combat/*` routes and untouched `POST /check`.

### Client (`multiplayer/client/src/`)
- `contracts/rooms.ts`: Added `InvestigationExitSnapshot`, optional `availableExits?` on `InvestigationSnapshot`, and `TravelInvestigationRequest`.
- `api/client.ts`: Allowlisted `investigation_state_conflict` in `StructuredServerCode`.
- `api/rooms.ts`: Added `RoomsApi.travelInvestigation` serializing strictly `{ expectedGameRevision, characterId, exitId }`.
- `components/LobbyView.vue`: Rendered server-projected exit buttons using shared `gameBusy`/`gameError`, refreshing once via `getGame` on stale/conflict/transport/5xx failures with no auto-retry and zero client scene graph, inference, or hidden metadata while preserving Phase 3A search and Phase 2J/2K combat UI.

### Tests Added
- `multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Gameplay/InvestigationSceneTests.cs` (new; existing `InvestigationTests.cs` preserved intact): Direct canonical initial search → travel → second search with exact revisions, source check IDs, zero travel RNG, commit-ordered clue retention, failure-allows-travel, other-owner/non-owner-Host isolation, old-action invalidation, per-scene 16 / total 32 caps, concurrent travel/search & double-travel stale handling, non-owner/Host/closed/cross-room/health/combat/invalid-exit rejections, no-skill travel, fault guard persistence across travel, CAS false vs throw outcomes, plus HTTP API strict JSON/chunked/auth/route-inventory/recovery coverage.
- `multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Realtime/SignalRGameDeliveryTests.cs`: Real SignalR cross-scene travel and second search parity across HTTP POST, live SignalR, HTTP GET, and reconnect `AttachSession` for owner, other member, and non-owner Host, with zero `CheckResolved` broadcasts and zero extra dice/publications on reads or retries.
- `multiplayer/client/src/api/client.test.ts` & `multiplayer/client/src/components/HomeView.test.ts`: Strict 3-field travel request serialization, `investigation_state_conflict` allowlisting, exit button rendering, cross-scene clue retention, client production-source non-hardcoding guard, and single-GET refresh without auto-retry on stale/conflict/5xx/transport failures.

## Parent Verification Gate (Pending)
- `dotnet build`, `dotnet test`, and `dotnet format --verify-no-changes` in `multiplayer/server`
- `npm test` and `npm run build` in `multiplayer/client`
- Protected Single Player regression, JS syntax, formal HTML integrity, fixture/dependency/UTF-8/diff/scope audit, and Git commit/push decision

## Independent lane verification (2026-12-01)

Full lane regression: server 604/604, client 77/77, both builds and format passed. Parent corrected nullable route assertion overload without weakening route inventory. Reviewed current-scene eligibility, shared transition, private knowledge retention, CAS and fault marker. Final integrated regression and protected assets verification pending.

Evidence: %LOCALAPPDATA%/trpg-phase3b-runs/20261201-172103-final-regression.txt
