# Phase 3D Delivery Report — Isolated Strict AI Narrative Proposal Protocol & Deterministic Validation

- **Date**: 2026-12-01
- **Branch**: `delivery/phase-3d-proposal`
- **Baseline**: `29b8a1d` (Phase 3A private investigation and clue discovery)
- **Validation Status**: **Authored coverage complete; pending parent validation** (no `dotnet build`, `dotnet test`, `dotnet format`, or Git commit/push was executed in this restricted session; no PASS is claimed).

## Scope & Isolation Guarantee

- **Only new files created**; zero existing files modified:
  - `multiplayer/server/src/Trpg.Multiplayer.Api/Ai/Proposals/AiNarrativeProposal.cs`
  - `multiplayer/server/src/Trpg.Multiplayer.Api/Ai/Proposals/AiNarrativeProposalValidator.cs`
  - `multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Ai/Proposals/AiNarrativeProposalValidatorTests.cs`
  - `reports/phase-3d-proposal.md`
- No modifications to `Program.cs`, DI registrations, routes/Hub, canonical gameplay state, client files, shared docs, Single Player source/artifacts, or package/project dependencies.
- Completely independent of Phase 3B/3C (no AI gateway, provider, HTTP/network, RNG, store, logger, or gameplay dependency).
- Does not rename or alter existing Single Player `AI Protocol 1.3`.

## Implemented Protocol & Validator (`multiplayer-narrative-proposal-v1`)

### Protocol Definition (`AiNarrativeProposal.cs`)
- **Protocol name**: `multiplayer-narrative-proposal-v1` (`AiNarrativeProposalProtocol.ProtocolName`).
- **First vertical slice**: strictly narrative-only. Canonical state changes, structured mutations, and private player messages are intentionally absent and rejected.
- **Bounds**:
  - `MaxPayloadBytes = 16,384` (16 KiB UTF-8 payload cap)
  - `MaxNarrativeLength = 4,000` (UTF-16 character cap)
  - `MaxJsonDepth = 8` (hard nesting cap)
- **Internal immutable types**:
  - `internal sealed record AiNarrativeProposalExpectation(Guid ExpectedRequestId, long ExpectedBaseRevision)` — trusted server-supplied expectations; never inferred from AI output.
  - `internal sealed class AiNarrativeProposal` — immutable, value-equatable typed proposal exposing only `ProtocolName`, `RequestId`, `BaseRevision`, and `Narrative`. `ToString()` omits `Narrative` content to prevent accidental log exposure of untrusted text.
  - `internal enum AiNarrativeProposalFailureCode` and `internal static class AiNarrativeProposalFailureCodes` — 17 fixed safe ASCII snake_case codes (`proposal_*`).
  - `internal sealed class AiNarrativeProposalValidationResult` — exposes only `Proposal`, `Failure`, `FailureCode`, and `IsSuccess`. Carries no exception, error message, or raw model text; `ToString()` emits only fixed metadata/failure code.

### Pure Synchronous Validator (`AiNarrativeProposalValidator.cs`)
- `internal interface IAiNarrativeProposalValidator` and stateless `internal sealed class AiNarrativeProposalValidator` (parameterless constructor, zero instance fields, zero external dependencies).
- Synchronous span parsing via `Utf8JsonReader` (`ReadOnlySpan<byte>` overload plus strict UTF-8 `string?` overload with `UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)`).
- Enforces fail-closed validation in deterministic order:
  1. Trusted expectation check (`expectation` non-null, `ExpectedRequestId != Guid.Empty`, `ExpectedBaseRevision > 0`) -> `proposal_invalid_expectation`.
  2. Empty/null/whitespace check -> `proposal_empty_payload`.
  3. Byte-size cap (`<= 16,384` bytes) -> `proposal_payload_too_large`.
  4. Strict UTF-8 check (`System.Text.Unicode.Utf8.IsValid` and strict UTF-16->UTF-8 encoding) -> `proposal_invalid_utf8`.
  5. Strict JSON syntax, disallowed comments/trailing commas, unpaired JSON surrogate escape check, nesting cap (`<= 8`), and trailing data check -> `proposal_malformed_json`, `proposal_excessive_nesting`, `proposal_trailing_data`. No tolerant repair, no Markdown fence stripping, no BOM stripping, no coercion.
  6. Root object check (rejects arrays, primitives, double-encoded JSON strings) -> `proposal_invalid_root_type`.
  7. Exact three case-sensitive root fields (`requestId`, `baseRevision`, `narrative`):
     - Rejects duplicate keys including case variants and JSON unicode escapes (in any key order) -> `proposal_duplicate_field`.
     - Rejects unknown/forbidden fields (`stateChanges`, `operations`, `privateMessages`, `toolCalls`, `dice`, `HP`/`hp`, `clues`, `playerId`, `protocolVersion`, `roomId`, `decision`, `check`, `san`, `combat`, wrong-cased required keys, etc.) -> `proposal_unknown_field`.
     - Rejects missing required fields -> `proposal_missing_required_field`.
  8. Strict field value checks:
     - `requestId`: JSON string, exact 36-char canonical `"D"` GUID, non-empty, equal to `ExpectedRequestId` -> `proposal_invalid_request_id` / `proposal_request_id_mismatch`.
     - `baseRevision`: JSON number token containing strictly ASCII digits (no numeric strings, decimals, exponents, signs, booleans, or `Int64` overflow), strictly positive, equal to `ExpectedBaseRevision` -> `proposal_invalid_base_revision` / `proposal_base_revision_mismatch`.
     - `narrative`: JSON string, non-empty/non-whitespace, length `<= 4,000`, no disallowed control characters (permits `\n`, `\r`, `\t`), preserved verbatim as untrusted plain text -> `proposal_invalid_narrative` / `proposal_narrative_too_long`.

