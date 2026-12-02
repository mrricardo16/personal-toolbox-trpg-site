# Phase 3H Client Lane Delivery Report — Public Narrative Action & Keeper Narration UI Integration

- **Date**: 2026-12-02
- **Branch**: `delivery/phase-3h-client`
- **Baseline**: `1efb5cd8a9a16f88e0287d0b0f55f1a7b21ff5f7`
- **Validation Status**: **Not run by this lane** (direct file edits only; no shell commands, network calls, MCP tools, builds, tests, or Git commands were executed. Parent owns tests, build verification, minimal `App.vue` root hookup, and Git.)

## 1. Scope & File Inventory

Only scoped client source files under `multiplayer/client/src/` and this unique report were created or modified. `multiplayer/client/src/App.vue` was read only and left untouched. `multiplayer/client/src/components/AiNarrativePanel.vue` was kept purely presentational and untouched. Existing combat, investigation, check, room roster, and host AI configuration code paths were preserved intact.

### Production Files Modified
- `multiplayer/client/src/contracts/narrative.ts`:
  - Preserved `MAX_RETAINED_NARRATIVE_ENTRIES`, `AiNarrativeEntrySnapshot`, `AiNarrativeSnapshot`, and `AiNarrativeSafeStatus`.
  - Added `MAX_NARRATIVE_ACTION_BYTES = 1024`, `NarrativeBatchState` (`'idle' | 'collecting' | 'generating'`), `NarrativeBatchSnapshot`, `NarrativeViewSnapshot`, `DeclareNarrativeActionRequest`, `GenerateNarrativeRequest`, `NarrativeChangedEvent`, and `NarrativeServerErrorCode` (the 8 fixed safe codes).
- `multiplayer/client/src/api/client.ts`:
  - Allowlisted all 8 fixed narrative safe error codes in `StructuredServerCode` and `isStructuredServerCode`:
    `narrative_invalid_intent`, `narrative_stale_revision`, `narrative_not_eligible`, `narrative_already_submitted`, `narrative_busy`, `narrative_unavailable`, `narrative_rejected`, `narrative_failed`.
  - Preserved existing safe error sanitization (drops unknown codes, `detail`, `message`, and raw response bodies; preserves only finite `currentGameRevision`).
- `multiplayer/client/src/api/rooms.ts`:
  - Added `RoomsApi.getNarrative(roomId, token)` -> `GET /api/rooms/{roomId}/game/narrative` with `Authorization: Bearer {token}`.
  - Added `RoomsApi.declareNarrativeAction(roomId, token, request)` -> `POST /api/rooms/{roomId}/game/narrative/declare` with `Authorization: Bearer {token}` and strict 3-field payload `{ expectedGameRevision, characterId, actionText }`.
  - Added `RoomsApi.generateNarrative(roomId, token, request)` -> `POST /api/rooms/{roomId}/game/narrative/generate` with `Authorization: Bearer {token}` and strict 1-field payload `{ expectedGameRevision }`.
- `multiplayer/client/src/realtime/roomConnection.ts`:
  - Added optional `onNarrativeChanged?(event: NarrativeChangedEvent): void` to `RoomConnectionCallbacks`.
  - Registered SignalR `NarrativeChanged` handler on the existing `RoomConnection` hub (no duplicate hub), validating and forwarding only `{ roomId: string }` as pure invalidation while stripping extra fields and ignoring malformed payloads.
- `multiplayer/client/src/state/narrativeSnapshot.ts`:
  - Preserved existing `isValidNarrativeSnapshot`, `areNarrativeSnapshotsEqual`, and `shouldAcceptNarrativeSnapshot`.
  - Added `measureNarrativeActionBytes(text)` using `TextEncoder` for exact UTF-8 byte counting.
  - Added `isValidNarrativeBatch`, `isValidNarrativeView`, and `shouldAcceptNarrativeView`: enforces room match (`view.roomId === roomId` and `view.history.roomId === view.roomId`), monotonic `gameRevision`, monotonic `history.sequence`, allows same-sequence batch updates when history is identical, and rejects equal-sequence conflicting history.
