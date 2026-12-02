# CURRENT_STATE

## 1. 文档定位

这是动态状态文档。任何 Codex 开始工作前 MUST 重新从 current Repository 验证动态事实。

Current verification date：**2026-09-08**

---

# 2. Current Verified Implementation Facts

Source repository：

```text
mrricardo16/personal-toolbox
└─ trpg-dm-assistant/
```

Imported into dedicated repository：

```text
mrricardo16/personal-toolbox-trpg-site
└─ repository root
```

Verified branch：`main`

- APP_VERSION：`1.6.10`
- Save Schema：`8`
- AI Protocol：`1.3`
- Regression baseline：`892 PASS / 0 FAIL`
- v1.6.10 focused suite：`45 PASS / 0 FAIL`
- Current stable product：`outputs/trpg-dm-assistant.html`
- Formal HTML size：`662681 bytes`
- Latest verified TRPG commit：`10188be886e6609feca8a2a426dfdf8426a49a0e`
- Commit title：`Release TRPG DM Assistant v1.6.10 Firearms / Impaling`

---

# 3. Current Source Shape

```text
README.md
build/
outputs/
reports/
src/
```

`src/` 已经按功能拆成多 JS files。正式 single HTML 是 build artifact，不是唯一 source file。

---

# 4. Current CI

Current `trpg-ci.yml`：

- path scoped to TRPG project；
- Node 24；
- 运行现有 security/save/AI/scenario/CoC/SAN/HP/combat/firearms regressions；
- JavaScript syntax check；
- single HTML build/verify；
- deterministic double build/hash；
- generated output diff check；
- 验证正式 HTML artifact 唯一。

Current `trpg-real-api.yml`：

- manual workflow；
- deterministic preflight；
- 通过 `DS_KEY` repository secret 传入 runtime；
- real DeepSeek full-case E2E。

---

# 5. Current Development Phase

```text
Phase 0 Architecture Audit       ✅ completed
Project Context Consolidation    ✅ completed
Dedicated Repository Bootstrap   ✅ completed
Multiplayer Phase 1              ✅ Host Provided Credential Foundation complete
Multiplayer Phase 2H             ✅ Player Combat Intent Protocol complete
```

---

# 6. Completed

## Stable Single Player

已完成并进入当前 baseline 的主要能力：

- structured state；
- save/import/export；
- Scenario Engine；
- Scenario Integrity；
- AI Protocol；
- state transaction；
- Player Action Guard；
- interaction availability；
- API response resilience；
- progress semantics；
- threat clock；
- NPC knowledge boundary；
- ending resolution；
- CoC resolution；
- consequence contract；
- failure forward；
- SAN loss / insanity tracking；
- HP damage state；
- dying / stabilization；
- healing recovery；
- combat opposed；
- combat damage / armor；
- Firearms / Impaling；
- deterministic regression；
- real provider acceptance workflow。

## Multiplayer Design

已完成：

- Multiplayer Architecture Audit；
- Server Authoritative decision；
- Vue 3 + Vite + TypeScript client decision；
- ASP.NET Core + SignalR server decision；
- BYOK/Host Provided API decision；
- Memory Only Phase 1 decision；
- Room/Credential boundary；
- PlayerSessionToken requirement；
- Reconnect principle；
- Player Projection requirement；
- phased migration plan；
- repository bootstrap prompt；
- Phase 1 first-two-commits prompt。

---

# 7. Current Phase Status

Current verified phase (2026-09-09): Phase 2H Player Combat Intent Protocol implementation and post-fix aggregate validation complete at `827cd33c93c07cb39bd5df31dde867db5e26451b`.

Completed in this phase:

