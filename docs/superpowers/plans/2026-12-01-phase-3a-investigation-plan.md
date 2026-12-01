# Phase 3A Implementation Plan — Narrow Server-Authoritative Investigation & Private Clue Discovery

- **Date**: 2026-12-01
- **Branch**: `delivery/phase-3a`
- **Baseline**: `391c11067152bf435b990c99caef2752246bb018`
- **Spec**: `docs/superpowers/specs/2026-12-01-phase-3a-investigation-design.md`

## Tasks

1. **Canonical Investigation State & Contracts**
   - Add `Gameplay/InvestigationState.cs` with built-in `warehouse-office` / `search-desk` / `shipping-note` definitions, eligibility helper, immutable bounded `InvestigationState` (max 16 attempts, 1 attempt per `PlayerId`), internal `InvestigationAttemptRecord` / `DiscoveredClueRecord`, internal search command/result/error types, and `InvestigationCommitInvariantException`.
   - Extend `MultiplayerGameState` with optional trailing `InvestigationState? investigation = null` defaulting to `InvestigationState.Empty`.
   - Extend `GameContracts.cs` with public `InvestigationActionSnapshot`, `InvestigationAttemptResultSnapshot`, `InvestigationClueSnapshot`, and `InvestigationSnapshot`.

2. **Coordinator, State Preservation & Projection**
   - Add `IInternalInvestigationCoordinator` to `IGameCoordinator.cs` and register singleton alias in `Program.cs`.
   - Implement `IInternalInvestigationCoordinator` on `GameCoordinator` using `WithRoomLockAsync` and `stateStore.TryReplace`; preserve `Investigation` across all 8 existing replacement `MultiplayerGameState` paths.
   - Extend `GameSnapshot` and `GameProjection.Build` with viewer-filtered `InvestigationSnapshot` (null without viewer-owned character, no Host bypass, no undiscovered clue metadata/placeholders, active combat hides actions while preserving learned knowledge).

3. **HTTP Route & Bounded Request Parsing**
   - Add `POST /api/rooms/{roomId:guid}/game/investigation/search` in `GameApi.cs` with pre-read bearer/member checks, 16 KiB bounded chunked-safe JSON reader rejecting duplicate keys and unmapped/non-strict fields, delivery-gate session/member recheck, single `PublishGameSnapshotAsync` publication (no `CheckResolved`), safe `500 investigation_consistency_failure` on post-RNG CAS failure, and safe `503 investigation_publication_failed` on post-commit notification failure.

4. **Vue Client Contracts, API & UI**
   - Update `contracts/rooms.ts`, `api/client.ts`, `api/rooms.ts`, and `components/LobbyView.vue` with strict 3-field `searchInvestigation`, server-projected action/result/clue UI, and single-GET refresh (no auto-retry) on stale/transport/5xx failures while keeping Phase 2J/2K behavior intact.

5. **Tests & Documentation**
   - Add `Gameplay/InvestigationTests.cs` (direct canonical, eligibility, capacity, CAS, state preservation, and API integration tests).
   - Extend `Realtime/SignalRGameDeliveryTests.cs` with real SignalR owner/member/non-owner-Host parity and zero `CheckResolved` broadcast verification.
   - Extend `client/src/api/client.test.ts` and `client/src/components/HomeView.test.ts`.
   - Update `docs/CURRENT_STATE.md`, `docs/HANDOFF.md`, and `reports/phase-3a-delivery.md` recording final local gate results. Parent fixes: synchronous bounded JSON parser for C# 12, actual room fixture constructor, partial GameCoordinator separation without changing old tests, and terminal room-scoped uncertain-commit guard. Final local evidence: server 594/594, client 69/69, build/format PASS, offline 37/37 + alias, JS 69/69, double exporter and formal HTML unchanged.
