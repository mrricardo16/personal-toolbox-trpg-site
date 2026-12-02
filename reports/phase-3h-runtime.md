# Phase 3H — Server-Side Narrative Orchestration Core

- **Date**: 2026-12-02
- **Baseline**: `1efb5cd8a9a16f88e0287d0b0f55f1a7b21ff5f7` (verified Phase 3E–3G integrated baseline)
- **Branch**: `delivery/phase-3h-runtime`
- **Validation Status**: **Pending parent execution** (direct file creation only; no builds, tests, format checks, external calls, or Git commands executed in this pass — no PASS claimed)

## Scope & Files Added (New Files Only)

No existing files were modified. `Program.cs`, `GameApi.cs`, `RoomApi.cs`, `RoomHub.cs`, gameplay coordinators, client code, `.csproj` files, shared docs, fixtures, and Single Player files remain untouched.

### Server (`multiplayer/server/src/Trpg.Multiplayer.Api/Ai/Runtime/`)
1. `IAiNarrativeCompletionExecutor.cs`
   - Defines internal fakeable completion abstraction `IAiNarrativeCompletionExecutor.ExecuteAsync(Guid roomId, AiNarrativeContext context, CancellationToken cancellationToken)` returning existing `AiCompletionResult`.
   - Keeps credentials, HTTP clients, DNS policy, and external services completely outside the testable runtime orchestration core; parent implements production wiring later.
2. `AiNarrativeRuntimeContracts.cs`
   - `AiNarrativeRuntimeLimits` & `AiNarrativeRuntimeOptions`: enforces 1 concurrent physical completion per room, max 8 globally (`MaxGlobalConcurrentCompletions = 8`), and bounded completion timeout (`DefaultRequestTimeout = 30s`, max `60s`).
   - `AiNarrativeRuntimeErrorCode`, `AiNarrativeRuntimeErrorCodes`, `AiNarrativeRuntimeError`, and `AiNarrativeRuntimeResult<T>`: allowlisted fixed safe ASCII wire codes and static constant messages with zero raw model diagnostics, user action text, exception messages, or identifiers.
   - `DeclareNarrativeActionCommand` and `GenerateNarrativeCommand`: canonical GUID-based internal commands with redacted `ToString()`.
   - `AiNarrativeViewerProjection` and `AiNarrativeBatchProjection`: internal viewer-safe projection contract exposing strictly `roomId`, `gameRevision`, `history` (existing `AiNarrativeSnapshot`), and `batch` (`state`: `"idle"` | `"collecting"` | `"generating"`, `baseRevision`, `declarationCount`, `hasSubmitted`, `canSubmit`, `canGenerate`). Never exposes action texts or other player/character identities.
   - `AiNarrativeGenerateOutcome` and `AiNarrativeLifecycleResult`.
3. `IAiNarrativeRuntimeOrchestrator.cs`
   - Internal orchestration contract exposing `GetProjectionAsync`, `DeclareActionAsync`, `GenerateAsync`, `HandleMembershipChangedAsync`, `HandleGameRevisionChangedAsync`, and `HandleRoomClosedAsync`.
4. `AiNarrativeRuntimeOrchestrator.cs`
   - Composes existing `IRoomStore`, `IGameStateStore`, `RoomMutationDeliveryGate`, `IAiNarrativeContextBuilder` (Phase 3E), `IAiNarrativeBatchScheduler` (Phase 3F), `IAiNarrativeProposalValidator` (Phase 3D), and `AiNarrativeHistory` (Phase 3G).
   - Derives all scheduler/history keys solely from canonical `Guid.ToString("D")` and parses sealed declarations strictly with `Guid.TryParseExact(..., "D", out _)`.

### Unit Tests (`multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Ai/Runtime/`)
1. `AiNarrativeRuntimeOrchestratorTests.cs` (5 test methods, 10 xUnit cases including 6 `[InlineData]` rows)
   - Ordered batching, public-only context construction in submission order, fake completion, history appended strictly once, canonical `MultiplayerGameState` unchanged.
   - Viewer projection contract wire shape (`roomId`, `gameRevision`, `history`, `batch`) across `idle`, `collecting`, and `generating` (queried while paused outside `RoomMutationDeliveryGate`), verifying zero leakage of action texts, player/character GUIDs, nicknames, or character names.
   - Strict rejection of malformed, fenced, wrong-`requestId`, wrong-`baseRevision`, mutation-bearing (`stateChanges`), and blank proposals without retry or raw model diagnostics.
   - Safe fixed error handling without retry or raw diagnostic leaks for provider exceptions, provider error codes, and runtime timeout.
   - Validation rejections for non-member, non-host, empty/unknown/unowned/incapacitated character, blank/oversized action text, duplicate declaration, stale revision (with authoritative `CurrentGameRevision`), and combat-active states.
   - Complete unique safe-ASCII error allowlist and `internal` visibility audit across all `Ai.Runtime` types.
