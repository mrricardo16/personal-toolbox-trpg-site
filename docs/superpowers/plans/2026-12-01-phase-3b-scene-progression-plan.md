# Phase 3B Implementation Plan — Shared Scene Progression & Cross-Scene Private Knowledge Retention

- **Date**: 2026-12-01
- **Branch**: `delivery/phase-3b`
- **Baseline**: `29b8a1deb658d82586b7ed0e9fc55697c9cd8d34`

## Steps

1. **Canonical State & Authored Two-Node Graph** (`Gameplay/InvestigationState.cs`)
   - Add `AuthoredInvestigationExit`, `AuthoredInvestigationScene`, `loading-bay`, `to-loading-bay`, `search-crates`, and `crate-marking` (`Crate Marking` / `A crate bears a chalk mark identifying the next shipment.`).
   - Preserve `MaxAttempts = 16` (per scene) and `SceneId = "warehouse-office"`, add `MaxTotalAttempts = 32`.
   - Enforce recognized scene/action, unique `(PlayerId, ActionId)` and `(PlayerId, SceneId)`, per-scene `16` and total `32` bounds, immutable attempt retention on `WithScene`, and separate health-only eligibility (`IsCharacterHealthyForInvestigation`) from search skill eligibility.
   - Add `InvestigationTravelCommand`, `InvestigationTravelErrorCode`, and `InvestigationTravelResult`.

2. **Coordinator & Projection** (`Gameplay/IGameCoordinator.cs`, `Gameplay/GameCoordinator.Investigation.cs`, `Gameplay/GameContracts.cs`, `Gameplay/GameProjection.cs`)
   - Add `TravelAsync` to `IInternalInvestigationCoordinator` (leaving `Program.cs` alias and `GameCoordinator.cs` untouched).
   - Update `SearchInvestigationCore` to validate current authored scene action after revision check (so concurrent stale search fails as `StaleGameRevision` pre-RNG while current-rev prior action fails as `InvalidIntent`), preserve fault marker check, and enforce per-scene + total caps.
   - Implement `TravelInvestigationCore` under room lock & CAS with zero RNG/check/`LastCheck`/knowledge mutation, never clearing `investigationFaultedRooms`, distinguishing CAS `false` known-state conflict (`StaleGameRevision` / `StateConflict`) from unknown commit exceptions.
   - Add `InvestigationExitSnapshot` and optional trailing `AvailableExits` on `InvestigationSnapshot`; update `GameProjection.BuildInvestigation` for current-scene actions, independent healthy-owner exits, commit-ordered cross-scene own clues, and own latest attempt.

3. **HTTP Travel Endpoint** (`GameApi.cs`)
   - Refactor bounded 16 KiB C# 12 synchronous span JSON parser into narrow generic `ReadBoundedInvestigationRequestAsync<TRequest>` / `ParseInvestigationRequest<TRequest>`.
   - Map `POST /api/rooms/{roomId:guid}/game/investigation/travel` with pre-body and inside-gate bearer/member auth, strict 3-field `TravelInvestigationRequest`, safe error mapping, single `PublishGameSnapshotAsync` (never `CheckResolved`), and safe 500/503 recovery responses.

4. **Vue Client & Contracts** (`contracts/rooms.ts`, `api/client.ts`, `api/rooms.ts`, `components/LobbyView.vue`)
   - Add optional `availableExits?`, `InvestigationExitSnapshot`, `TravelInvestigationRequest`, allowlisted `investigation_state_conflict`, and strict 3-field `RoomsApi.travelInvestigation`.
   - Render server-projected exit buttons in `LobbyView.vue` sharing `gameBusy`/`gameError`, refreshing once via `getGame` on stale/conflict/transport/5xx with no auto-retry and zero client graph/inference.

5. **Tests & Documentation**
   - Server direct + API tests in `Gameplay/InvestigationSceneTests.cs` (preserving `InvestigationTests.cs` intact).
   - Real SignalR cross-scene travel + second search parity/isolation/reconnect tests in `Realtime/SignalRGameDeliveryTests.cs`.
   - Client API + component tests in `api/client.test.ts` and `components/HomeView.test.ts` (no `LobbyView.test.ts`).
   - Update `docs/CURRENT_STATE.md`, `docs/HANDOFF.md`, and author `reports/phase-3b-delivery.md` noting parent verification gate pending.