- ASP.NET Core server skeleton
- `/health` integration test
- `RoomSession`, `RoomPlayer`, `IRoomStore`, and `InMemoryRoomStore`
- In-memory Room Store behavior and concurrency tests
- `RoomCoordinator` Create / Join / Leave / Ready lifecycle semantics
- Per-room mutation serialization and revision/error-result contracts
- Ephemeral CSPRNG `PlayerSessionToken` session store
- Server-generated `InviteCode` registry with collision retry and close invalidation
- Minimal HTTP Create / Join / Leave / Ready bootstrap API
- Public room/player snapshot DTOs without session credentials
- SignalR `RoomHub` at `/hubs/room` with explicit `AttachSession(playerSessionToken)`
- Identity-only in-memory Player Connection Registry with first/last connection accounting
- Shared RoomSnapshot projection and token-free realtime event DTOs
- HTTP Join/Ready/Leave committed-state realtime delivery with room isolation
- `MemberConnectionChanged` delivery for first attach and last disconnect
- `IsConnected` first-attach/last-disconnect lifecycle with same-session reattach
- Disconnect preserves Room membership/readiness; multiple active connections are safe
- Explicit Leave and host close invalidate session tokens and clean group/registry state
- Shared per-room mutation delivery gate covering HTTP and Hub lifecycle ordering

### Host Provided Credential Foundation

- Host-only public AI configuration (`Provider`, `Endpoint`, `Model`, `CredentialPresent`)
- Process-memory `IRoomCredentialStore` with set, replace, read, exists, and remove lifecycle
- Credential cleanup on explicit room close; disconnect does not delete credentials
- Server-side host-only connection test at `POST /api/rooms/{roomId}/ai-config/test`
- HTTPS-only outbound endpoint policy with userinfo, localhost, loopback, private, link-local, unique-local, multicast, and metadata-range rejection
- DNS resolution and resolved-address validation before outbound request
- No automatic redirects, bounded 64 KiB response body, 10-second timeout, and finite sanitized failure codes
- Connection tests use `IHttpClientFactory`, do not mutate canonical room state, and enforce one active test per room

### Multiplayer Phase 1 Lobby MVP

- Vue 3 + Vite + TypeScript client bootstrap under `multiplayer/client`
- Home/Create/Join/Lobby/Ready/Leave/host-close flow using the actual server contracts
- Authenticated room snapshot recovery after page reload through a narrow member-only GET
- `sessionStorage` session identity recovery; no API key is written to browser storage
- SignalR `RoomSnapshot` replacement model with `AttachSession` reattach after reconnect
- Reconnecting/connected/disconnected status UX and `RoomClosed` cleanup back to Home
- Host-only AI provider/model/endpoint configuration and safe connection-test feedback
- API key is held in memory only and cleared after the configuration/test submission

Phase 1 Lobby MVP deliberately does not include gameplay, shared GameState, Scenario, Character,
AI gameplay protocol, database, Redis, matchmaking, or Azure SignalR.

### Multiplayer Phase 2A

- Independent in-memory `MultiplayerGameState` store and `GameCoordinator` separate from `RoomSession`
- Independent Game revision starting at 1 and incrementing only on successful Check mutation
- Server-generated CharacterId with Player → Character ownership validation
- Host-only game initialization with member roster validation and deterministic conflict policy
- Player-safe `GameSnapshot` projection boundary with viewer context and no session credentials or AI credential
- Room-close GameState cleanup; disconnect preserves GameState; active-game join/member-leave mutation is rejected
- JS reference export script and committed 19-case deterministic Check/Dice conformance fixture
- Pure C# CoC Check resolution engine with server-side secure percentile dice generation
- Minimal authenticated `/api/rooms/{roomId}/game/check` API using canonical Character check values
- Minimal LastCheck record, independent game revision mutation, ownership/error/concurrency coverage

Phase 2A deliberately does not include gameplay Vue UI, realtime GameState sync, Scenario progression,
SAN, HP, healing, combat, firearms, AI KP gameplay, persistence, database, Redis, or Phase 3 work.

### Historical: Multiplayer Phase 2B

- Independent `IGameRealtimeNotifier` / SignalR game delivery boundary
- Canonical GameSnapshot broadcast after committed initialize/check mutations
- Viewer-safe per-player projections with other players' check values hidden
- Optional GameSnapshot recovery on `AttachSession` after page refresh/reconnect
- `CheckResolved` semantic event without roll/target/result payload duplication
- Game revision stale-snapshot rejection in the Vue client
- Minimal host game initialization and per-owner Check UI using the actual Phase 2A APIs
- Server LastCheck snapshot rendering, safe HTTP error handling, and RoomClosed game cleanup
- Real WebApplicationFactory + SignalR client integration coverage and two-tab localhost acceptance