2. `AiNarrativeRuntimeConcurrencyAndLifecycleTests.cs` (9 test methods, 9 xUnit cases)
   - Duplicate/concurrent generate on the same room and strict 1-per-room physical completion limit (including blocking a rev-4 generation while a cancelled rev-3 physical completion has not yet exited, without losing the rev-4 collecting batch).
   - Simultaneous `Task.WhenAll` racing `GenerateAsync` calls on the same room yielding strictly one winner and one history append.
   - Global physical concurrency limit of 8 across 9 rooms: 9th room rejected with `narrative_global_capacity_reached` without sealing its collecting batch, then succeeds after a slot frees.
   - Canonical game revision change while paused (both implicit store update and explicit `HandleGameRevisionChangedAsync`): immediate cancellation of provider token, stale proposal rejected, history and game state unchanged.
   - Room close while paused (`HandleRoomClosedAsync`): immediate provider token cancellation without blocking on provider, late proposal rejected, history and tracked room state cleaned up.
   - Membership change while paused (`HandleMembershipChangedAsync`): immediate provider token cancellation, late proposal rejected, prior committed history preserved, departed member rejected as `not_member`.
   - Character ownership change while paused (same revision and membership): commit rejected without appending history.
   - Cross-room isolation (paused/closed Room A does not block or leak into Room B).
   - Bounded immutable history retention across 34 sequential generations at the same revision (retains latest 32 entries monotonically, zero game state mutation).

## Core Orchestration Invariants

1. **Gate Serialization & Out-of-Gate Provider I/O**:
   - Validation, declaration acceptance, batch sealing, context construction, lifecycle cancellation, and terminal commit run inside `RoomMutationDeliveryGate.RunAsync(roomId, ...)`.
   - `IAiNarrativeCompletionExecutor.ExecuteAsync` and pure proposal validation run strictly outside `RoomMutationDeliveryGate`, preventing slow provider I/O from blocking viewer projections, gameplay mutations, membership changes, or room closure.
2. **Physical Concurrency Limits & Zero Auto-Retry**:
   - Enforces at most 1 physical completion per room (`PhysicalInFlight` tracked separately from logical state so a slow cancelled provider call still blocks a second physical call for that room until it exits) and at most 8 physical completions globally via a non-blocking `SemaphoreSlim(8, 8)` checked prior to sealing.
   - Every error, timeout, cancellation, or proposal validation failure terminates cleanly without automatic retry and releases both physical and global slots in `finally`.
3. **Completion Recheck & Atomic Append-Once**:
   - Before committing, re-enters `RoomMutationDeliveryGate` and rechecks: exact active logical request identity, non-cancelled lifecycle state, active non-closed room in `IRoomStore`, unchanged host and room membership set, active `MultiplayerGameState` in `IGameStateStore`, exact `currentGameState.Revision == activeRequest.BaseRevision`, inactive combat, recognized scene, and every sealed participant's continued membership, unique character existence, ownership, and investigation health eligibility.
   - Evaluates immutable `AiNarrativeHistory.TryAppend(...)` against exact `History.Sequence` and `currentGameState.Revision` AND requires `IAiNarrativeBatchScheduler.CompleteRequest(token)` to succeed before replacing `History`. Never mutates `IGameStateStore` or `MultiplayerGameState`.
4. **Explicit Lifecycle Cancellation**:
   - `HandleRoomClosedAsync`, `HandleMembershipChangedAsync`, and `HandleGameRevisionChangedAsync` immediately trigger per-request `CancellationTokenSource.Cancel(throwOnFirstException: false)` under `RoomMutationDeliveryGate`, clear logical active state, and discard obsolete collecting batches. Tracked state also defensively reconciles revision/membership/combat drift on subsequent calls.

---

## Public-Facing Adapter Obligations for Parent Integration

When parent wires Phase 3H into `Program.cs`, HTTP endpoints, SignalR/realtime delivery, and the production AI gateway adapter, the following obligations are mandatory:

### 1. Required HTTP Endpoints (Authorized Viewer Only)

All three routes MUST require a valid `Authorization: Bearer <token>` session resolved via `IPlayerSessionStore` (identical to `GameApi.TryGetSession`), verify `session.RoomId == roomId`, and derive `PlayerId` strictly from the authenticated server session (never accept client-supplied `playerId`, `isHost`, `roomRevision`, or `requestId`).

