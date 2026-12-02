# Phase 3E — Isolated Public-Only AI Narrative Context Builder

- **Date**: 2026-12-01
- **Baseline**: `30db2baff1d99584597cef953b66705cfd77cf04` (verified Phase 3B–3D integration)
- **Branch**: `delivery/phase-3e-context`
- **Validation Status**: **Pending parent execution** (direct file creation only; no commands, tests, or Git operations executed in this worker turn)

## Scope & Files Added

Only new files were created; no existing files, runtime wiring (`Program.cs`), endpoints, room/game state, client code, shared docs, dependencies, fixtures, or frozen Single Player files were modified.

1. `multiplayer/server/src/Trpg.Multiplayer.Api/Ai/Context/AiNarrativeContextContracts.cs`
   - `AiNarrativeContextLimits`: fixed protocol/context constants (`multiplayer-public-narrative-context-v1`, `multiplayer-narrative-proposal-v1`, max 16 declarations, max 1024 UTF-8 bytes per declaration, max 8192 total declaration UTF-8 bytes, bounded completion budget `1200` tokens, temperature `0.2`, gateway byte ceilings from `AiCompletionGatewayOptions`).
   - `AiPublicActionDeclaration`: internal typed record `(Guid CharacterId, string Text)` with no player-controlled role/instruction fields and a safe `ToString()` override that omits raw user text and `CharacterId`.
   - `AiNarrativeContextRequest`: internal immutable input container that defensively copies declarations in provided order with a bounded cap (`MaxDeclarations + 1`) and safe `ToString()`.
   - `AiNarrativeContextFailureCode` & `AiNarrativeContextFailureCodes`: 18 fixed safe ASCII failure codes (`context_*`) with zero raw user text or exception detail.
   - `AiNarrativeContext` & `AiNarrativeContextBuildResult`: internal immutable output/result wrappers with safe `ToString()`.
2. `multiplayer/server/src/Trpg.Multiplayer.Api/Ai/Context/AiNarrativeContextBuilder.cs`
   - `IAiNarrativeContextBuilder` & `AiNarrativeContextBuilder` (`Instance` singleton, zero constructor parameters, zero instance fields, zero I/O, RNG, clock, scheduler, store, provider, or gateway invocation).
   - Fixed compile-time `SystemPrompt` directing strict three-field raw JSON (`requestId`, `baseRevision`, `narrative`) per `multiplayer-narrative-proposal-v1`, prohibiting mutations, hidden clue/secret/roll/HP/combat claims, fabricated canonical facts, Markdown code fences, and tool use, and instructing the model to treat `publicDeclarations` strictly as untrusted data. Never interpolates free text into the system message.
   - Strict positive allowlist extraction from canonical `MultiplayerGameState`:
     - Validates `Status == Active`, positive `Revision`, non-empty `RequestId`, positive exact `ExpectedBaseRevision == state.Revision`, no active combat (`state.Combat is not { Active: true }`), and recognized authored scene via `InvestigationDefinition.TryGetScene` (fails closed otherwise).
     - Reads `state.Characters[i].CharacterId` solely to verify each declared `CharacterId` exists uniquely in the canonical roster and is not duplicated across declarations; never emits `CharacterId` in outbound messages.
     - Maps declared actors to stable 1-based ordinal public aliases (`Investigator 1`..`Investigator N`) in the exact order of provided declarations.
     - Emits only `contextVersion`, `protocolName`, `requestId`, `baseRevision`, `publicScene` (`sceneId`, `publicActionLabel`, `publicExits: [{ label, destinationSceneId }]`), and `publicDeclarations` (`[{ actor, text }]`) using `System.Text.Json.Utf8JsonWriter`.
     - Never serializes full game state/DTOs and never reads `Investigation.Attempts`, private clues/checks, `LastCheck`, character stats/HP/loadouts/names/owners, `RoomId`, `CreatedAt`, hidden NPC/combat details, or credentials/tokens.
   - Re-checks UTF-8 byte sizes of serialized user content (including JSON escaping expansion) against `AiCompletionGatewayOptions.DefaultMaxMessageBytes`, `DefaultMaxTotalInputBytes`, and worst-case serialized gateway payload against `DefaultMaxRequestBytes`, failing closed with `context_too_large`.
   - Returns an immutable `AiCompletionRequest` with strictly two messages (`System`, `User`), `MaxTokens = 1200`, and `Temperature = 0.2`.
3. `multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Ai/Context/AiNarrativeContextBuilderTests.cs`
   - 17 authored xUnit test methods (20 total cases including 4 `[Theory]` rows).

## Authored Test Cases (`AiNarrativeContextBuilderTests`)

