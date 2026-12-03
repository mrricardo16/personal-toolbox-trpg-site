# Phase 4C Delivery Report — CoC 7 Character Card Module (Isolated Lane)

- **Baseline**: `b4eb9beabf9104fe072e38d8dccbe63ff52010cb` (`docs: establish shared Phase 4A-4C data and integration contract`)
- **Branch**: `delivery/phase-4c-character`
- **Lane Status**: Isolated module implementation and deterministic test suites authored via direct file edits only. **Tests, builds, formatting checks, and Git operations were NOT executed by this lane and remain for the parent verification gate** (no PASS claimed).

---

## 1. Actual Scope Delivered

### Owned Server Files (`multiplayer/server/src/Trpg.Multiplayer.Api/Characters/`)
1. `Coc7Catalog.cs`
   - Faithful typed C# port of the frozen Single Player catalog from `src/scenarios/library.js` and `src/state.js`:
     - All **8** attributes (`str`, `con`, `siz`, `dex`, `app`, `int`, `pow`, `edu`) with exact Chinese labels, bounds (`15..90`, and `40..90` for `siz`/`int`/`edu`), and dice formulas (`3d6 * 5` / `(2d6 + 6) * 5`).
     - All **52** skills (`COC_SKILL_DEFINITIONS`) with exact IDs, Chinese names, categories, fixed/dynamic bases (`dodge = floor(dex / 2)`, `own_language = edu`), and `cthulhu_mythos` locked flag.
     - All **11** Chinese occupation templates (`COC_OCCUPATIONS`: `archaeologist`, `author`, `cat_burglar`, `dilettante`, `explorer`, `journalist`, `nurse`, `private_investigator`, `professor`, `soldier`, `custom`) with exact credit ranges, formula definitions (`edu4`, `edu2dex2`, `edu2app2`, `edu2str2`), fixed skills, ordered choice groups, and free-skill counts.
   - Pure formula helpers matching `src/check-engine.js`: `GetSkillBase`, `CalculateOccupationPoints`, `CalculateInterestPoints`, `ComputeInitialDerived` (`MaxHp = InitialHp = floor((con + siz) / 10)`, `InitialSan = pow`, `MaxSan = 99`).
2. `CharacterContracts.cs`
   - Shared `CharacterSheetV1` wire/domain types (`schemaVersion = 1`, `system = "coc7"`): `CharacterCreationContext` (trusted server-supplied `RoomId` and `OwnerPlayerId`, never client-supplied), `Coc7HouseRules` (default `80 / 60`, optional `RequireServerLuckRollForPointBuy`), `CharacterSheetDraftV1`, `ValidatedCharacterSheetV1`, `Coc7InitialDerivedStats`, `ComputedCoc7Skill`, `Coc7SkillPointPools`, `CharacterCreationProvenance`, `Coc5RollTicketSnapshot`, `LuckRollTicketSnapshot`, `CharacterValidationErrorCode`, and `CharacterOperationResult<T>`.
3. `Coc7RollTicketService.cs`
   - Per-instance, thread-safe, bounded ticket store (`ICoc7RollTicketService` / `Coc7RollTicketService`) with zero mutable static/global state.
   - Reuses existing `IDiceRoller` (`RollDice`) and injectable `TimeProvider`:
     - `IssueCoc5RollSet(context)`: rolls 5 full candidate sets in exact SP `rollCocAttributeSet()` order (`str, con, siz, dex, app, int, pow, edu, luck`) using `3d6 * 5` and `(2d6 + 6) * 5`.
     - `IssueLuckRoll(context)`: rolls an independent `3d6 * 5` luck value bound to a separate one-use ticket.
   - Enforces room + player ownership binding first, single-use consumption (consumed atomically only after the full sheet validates), superseding of prior unconsumed tickets on re-roll (`RollTicketStale` / `LuckTicketStale`), TTL expiration (`RollTicketStale` / `LuckTicketStale`), anti-tamper equality check against server-rolled attributes and luck (`RolledStatsTampered` / `LuckTampered`), bounded storage with inactive-entry pruning and `ClearRoom(roomId)`.
4. `Coc7CharacterCreationService.cs`
   - Server-authoritative validator and immutable sheet builder (`ICoc7CharacterCreationService` / `Coc7CharacterCreationService`):
     - Validates trusted `CharacterCreationContext`, `schemaVersion = 1`, `system = "coc7"`, profile bounds (`name` trimmed `1..80`, `age` `15..99`, `background` `<= 2000`, disallowed control chars rejected), and creation method (`pointbuy480` or `coc5`).
     - Enforces `pointbuy480`: all 8 attributes within bounds, multiples of `5`, sum exactly `480` excluding `luck`; rejects unexpected `coc5Selection`.
     - Enforces `coc5`: requires authorized server `coc5Selection` ticket bound to `(RoomId, OwnerPlayerId)` and optional independent `luckTicketId`; forbids client edits to rolled stats.
     - Strictly validates occupation ID, occupation formula ID, ordered choice group membership/count, free choice exclusions (`cthulhu_mythos` and `credit_rating` prohibited), and duplicate occupation skills.
     - Recomputes all derived initial stats, all 52 skill bases/finals/hard/extreme targets/effective caps (`Math.Max(base, cap)` preserving base above cap while blocking further investment), locks `cthulhu_mythos`, rejects duplicate/unknown/negative/overflow allocations, enforces exact exhaustion of both occupation and `INT * 2` interest pools, and enforces occupation credit rating bounds.
     - Never reads or accepts arbitrary `currentHp`/`currentSan` from drafts.
