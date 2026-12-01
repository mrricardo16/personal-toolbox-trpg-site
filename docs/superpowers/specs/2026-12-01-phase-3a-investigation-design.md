# Phase 3A Design — Narrow Server-Authoritative Investigation & Private Clue Discovery

- **Date**: 2026-12-01
- **Branch**: `delivery/phase-3a`
- **Baseline**: `391c11067152bf435b990c99caef2752246bb018` (Phase 2K remote CI passed)
- **Scope**: Pre-AI server-authoritative investigation vertical slice (not an AI KP or full scenario engine migration)

## 1. Authored Demonstration Content

- **Scene**: `warehouse-office`
- **Public Action**: `search-desk`, labelled `Search the desk`
- **Server-Owned Rules**:
  - Skill key: `spotHidden`
  - Difficulty: `hard` (regular success fails; hard/extreme/critical passes)
  - Bonus/Penalty dice: `0` / `0`
  - Dice & resolution: existing `IDiceRoller` and `ICheckResolutionEngine`
- **Server-Private Clue**:
  - `clueId`: `shipping-note`
  - `title`: `Shipping Note`
  - `text`: `A shipment note points to a late-night delivery.`
  - Never exposed in any public catalog, error response, or undiscovered projection.

## 2. Canonical State & Invariants

- Owned directly inside `MultiplayerGameState.Investigation` (`InvestigationState`), with an immutable empty default (`InvestigationState.Empty`) as a trailing optional constructor parameter for backward compatibility.
- Internal typed records `InvestigationAttemptRecord` and `DiscoveredClueRecord` bind `PlayerId`, `CharacterId`, `ActionId`, exact `GameCheckRecord` (`CheckId`), committed `GameRevision`, and optional discovered clue (`SourceCheckId == Check.CheckId`).
- **One attempt per `PlayerId` per room/game** (even on failure): no rerolls, no repeated reveals.
- **Global bounded capacity**: maximum `16` attempts per game; fail closed before RNG with no eviction (`investigation_capacity_reached`).
- **Eligibility**: active member in open room, exact character ownership (no Host bypass), not in active combat, character has valid `spotHidden` (`1..100`), and character is not dead, unconscious, dying, or `HP <= 0`.
- **State preservation**: every existing `GameCoordinator` replacement `MultiplayerGameState` path (combat start, opposed exchange, combat damage, round-wrap repair, combat state replace, generic check, HP damage, dying/First Aid stabilization) preserves the exact `InvestigationState` instance.
- **Generic check isolation**: `POST /api/rooms/{roomId}/game/check` remains unchanged and cannot discover clues or consume investigation allowance even on a hard `spotHidden` success.
- **Shared `LastCheck` isolation**: investigation search commits its check inside `InvestigationState` and does NOT overwrite shared `MultiplayerGameState.LastCheck`.

## 3. Coordinator, Route & Delivery Semantics

- New internal interface `IInternalInvestigationCoordinator` in `IGameCoordinator.cs`, implemented by existing singleton `GameCoordinator` using the same `WithRoomLockAsync` and `stateStore.TryReplace` (registered as a singleton alias in `Program.cs`).
- Single mutation endpoint: `POST /api/rooms/{roomId:guid}/game/investigation/search` (preserving strictly 5 `/game/combat/*` routes).
- Strict bounded JSON reader (max `16 KiB`, including chunked requests; rejects non-object JSON, duplicate keys, unmapped fields, and string-encoded numbers): accepts only `expectedGameRevision` (`> 0`), `characterId` (non-empty GUID), and `actionId` (exact authored ID).
- Bearer identity and open-room membership enforced before media-type/body read, and rechecked inside `RoomMutationDeliveryGate`.
- Validation before RNG: membership, game existence, character existence & exact ownership, exact authored action (`400 invalid_intent`, no hidden clue existence oracle), revision (`409 stale_game_revision` + `currentGameRevision`), active combat (`409 combat_active`), eligibility (`409 character_not_eligible`), duplicate attempt at current revision (`409 investigation_already_attempted`), and global capacity (`409 investigation_capacity_reached`).
- Exactly one percentile roll and atomic `revision + 1` CAS commit. Before RNG, set a room-scoped operational fault marker under the existing room lock; clear it only after the exact CAS succeeds. CAS false or any exception before confirmed commit throws `InvestigationCommitInvariantException` and fails closed with safe `500 investigation_consistency_failure` (no rollback, no publication, no retryable stale downgrade). Further investigation is blocked for that game even at a later revision; marker removed with game removal. The marker is process-local, does not contain knowledge, and is not projected as a canonical fact; a canonical action may still be displayed on this exceptional fault path, but the server rejects it without RNG.
- Snapshot published once via outer `RoomMutationDeliveryGate` using `IGameRealtimeNotifier.PublishGameSnapshotAsync(roomId)` only — NO `CheckResolved` broadcast. Post-commit notification failure logs server-side and returns safe `503 investigation_publication_failed`; client recovers via GET while one-attempt and revision rules prevent a second roll.

## 4. Viewer-Specific Projection & Client Contract

- Trailing optional `InvestigationSnapshot? Investigation = null` on `GameSnapshot`.
- `GameProjection.Build` returns `null` whenever the viewer owns no character (including non-owner Host; zero Host override).
- Owners receive only their own `AvailableActions` (`actionId`, `label`, `characterId` when eligible and not in active combat), their own `LastAttempt` (safe check fields + `actionId`, zero clue metadata or null placeholders on failure), and their own `DiscoveredClues` (`clueId`, `title`, `text`, `sourceCheckId`).
- Active combat hides `AvailableActions` while preserving learned `LastAttempt` and `DiscoveredClues`.
- Same projection path feeds HTTP POST response, HTTP GET, live SignalR broadcast, and SignalR `AttachSession`/reconnect.
- Vue client adds optional `InvestigationSnapshot` types, strict 3-field `RoomsApi.searchInvestigation`, and server-driven action/result/clue UI in `LobbyView.vue`. On `409 stale_game_revision`, transport failure, or `5xx`, the client refreshes once via `getGame` and never auto-retries. Phase 2J Start retry and Phase 2K combat ended UI remain intact.
