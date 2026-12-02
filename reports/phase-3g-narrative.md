# Phase 3G — Isolated Server Narrative History & Standalone Client Presentation Panel

Base commit: `30db2baff1d99584597cef953b66705cfd77cf04`

## Scope & Isolation

Only new files were authored in this lane. No existing files, `Program.cs`, DI registrations, routes, hubs, `GameSnapshot`, `LobbyView`, shared docs, dependencies, test fixtures, or Single Player files were modified.

### New Files Created

- Server (internal, isolated):
  - `multiplayer/server/src/Trpg.Multiplayer.Api/Ai/Narrative/AiNarrativeSnapshot.cs`
  - `multiplayer/server/src/Trpg.Multiplayer.Api/Ai/Narrative/AiNarrativeHistory.cs`
- Server unit tests (xUnit):
  - `multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Ai/Narrative/AiNarrativeHistoryTests.cs`
- Client (typed contract, pure snapshot guard, standalone Vue 3 component, Vitest tests):
  - `multiplayer/client/src/contracts/narrative.ts`
  - `multiplayer/client/src/state/narrativeSnapshot.ts`
  - `multiplayer/client/src/state/narrativeSnapshot.test.ts`
  - `multiplayer/client/src/components/AiNarrativePanel.vue`
  - `multiplayer/client/src/components/AiNarrativePanel.test.ts`
- Delivery report:
  - `reports/phase-3g-narrative.md`

## Server Design (`Trpg.Multiplayer.Api.Ai.Narrative`)

- All types remain `internal` (`AiNarrativeHistoryProtocol`, `AiNarrativeAppendFailureCode`, `AiNarrativeAppendFailureCodes`, `AiNarrativeEntry`, `AiNarrativeSnapshotEntry`, `AiNarrativeSnapshot`, `AiNarrativeAppendResult`, `AiNarrativeHistory`).
- `AiNarrativeHistory` is an immutable, server-owned presentation history scoped to a single `RoomId` with monotonic `long Sequence` (initial `0`) and bounded retention of the last `32` public narration entries.
- `TryAppend(AiNarrativeProposal? proposal, long expectedHistorySequence, long currentGameRevision)` requires a validated Phase 3D `AiNarrativeProposal` and exposes no raw unvalidated text entry point:
  - Rejects null/invalid proposals (`narrative_invalid_proposal`, `narrative_invalid_request_id`) and non-positive trusted revisions (`narrative_invalid_game_revision`).
  - Requires exact `expectedHistorySequence == Sequence` (`narrative_stale_history_sequence`).
  - Requires exact `currentGameRevision == proposal.BaseRevision` (`narrative_stale_game_revision`).
  - Rejects duplicate `RequestId` already retained in the 32-entry window (`narrative_duplicate_request_id`).
  - Guards sequence increment with explicit `long.MaxValue` / `checked` overflow protection (`narrative_sequence_overflow`).
  - Allows distinct new narrations (new `RequestId`, updated `expectedHistorySequence`) at the same `baseRevision`.
  - Copies entries immutably and performs deterministic oldest-first eviction only on successful append when already at 32 entries; failed appends return the exact unchanged instance with fixed safe failure codes and zero mutation or eviction.
- `ToSnapshot()` projects explicit `AiNarrativeSnapshot` (`roomId`, `sequence`, `entries`) where each `AiNarrativeSnapshotEntry` exposes only the four safe wire fields (`sequence`, `requestId`, `baseRevision`, `narrative`) via explicit `[JsonPropertyName]` attributes. No owner/private metadata, credentials, or raw failure diagnostics are included, and `ToString()` omits raw narrative text.
- **Explicit architectural boundaries (deferred to Phases 3E/3F/3H)**:
  - Narration entries are presentation-only untrusted plain text, never canonical gameplay facts or state mutations (no dice, check, HP, clue, or scene state changes).
  - Phase 3D proposal validation does not prove narration true; public-only prompt context privacy belongs to Phases 3E/3H.
  - `AiNarrativeHistory` is a bounded read history (last 32 entries), not a full replay registry; Phases 3F/3H must enforce exact active request tokens, canonical recheck under the existing room mutation gate, CAS/publish-once semantics, and must not allow replay of evicted request IDs.
  - No persistence, gateway, store, network, public API, or runtime hookup exists in Phase 3G.

