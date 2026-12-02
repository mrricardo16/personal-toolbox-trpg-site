# Phase 3F — Isolated Bounded Room Action Batching & AI Request Lifecycle State Machine

Base commit: `30db2baff1d99584597cef953b66705cfd77cf04`

## Scope & Authored Files (New Files Only)

No existing files were modified. No `Program.cs`, DI registrations, HTTP/SignalR routes, game state, client code, shared docs, dependencies, fixtures, or Single Player files were touched.

### Source (`multiplayer/server/src/Trpg.Multiplayer.Api/Ai/Scheduling/`)
- `AiBatchSchedulerErrorCodes.cs`: Allowlisted error code constants and static constant safe messages (no dynamic interpolation of user input or identifiers).
- `AiNarrativeBatchModels.cs`: Immutable enums, request token, declaration, batch/request/room snapshots, and operation result records with redacted `ToString()` overrides.
- `IAiNarrativeBatchScheduler.cs`: Internal server scheduling contract and documented trust boundaries / Phase 3H obligations.
- `AiNarrativeBatchScheduler.cs`: Synchronized in-memory bounded room batch scheduler and AI request lifecycle state machine (BCL-only; zero gateway, validator, HTTP, SignalR, state-store, logging, or timer dependencies).

### Tests (`multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Ai/Scheduling/`)
- `AiNarrativeBatchSchedulerTests.cs`: 13 test methods (15 xUnit cases) covering ordering, explicit seal, duplicate player/character rejection, in-flight gating, room isolation, stale/future revision policy and invalidation, terminal transitions, room close/recreate late completions, malformed inputs, defensive immutability, and error/ToString redaction.
- `AiNarrativeBatchSchedulerConcurrencyAndCapacityTests.cs`: 7 test methods (7 xUnit cases) covering concurrent same-room seals, concurrent duplicate submits and terminal transitions, parallel independent rooms, 16-player/character cap, 8192-byte UTF-8 total text cap, 256-room fail-closed cap without eviction, and bounded room cleanup without tombstones.

## Design & Invariants

- **Synchronization**: Single short private `lock (_gate)` protecting per-room state transitions and the 256-room table. Input validation and strict UTF-8 byte counting occur before lock acquisition. All methods are synchronous (no `async` waits, no background tasks/timers/retries/caches); locks are never held across AI provider I/O.
- **State Machine**: Each tracked room holds at most one `Collecting` OR one `InFlight` batch (never both), plus a monotonic positive `CanonicalRevision` high-watermark and a single metadata-only `LastTerminal` slot (`Completed`, `Failed`, `Cancelled`, `Invalidated`) with zero retained raw action text after sealing or terminal transition.
- **Submission & Sealing**:
  - One declaration per player per batch (including attempts with a different character -> `duplicate_player_declaration`) and one declaration per character per batch (other player -> `duplicate_character_declaration`); rejected without mutation.
  - Declarations accumulate in accepted submission order without triggering provider calls.
  - Explicit `SealBatch(roomId, expectedBaseRevision)` rejects empty batches, atomically transitions `Collecting -> InFlight` with a server-generated `Guid.NewGuid()` `RequestId`, and returns an immutable `ReadOnlyCollection` defensive copy of declarations. Concurrent seals on the same room allow exactly one winner.
- **Terminal Transitions**:
  - `CompleteRequest`, `FailRequest` (allowlisted `AiRequestFailureReason` enum only), and `CancelRequest` require an exact `(roomId, requestId, baseRevision)` match.
  - Exactly one terminal transition is permitted; duplicate, wrong-room, wrong-requestId, stale, or future-revision tokens are rejected without mutation.
  - After a terminal transition, a new explicit batch is allowed even at the same canonical revision; previous tokens cannot complete newer requests.
- **Canonical Revision Invalidation & High-Watermark**:
  - Stale revisions (`< CanonicalRevision`) are always rejected without regressing the room high-watermark.
  - Trusted newer canonical revisions (via explicit `InvalidateRevision` or trusted entry on `SubmitDeclaration`/`SealBatch`) advance the high-watermark, discard obsolete collecting batches, and mark obsolete in-flight requests `Invalidated` so late completions are rejected.
  - Same-revision `InvalidateRevision` is idempotent and preserves active work at that revision; untracked rooms are a no-op without consuming capacity.
- **Bounds & Cleanup (Fail Closed)**:
  - `MaxDeclarationsPerBatch = 16` (16 distinct players and 16 distinct characters).
  - `MaxDeclarationTextUtf8Bytes = 1024` (strict UTF-8 validation; rejects blank, NUL, unpaired UTF-16 surrogates, and >1024 UTF-8 bytes).
  - `MaxBatchTotalTextUtf8Bytes = 8192`.
  - `MaxTrackedRooms = 256` (fail closed with `room_capacity_exceeded`; zero eviction of active or tracked rooms).
  - `MaxIdUtf8Bytes = 128` (non-empty, trimmed, no control chars, valid UTF-8).
  - `RemoveRoom` clears collecting, in-flight, terminal metadata, and high-watermark (no unbounded tombstones). Late completion with an old token is rejected both while removed (`room_not_found`) and if the room is later recreated (`no_active_request` / `request_token_mismatch`).
- **Redaction**: All error codes and error messages are allowlisted static constants; all model and result `ToString()` implementations redact raw action text and room/player/character/request identifiers.

## Mandatory Phase 3H Caller Obligations

1. **Pre-call authorization & state gate**: This scheduler trusts server-supplied inputs and performs no authentication, membership checks, ownership/eligibility checks, or game-state reads. Phase 3H MUST authenticate the player, verify room existence, membership, character ownership/eligibility, and supply the exact canonical revision under the existing room mutation gate before every scheduler call.
2. **Post-completion publishing gate**: Succeeding on `CompleteRequest` with an exact token does NOT authorize publishing AI output. Phase 3H MUST re-check room existence, membership, and exact canonical revision under the room mutation gate before applying or broadcasting any narrative output.
3. **Explicit timeout & close lifecycle**: This narrow MVP contains no clock or automatic expiration. Phase 3H MUST explicitly call `CancelRequest` on provider timeouts/aborts and call `RemoveRoom` when a room closes.
4. **Post-removal room verification**: Because `RemoveRoom` removes the room's high-watermark to avoid unbounded tombstones, Phase 3H MUST re-authenticate and re-verify room existence and canonical revision under the mutation gate before issuing any call for a previously closed room identifier.

## Verification Status

- **Authored coverage**: 20 test methods (22 xUnit test cases) across 2 new test files.
- **Execution**: **Pending parent verification** (`dotnet build`, `dotnet test`, `dotnet format`, and Git checks were intentionally not executed in this lane per parent-owned test/Git boundary).

## Independent lane verification (2026-12-02)

Parent corrected CS1739 named argument, made scheduler/contracts internal (theory inputs converted to ints with original enum assertions retained), aligned action control-character validation with context builder and added four regression cases. Final build 0 warnings/errors, server 831/831, format PASS. Scheduler uses ordinal string identity keys; Phase 3H must derive keys solely from canonical nonempty Guid.ToString(D) and parse/validate the sealed declarations before context build, never accept raw client IDs as scheduler keys. On revision invalidation the old logical token is rejected, but caller must cancel outstanding provider I/O and enforce physical concurrency and timeouts. High-watermark retained for tracked rooms only; room removal requires authoritative membership/existence recheck.

Evidence: %LOCALAPPDATA%/trpg-phase3f-scheduling-runs/20261202-092024-final-regression.txt