Phase 2B deliberately does not include new deterministic rules, SAN, HP, healing, combat, firearms,
Scenario progression, AI KP gameplay, persistence, database, Redis, matchmaking, or Phase 3 work.

Phase 2B's two feature commits were validated and pushed to the dedicated repository `main`.

当前 Bootstrap 已完成：稳定 Single Player 已导入 standalone repository，CI 路径已适配，Context Docs 已固化。

本轮已完成 Multiplayer Phase 2B 的两次 feature commit，且均已通过测试并推送到 dedicated repository `main`。

---

# 8. Phase 2C Deterministic Rule Audit Complete (Phase 3 Deferred)

Phase 2B Realtime GameState + Minimal Check gameplay vertical slice 已完成。后续如继续开发，应先审计并选择下一个 deterministic gameplay rule slice；本轮不启动 Phase 3。

当前明确未实现且留待后续任务：Scenario progression、SAN、HP、healing、combat、firearms、AI KP gameplay、持久化、DB、Redis、matchmaking 与 Azure SignalR。

2026-08-17 Phase 2C audit 已完成：下一条 deterministic vertical slice 选择为 `HP / Damage State`。本轮只新增审计文档，没有修改 production code、Single Player rule code、Multiplayer behavior 或 formal HTML。下一步必须使用单独 implementation prompt，且继续保持 HP slice 不包含 Stabilization、Healing、Combat、Firearms、SAN、Scenario progression 或 Phase 3。

---

# 9. Known Risks

## High

- shared global state；
- late module wrapping / monkey-patch dependency；
- canonical vs secret projection；
- concurrent Room mutations；
- single-process in-memory connection registry；
- per-room mutation gate retention and delivery failure semantics；
- configurable outbound AI endpoint SSRF；
- JS→Server semantic drift。

## Medium / High

- Single character → multiple player characters；
- current Combat assumes one main player character；
- AI Protocol multi-actor evolution；
- reconnect/host lifecycle；
- credential cleanup timing。

## Medium

- Save Schema 8 与 Multiplayer snapshot boundary；
- action batching policy；
- Room command scheduling。

---

# 10. Known Technical Debt

当前 Single Player 中已有但暂不要求立即清理：

- fixed script load order；
- global `state`；
- global helper dependency；
- function wrapping / decoration chain；
- `memory.js` 混合 runtime + UI；
- `check-engine.js` 混合 pure-ish rules 与 DOM/form logic；
- `scenarios/library.js` 同时承载 constants/default config/scenario data；
- `ui.js` 强 DOM coupling；
- Single Player API key persistence 属于 browser-side BYOK model。

这些 technical debt MUST NOT 在 Phase 1 被顺便全量重构。

---

# 11. Dynamic Facts Requiring Re-verification Before Coding

- APP_VERSION；
- Save Schema；
- AI Protocol；
- deterministic test count；
- current `main` commit；
- file tree；
- CI commands；
- dedicated repo 是否已存在；
- installed .NET SDK；
- installed Node/npm；
- required GitHub secrets 是否存在。

---

# 12. Historical Evidence Gaps

本次可检索历史没有足够直接证据说明：

- “之前 Codex 开发结果不满意”的具体失败案例；
- “为什么后来继续由网页版 ChatGPT 开发”的明确单一原因；
- 该切换发生的确切日期/对话标题。

已能确认的是：

- 项目长期在 ChatGPT Project 中积累设计和开发上下文；
- 2026-08-14 已生成专门的 Codex Repository Bootstrap 与 Phase 1 task prompts；
- 当前工作方式明确准备把工程执行逐步交给 Codex，同时用 Project/Docs 固化设计上下文。

若未来找到原对话，应补入 `CONTEXT_MAP.md`，不要反向编造原因。

---

# Historical Phase 2D — HP / Damage State

已完成 JS `src/hp-damage-state.js` → C# conformance fixture、pure `CocHpDamageEngine`、canonical character health state 与 server-internal `GameCoordinator.ApplyDamageAsync`。HP mutation 在 per-room serialization 内 commit 后才生成 viewer-specific SignalR snapshots；没有新增玩家或 Host 的 arbitrary damage HTTP API。

