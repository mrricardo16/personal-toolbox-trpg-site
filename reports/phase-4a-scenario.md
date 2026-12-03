# Phase 4A Delivery Report — Scenario Module (Immutable Catalog, Strict Importer, Progression Core & Standalone Chinese UI)

- **Date**: 2026-12-02
- **Branch**: `delivery/phase-4a-scenario`
- **Baseline**: `b4eb9beabf9104fe072e38d8dccbe63ff52010cb` (`docs: establish shared Phase 4A-4C data and integration contract`)
- **Validation Status**: **Pending parent validation** (isolated file edits and tests only; no shell, build, test, format, network, MCP, or Git commands executed in this pass).
- **Product Status**: Independent Phase 4A module building blocks and tests only; **not wired** into `Program.cs`, `GameApi.cs`, `MultiplayerGameState`, `InvestigationState`, `GameProjection`, `App.vue`, or `LobbyView.vue`, and therefore **not** a complete playable multiplayer scenario flow until parent integration.

---

## Owned Files Created

### Server (`multiplayer/server/src/Trpg.Multiplayer.Api/Scenario/`)
1. `ScenarioContracts.cs`
   - Shared `ScenarioRef` (`{ scenarioId, version, contentSha256 }`), `ScenarioLimits` (`schemaVersion = 1`, `maxImportBytes = 512 KiB`, `maxJsonDepth = 24`, `maxScenes = 64`, `maxTransitions = 256`, `maxTotalAttempts = 512`), `ScenarioIdentifiers`, `ScenarioEndingOutcomes` (`resolved` | `partial` | `failure`).
   - Immutable domain model: `ScenarioDefinition`, `ScenarioMetadata`, `ScenarioBriefing`, `ScenarioPublicEventDefinition`, `ScenarioNpcDefinition`, `ScenarioClueRewardDefinition`, `ScenarioActionDefinition`, `ScenarioExitDefinition`, `ScenarioSceneDefinition`, `ScenarioPackage`.
   - Separate public / author-preview / viewer-projection DTOs (`ScenarioPublicSummary`, `ScenarioAuthorImportPreview`, `ScenarioViewerProjection`) and typed validation/catalog error results.
2. `ScenarioSkillCatalog.cs`
   - Authoritative 52-skill Single Player CoC 7e catalog aligned with frozen `src/scenarios/library.js` (`COC_SKILL_DEFINITIONS`).
   - Explicit runtime check-key adapter `ToRuntimeCheckKey(string skillId)` mapping `spot_hidden -> spotHidden` and preserving canonical IDs for all other skills.
3. `ScenarioJsonImporter.cs`
   - `ScenarioJsonImporter`: strict bounded synchronous `Utf8JsonReader` importer (no `CS9202` async span issues).
     - Enforces non-empty payload, `<= 512 KiB`, strict UTF-8 decoding (rejects invalid byte sequences and UTF-8 BOM), JSON depth `<= 24`, disallow comments/trailing commas/trailing tokens, root object only.
     - Enforces unique JSON property names at every nesting depth (`DuplicateProperty`), rejects unknown fields including smuggled role fields (`UnknownProperty`), and rejects non-strict JSON types (`InvalidType`).
     - Validates `schemaVersion == 1`, `system == "coc7"`, ASCII ordinal identifiers (`1..80`, `[A-Za-z0-9_-]`, forbidding `__proto__`/`prototype`/`constructor`), positive bounded `version`, text bounds, no control characters or executable/HTML/template fragments, SP skill IDs, difficulties (`regular` | `hard` | `extreme`), and all cross-references (exit prerequisites restricted to declared PUBLIC event IDs only).
     - Graph validation: forward BFS reachability from `initialSceneId` (`UnreachableScene`), reverse BFS from explicit endings (`NonTerminalDeadEnd`), and reverse BFS over unconditional exits only to guarantee fail-forward reachability to an ending without any successful check (`FailForwardPathMissing`); cycles are allowed safely.
   - `ScenarioCanonicalSerializer`: deterministic canonical UTF-8 JSON serializer and lower-case 64-char hex SHA-256 hasher invoked **only after** full definition validation.
     - Sorted ordinally (unordered maps/IDs/sets): object keys, `scenes` (by `sceneId`), `publicEvents` (by `eventId`), `exit.requiredPublicEventIds`, `metadata.themes`, `metadata.recommendedSkills`.
     - Preserved in intentional authored order: `briefing.knownFacts`, `briefing.objectives`, `scene.actions`, `scene.exits`, `scene.npcs`.
