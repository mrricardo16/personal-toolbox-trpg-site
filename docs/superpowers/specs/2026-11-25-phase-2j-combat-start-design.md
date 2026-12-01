# Phase 2J — Server-Authoritative Combat Encounter Start (Revised Design)

Date: 2026-12-01
Baseline: `a215481ad1effe23a981aff225b00e37d35e3f47` (`delivery/phase-2j`)
Migration source (read-only): `752d5999fdfee614f95ddc1e0fdefae7e231e903` (revised to address confirmed P1–P5 defects)

## 1. Scope and Route Boundary

Public combat routes are strictly limited to five endpoints:

1. `POST /api/rooms/{roomId}/game/combat/melee-attack` (existing)
2. `POST /api/rooms/{roomId}/game/combat/respond` (existing)
3. `POST /api/rooms/{roomId}/game/combat/pass` (existing)
4. `GET /api/rooms/{roomId}/game/combat/encounters` (new, Host-only allowlist returning only `{ encounterId, label }`)
5. `POST /api/rooms/{roomId}/game/combat/start` (new, Host-only strict 16 KiB JSON with `UnmappedMemberHandling.Disallow`)

Explicitly absent: public End, Damage, ResolveDamage, NPC Pass/control routes, AI, movement, firearms, persistence, arbitrary NPC stats, and PvP. `PlayerCombatIntentCoordinator` keeps 3 dependencies; `CombatContinuationCoordinator` keeps 2 dependencies.

## 2. P1–P5 Design Corrections

### P1 — Exact Canonical Checkpoint & Projection Binding
- Every unfinished resume and completion step in `CombatEncounterStartCoordinator` verifies exact canonical identity (`ReferenceEquals` plus `RoomId`, `CombatId`, `Revision`, and `Combat` instance) against `IGameStateStore`, regardless of whether `PublicationConfirmed` is `true` or `false`.
- A continuation checkpoint must be the exact next canonical state (`Revision + 1`, same room/combat, exact store reference); the final outcome must be that same checkpoint, not an independently advanced state.
- Final `GetProjectionAsync` snapshots are verified against the exact validated checkpoint (`RoomId`, `Revision`, `CombatId`) and post-projection store state before caching `CompletedSnapshot`.
- If canonical state advanced or a different combat began before completion, the operation transitions to `AdvancedTerminal` and returns `409 stale_game_revision` (with `currentGameRevision` when available) so the client refreshes via `GET /api/rooms/{roomId}/game` without replaying, republishing, mutating, or adopting unrelated state.
- Within the 15-minute retention window, completed exact replays return the cached Host snapshot without touching canonical state or notifier; the Vue client's monotonic `shouldAcceptGameSnapshot` revision guard prevents an older cached replay from overwriting a newer snapshot.

### P2 — Terminal Consistency Failure & Postcondition-First Checkpointing
- `CombatContinuationCoordinator.ContinueAsync` runs `ValidateBeginResult` **before** invoking the publication-confirmed `checkpoint` callback, preventing malformed states from ever being certified.
- On `CommittedCombatTransitionException`, `ContinueAsync` validates `exception.State` via `ValidateBeginResult` before propagating and does **not** invoke the publication-confirmed checkpoint.
- In `CombatEncounterStartCoordinator`, any known invariant exception (`NpcCombatContinuationInvariantException`, `CombatDamageStateInvariantException`, `CombatDamageCommitInvariantException`, `PlayerCombatIntentInvariantException`) or failed Start/Begin postcondition transitions the operation to `ConsistencyFailureTerminal` (compact tombstone, no rollback of prior committed canonical state). Repeated requests immediately return safe `500 {"code":"combat_consistency_failure"}` (logged server-side) with zero retry, continuation, or republication.
- An untyped Start exception is recoverable only when the canonical state remains the same exact pre-Start reference; if canonical state changed without a valid typed commit result, mark a terminal consistency failure and never call Start again for that operation.
- The client retains the original request ID, expected revision, encounter and ordered character IDs for unknown HTTP 500 or transport errors. Only a structured `500 combat_consistency_failure` is a known terminal server error.
- Only recoverable transient pre-commit continuation failures (with canonical state verified unchanged) or typed valid `CommittedCombatTransitionException` post-commit publication failures return `503 request_in_progress`, capped at 3 continuation attempts total.

