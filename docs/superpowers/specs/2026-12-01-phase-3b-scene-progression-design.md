# Phase 3B Design — Shared Scene Progression & Cross-Scene Private Knowledge Retention

- **Date**: 2026-12-01
- **Branch**: `delivery/phase-3b`
- **Baseline**: `29b8a1deb658d82586b7ed0e9fc55697c9cd8d34` (Phase 3A CI passed)
- **Scope**: Pre-AI shared party-world scene transition (`warehouse-office -> loading-bay`) and cross-scene private clue retention inside `MultiplayerGameState.Investigation`

## 1. Authored Two-Node Graph

The server owns an immutable two-node directed acyclic graph with no backtracking, no hidden routes, no automatic movement, no voting, and no AI or clue-sharing side effects:

| Scene ID | Public Search Action | Check Rules | Server-Private Clue | Public One-Way Exit |
| :--- | :--- | :--- | :--- | :--- |
| `warehouse-office` | `search-desk` (`Search the desk`) | `spotHidden`, `hard`, `0` bonus / `0` penalty | `shipping-note` — `Shipping Note`: `A shipment note points to a late-night delivery.` | `to-loading-bay` (`Move to Loading Bay`) → `loading-bay` |
| `loading-bay` | `search-crates` (`Search the crates`) | `spotHidden`, `hard`, `0` bonus / `0` penalty | `crate-marking` — `Crate Marking`: `A crate bears a chalk mark identifying the next shipment.` | None |

Exit availability is strictly independent of all private clues, search outcomes (including failure), and per-scene attempt counts so no failure softlock can occur.

## 2. Canonical `InvestigationState` Invariants

- Preserves constructor compatibility `InvestigationState(string sceneId, IEnumerable<InvestigationAttemptRecord> attempts)` and existing constants (`InvestigationDefinition.SceneId = "warehouse-office"`, `InvestigationDefinition.MaxAttempts = 16` per scene), adding `MaxTotalAttempts = 32`.
- Rejects unrecognized scene IDs, unrecognized action IDs, duplicate `(PlayerId, ActionId)`, duplicate `(PlayerId, SceneId)`, more than `16` attempts in any scene, and more than `32` attempts in total.
- `WithScene(destinationSceneId)` updates only `SceneId` while retaining every prior immutable `InvestigationAttemptRecord` in commit order.
- `WithAttempt(attempt)` permits only the authored action of the current scene, enforcing one attempt per player per scene (including failed attempts), per-scene cap `16`, and total cap `32`.
- Existing room-level operational fault marker (`investigationFaultedRooms`) is never cleared by travel and continues blocking future searches even after traveling to a new scene/revision.

## 3. Coordinator & HTTP Protocol

- Extends internal `IInternalInvestigationCoordinator` with `TravelAsync(InvestigationTravelCommand)` on the existing partial `GameCoordinator` singleton (no change to `Program.cs` alias or `GameCoordinator.cs`), sharing the same per-room lock and `IGameStateStore` CAS.
- Maps `POST /api/rooms/{roomId:guid}/game/investigation/travel` alongside existing `POST .../investigation/search`, keeping strictly five `/game/combat/*` routes and leaving `POST /check` untouched.
- Strict 3-field request body: `{ expectedGameRevision, characterId, exitId }` parsed by a C# 12 synchronous `ReadOnlySpan<byte>` helper over a 16 KiB chunked-safe bounded buffer with duplicate-key, unmapped-field, non-object, and strict-number rejection.
- Pre-body bearer session and open-room membership validation, re-checked inside `RoomMutationDeliveryGate`.
- Eligibility for travel: exact owned character (no Host bypass), positive expected revision, current authored exit, combat inactive, and living/healthy character (`!Dead && !Unconscious && !Dying && CurrentHp > 0`). No skill value is required to travel.
- Commit semantics: zero RNG, zero check resolution, zero `LastCheck` mutation, zero knowledge mutation; increments `Revision` by `+1` changing only `Investigation.SceneId`.
- Concurrency & error semantics:
  - Same-revision concurrent travel/search or double-travel commits exactly one mutation; the loser fails with `409 stale_game_revision` + `currentGameRevision` before RNG.
  - New-revision duplicate travel or unrecognized/non-current exit fails with safe `400 invalid_intent`.
  - CAS `false` with known canonical state returns safe `409` (`stale_game_revision` if revision moved, `investigation_state_conflict` if same revision); unknown commit failure returns safe `500 investigation_consistency_failure` without exception detail or publication.
  - Publishes once via `PublishGameSnapshotAsync` (never `CheckResolved`); post-commit publication failure returns safe `503 investigation_publication_failed` for `GET` recovery.

## 4. Viewer-Specific Projection & Vue Client

- Appends optional trailing `AvailableExits` (`IReadOnlyList<InvestigationExitSnapshot>? = null`) to `InvestigationSnapshot` (and optional `availableExits?` in TypeScript for backwards compatibility).
- `InvestigationExitSnapshot` exposes only `exitId`, `label`, `characterId`, and public `destinationSceneId` — zero other-owner clues, attempts, checks, or hidden metadata.
- Non-owner viewers (including non-owner Host) still receive `Investigation = null`.
- `AvailableActions` shows only the current scene's authored search when outside combat, character eligible, not yet attempted in current scene, and under per-scene/total caps.
- `AvailableExits` independently shows current authored exits to any healthy character owner outside combat regardless of clue, attempt, or cap state.
- `DiscoveredClues` aggregates the viewer's own discovered clues across both scenes in commit order with exact `SourceCheckId` values; `LastAttempt` reports the viewer's own latest attempt across scenes.
- Vue client adds strict 3-field `RoomsApi.travelInvestigation`, allowlists `investigation_state_conflict`, renders projected exit buttons in `LobbyView.vue` with shared busy/error state, refreshes once via `GET` on stale/conflict/transport/5xx with zero auto-retry, and keeps zero client-side scene graph or inference.