4. `ScenarioCatalogStore.cs`
   - `ScenarioCallerContext`: server-trusted identity (`RoomId`, `PlayerId`, `IsAuthenticatedMember`, `IsRoomHost`) with strict non-empty GUID factories (`ForHost`, `ForMember`, `Unauthenticated`).
   - `IScenarioCatalogStore` / `InMemoryScenarioCatalogStore`: thread-safe (`lock`) bounded immutable version store (`MaxDistinctScenarios = 64`, `MaxVersionsPerScenario = 16`, `MaxTotalPackages = 256`, `MaxPinnedRooms = 512`).
     - Idempotent identical import (`(scenarioId, version)` with matching `contentSha256` returns `WasAlreadyPresent = true`).
     - Rejects conflicting same `(scenarioId, version)` with different `contentSha256` (`VersionConflict`).
     - Immutable room pinning (`PinToRoom`, `TryGetPinnedForRoom`, `ReleaseRoomPin`): rejects silent replacement (`RoomAlreadyPinned`) and keeps pinned v1 intact when v2 is imported.
   - `IScenarioManagementService` / `ScenarioManagementService` + `ScenarioProjectionMapper`:
     - Separates host management (`PreviewImport`, `Import`, `PinToRoom` require `IsAuthenticatedMember && IsRoomHost`) from member public catalog queries (`ListCatalog`, `GetPinnedSummary` require `IsAuthenticatedMember`).
     - Neither `ScenarioAuthorImportPreview` nor `ScenarioPublicSummary` ever returns `KeeperGuide`, `KeeperNotes`, or private clue `Text`.
5. `ScenarioProgression.cs`
   - `ScenarioCheckOutcomeAdapter`: adapts existing server `Gameplay.GameCheckRecord` + `Gameplay.CheckResolutionResult` into validated `ScenarioServerCheckOutcome` without rolling dice or accepting client authority.
   - `ScenarioProgressionState`: immutable room-bound progression state (`ScenarioRef`, `CurrentSceneId`, monotonic `TransitionCount`, monotonic `ProgressionRevision`, commit-ordered `Attempts` keyed uniquely by `(SceneId, ActionId, PlayerId)`, owner-scoped deduplicated `DiscoveredClues`, and `TriggeredPublicEventIds`).
   - `IScenarioProgressionEngine` / `ScenarioProgressionEngine`:
     - Pure deterministic mutations (`CreateInitialState`, `ApplyActionAttempt`, `ApplySceneTransition`) enforcing exact `ScenarioRef`, expected revision/transition/scene freshness, check-outcome consistency against mapped runtime check key and difficulty, no duplicate attempts/grants (including across cycles), bounded runtime cycle transitions (`MaxTransitions = 256`), no auto-transition, and knowledge retention across scenes.
     - `BuildViewerProjection`: projects strictly current scene public facts, NPC public descriptors, unlocked exits (completely omitting locked exits and their prerequisites), viewer's own last attempt, and viewer's own discovered clues across all scenes. Never leaks another player's clues/attempts or hidden keeper text, even to a Host observer.