当前 projection policy：角色 owner 可见 `currentHp/maxHp` 与 active condition booleans；非 owner 不接收 HP details、damage history、event key 或 CON roll。reconnect 继续通过现有 GameSnapshot 恢复最新 owner-visible HP。

仍 deferred：Healing、SAN、Combat Opposed/Damage、Firearms、Scenario、AI gameplay、DB、Redis。

# Phase 2E — Health Stabilization

Phase 2E is completed. The JS `hp-damage-state.js` and `health-stabilization.js` semantics are covered by the committed 21-case VM-exported conformance fixture and pure C# `CocHealthStabilizationEngine` tests. Canonical server state now tracks dying episodes, dying checks, stabilization, dead conditions, and treatment history without exposing internal provenance.

`GameCoordinator` provides server-internal dying-round and First Aid transitions under the existing per-room lock. Successful mutations commit one revision before viewer-safe realtime delivery; injected `IDiceRoller` is the fallback for omitted internal CON rolls, while explicit forced rolls remain a test/internal seam. Focused coordinator coverage includes prerequisites, ordinals, treatment/revision history, stale stabilization invalidation, concurrent transitions, and cross-room isolation.

The owner-safe projection exposes HP and only simplified booleans (`stabilized`, `dying`, `dead`, `unconscious`, plus the existing major-wound status). Non-owners receive `Health = null`. SignalR uses the existing `GameSnapshot` event, and reconnect recovers the latest committed owner-safe projection. Vue renders the stabilized state read-only; it adds no health action, dice, API method, or route. Detailed health records, rolls, targets, source IDs, event keys, reason fields, and provenance remain owner/server-internal only for Phase 2E.

# Phase 2G — Combat Damage Read-only Client Summary

The client contract now recognizes nullable `CombatSnapshot.lastDamage` with exactly six server-projected fields: `exchangeId`, owner/target participant IDs, semantic `outcome`, `netDamage`, and `targetDefeated`. `LobbyView` renders those facts together with the existing server-projected current actor, stable participant order, and owner-only Health. It derives no damage, HP, defeat, Armor, turn, or round value.

The client adds no Combat Damage button, input, handler, API method, dice routine, or local damage calculation. The existing monotonic GameSnapshot revision acceptance remains the stale-snapshot guard. Focused client RED recorded the missing summary; focused GREEN passed 8/8. A fresh `npm ci` completed with 0 vulnerabilities (with the existing transitive `glob@10.5.0` deprecation warning), the full client suite passed 23/23, and the production build passed. Full server and Single Player aggregation, publication, and any repository-wide Phase 2G completion claim remain outside this client validation record.

# Phase 2H — Player Combat Intent Protocol

Phase 2H exposes exactly three authenticated player intents: melee attack, respond, and pass. The application coordinator depends only on `IGameCoordinator` and `IInternalCombatResolutionCoordinator`; it has no direct state-store, dice, damage-engine, notifier, Hub, persistence, or AI dependency. It prevalidates from the viewer projection, while every internal transition remains the canonical authority.

At the public protocol boundary, bearer-session and room-membership checks run before media-type or body parsing. Early rejection returns fixed structured JSON codes; dedicated combat invariant failures are logged server-side and return only `combat_consistency_failure` with no revision or internal exception detail. This safety correction is recorded in commit `827cd33c93c07cb39bd5df31dde867db5e26451b` and does not add routes, retries, rollback, dice, mutation, or publication behavior.

NPC defender response selection uses only the typed private policy in the Begin-returned state. Damage selection uses only the exact disposition and revision in the Resolve-returned state. A successful request returns a fresh viewer-specific `GameSnapshot`; it never returns internal state. Human defenders stop after Begin so only the exact owner receives the projected response affordance.

Committed Begin/Resolve/Damage transitions publish once in revision order. Partial commits are retained as canonical and reconnectable; there is no rollback, whole-intent replay, automatic reroll, or application-layer duplicate publication. Disconnect and reconnect do not mutate the Game revision or advance combat.