| Method & Route | Authorized Caller | Request Body | Success Response |
| :--- | :--- | :--- | :--- |
| `GET /api/rooms/{roomId:guid}/game/narrative` | Active room member (`room.Players` contains `session.PlayerId`) | None | `200 OK` JSON `AiNarrativeViewerProjection` (`roomId`, `gameRevision`, `history`, `batch`) |
| `POST /api/rooms/{roomId:guid}/game/narrative/declare` | Active room member owning an eligible character | Strict JSON: `{ "expectedGameRevision": long, "characterId": Guid, "actionText": string }` | `200 OK` JSON `AiNarrativeViewerProjection` (viewer-scoped for declaring member) |
| `POST /api/rooms/{roomId:guid}/game/narrative/generate` | Active room Host (`room.HostPlayerId == session.PlayerId`) | Strict JSON: `{ "expectedGameRevision": long }` | `200 OK` JSON `AiNarrativeViewerProjection` (with newly appended entry present in `history.entries`) or an explicit wrapper containing only `projection` and `appendedEntry` (no raw model text/diagnostics) |

### 2. Request Body Parsing & Validation Obligations

- Require `application/json` (`HasJsonContentType()`), bounded body streaming (e.g., `<= 16_384` bytes for `declare`, `<= 4_096` bytes for `generate`), `JsonUnmappedMemberHandling.Disallow`, `JsonNumberHandling.Strict`, and duplicate JSON key rejection (reusing the pattern in `GameApi.ReadBoundedInvestigationRequestAsync`).
- For `POST .../narrative/declare`:
  - `expectedGameRevision`: positive integer (`> 0` and `<= 9_007_199_254_740_991L` JS safe integer bound).
  - `characterId`: non-empty GUID (`!= Guid.Empty`).
  - `actionText`: non-null, non-whitespace UTF-8 string (`<= 1024` UTF-8 bytes; no disallowed control characters).
- For `POST .../narrative/generate`:
  - `expectedGameRevision`: positive integer (`> 0` and `<= 9_007_199_254_740_991L`).
  - Pass `httpRequest.HttpContext.RequestAborted` (or a detached request policy if parent chooses to decouple client disconnect from Host-initiated completion; if passed, client disconnect cancels cleanly via `RequestCancelled` without retry).
- Re-check session validity (`IPlayerSessionStore`) after `RoomMutationDeliveryGate` entry or before returning responses, matching `GameApi.SearchInvestigationAsync`.

### 3. Safe Fixed HTTP Error Mapping Obligations

Map every error strictly to `{ "code": "<wireCode>" }` (plus `"currentGameRevision": <long>` when available on `stale_game_revision`, matching `CombatIntentErrorResponse`). Never return raw model output, provider HTTP bodies, DNS/endpoint URLs, credentials, or exception messages.

| `AiNarrativeRuntimeErrorCode` | Wire `code` | Recommended HTTP Status | Include `currentGameRevision` |
| :--- | :--- | :--- | :--- |
| Missing/invalid Bearer token (adapter-level) | `invalid_session` | `401 Unauthorized` | No |
| `InvalidRequest`, `InvalidActionText`, `ActionTextTooLarge` | `narrative_invalid_request`, `narrative_invalid_action_text`, `narrative_action_text_too_large` | `400 Bad Request` | No |
| `NotMember`, `NotHost`, `CharacterNotOwned` | `not_member`, `not_host`, `character_not_owned` | `403 Forbidden` | No |
| `RoomNotFound`, `GameNotFound` | `room_not_found`, `game_not_found` | `404 Not Found` | No |
| `InvalidCharacter` | `narrative_invalid_character` | `400 Bad Request` or `404 Not Found` | No |
| `RoomClosed` | `room_closed` (or `401 invalid_session` if matching existing `GameApi` closed-room session invalidation) | `409 Conflict` (or `401`) | No |
| `StaleGameRevision` | `stale_game_revision` | `409 Conflict` | **Yes** |
| `CombatActive`, `CharacterNotEligible`, `InvalidGameState`, `DuplicateDeclaration`, `BatchCapacityReached`, `EmptyBatch`, `GenerationInProgress`, `ContextRejected`, `MembershipChanged`, `RequestCancelled`, `HistoryRejected` | Exact `AiNarrativeRuntimeErrorCodes` wire code | `409 Conflict` | Optional (safe on conflict) |
| `InvalidProposal` | `narrative_invalid_proposal` | `502 Bad Gateway` | No |
| `ProviderUnavailable` | `narrative_provider_unavailable` | `502 Bad Gateway` or `503 Service Unavailable` | No |
| `RoomCapacityReached`, `GlobalCapacityReached` | `narrative_room_capacity_reached`, `narrative_global_capacity_reached` | `503 Service Unavailable` | No |
| `ProviderTimeout` | `narrative_provider_timeout` | `504 Gateway Timeout` | No |