6. `BuiltInExampleScenario.cs`
   - Original server-side multi-scene Chinese CoC 7e scenario (`clocktower-bell-case` v1 — 《静默钟楼的第七声》, 7 scenes, backtracking cycles, 2 public events, NPC public descriptors vs server-only keeper notes, private clue rewards, and 3 explicit endings including unconditional fail-forward `failure` ending `ending-silent-retreat`).
   - Stored strictly on the server; zero secret text bundled in client source.

### Server Tests (`multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Scenario/`)
1. `ScenarioImportValidationTests.cs` — 25 xUnit cases (14 test methods) covering built-in example validation, empty/oversized >512 KiB, invalid UTF-8/BOM, malformed JSON/comments/trailing commas/trailing tokens/non-object root, depth >24, duplicate keys at root & nested levels, unknown/smuggled role properties, wrong JSON types, invalid IDs/version/schemaVersion/system, duplicate IDs, invalid references/private-clue-as-exit-prerequisite/camelCase skill/invalid difficulty, text limits & executable/HTML/template payloads, >64 scenes, unreachable orphan scene, nonterminal dead-end/trap cycle, missing fail-forward unconditional path, and valid cycles.
2. `ScenarioCanonicalHashAndCatalogTests.cs` — 6 xUnit cases covering deterministic lower-case SHA-256 invariance across whitespace/key order/unordered sets, sensitivity to intentional array order & hidden secrets, idempotent import & conflicting version rejection, immutable pinned version preservation across v2 import, capacity bounds, multi-threaded concurrent import safety, caller-context authorization boundaries, and unescaped UTF-8 JSON verification that hidden secrets never appear in preview or summary DTOs.
3. `ScenarioProgressionAndIsolationTests.cs` — 7 xUnit cases covering initial public projection & locked exit hiding, real `CocCheckResolutionEngine` + `GameCheckRecord` + `ScenarioCheckOutcomeAdapter` (`spot_hidden -> spotHidden`) private clue grant without auto-transition, strict cross-player & non-owner Host isolation (unescaped JSON secret assertions), stale revision/transition/scene/invalid action/locked exit/check mismatch rejections, duplicate attempt/grant rejection across cycles, fail-forward progression with failed checks to explicit `failure` ending + post-ending mutation lock, public event unlock + cross-scene clue retention to `resolved` ending, bounded cycle limit + combat hiding, and inconsistent check record rejection.

### Client (`multiplayer/client/src/scenario/`)
1. `contracts.ts` — Typed wire contracts matching server DTOs, `ScenarioRef` guard, lightweight draft pre-check (`<= 512 KiB`, non-empty JSON object; never claims authority or parses hidden fields), allowlisted safe Simplified Chinese error messages, display helpers, and `ScenarioAdapterClient` interface.
2. `ScenarioSelectorPanel.vue` — Standalone Simplified Chinese catalog selector, spoiler-free briefing panel, and host-only JSON import & server-result author preview UI (zero `v-html`, zero hidden text exposure).
3. `ScenarioSceneView.vue` — Standalone Simplified Chinese public scene renderer driven strictly by `ScenarioViewerProjection` with safe Vue text interpolation (`{{ ... }}`), explicit ending outcome banner, NPC public descriptors, unlocked exits, eligible actions, own last attempt, and own discovered clues.
4. `scenario.test.ts` — 6 Vitest cases covering `ScenarioRef` & draft pre-checks, host preview/import/select flow using server result only, non-host read-only isolation, safe Chinese error presentation, public scene rendering + XSS plain-text escaping + explicit failure ending rendering, and production-source scan verifying zero `v-html`/`innerHTML` and zero server-side example secrets in `multiplayer/client/src/`.

### Untouched Scope Confirmation
- Frozen Single Player (`src/`, `build/`, `outputs/`), `Program.cs`, `GameApi.cs`, `Gameplay/*`, `Rooms/*`, `Realtime/*`, `App.vue`, `LobbyView.vue`, `.csproj` files, `package.json`, and Phase 4B/4C paths were not modified.