The Vue client renders and submits only server-projected actions and targets. A stale conflict refreshes once and requires the player to choose again; it never auto-replays the mutation. The client contains no Combat dice, target-legality, opposed-resolution, damage, HP, turn, or round authority.

Post-fix aggregate validation at `827cd33c93c07cb39bd5df31dde867db5e26451b` passed: server `409/409` with 0 failed/skipped and build 0 warnings/errors; client `39/39` across six files and production build; focused aggregate server `30/30`, expanded route/coordinator protocol `63/63`, and focused client `31/31`; format verification; conformance counts `19/10/21/19/48`; Combat Damage double-export SHA `0036133BF2BF1F37CBEF7DC7707832C258DE869870B46C17ADCA748FE905CEE7`; workflow-ordered Single Player regressions `37/37` plus the legacy alias; JavaScript syntax `69/69`; strict UTF-8 across 39 Phase 2H files; and formal HTML double-build SHA `0A635D94CDD7284B35433092C834D92BCAD44961C14E30DBD565AB48B7E14D4D` with one output and no diff. `npm ci` was not repeated because the protocol-fix commit changed no client dependency or lock file and the prior Task 10 immutable clean install remains the applicable install evidence. Credentialed real-API tests were not run and are not required for this gate.

Phase 2I A+B delivery recovery (2026-11-24): candidate validation passed on delivery/phase-2i-ab from 752d599. Server restore/build/full tests/format passed (526/526); focused server 195/195; client 39/39 and build; conformance 19/10/21/19/48; Single Player offline 37/37 plus legacy alias; JavaScript syntax 69/69; Combat Damage exporter and LF-normalized formal HTML hashes matched approved values. The committed baseline spec does not name OppositionCharacterIds; candidate-only side assignment was removed and investigator Kind/Side remain canonical. Exactly three public combat routes remain. Start scope is excluded. Simultaneous last-investigator/last-NPC defeat ends as investigators_defeated after exact damage consumption. Source manifest and all 44 individual hashes match before/after; diff, scope, and strict UTF-8 audits pass. No push/merge was performed; remote delivery awaits parent review. See reports/phase-2i-ab-delivery-recovery.md.

Phase 2J Server-Authoritative Combat Start (2026-12-01, final local delivery gate passed): implemented and independently validated on `delivery/phase-2j` from baseline `a215481ad1effe23a981aff225b00e37d35e3f47`. Public combat routes are now exactly five: the three Phase 2H player intents (`melee-attack`, `respond`, `pass`) plus Host-only `GET /api/rooms/{roomId}/game/combat/encounters` and `POST /api/rooms/{roomId}/game/combat/start`. Fixed confirmed P1–P5 defects: exact canonical checkpoint/projection verification on all unfinished resumes without adopting newer/unrelated states (P1); postcondition-first continuation checkpointing and terminal `ConsistencyFailureTerminal` safe-500 handling without retry/republication (P2); synchronized active leases, compact tombstones for uncertain committed operations in open rooms, closed-room reclamation, fail-closed capacity 256 / 15-minute retention, and stale revision readback (P3); combat-ready default investigator stats in `LobbyView.vue` `initializeGame` paired with default server `CombatLoadout` while keeping legacy incomplete rosters strictly rejected as `invalid_roster` (P4); and preservation of canonical investigator `Kind`/`Side`, no `OppositionCharacterIds`, no PvP, no runtime NPC Pass, and `a215481` simultaneous-defeat/pending-damage invariants (P5). Final parent audit also requires an exact next canonical checkpoint, distinguishes unknown pre/post-commit Start failures, checks request-id conflicts before catalog resolution, and preserves the exact client request on unknown 500/transport failures (only structured `combat_consistency_failure` is terminal). Final local gates: server 568/568 with 0 failures/skips and clean build/format; client 51/51 and build; Single Player 37/37 plus legacy alias; JS 69/69; conformance 19/10/21/19/48; double exporter/HTML SHA matched frozen baselines; 32 strict UTF-8 files and 44-file source manifest verified. See `reports/phase-2j-delivery.md`.