## Future Integration Trust Boundaries (Documented Only — Not Wired in Phase 3D)

- `AiNarrativeProposal.Narrative` is **untrusted plain text**, never canonical game facts and never rendered as HTML.
- Any future AI context builder must restrict prompt inputs to **public canonical facts** (never leaking private clues, hidden rolls, or credentials).
- Any future coordinator integrating this validator must **re-check the canonical game revision under the existing room mutation/delivery gate** before any commit or publication.

## Authored Test Coverage (Pending Parent Validation)

Authored deterministic xUnit tests in `multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Ai/Proposals/AiNarrativeProposalValidatorTests.cs` (zero provider, zero network, zero RNG, zero store):

- **Valid & boundary success**: exact 3-field UTF-8 span/string parity, field reordering, uppercase `"D"` GUID, `long.MaxValue` revision, multiline/UTF-8 Chinese narrative, verbatim HTML-like plain text without coercion, repeatability/determinism, exact `MaxNarrativeLength` (4,000 ASCII and 4,000 CJK) and exact `MaxPayloadBytes` (16,384 bytes) acceptance.
- **Trusted expectation guardrails**: `null`, `Guid.Empty`, `0`, and negative expected revisions fail closed even when AI echoes those invalid values.
- **Input size & encoding boundaries**: empty/null/whitespace payloads, `MaxPayloadBytes + 1` (16,385 bytes), `MaxNarrativeLength + 1` (4,001 chars), invalid UTF-8 byte sequences (invalid continuation, overlong, raw UTF-8 surrogate, truncated multi-byte), and unpaired UTF-16 surrogates.
- **Strict no-repair syntax & framing**: Markdown code fences, preamble prose, UTF-8 BOM (string and raw bytes), trailing commas, comments, single quotes, unquoted keys, truncated JSON, escaped lone `\uD800`, and trailing data (prose, second object, primitives, comments, NUL byte, extra braces/commas).
- **Nesting & root type**: deeply nested arrays/objects (> `MaxJsonDepth`, up to 200 deep) at root and inside fields; non-object roots including double-encoded JSON string.
- **Unknown/forbidden fields, duplicates, missing fields**: explicit coverage of `stateChanges`, `operations`, `privateMessages`, `toolCalls`, `dice`, `HP`, `hp`, `clues`, `playerId`, `protocolVersion`, `roomId`, `decision`, `check`, `san`, `combat`; wrong-cased required fields; exact, case-variant (both orders), and unicode-escaped duplicate keys; empty object and each single missing required field.
- **Field types, malformed IDs, stale/wrong values**: non-string/malformed/empty/padded/braced/paren/`N`-format `requestId`; wrong valid `requestId`; numeric strings/booleans/null/objects/arrays/`0`/`-0`/negative/decimals/exponents/`long.MaxValue + 1` `baseRevision`; stale and future `baseRevision`; non-string/empty/whitespace/control-char (`\u0000`, `\u0007`, `\u001B`, `\u007F`, `\u0085`) `narrative`.
- **Code safety & isolation reflection**: verifies all 17 enum values map to unique `^proposal_[a-z0-9_]+$` constants in `AiNarrativeProposalFailureCodes.All`, sentinel raw model text never leaks into `FailureCode` or `ToString()` on failure (nor untrusted narrative into `ToString()` on success), all 8 types are `internal`, validator has zero fields/injected dependencies, proposal is strictly immutable with exact 4 properties, and validation result exposes no exception/raw-text members.

## Required Parent Validation Gate

Before any delivery or merge decision, parent should run and verify:
- `dotnet build` and `dotnet test` in `multiplayer/server` (including focused filter `FullyQualifiedName~AiNarrativeProposalValidatorTests` and full server test suite)
- `dotnet format --verify-no-changes` in `multiplayer/server`
- `git status` / diff audit confirming only the 4 new files exist and zero existing files were modified
- UTF-8 and Single Player protected-artifact integrity check

## Independent lane verification (2026-12-01)

Parent fixed two ambiguous xUnit sequence assertions without weakening expected property lists; corrected JSON whitespace-only classification to EmptyPayload while preserving byte limits/strict UTF-8. Build 0 warnings/errors, server 719/719 and format passed. Narrative-only parser validates request identity and exact trusted base revision; no state write or runtime wiring.

Evidence: %LOCALAPPDATA%/trpg-phase3d-proposal-runs/20261201-172110-final-regression.txt