---

## Adapter Signatures & Authenticated Gate Requirements (For Parent Integration)

### Server Adapter & Service Signatures (`namespace Trpg.Multiplayer.Api.Scenario`)
- Importer & Canonical Hash:
  - `ScenarioImportParseResult ScenarioJsonImporter.ParseAndValidate(ReadOnlySpan<byte> utf8Bytes)`
  - `ScenarioImportParseResult ScenarioJsonImporter.ParseAndValidate(ReadOnlyMemory<byte> utf8Bytes)`
  - `ScenarioImportParseResult ScenarioJsonImporter.ParseAndValidate(string json)`
  - `byte[] ScenarioCanonicalSerializer.SerializeCanonicalUtf8(ScenarioDefinition definition)`
  - `string ScenarioCanonicalSerializer.ComputeContentSha256(ScenarioDefinition definition)`
- Skill Convention Adapter:
  - `bool ScenarioSkillCatalog.IsValidSkillId(string? skillId)`
  - `string ScenarioSkillCatalog.ToRuntimeCheckKey(string skillId)` (`"spot_hidden"` → `"spotHidden"`)
- Trusted Caller Context & Catalog / Management Service:
  - `ScenarioCallerContext.ForHost(Guid roomId, Guid playerId)`
  - `ScenarioCallerContext.ForMember(Guid roomId, Guid playerId)`
  - `ScenarioCatalogResult<ScenarioAuthorImportPreview> IScenarioManagementService.PreviewImport(ScenarioCallerContext caller, ReadOnlyMemory<byte> utf8Json)`
  - `ScenarioCatalogResult<ScenarioAuthorImportPreview> IScenarioManagementService.Import(ScenarioCallerContext caller, ReadOnlyMemory<byte> utf8Json, DateTimeOffset? importedAtUtc = null)`
  - `ScenarioCatalogResult<IReadOnlyList<ScenarioPublicSummary>> IScenarioManagementService.ListCatalog(ScenarioCallerContext caller)`
  - `ScenarioCatalogResult<ScenarioPublicSummary> IScenarioManagementService.PinToRoom(ScenarioCallerContext caller, ScenarioRef scenarioRef)`
  - `ScenarioCatalogResult<ScenarioPublicSummary?> IScenarioManagementService.GetPinnedSummary(ScenarioCallerContext caller)`
  - `bool IScenarioCatalogStore.TryGetExact(ScenarioRef scenarioRef, out ScenarioPackage? package)`
  - `bool IScenarioCatalogStore.TryGetPinnedForRoom(Guid roomId, out ScenarioPackage? package)`
  - `bool IScenarioCatalogStore.ReleaseRoomPin(Guid roomId)`
- Progression Core & Existing Check Contract Adapter:
  - `bool ScenarioCheckOutcomeAdapter.TryFromServerCheck(GameCheckRecord? checkRecord, CheckResolutionResult? resolution, out ScenarioServerCheckOutcome? outcome)`
  - `ScenarioServerCheckOutcome ScenarioCheckOutcomeAdapter.FromServerCheck(GameCheckRecord checkRecord, CheckResolutionResult resolution)`
  - `ScenarioProgressionState IScenarioProgressionEngine.CreateInitialState(ScenarioPackage package)`
  - `ScenarioProgressionMutationResult IScenarioProgressionEngine.ApplyActionAttempt(ScenarioPackage package, ScenarioProgressionState state, ScenarioActionAttemptCommand command)`
  - `ScenarioProgressionMutationResult IScenarioProgressionEngine.ApplySceneTransition(ScenarioPackage package, ScenarioProgressionState state, ScenarioTransitionCommand command)`
  - `ScenarioViewerProjectionResult IScenarioProgressionEngine.BuildViewerProjection(ScenarioPackage package, ScenarioProgressionState state, ScenarioCallerContext viewer, bool viewerHasEligibleCharacter = true, bool combatActive = false)`