- `multiplayer/client/src/components/LobbyView.vue`:
  - Added optional prop `narrativeRefreshKey?: number`.
  - Integrated `<AiNarrativePanel>` displaying actual `narrativeView?.history ?? null` with `:busy` and safe `:status` only when the game is initialized for the active room (`gameSnapshot && gameSnapshot.roomId === room.roomId`).
  - Added clearly public action declaration input for the player's own character with live `TextEncoder` UTF-8 byte counter and client-side `1024`-byte validation, strictly obeying server `batch.canSubmit`.
  - Added explicit Host-only generate control strictly obeying server `batch.canGenerate` (never auto-triggered after declaration; hidden for non-Hosts).
  - Disabled duplicate in-flight declare/generate submissions via `narrativeBusy`, with zero automatic mutation retry timers.
  - Applied authorized `NarrativeViewSnapshot` directly on POST success; on `narrative_stale_revision` (or `stale_game_revision`), transport failure (`status === 0` / non-`ApiRequestError`), or `5xx`, refreshes narrative once via authorized GET and refreshes game snapshot (`api.getGame`) once on stale when needed (`currentGameRevision` newer than `gameSnapshot.revision`, or refreshed narrative revision newer, or narrative recovery GET failed).
  - Watched `room.roomId`, `room.revision`, `token`, initialized `gameSnapshot.revision`, `connectionStatus` reconnect into `'connected'`, and `narrativeRefreshKey` with single-flight coalescing (`narrativeRefreshPromise` + `narrativeRefreshQueued`), room/token/generation/request-order guards, monotonic `shouldAcceptNarrativeView`, and full state clearing on room/token switch, uninitialized game, and `onBeforeUnmount`.

### Test Files Modified / Added
- `multiplayer/client/src/api/client.test.ts` (modified, existing tests preserved):
  - `GET /api/rooms/{roomId}/game/narrative` authorization header and URL token hygiene.
  - `POST /declare` strict 3-field serialization (stripping spoofed extra fields) and Bearer token isolation.
  - `POST /generate` strict 1-field serialization (`expectedGameRevision` only, stripping spoofed extra fields) and Bearer token isolation.
  - Allowlisting and raw-error-text suppression for all 8 fixed narrative safe error codes with `currentGameRevision`.
- `multiplayer/client/src/realtime/roomConnection.test.ts` (modified, existing tests preserved):
  - `NarrativeChanged` delivers `{ roomId }` only, strips extra payload fields, ignores malformed/empty payloads, and safely no-ops when `onNarrativeChanged` is omitted.
- `multiplayer/client/src/state/narrativeSnapshot.test.ts` (modified, existing tests preserved):
  - `measureNarrativeActionBytes` exact UTF-8 byte counts for ASCII, 3-byte CJK, and 4-byte emoji at 1024/1025/1026 byte boundaries.
  - `shouldAcceptNarrativeView` monotonic `gameRevision` and `history.sequence`, same-sequence batch updates allowed, equal-sequence conflicting history rejected, wrong-room / mismatched history room / malformed batch rejected.