### 4. Production Wiring, Security, and Lifecycle Obligations

1. **Production `IAiNarrativeCompletionExecutor` Adapter**:
   - Read `RoomSession.AiConfiguration` from `IRoomStore` and ephemeral API key from `IRoomCredentialStore` strictly server-side immediately prior to invocation (never log, cache, or include in projections).
   - Delegate to `IAiCompletionGateway` registered with the dedicated named client `AiCompletionGatewayHttpClientFactory.HttpClientName` (`"ai-completion-gateway"`) and a `SocketsHttpHandler.ConnectCallback` enforcing connection-time DNS/IP SSRF blocking (per `reports/phase-3c-gateway.md`).
   - Return `AiCompletionResult.Failed(AiCompletionFailureCodes.CredentialMissing)` / `ConfigurationInvalid` when AI config or credential is absent without invoking HTTP.
2. **DI Registration (`Program.cs`)**:
   - Register `IAiNarrativeContextBuilder` (`AiNarrativeContextBuilder.Instance`), `IAiNarrativeBatchScheduler` (`AiNarrativeBatchScheduler`), `IAiNarrativeProposalValidator` (`AiNarrativeProposalValidator.Instance`), production `IAiNarrativeCompletionExecutor`, and `IAiNarrativeRuntimeOrchestrator` (`AiNarrativeRuntimeOrchestrator`) as singletons sharing the existing `IRoomStore`, `IGameStateStore`, and `RoomMutationDeliveryGate`.
3. **Mandatory Lifecycle Hook Wiring**:
   - On room close (`RoomApi.LeaveAsync` when `RoomWasClosed`): invoke `HandleRoomClosedAsync(roomId)` (ideally before/with `games.RemoveAsync(roomId)` so any in-flight provider HTTP request is cancelled immediately).
   - On room membership change (`RoomApi.JoinAsync`, `RoomApi.LeaveAsync` non-closing): invoke `HandleMembershipChangedAsync(roomId)`.
   - On any canonical gameplay revision advance (checks, damage, stabilization, investigation search/travel, combat start/exchange/damage/pass/end): invoke `HandleGameRevisionChangedAsync(roomId, newRevision)` so obsolete collecting batches clear and in-flight provider HTTP calls cancel immediately rather than waiting until completion.
4. **Viewer-Scoped Realtime Publication & Wire Safety**:
   - Never broadcast one viewer's `AiNarrativeViewerProjection` to another viewer (because `hasSubmitted`, `canSubmit`, and `canGenerate` are viewer-specific). Either compute per-connection `GetProjectionAsync(roomId, viewerPlayerId)` under `RoomMutationDeliveryGate` or broadcast only the shared public `AiNarrativeSnapshot` and let authorized viewers fetch/refresh their viewer-scoped batch projection.
   - Never expose raw player action texts, other member IDs, character IDs, or model diagnostics over HTTP or SignalR.
   - Keep `gameRevision` and `history.sequence` within JS safe integer range (`<= 9_007_199_254_740_991L`).
   - In client UI integration (`AiNarrativePanel.vue` + `shouldAcceptNarrativeSnapshot`), explicitly label the declaration input as public text shared in narration context and do not implement automatic retry loops.

## Pending Parent Verification

- `dotnet build` in `multiplayer/server` (0 warnings, 0 errors)
- `dotnet test` in `multiplayer/server` (including `AiNarrativeRuntimeOrchestratorTests` and `AiNarrativeRuntimeConcurrencyAndLifecycleTests`)
- `dotnet format --verify-no-changes` in `multiplayer/server`
- Scope/diff/UTF-8 check verifying only new files in `Ai/Runtime/`, `tests/Ai/Runtime/`, and `reports/phase-3h-runtime.md` were created, with zero existing file modifications
- Git commit / integration owned by parent

## Independent parent verification (2026-12-02)

Independent parent review of room gate, physical and logical request tracking, bounded history, participant and membership revalidation, revision and token checks. Fixed acceptance of valid responses after caller cancellation or timeout, retained exact canonical state reference and configuration at generation begin, added two cancellation regression cases and preserved ownership error precedence. Final server build 0 warnings/errors, 887/887, format PASS. This is the fakeable internal core: secure executor, session-bound API, lifecycle and live delivery still require parent integration. Idle baseRevision and error-code wire mapping must be reconciled at HTTP adapter.

Evidence: %LOCALAPPDATA%/trpg-phase3h-runtime-runs/20261202-111342-final2-regression.txt
