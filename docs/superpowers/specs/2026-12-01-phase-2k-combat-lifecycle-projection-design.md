# Phase 2K Design — Combat Terminal-State Projection and Lifecycle UI

- **Date**: 2026-12-01
- **Branch**: `delivery/phase-2k`
- **Baseline**: `b59921e2be76ff2b1bea0310c48035342236ea25` (Phase 2J server-authoritative Combat Start)
- **Status**: Implemented; independent local build/test/format and protected regression gates passed; remote CI pending verification

## 1. Problem & Goal

Canonical `CombatSession` already stores `Active`, `EndedAt`, and `EndReason`. Before Phase 2K, `GameSnapshot.Combat` did not project `EndReason`, and `LobbyView.vue` displayed a generic `COMBAT INACTIVE` state without an explicit terminal outcome while still displaying `CURRENT` actor text.

Phase 2K adds a narrowly scoped, read-only terminal-state projection and lifecycle UI without adding any new route, mutation, rule, dice call, persistence, or Single Player change.

## 2. Scope Boundaries

### In Scope
1. **Server Contract (`GameContracts.cs`)**: Append optional nullable `string? EndReason = null` to the end of positional `CombatSnapshot` for full backward compatibility with existing callers; serializes as camelCase `endReason`.
2. **Server Projection (`GameProjection.cs`)**:
   - Project `EndReason` strictly from canonical `session.EndReason` **only** when `session.Active == false` and exact allowlist matches one of:
     - `investigators_defeated`
     - `opposition_defeated`
     - `combat_ended_before_resolution`
   - Active sessions, missing reasons, and unknown/internal strings project `EndReason = null`.
   - Never derive `EndReason` from participant flags, HP, or dice; never rewrite canonical state; do not expose `EndedAt`.
   - When `session.Active == false`, project `CurrentActorParticipantId = null`, every `participant.Current = false`, `Pending = null`, and `ViewerActions = null` in both participant and non-participating Host observer projections while keeping underlying participant `Active` flags and owner `Health` intact.
   - Preserve safe `LastExchange` and `LastDamage` facts for participating owners; keep `LastCheck`, `LastExchange`, `LastDamage`, `ViewerActions`, and participant `Stats` suppressed for non-participating Host observers; keep `Combat = null` for non-Host non-participants.
3. **Client Contract & UI (`rooms.ts`, `LobbyView.vue`)**:
   - Add `CombatEndReason` union type and optional `endReason?: CombatEndReason | null` on `CombatSnapshot`.
   - Render explicit terminal outcome (`data-testid="combat-outcome"`) only when `!gameSnapshot.combat.active`:
     - `investigators_defeated` -> `Investigators defeated`
     - `opposition_defeated` -> `Opposition defeated`
     - `combat_ended_before_resolution` -> `Combat ended before resolution`
     - missing/unknown -> `Combat ended`
   - Suppress `CURRENT`, `WAITING`, and all melee-attack/target/pass/response controls whenever `!gameSnapshot.combat.active`, even on malformed projected actions, and guard intent handlers against inactive combat.
   - Preserve existing active combat rendering, Phase 2J Start recovery/retry behavior, Host-only Start panel reappearing after combat ends (without auto-start or auto-replay), non-Host Start panel hidden, and natural clearing of terminal UI when a fresh active combat snapshot arrives.

### Explicitly Out of Scope
- No public End Combat route or new mutation endpoint (public combat routes remain strictly the existing five).
- No changes to `GameCoordinator`, `CombatSessionState`, `GameApi`, DI, `CombatContinuationCoordinator`, Start journal, Host auth, owner privacy, rules, scenarios, healing, AI, persistence, PvP, dependencies, or Single Player assets.

## 3. Verification Plan (Executed by Parent)
- Direct unit projection tests (`CombatLifecycleProjectionTests.cs`) covering active suppression, allowlisted ended reasons, unknown/missing fallback, non-derivation from flags, participant/Host-observer/unrelated-member views, privacy, and camelCase wire serialization.
- Real SignalR integration tests (`SignalRGameDeliveryTests.cs`) extending existing terminal tests (including simultaneous defeat and pending-damage precedence) plus non-participating Host observer terminal parity across HTTP, live SignalR, HTTP GET, and SignalR attach/reconnect with zero extra mutations or dice calls.
- Vue component tests (`HomeView.test.ts`) covering terminal labels vs active state, fallback, malformed inactive snapshots hiding controls, Host Start panel after end, non-Host hiding Start, and reset on fresh active combat.