Phase 2K Combat Terminal-State Projection and Lifecycle UI (2026-12-01, candidate implemented on `delivery/phase-2k` from baseline `b59921e2be76ff2b1bea0310c48035342236ea25`; **final local gate passed**): appends optional nullable `EndReason` (camelCase `endReason`) to `CombatSnapshot`, allowlists exact canonical `investigators_defeated` / `opposition_defeated` / `combat_ended_before_resolution` only when inactive, clears `CurrentActorParticipantId`, participant `Current`, and `Pending` on ended sessions for both participants and non-participating Host observers without mutating canon or relaxing privacy, and updates `LobbyView.vue` to render explicit terminal outcomes (with `Combat ended` fallback) while hiding `CURRENT`, `WAITING`, and combat action controls on inactive snapshots. Keeps strictly the existing five public combat routes, Phase 2J Start recovery/retry behavior, and all Single Player assets unchanged. See `reports/phase-2k-delivery.md`.

Phase 3B Shared Scene Progression & Cross-Scene Private Knowledge Retention (2026-12-01, candidate implemented on `delivery/phase-3b` from baseline `29b8a1deb658d82586b7ed0e9fc55697c9cd8d34`; **final integrated local gate passed**): extends canonical `InvestigationState` with an immutable two-node authored graph (`warehouse-office -> loading-bay` via public one-way exit `to-loading-bay`), preserving `search-desk` / `shipping-note` and adding `loading-bay` action `search-crates` (`spotHidden` `hard`, `0` bonus/penalty) with private clue `crate-marking` (`Crate Marking`). Enforces unique `(PlayerId, ActionId)` and one attempt per player per scene (including failure), per-scene `MaxAttempts = 16`, `MaxTotalAttempts = 32`, immutable retention of prior attempts across travel, and persistent room fault-marker blocking of future searches across travel/new revisions. Adds `IInternalInvestigationCoordinator.TravelAsync` on existing partial `GameCoordinator` and `POST /api/rooms/{roomId:guid}/game/investigation/travel` (strict 3-field `{ expectedGameRevision, characterId, exitId }`, 16 KiB bounded sync span parser, bearer/member auth pre-body and inside `RoomMutationDeliveryGate`, zero RNG/check/`LastCheck`/knowledge mutation, single `GameSnapshot` publication without `CheckResolved`, safe 400/409/500/503 recovery). Appends optional trailing `AvailableExits` to viewer-filtered `GameSnapshot.Investigation` (independent of clues/attempts/caps for healthy owners outside combat; non-owner/Host still `null`), aggregates own clues across scenes in commit order, and adds Vue `travelInvestigation` UI with single-GET refresh and no auto-retry. Keeps strictly five `/game/combat/*` routes, legacy `POST /check`, Phase 3A search, Phase 2J/2K UI, and all Single Player assets intact. See `reports/phase-3b-delivery.md`.

Phase 3C and 3D parallel integration (2026-12-01): isolated internal AI completion gateway and strict narrative-only proposal validator integrated with Phase 3B; 805/805 server, 77/77 client, builds/format PASS, Single Player 37/37 plus alias, JS 69/69, deterministic exporter/HTML and protected scope PASS. No runtime AI wiring or provider call. Connection-time endpoint protection, public-only context, scheduling and exact revision revalidation are required before enabling AI KP. See `reports/phase-3bcd-integration.md`.

Phase 3J Simplified Chinese (2026-12-02): local gate passed, default zh-CN UI and narrative instruction; stable protocol IDs, server-owned translated private clue text, optional scene/action display labels. Server 1012/1012, client 118/118, build/format and 8/8 real browser scenarios PASS. Real model output remains unverified. All delivery workspaces moved under E:/trpg/. See reports/phase-3j-zh-cn.md.

Phase 3I browser acceptance (2026-12-02): three isolated Chrome/Playwright contexts against actual local Vue/HTTP/SignalR verified 8 production no-key scenarios and 6 isolated synthetic-provider scenarios. Updated stale banner, clarified public action scope, added disabled Host generation guidance. Both browser retests PASS; server unchanged 1012/1012, client 118/118, build PASS, protected scope and original manifest intact. Real model and long-term persistence remain unverified. See reports/phase-3i-browser-acceptance.md.