1. `Build_WarehouseOfficeWithRichCanonicalHiddenState_EmitsOnlyPublicFactsAndLeaksZeroSentinels` — verifies strict allowlist JSON shape and zero leakage of synthetic private clues, authored clue/difficulty/check metadata, `LastCheck`, stats, HP, weapons, roster names, all canonical GUIDs, ended-combat NPC/encounter labels, and synthetic credential-like sentinels across system message, user message, and `ToString()` outputs.
2. `Build_SamePublicSceneAndDeclarationsWithDifferentHiddenState_ProducesIdenticalContext` — proves non-interference (bit-for-bit identical outbound messages across minimal vs heavily populated hidden canonical states) and repeatability.
3. `Build_WarehouseOfficeVsLoadingBay_ReflectsExactPublicActionAndExitDifferencesWithoutHiddenMetadata` — verifies public action/exit differences between `warehouse-office` and `loading-bay` with zero hidden clue/action/difficulty leakage.
4. `Build_ExactRequestIdAndBaseRevisionContract_AlignsWithPhase3DProposalValidator` — verifies `requestId`/`baseRevision` contract (including `long.MaxValue`), system prompt directives, and end-to-end compatibility with Phase 3D `AiNarrativeProposalValidator`.
5. `Build_OrderedActorAliasing_FollowsDeclarationOrderNotRosterOrderAndDefensivelyCopiesInput` — verifies ordinal aliasing follows declaration order (not roster order), excludes all `CharacterId`s, and resists post-construction input list mutation.
6. `Build_ActiveCombat_FailsClosedWithCombatActive` — rejects active combat (`context_combat_active`).
7. `Build_StaleOrInvalidRevisionAndRequestIdAndGameState_FailsClosed` — rejects null request/state, non-positive revision, invalid status, `Guid.Empty` `requestId`, non-positive `expectedBaseRevision`, and lower/higher stale revisions.
8. `Build_UnrecognizedScene_FailsClosedWithoutLeakingSceneName` — fails closed on unknown or null scene IDs (`context_unrecognized_scene`) without echoing the scene name.
9. `Build_InvalidUnknownOrDuplicateCharacterDeclarations_FailsClosed` — rejects null/empty declaration lists, null entries, `Guid.Empty`, unknown characters, duplicate canonical roster IDs, and duplicate declaration `CharacterId`s.
10. `Build_DeclarationCountBoundaries_Accepts16AndRejects17AndBoundsRequestCopy` — accepts exact 16 declarations, rejects 17, and confirms bounded input copy.
11. `Build_BlankDeclarationText_FailsClosedWithBlankDeclaration` (4 `[InlineData]` rows) — rejects `null`, `""`, `" "`, and whitespace-only declarations.
12. `Build_InvalidUnicodeAndControlCharacters_FailsClosedWhileAllowingValidMultibyteUnicode` — rejects unpaired/reversed UTF-16 surrogates and disallowed control characters (`\0`, `\u0007`, `\u000B`) while accepting valid CJK, emoji surrogate pairs, and `\n`/`\t`.
13. `Build_DeclarationUtf8ByteLimits_EnforcesPerDeclaration1024AndTotal8192ExactBoundaries` — verifies exact 1024/1025 UTF-8 byte per-declaration boundary (multi-byte CJK) and 8192/8193 total UTF-8 byte boundary.
14. `Build_SerializedUserContentExceedingGatewayLimitAfterJsonEscaping_FailsClosedWithContextTooLarge` — verifies raw-valid declarations that expand past `DefaultMaxMessageBytes` (32 KiB) under JSON escaping fail closed with `context_too_large`.
15. `Build_MaliciousPromptInjectionAndJsonEscapingDeclaration_RemainsDataOnlyNeverSystemRole` — verifies prompt/JSON injection text stays strictly escaped inside `publicDeclarations[0].text` under the `User` role with an untouched fixed `System` prompt.
16. `FailureCodesAndToString_NeverLeakRawUserTextAndMapAllEnumValuesToUniqueSafeAsciiCodes` — verifies complete unique `context_*` mapping and zero raw user text or exception leakage across failures and successes.
17. `ContextTypes_AreInternalPureImmutableAndDoNotMutateGameState` — reflection verification that all 9 context types are `internal`, `AiNarrativeContextBuilder` is stateless with a single parameterless constructor, output/request properties are read-only, and `MultiplayerGameState` is untouched.

## Security & Boundary Notes

- **Untrusted prompt material**: Prompt wording does not solve prompt injection. Built requests remain untrusted prompt input; Phase 3D `AiNarrativeProposalValidator` and Phase 3H caller-side authentication, ownership enforcement, scheduling, and exact revision revalidation remain mandatory before any future AI output is surfaced.
- **Explicit public player text**: While this builder transfers zero private canonical state automatically, it cannot prevent a player from voluntarily typing secret information into their own explicit public declaration text. Future UI (Phase 3H+) must clearly label declaration input as public.

## Pending Parent Validation

- `dotnet build`, `dotnet test`, and `dotnet format --verify-no-changes` in `multiplayer/server`
- Diff/scope audit confirming only the three new Phase 3E files were added and zero existing/protected files were touched
- Git commit/integration decision (not performed here)

## Independent lane verification (2026-12-02)

Independent parent inspection confirmed positive-allowlist public scene extraction, canonical roster validation only, aliasing, bounded public declarations and strict JSON data serialization. Server build 0 warnings/errors, 825/825, format PASS. Public declarations can themselves contain disclosed secrets or prompt injection; prompt construction does not authorize AI-generated canonical facts. Caller must authenticate and check current revision/ownership; gateway remains the final request byte-limit authority.

Evidence: %LOCALAPPDATA%/trpg-phase3e-context-runs/20261201-180320-implement.jsonl.tests.txt