- `multiplayer/client/src/components/LobbyNarrative.test.ts` (new):
  - Pre-game (`gameSnapshot === null`) performs no narrative GET and renders no narrative workspace.
  - Initialized game loads authorized GET view, renders escaped HTML/XSS history through `AiNarrativePanel` without leaking request UUIDs, enforces server `canSubmit`/`canGenerate`, blocks non-Host generate, and blocks non-owner submission without an own character.
  - Exact 1024 UTF-8 byte `TextEncoder` boundary (1026-byte CJK blocked, 1024-byte CJK+ASCII accepted), exact declare/generate payloads, explicit Host generate (no auto-generate), busy disables duplicate in-flight POSTs, and POST success applies authorized view without extra GET.
  - Stale revision refreshes narrative once + `getGame` once when needed (and skips `getGame` when `gameSnapshot.revision` already matches `currentGameRevision`, and avoids redundant second GET when parent applies the recovered `gameSnapshot`), with no auto-retry.
  - Transport and `5xx` errors (`narrative_unavailable`, `narrative_rejected`, `narrative_failed`, network failure) refresh narrative once without auto-retry or raw error leakage.
  - Non-5xx structured errors (`narrative_invalid_intent`, `narrative_not_eligible`, `narrative_already_submitted`, `narrative_busy`) render fixed safe messages without auto-retry.
  - Coalesced refresh across `narrativeRefreshKey`, `room.revision`, `gameSnapshot.revision`, reconnect (`reconnecting -> connected`), and `token` change.
  - Room/token/generation guards drop late old-room responses, reject equal-sequence conflicting history while allowing same-sequence batch updates, and clear state on switch to uninitialized room and unmount.
  - Static & runtime guards confirming no duplicate SignalR hub, no `v-html`/`innerHTML`, and no `setTimeout`/`setInterval` auto-retry timers.

## 2. Exact `App.vue` Integration Point (For Parent Minimal Root Hookup)

`multiplayer/client/src/App.vue` was NOT edited by this lane. Parent should apply the following minimal root hookup in `multiplayer/client/src/App.vue`:

1. **State ref** (next to `connectionStatus` around line 25):
   ```ts
   const narrativeRefreshKey = ref(0);
   ```
2. **Reset on room transition / close / leave** (in `createRoom` around line 42, `joinRoom` around line 60, `restoreRoom` around line 83, `handleRoomClosed` around line 149, and `leaveRoom` around line 171):
   ```ts
   narrativeRefreshKey.value = 0;
   ```
3. **Wire `onNarrativeChanged` in `startRealtime`** (around lines 126–134, active room guard only):
   ```ts
   roomConnection = createRoomConnection({
     onSnapshot: (snapshot) => { room.value = snapshot; },
     onGameSnapshot: acceptGameSnapshot,
     onCheckResolved: (event: CheckResolvedEvent) => {
       recoveryMessage.value = `Check resolved at game revision ${event.gameRevision}.`;
     },
     onNarrativeChanged: (event) => {
       if (session.value && event.roomId === session.value.roomId) {
         narrativeRefreshKey.value += 1;
       }
     },
     onRoomClosed: () => { void handleRoomClosed(); },
     onStatus: (status) => { connectionStatus.value = status; },
   });
   ```
4. **Pass prop to `<LobbyView>`** (line 183):
   ```html
   <LobbyView
     v-else
     :room="room"
     :game-snapshot="gameSnapshot"
     :current-player-id="session!.playerId"
     :busy="busy"
     :error-message="errorMessage"
     :connection-status="connectionStatus"
     :api="roomsApi"
     :token="session!.playerSessionToken"
     :narrative-refresh-key="narrativeRefreshKey"
     @ready="toggleReady"
     @leave="leaveRoom"
     @snapshot="room = $event"
     @game-snapshot="acceptGameSnapshot"
   />
   ```

## 3. Parent Verification Pending

Recommended parent commands in `multiplayer/client`:
```powershell
npm test -- --run
npm run build
```
No test pass, build pass, or Git operation is claimed in this report.

## Independent parent verification (2026-12-02)

Parent inspected and accepted the uniquely named LobbyNarrative.test.ts and delivery report, both within the client task purpose; original automated scope filter had blocked these names. Fixed three Vue Test Utils get/exists typing errors with find and guarded promise self-reference while retaining synchronous GET initiation/coalescing. Final 117/117 tests, TypeScript and Vite build PASS. Actual App.vue callback wiring and server HTTP contract parity remain pending integration.

Evidence: %LOCALAPPDATA%/trpg-phase3h-client-runs/20261202-111353-final2-regression.txt