### Client Adapter Signature (`multiplayer/client/src/scenario/contracts.ts`)
- `interface ScenarioAdapterClient`:
  - `previewImport(rawJson: string): Promise<ScenarioAuthorImportPreview>`
  - `importScenario(rawJson: string): Promise<ScenarioAuthorImportPreview>`
  - `selectScenario(ref: ScenarioRef): Promise<ScenarioPublicSummary>`

### Mandatory Authenticated Adapter & Gate Invariants for Parent Wiring
1. **Trusted `ScenarioCallerContext` construction**: Parent HTTP/SignalR endpoints must authenticate bearer `PlayerSessionToken` via `IPlayerSessionStore`, verify open-room membership and `room.HostPlayerId == session.PlayerId` via `IRoomStore`, and re-verify membership/host inside `RoomMutationDeliveryGate.RunAsync(roomId, ...)` before constructing `ScenarioCallerContext`. Never infer host/member roles from request payloads.
2. **Single canonical authority**: Parent integration must attach `ScenarioProgressionState` to canonical `MultiplayerGameState` under the existing room lock and `IGameStateStore.TryReplace` CAS (and synchronize `GameRevision` / `RoomMutationDeliveryGate` delivery), rather than maintaining a second competing mutable progression store.
3. **Check execution boundary**: Parent investigation/action routes must continue executing `IDiceRoller` + `ICheckResolutionEngine` on the server (with existing character ownership, eligibility, active-combat, and post-RNG fault-marker guards), adapt the result through `ScenarioCheckOutcomeAdapter.FromServerCheck`, and commit progression atomically with `MultiplayerGameState`.
4. **Cleanup & persistence**: On explicit room close, call `IScenarioCatalogStore.ReleaseRoomPin(roomId)`. For Phase 4B checkpointing, persist the pinned `ScenarioRef` and `ScenarioProgressionState` (never client projections), and fail closed on restore if the exact `(ScenarioId, Version, ContentSha256)` package is unavailable.

---

## Test Inventory (Pending Parent Validation)

| Suite | File | Cases | Status |
| :--- | :--- | ---: | :--- |
| Server xUnit | `Scenario/ScenarioImportValidationTests.cs` | 25 | Pending parent `dotnet test` |
| Server xUnit | `Scenario/ScenarioCanonicalHashAndCatalogTests.cs` | 6 | Pending parent `dotnet test` |
| Server xUnit | `Scenario/ScenarioProgressionAndIsolationTests.cs` | 7 | Pending parent `dotnet test` |
| **Server Subtotal** | **3 files (27 methods)** | **38** | **Pending parent build/test/format** |
| Client Vitest | `src/scenario/scenario.test.ts` | 6 | Pending parent `npm test` & `npm run build` |
| **Total New Cases** | **4 test files** | **44** | **Pending parent verification gate** |

### Parent Verification Gate Checklist (Pending)
- `dotnet build`, `dotnet test`, and `dotnet format --verify-no-changes` in `multiplayer/server`
- `npm test` and `npm run build` (`vue-tsc --noEmit && vite build`) in `multiplayer/client`
- Frozen Single Player integrity, UTF-8/diff/scope audit, and Git commit/push decision

## Parent isolated delivery verification

Parent review: corrected catalog Keys return type and byte-array importer overload resolution, plus test raw-string interpolation. Verified 1050/1050 server tests, 124/124 frontend tests, build/format PASS. Actual implementation remains a pure module; integration must bind trusted room/character ownership and prevalidate intent before RNG. Preserve pinned authored package across restart and enforce bounded transitions without failure softlock.

Evidence: %LOCALAPPDATA%/trpg-phase4a-scenario-runs/parent-fix2-regression.txt. Original worker did not execute tests; parent gate supersedes pending status. Original 595b manifest and protected paths unchanged. No integrated product or real provider acceptance claimed.