### P3 — Bounded Operation Store, Compact Tombstones, and Synchronized Leases
- `CombatStartOperationStore` synchronizes all lookups, state transitions, lease acquisitions (`IsActive`), releases, and expiry sweeps under one lock (`sync`), so another room can never expire, mutate, or remove an actively executing operation.
- Maximum capacity: `256` records; retention window: `15 minutes` (single-process in-memory; process restart loses both in-memory game state and operation records — eternal durable idempotency is not promised).
- Expiry semantics:
  - Active operations (`IsActive == true`): never mutated or reclaimed.
  - Closed or missing rooms (inactive records only): provably safe to reclaim because closed rooms cannot reopen and sessions are revoked.
  - Open rooms past 15-minute retention: `Completed` and `NoCommitTerminal` records are safely reclaimed; uncertain/committed/advanced records are compacted into lightweight tombstones (`LastCommittedState = null`, `CompletedSnapshot = null`, `Phase = Expired` or `ConsistencyFailureTerminal`) and retained for the open room/process lifetime.
  - Reusing an expired tombstone's `requestId` with the same host + fingerprint returns `410 request_recovery_expired` (never recreates `Prepared` or calls Start again); reusing with a different host or fingerprint returns `409 request_id_conflict`.
  - On capacity exhaustion with no safely reclaimable records, the store fails closed with `503 request_store_full`.
- Check the journal identity/fingerprint before encounter catalog resolution; a changed encounter ID (including an unknown ID) for a retained key is `409 request_id_conflict`, not `404`. A new unknown encounter has a bounded no-commit entry and returns `404 encounter_not_found`.
- `NoCommitTerminal` preserves `TerminalCurrentGameRevision` for stale-revision readback within retention.

### P4 — Actual UI Initialization & Legacy Incomplete Roster Handling
- `LobbyView.vue` `initializeGame` sends the minimal validated CoC investigator payload (`spotHidden: 60`, `dex: 60`, `fighting_brawl: 50`, `dodge: 30`, `str: 55`, `siz: 55`; `health: { currentHp: 12, maxHp: 12, con: 60 }`), paired with `CharacterState`'s existing server-side default `CombatLoadout` (`unarmed`, `1d3`, `addsDamageBonus: true`, `FixedArmor: 0`).
- With built-in `warehouse-ambush` (`Cultist`, `Dex: 90`), the actual UI flow runs `initialize -> GET encounters -> POST start -> NPC-first Begin -> owner respond`.
- `StartCombatCore` validity checks are not weakened and no late Start stat repair is fabricated: any legacy or externally initialized character missing required combat stats (`dex`, `fighting_brawl`, `dodge`, `str`, `siz`) or valid `CombatLoadout` continues to fail closed with `409 invalid_roster`.

### P5 — Preservation of Phase 2I A+B Invariants
- Canonical investigators retain `Kind = "investigator"` and `Side = "investigator"`; `OppositionCharacterIds` is not restored and PvP is not introduced.
- `GameCoordinator` preserves `a215481` exact pending damage consumption, idempotent consumed-result readback, and simultaneous-defeat `investigators_defeated` precedence.
- Non-participating Host observer projection is identical across HTTP POST Start, HTTP GET Game, live SignalR broadcast, and SignalR attach/reconnect: includes `CombatId`, `EncounterId`, round, current actor, safe participant flags, and `Pending(observer)` while suppressing `LastCheck`, `LastExchange`, `LastDamage`, `ViewerActions`, participant `Stats`, and non-owned character `Health`/`CheckValues`.
