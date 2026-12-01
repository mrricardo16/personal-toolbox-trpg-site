# Phase 2K Implementation Plan — Combat Terminal-State Projection and Lifecycle UI

- **Date**: 2026-12-01
- **Branch**: `delivery/phase-2k`
- **Baseline**: `b59921e2be76ff2b1bea0310c48035342236ea25`
- **Spec**: `docs/superpowers/specs/2026-12-01-phase-2k-combat-lifecycle-projection-design.md`

## Tasks

1. **Server Contract (`multiplayer/server/src/Trpg.Multiplayer.Api/Gameplay/GameContracts.cs`)**
   - Append `string? EndReason = null` to the end of `CombatSnapshot`.
2. **Server Projection (`multiplayer/server/src/Trpg.Multiplayer.Api/Gameplay/GameProjection.cs`)**
   - Add `ProjectEndReason(CombatSession)` allowlisting exact `investigators_defeated`, `opposition_defeated`, and `combat_ended_before_resolution` only when `!session.Active`.
   - Clear `CurrentActorParticipantId`, every `participant.Current`, and `Pending` when `!session.Active` in both `BuildCombat` and `BuildHostObserverCombat`, preserving participant `Active`, owner `LastExchange`/`LastDamage`, Host observer suppression, and non-Host non-participant `null`.
3. **Client Contract & UI (`multiplayer/client/src/contracts/rooms.ts`, `multiplayer/client/src/components/LobbyView.vue`)**
   - Add `CombatEndReason` and optional `endReason?: CombatEndReason | null` on `CombatSnapshot`.
   - Add `combatOutcomeLabel` and render `[data-testid="combat-outcome"]` only when `!gameSnapshot.combat.active`.
   - Hide `CURRENT`, `WAITING`, and all combat action controls when `!gameSnapshot.combat.active` and guard action handlers.
   - Leave Phase 2J Start recovery/retry subsystem untouched.
4. **Regression Tests**
   - Add `multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Gameplay/CombatLifecycleProjectionTests.cs`.
   - Extend real SignalR terminal tests in `multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Realtime/SignalRGameDeliveryTests.cs` (owner HTTP/live/GET/reconnect parity on `opposition_defeated` and `investigators_defeated` including simultaneous defeat and pending-damage precedence, plus non-participating Host observer terminal parity).
   - Add Vue terminal/active/fallback/malformed-inactive/Host-Start/non-Host/reset tests in `multiplayer/client/src/components/HomeView.test.ts`.
5. **Documentation & Delivery Report**
   - Record design spec, plan, delivery report, and final-local-gate status in `docs/CURRENT_STATE.md`, `docs/HANDOFF.md`, and `reports/phase-2k-delivery.md`.
   - Independent local verification completed: server 581/581, client 59/59, builds and format PASS, Single Player 37/37 + alias, JS 69/69, deterministic exporter/HTML and protected scope PASS.