5. `CharacterRuntimeMapper.cs`
   - Adapter-ready mapper from immutable `ValidatedCharacterSheetV1` to existing runtime types without modifying `GameCoordinator` or `MultiplayerGameState`:
     - `MapSkillIdToRuntimeCheckKey`: maps `spot_hidden -> spotHidden`, preserves all other canonical SP skill IDs.
     - `BuildRuntimeCheckValues`: maps all 8 lowercase attributes (`str..edu`), `luck`, and checkable skills (`FinalValue` in `1..100`). Zero-valued skills (`cthulhu_mythos` at `0`, or `credit_rating` at `0` under `custom`) remain intact on `ValidatedCharacterSheetV1.Skills` (all 52 skills) and are omitted from runtime `CheckValues` because unmodified `GameCoordinator.InitializeCore` and `CocCheckResolutionEngine` require check targets in `1..100`.
     - `BuildInitialHealthSetup` / `BuildInitialHealthState`: derives fresh runtime health (`CurrentHp = InitialHp`, `MaxHp = MaxHp`, `Con`) while keeping creation-time `ValidatedCharacterSheetV1.Derived` immutable and distinct from campaign runtime HP/SAN.
     - `ToInitializeCharacterCommand(sheet)`: directly consumable by unmodified `GameCoordinator.InitializeAsync`.
     - `ToCharacterState(sheet, canonicalCharacterId)`: requires parent-assigned non-empty `canonicalCharacterId` distinct from `OwnerPlayerId`, allowing safe reuse of a creation sheet across campaigns.
6. `CharacterDraftJsonCodec.cs`
   - Bounded safe JSON export/import (`MaxJsonBytes = 65_536`, `MaxJsonDepth = 16`, node cap `4096`):
     - Rejects malformed JSON, non-object roots, dangerous keys (`__proto__`, `prototype`, `constructor`), duplicate keys, string-encoded numbers, and unmapped/smuggled fields (`ownerPlayerId`, `roomId`, `currentHp`, `maxHp`, `initialSan`, `coc5Selection`, etc.).
     - `ExportDraftJson`: outputs portable `CharacterSheetDraftV1` without tickets, derived stats, or identities.
     - `ParseDraftJson(..., allowLegacySpConversion: true)`: supports explicit legacy SP conversion (standalone SP `character` object and Save Schema `1..8` envelope `state.character`), stripping runtime/derived fields and **never** synthesizing roll tickets. Imported `coc5` drafts (V1 or legacy SP) still fail server validation with `RollTicketRequired` unless replaced with a fresh server-authorized roll or switched to a valid `pointbuy480` draft.

### Owned Server Tests (`multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Characters/`)
1. `Coc7CatalogParityTests.cs` — Directly parses frozen `src/scenarios/library.js` to assert byte-for-byte parity of all 52 skills and 11 occupations, plus formula and derived-stat parity.
2. `Coc7CharacterValidationTests.cs` — Covers `pointbuy480` happy path, 480 sum/step/range/luck rejections, base-above-cap preservation (`edu = 90` on `own_language`), locked `cthulhu_mythos`, credit bounds, non-occupation cap/points, `soldier` multi-group ordered choice validation, duplicate/unknown/negative/overflow allocations, budget mismatches, and profile/context bounds.
3. `Coc7RollTicketTests.cs` — Deterministic `IDiceRoller` + `TimeProvider` tests for 5-set SP dice order/formulas, single-use enforcement, failed-validation non-burn, anti-tamper rejection, cross-player/cross-room ownership denial, superseding stale tickets, TTL expiry, independent luck roll with both `coc5` and `pointbuy480` (`RequireServerLuckRollForPointBuy`), and per-instance isolation (no global leak).
4. `CharacterMappingAndCodecTests.cs` — Covers `spot_hidden -> spotHidden` and lowercase attribute mapping, direct end-to-end initialization and damage separation against unmodified `GameCoordinator`, parent-assigned `CharacterId` invariants, V1 export/import round-trip, malformed/dangerous/duplicate/smuggled/oversized JSON rejections, `coc5` import non-bypass, and legacy SP Save Schema 8 conversion + server re-validation.