## Client Design (`contracts/narrative.ts`, `state/narrativeSnapshot.ts`, `components/AiNarrativePanel.vue`)

- `contracts/narrative.ts` defines the exact public wire interfaces `AiNarrativeSnapshot` (`roomId`, `sequence`, `entries`) and `AiNarrativeEntrySnapshot` (`sequence`, `requestId`, `baseRevision`, `narrative`), `MAX_RETAINED_NARRATIVE_ENTRIES = 32`, and fixed `AiNarrativeSafeStatus` presentation status codes. No private message fields exist.
- `state/narrativeSnapshot.ts` provides pure `shouldAcceptNarrativeSnapshot(current, next, roomId)` (plus `isValidNarrativeSnapshot` and `areNarrativeSnapshotsEqual`):
  - Validates snapshot shape, bounded length (`<= 32`), strict monotonic entry sequencing, tail-sequence alignment, and non-duplicate retained request IDs.
  - Allows initial `sequence: 0` empty snapshots and initial active snapshots for the matching `roomId`.
  - Rejects wrong-room snapshots, mismatched current-room state, older sequences, and equal-sequence conflicts, while no-oping identical equal-sequence snapshots.
- `components/AiNarrativePanel.vue` is a standalone, pure presentational Vue 3 component accepting optional `snapshot` (nullable), `busy`, and safe `status`:
  - Renders an accessible labeled `<section>` (`aria-labelledby`, `aria-busy`), empty state, pending indicator, safe status messaging (mapping fixed codes only and never echoing unrecognized raw provider error text), and chronological `<ol>` entries keyed stably by `entry.sequence`.
  - Renders plain text exclusively via Vue mustache interpolation (no `v-html`, no Markdown HTML) and preserves line breaks with CSS `white-space: pre-wrap`.
  - Never displays or binds `entry.requestId` UUIDs in text or DOM attributes.
  - Performs no API calls, no hardcoded mock data, no action inputs, no browser storage writes, and no auto-retry timers. Not integrated into `LobbyView` yet (deferred to Phase 3H).

## Verification Status

- **Pending parent verification**: Direct file tools only were used per lane constraints (no shell commands, builds, test runs, or Git operations executed).
- Authored test suites ready for parent execution:
  - Server (`dotnet test` / `dotnet build` / `dotnet format`): `multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Ai/Narrative/AiNarrativeHistoryTests.cs` (9 `[Fact]`/`[Theory]` test groups covering initial state, invalid room IDs, immutability, chronological ordering, same-`baseRevision` distinct appends, 32-entry deterministic oldest-first eviction without reset, all failure codes without mutation/eviction, `long.MaxValue` overflow boundary, room isolation, exact JSON wire shape & verbatim plain text, internal visibility, and no raw-text append entry point).
  - Client (`vitest` / `vue-tsc --noEmit && vite build`): `multiplayer/client/src/state/narrativeSnapshot.test.ts` (4 test cases) and `multiplayer/client/src/components/AiNarrativePanel.test.ts` (4 test cases).
- No commit or push performed; parent owns verification and Git integration.

## Independent lane verification (2026-12-02)

Independent parent inspected immutable append, exact revision/sequence, bounded eviction, explicit public projection, client room/sequence guard and escaped Vue interpolation. Server 819/819, client 85/85, both builds and format PASS. No runtime registration or LobbyView integration. History is not a replay registry: active request token and room identity must be checked before append, and publication must be coordinated under the room gate. Client uses safe integers; runtime must keep sequence and revision representable on the wire.

Evidence: %LOCALAPPDATA%/trpg-phase3g-narrative-runs/20261201-180337-implement.jsonl.tests.txt