Phase 3H runtime integration (2026-12-02): **final local gate passed**. Secure AI transport, authenticated public action batching, explicit Host generation, exact session/room/state/revision/token/configuration/credential revalidation, bounded immutable public narrative history, SignalR invalidation + authorized GET and Vue lobby wired end to end. Server 1012/1012, client 117/117, API/SignalR 5/5, build/format PASS, frozen Single Player 37/37 plus alias, JS 69/69, deterministic exporter/HTML and original 595b manifest PASS. Real provider smoke test and manual multi-browser E2E not executed; in-memory state and narrative-only scope remain. See reports/phase-3h-integration.md.

Phase 3E–3G parallel integration (2026-12-02): isolated public-only AI narrative context, internal bounded batch scheduler, and immutable public history plus standalone Vue panel integrated; server 865/865, client 85/85, builds/format PASS, Single Player 37/37 plus alias, JS 69/69, deterministic exporter/HTML and protected scope PASS. No runtime wiring, real provider call or LobbyView integration. Phase 3H must enforce authenticated canonical GUID identity, request token/revision, secure outbound DNS/IP at connection time, cancellation, bounded concurrency, append/publish-once and reconnect parity before enabling AI narration. See `reports/phase-3efg-integration.md`.

Phase 3A Narrow Server-Authoritative Investigation & Private Clue Discovery (2026-12-01, candidate implemented on `delivery/phase-3a` from baseline `391c11067152bf435b990c99caef2752246bb018`; **final local gate passed**): adds canonical bounded `InvestigationState` owned inside `MultiplayerGameState` (preserved across all 8 existing `GameCoordinator` replacement paths) with one built-in demo scene (`warehouse-office`), one public action (`search-desk` / `Search the desk`, server-owned `spotHidden` `hard` check, zero bonus/penalty), and one server-private clue (`shipping-note`). Enforces one attempt per `PlayerId` per game, max 16 global attempts fail-closed before RNG without eviction, strict ownership (no Host bypass), eligibility/active-combat checks before RNG, single `revision + 1` CAS commit (`500 investigation_consistency_failure` on uncertain RNG-to-commit outcome, without rollback/publication; room-level operational fault marker prevents further investigation rolls until game removal), and single outer-gate `GameSnapshot` publication without `CheckResolved` broadcast (`503 investigation_publication_failed` on post-commit notification failure with GET recovery). Adds `IInternalInvestigationCoordinator` alias on `GameCoordinator`, `POST /api/rooms/{roomId:guid}/game/investigation/search` with 16 KiB bounded strict JSON parsing (rejecting unmapped/duplicate fields), viewer-filtered `GameSnapshot.Investigation` (`null` without owned character even for Host, zero undiscovered clue metadata/null placeholders, active combat hides actions while preserving learned clues), and minimal Vue `searchInvestigation` UI with single-GET refresh and no auto-retry. Keeps legacy `POST /check`, strictly five `/game/combat/*` routes, Phase 2J Start retry, Phase 2K ended UI, and all Single Player assets intact. See `reports/phase-3a-delivery.md`.

Still deferred for Multiplayer: public End/Damage/ResolveDamage/NPC routes, runtime NPC Pass, Host gameplay bypass, PvP, IntentId registry, Firearms/Impaling, weapon switching, movement/range, timeout/forfeit, AI gameplay, Scenario progression, persistence, database, Redis, matchmaking, and Azure SignalR.

## Future Team Status Visibility Policy (Not Implemented)

Future team status visibility must be explicit rather than inferred from HP or a global shared health flag:

- `AlwaysVisible`: a status intentionally visible to every player by product rule.
- `Contextual`: a status visible only when the current scene, interaction, or permission context allows it.
- `Last Known Status`: the last status a player was legitimately told, retained as knowledge rather than live canonical truth.
- `PlayerKnowledgeState`: the per-player record of what status or fact that player has learned, including its scope and freshness.

Location, communication, knowledge propagation, and runtime `PlayerKnowledgeState` are not implemented. This policy is documentation for a future projection/knowledge slice only.