### Owned Client Files (`multiplayer/client/src/character/`)
1. `contracts.ts` — Shared `CharacterSheetV1` TypeScript interfaces and `CharacterCreationServiceAdapter` seam (`rollCoc5`, `rollLuck`, `submitDraft`).
2. `catalog.ts` — Exact typed port of SP attributes, 52 skills, 11 Chinese occupations, preview calculators, runtime key mapper, default choice builder, and deterministic auto-allocation helper.
3. `draftCodec.ts` — Safe bounded JSON export/import and legacy SP conversion matching server rules (never trusts/forges tickets, strips derived/runtime fields).
4. `Coc7CharacterEditor.vue` — Standalone Simplified Chinese Vue 3 editor modeled on SP `renderCharacter` / `bindCocCharacterControls`: method selector, server 5-set candidate roll & selector, independent server luck roll, 8-attribute editor/lock, derived preview, occupation/formula/ordered choices, filterable skill allocation table with remaining budgets/caps/locked mythos, bounded background, JSON import/export panel, and server-authoritative submission/error feedback. Uses zero `v-html`, zero `innerHTML`, and zero client RNG.
5. `index.ts` — Clean barrel export for parent integration.
6. `character.test.ts` — Vitest suite covering SP library parity against frozen `src/scenarios/library.js`, formulas/mapping, codec round-trip/malformed/legacy SP conversion, Vue 480 & `coc5`+luck interactions, exact server payload verification, server error display, XSS text-escaping safety, and static source hygiene (no `Math.random`, `getRandomValues`, `v-html`, or `innerHTML`).

---

## 2. Adapter Interfaces & Unwired Integration Boundaries

This isolated lane deliberately **does not** modify `Program.cs`, `GameApi.cs`, `GameCoordinator`, `MultiplayerGameState`, `App.vue`, `LobbyView.vue`, `.csproj`, `package.json`, or frozen Single Player files. Parent integration remains responsible for:

1. **Server DI registration (`Program.cs`)**:
   - Register `Coc7RollTicketService` (singleton, injecting `IDiceRoller` and `TimeProvider.System`) as both `Coc7RollTicketService` and `ICoc7RollTicketService`.
   - Register `ICoc7CharacterCreationService` -> `Coc7CharacterCreationService`.
   - Call `ICoc7RollTicketService.ClearRoom(roomId)` when a room closes.
2. **Server HTTP endpoints & session/room ownership enforcement**:
   - Authenticate bearer session (`IPlayerSessionStore`), verify open room membership (`IRoomStore`), and construct trusted `new CharacterCreationContext(roomId, session.PlayerId)` (never accepting `ownerPlayerId` or `roomId` from request body).
   - Expose bounded JSON routes delegating to `IssueCoc5RollSet`, `IssueLuckRoll`, and `ValidateAndBuild` (or `CharacterDraftJsonCodec.ParseDraftJson` + `ValidateAndBuild`).
   - Store validated sheets per room/player and pass `CharacterRuntimeMapper.ToInitializeCharacterCommand(sheet)` into `GameCoordinator.InitializeAsync` (or `ToCharacterState(sheet, canonicalCharacterId)` under gate) and Phase 4B durable checkpoints.
3. **Client wiring (`App.vue` / `LobbyView.vue` / `api/`)**:
   - Implement `CharacterCreationServiceAdapter` calling the new authenticated server endpoints and mount `Coc7CharacterEditor` in the lobby/character creation flow.

---

## 3. Legacy Single Player Import Policy

- Supported **only as draft conversion followed by full server re-validation** (`CharacterDraftJsonCodec.ParseDraftJson` / `importCharacterDraftJson` -> `Coc7CharacterCreationService.ValidateAndBuild`).
- Both standalone SP `character` JSON (`system: "coc7"`) and SP Save Schema `1..8` envelopes (`state.character`) are converted to `CharacterSheetDraftV1` with all derived/runtime fields (`hp`, `maxHp`, `san`, `maxSan`, `attributeTotal`, `skillPointPools`, `creationValidation`, save config/API keys) stripped.
- Legacy `pointbuy480` characters pass only if all 480 point-buy, skill pool, cap, locked mythos, and credit rules pass server validation.
- Legacy `coc5` characters are **never** granted an automatic roll ticket; submitting them without a fresh server-authorized `coc5` roll ticket (or switching to a valid `pointbuy480` distribution) is rejected with `RollTicketRequired`.

---

## 4. Verification Pending Parent Execution

Because this lane performed direct file edits only, parent must run:
- `dotnet build`, `dotnet test`, and `dotnet format --verify-no-changes` in `multiplayer/server`
- `npm test` and `npm run build` (`vue-tsc --noEmit && vite build`) in `multiplayer/client`
- Frozen Single Player integrity/regression checks and Git diff/UTF-8 audit before commit/push.

## Parent isolated delivery verification

Parent review: checked server validation and one-use roll ticket paths, runtime mapping and frozen catalog parity tests. Actual server 1038/1038, frontend 126/126, build/format PASS. Point-buy luck is validated as a legal multiple of five by default; parent may require a server-issued luck roll. Integration must bind identity to trusted room membership, store validated sheets and initialize canonical characters; no existing endpoint or Lobby wiring yet.

Evidence: %LOCALAPPDATA%/trpg-phase4c-character-runs/20261202-155000-implement.jsonl.tests.txt. Original worker did not execute tests; parent gate supersedes pending status. Original 595b manifest and protected paths unchanged. No integrated product or real provider acceptance claimed.
