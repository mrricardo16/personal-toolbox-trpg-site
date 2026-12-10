# HANDOFF

## Current Goal

固定朋友群体自托管多人 AI KP 长线跑团。现有 Single Player 和服务端权威规则保留。Phase 5 已完成交付（`de9fad9`），**Phase 6A 全部技术验收项已在基线 `3563c39` 全部通过（PASS）**，当前处于交付候选待合入与推送阶段（尚未推送至远程仓库）；待 Phase 6A 正式交付（评审/合入/推送）完成后，下一步进入 [MULTIPLAYER_PLAN.md](MULTIPLAYER_PLAN.md) 的 **Phase 6B**（本地检索基础设施），并依次开展 Phase 6C 知识库、长期记忆、AI KP Agent、规则体验和未来朋友自托管交付。社区、真人 KP 和平台功能继续暂缓。

## Latest delivery checkpoint (Phase 6A technical acceptance PASS at 3563c39; delivery candidate pending integration/push)

- **Phase 5 已交付**：基线 `de9fad9`（此前 2026-12-07 的 5A `e1752e7` / 5B `3346fcd` 及后续 5C 验收已汇入交付基线；真实外部 LLM 质量与长程压测仍列为显式后续补齐项）。
- **Phase 6A 全部技术验收已本地通过（基线 `3563c39`，`2026-12-09`）**：
  - Phase 6A-1 PostgreSQL 18.4 检查点兼容持久层（`207cb91`，`reports/phase-6a-1-postgresql-acceptance.md`）；
  - SQLite → PostgreSQL 离线只读无损迁移 CLI（`17fa71f`，`reports/phase-6a-migration-acceptance.md`）；
  - 真实浏览器迁移与双库 `pg_dump`/`pg_restore` 恢复验收（`82eef76`，`reports/phase-6a-browser-backup-acceptance.md`，**15/15** 断言通过，使用确定性合成 AI 网关，非真实大模型，零未捕获页面错误）；
  - `pgvector 1.0.0` 与 `.NET` / EF Core 8 测试侧兼容探测（`3563c39`，`reports/phase-6a-pgvector-acceptance.md`，`2026-12-09` 独立 DC 门禁 PID `49080` exit `0` 耗时 `152.95s`）：`restore`/`build`/`format` 全通过；离线后端 **`1146` 通过 / `21` 真实库跳过**；隔离真实持久层 **`80/80` 通过 / `0` 跳过**（含 `17` 项 PG 检查点/迁移 + `4` 项真实向量探测）；**后端去重 `1167/1167` 通过**；新增 `18` 项向量用例（`14` 连接串护栏 + `4` 真实探测：PG 18.4 `pgvector 1.0.0` `CREATE EXTENSION` 成功、同向量余弦距离精确 `0`、`4`/`1024` 维往返、精确余弦排序、EF Core 8 映射与 `<=>` 翻译、HNSW 实际索引扫描）；官方源码 commit `5ffa949c3f286ec8fe3b37ec4c17dd24d2522afc`，原生 `vector.dll` SHA-256 `F925BD887A3A879E18D59DBE97B816E6922E1888C00C93EEA248A45E4AF8ECD2`；仅测试项目锁定 `Pgvector 0.3.2` / `Pgvector.EntityFrameworkCore 0.2.2`，生产依赖与正常 SQLite/PG 启动零改动。
  - 联机前端独立门禁（PID `11408` exit `0`）：**`177/177`** Vitest 单测通过 + 生产构建通过。
  - 保持 SQLite 可用；本机既有 `5432` PostgreSQL 服务全程保持 `Running` 且未受影响，临时隔离集群已停止清理；尚未迁移任何真实在线战役，亦未落地任何 RAG 业务表或嵌入模型；不宣称已具备生产级公网部署能力。
- **交付与下一阶段边界**：当前分支/提交仅为 **Phase 6A 交付候选，待父级独立评审、合入并推送远端（尚未推送至远程仓库）**；正式交付完成后进入 **Phase 6B**（本地检索基础设施）。**后续强制规则**：任何新增环境依赖、监听端口、配置项/环境变量、安装步骤或门控验证命令，必须同步维护更新根目录 `README.md`。
- 每次施工前重新核实当前分支、提交及测试报告；不得将历史 Phase 2H 记录作为当前施工指令。新路线及 ADR-026/027 优先于以下历史记录。

---

## Historical Phase (2H baseline)

Current verified phase (2026-09-09): Phase 2H Player Combat Intent Protocol implementation and post-fix aggregate validation complete at `827cd33c93c07cb39bd5df31dde867db5e26451b`.

Completed:

- ASP.NET Core server skeleton and `/health` integration test
- `RoomSession`, `RoomPlayer`, `IRoomStore`, and `InMemoryRoomStore`
- Room Store create/get, unknown, remove, duplicate, isolation, existence, and concurrency tests
- `RoomCoordinator` Create / Join / Leave / Ready lifecycle semantics
- Per-room mutation serialization and revision/error-result contracts
- Ephemeral CSPRNG `PlayerSessionToken` session store
- Server-generated `InviteCode` registry with collision retry and close invalidation
- Minimal HTTP Create / Join / Leave / Ready bootstrap API
- Public room/player snapshot DTOs without session credentials
- SignalR `RoomHub` mapped at `/hubs/room` with explicit `AttachSession(playerSessionToken)`
- Identity-only in-memory Player Connection Registry with first/last active connection accounting
- Token-free RoomSnapshot/event projection and room-group delivery
- HTTP Join/Ready/Leave realtime delivery after canonical Coordinator commits
- First attach/last disconnect `IsConnected` lifecycle and `MemberConnectionChanged`
- Membership/readiness preservation across disconnect and same-session reattach
- Explicit Leave/host close token invalidation and group/registry cleanup
- Shared per-room mutation gate for HTTP and Hub lifecycle ordering
- Host-only public AI configuration with DeepSeek and OpenAI-compatible provider values
- In-memory server-private credential lifecycle: set, replace, read, exists, remove
- Credential cleanup on explicit host room close; ordinary leave and disconnect preserve it
- Server-side host-only API connection test without GameState or Room revision mutation
- HTTPS-only outbound endpoint policy with localhost, loopback, private, link-local, unique-local, multicast, and metadata-range rejection
- DNS resolution and resolved-address validation before outbound request
- Disabled automatic redirects, 64 KiB response bound, 10-second timeout, and sanitized result codes
- Per-room connection-test concurrency guard and fake resolver/fake handler coverage
- Vue 3 + Vite + TypeScript Lobby client with Home/Create/Join/Lobby/Ready/Leave flows
- Authenticated member-only room snapshot recovery after page reload
- SignalR snapshot replacement, reconnect reattach, connection status UX, and RoomClosed cleanup
- Host-only AI configuration and safe connection-test UI; API key remains memory-only and clears after submit
- Independent in-memory MultiplayerGameState store/coordinator separate from RoomSession
- Independent Game revision, Player → Character ownership, host initialization, and player-safe projection
- Room-close cleanup with disconnect preservation and active-game roster mutation guard
- JS reference export plus committed 19-case deterministic Check/Dice conformance fixture
- Pure C# CoC Check engine, server-side secure percentile dice, canonical target lookup, LastCheck mutation, and minimal authenticated Check API
- Independent game realtime notifier and SignalR `GameSnapshot` / `CheckResolved` delivery
- Canonical-after-commit GameSnapshot broadcast with viewer-safe per-player check-value projection
- Attach/reconnect GameSnapshot recovery and Game revision stale-snapshot rejection in Vue
- Minimal host initialization and owner-only Check controls using the actual Phase 2A contracts
- Real SignalR integration tests and two-tab localhost acceptance for both player directions and RoomClosed cleanup

Historical Phase 2B Realtime GameState + Minimal Check gameplay vertical slice is complete. Reconnect expiry/grace timers remain a future decision.

```text
Single Player v1.6.10        ✅ stable
Architecture Audit          ✅ complete
Context Consolidation       ✅ this package
Dedicated Repo Bootstrap    ✅ complete
Multiplayer Phase 1         ✅ Lobby MVP complete
Historical Phase 2B         ✅ Realtime GameState + Minimal Check client complete
Multiplayer Phase 2E        ✅ Health Stabilization complete
Multiplayer Phase 2G        ✅ Combat Damage projection boundary complete
Multiplayer Phase 2H        ✅ Player Combat Intent Protocol complete
```

---

## Current Verified Baseline

Source：

```text
mrricardo16/personal-toolbox/trpg-dm-assistant
main
```

Verified 2026-08-14：

- APP_VERSION `1.6.10`
- Save Schema `8`
- AI Protocol `1.3`
- deterministic regression `892 PASS / 0 FAIL`
- formal output `outputs/trpg-dm-assistant.html`
- output size `662681 bytes`

Dedicated target：

```text
mrricardo16/personal-toolbox-trpg-site
```

Dedicated Repository Bootstrap is complete. This repository is the primary development repository. `mrricardo16/personal-toolbox` remains a read-only legacy/stable source. The two Credential Foundation feature commits are now the current dedicated `main` history after remote verification.

## Real API Secret Configuration

**NEEDS MANUAL SECRET CONFIGURATION:** target repository secret `DS_KEY` is not configured. The manual Real API workflow remains protected by its existing secret reference and was not run locally.

---

## Current Architecture

### Single Player

```text
modular JS source
→ build-single-html
→ one standalone HTML
```

保持不重写。

### Multiplayer

```text
Vue 3 + Vite + TypeScript
          ↓
ASP.NET Core + SignalR
          ↓
Server Authoritative
```

Phase 1 Memory Only 为历史初始阶段决策；当前服务端默认无持久化，并已支持显式启用 SQLite 或 PostgreSQL 18.4 检查点持久化（详见根目录 `README.md` 与 `multiplayer/docs/phase6a-*.md`）。

---

## Stable Assets

不要破坏：

- existing JS source/build；
- Scenario Engine；
- AI Protocol semantics；
- Save Schema 8 compatibility；
- Player Action Guard；
- Scenario Integrity；
- API resilience；
- Check/SAN/HP/Combat/Damage/Firearms rules；
- existing CI；
- 892 deterministic baseline。

---

## Non-negotiable Principles

1. AI 负责叙事，程序负责规则。
2. AI proposal → validation → commit。
3. Player input = intent, not world fact。
4. BLOCK UNSAFE STATE, NOT PLAYER ACTION。
5. Multiplayer Server Authoritative。
6. Client 不拥有 canonical game state。
7. Credential 不属于 Game State。
8. Secret data 不广播。
9. Disconnect ≠ Leave。
10. Preserve verified behavior。
11. Existing tests MUST remain。
12. Future ≠ Current Task。

---

## Do Not Do

不要：

- 改 old `personal-toolbox`；
- 全量 Vue rewrite；
- 一次迁所有 rules；
- Phase 1 加 DB/Redis；
- 每玩家单独 AI；
- Browser 做 Multiplayer canonical owner；
- 把 key 写入 Room DTO/save/log；
- 一次实现完整 Phase 1；
- 为了新 tests 删除旧 tests；
- 自动开始 matchmaking/accounts/billing。

---

## Historical Task (Phase 2 records; not current dispatch)

Phase 3B Shared Scene Progression & Cross-Scene Private Knowledge Retention (2026-12-01, candidate implemented on `delivery/phase-3b` from baseline `29b8a1deb658d82586b7ed0e9fc55697c9cd8d34`; **final integrated local gate passed**): extends canonical `InvestigationState` with an immutable two-node authored graph (`warehouse-office -> loading-bay` via public one-way exit `to-loading-bay`), preserving `search-desk` / `shipping-note` and adding `loading-bay` action `search-crates` (`spotHidden` `hard`, `0` bonus/penalty) with private clue `crate-marking` (`Crate Marking`). Retains all prior attempts across travel with unique `(PlayerId, ActionId)` / one attempt per player per scene, per-scene cap `16`, total cap `32`, and persistent room fault-marker blocking of future searches across travel/new revisions. Adds `IInternalInvestigationCoordinator.TravelAsync`, `POST /api/rooms/{roomId:guid}/game/investigation/travel` (strict 3-field `{ expectedGameRevision, characterId, exitId }`, 16 KiB bounded sync span parser, pre-body and inside-gate bearer/member auth, zero RNG/`LastCheck`/knowledge mutation, single `GameSnapshot` publication without `CheckResolved`, safe 400/409/500/503 recovery), optional trailing `AvailableExits` on viewer-filtered `InvestigationSnapshot`, cross-scene commit-ordered own clue aggregation, and Vue `travelInvestigation` UI with single-GET refresh and no auto-retry. Keeps strictly five `/game/combat/*` routes, legacy `POST /check`, Phase 3A search, Phase 2J/2K UI, and frozen Single Player assets untouched. Integrated local gate passed: server 805/805, client 77/77, both builds, format, and protected asset verification. See `reports/phase-3b-delivery.md`.

Phase 3C and 3D parallel integration (2026-12-01): isolated internal AI completion gateway and strict narrative-only proposal validator integrated with Phase 3B; 805/805 server, 77/77 client, builds/format PASS, Single Player 37/37 plus alias, JS 69/69, deterministic exporter/HTML and protected scope PASS. No runtime AI wiring or provider call. Connection-time endpoint protection, public-only context, scheduling and exact revision revalidation are required before enabling AI KP. See `reports/phase-3bcd-integration.md`.

Phase 3J Simplified Chinese (2026-12-02): local gate passed, default zh-CN UI and narrative instruction; stable protocol IDs, server-owned translated private clue text, optional scene/action display labels. Server 1012/1012, client 118/118, build/format and 8/8 real browser scenarios PASS. Real model output remains unverified. All delivery workspaces moved under E:/trpg/. See reports/phase-3j-zh-cn.md.

Phase 3I browser acceptance (2026-12-02): three isolated Chrome/Playwright contexts against actual local Vue/HTTP/SignalR verified 8 production no-key scenarios and 6 isolated synthetic-provider scenarios. Updated stale banner, clarified public action scope, added disabled Host generation guidance. Both browser retests PASS; server unchanged 1012/1012, client 118/118, build PASS, protected scope and original manifest intact. Real model and long-term persistence remain unverified. See reports/phase-3i-browser-acceptance.md.

Phase 3H runtime integration (2026-12-02): **final local gate passed**. Secure AI transport, authenticated public action batching, explicit Host generation, exact session/room/state/revision/token/configuration/credential revalidation, bounded immutable public narrative history, SignalR invalidation + authorized GET and Vue lobby wired end to end. Server 1012/1012, client 117/117, API/SignalR 5/5, build/format PASS, frozen Single Player 37/37 plus alias, JS 69/69, deterministic exporter/HTML and original 595b manifest PASS. Real provider smoke test and manual multi-browser E2E not executed; in-memory state and narrative-only scope remain. See reports/phase-3h-integration.md.

Phase 3E–3G parallel integration (2026-12-02): isolated public-only AI narrative context, internal bounded batch scheduler, and immutable public history plus standalone Vue panel integrated; server 865/865, client 85/85, builds/format PASS, Single Player 37/37 plus alias, JS 69/69, deterministic exporter/HTML and protected scope PASS. No runtime wiring, real provider call or LobbyView integration. Phase 3H must enforce authenticated canonical GUID identity, request token/revision, secure outbound DNS/IP at connection time, cancellation, bounded concurrency, append/publish-once and reconnect parity before enabling AI narration. See `reports/phase-3efg-integration.md`.

Phase 3A Narrow Server-Authoritative Investigation & Private Clue Discovery (2026-12-01, candidate implemented on `delivery/phase-3a` from baseline `391c11067152bf435b990c99caef2752246bb018`; **final local gate passed**): implements pre-AI server-authoritative investigation vertical slice inside `MultiplayerGameState.Investigation` with fixed demo scene `warehouse-office`, action `search-desk` (`Search the desk`, server-owned `spotHidden` `hard` check), and server-private clue `shipping-note`. Uses `IInternalInvestigationCoordinator` on existing singleton `GameCoordinator` (same lock/store), preserves `Investigation` across all 8 existing `GameCoordinator` replacement paths, exposes `POST /api/rooms/{roomId:guid}/game/investigation/search` with strict 16 KiB bounded JSON parsing, enforces one attempt per `PlayerId` and 16-attempt global cap before RNG, publishes viewer-filtered `GameSnapshot.Investigation` once without `CheckResolved` broadcast, and adds minimal Vue `searchInvestigation` UI with single-GET refresh on stale/transport/5xx failures and no auto-retry. Legacy `/check`, strictly five `/game/combat/*` routes, Phase 2J/2K behavior, and frozen Single Player assets remain untouched. Independent final verification: server 594/594, client 69/69, builds and format PASS, Single Player 37/37 plus alias, JS 69/69, deterministic exporter and formal HTML unchanged. C# 12 synchronous parser, existing room constructor fixture, partial coordinator separation and fail-closed uncertain commit guard verified. See `reports/phase-3a-delivery.md`.

Phase 2K Combat Terminal-State Projection and Lifecycle UI (2026-12-01, candidate implemented on `delivery/phase-2k` from baseline `b59921e2be76ff2b1bea0310c48035342236ea25`; **final local gate passed**): candidate code, direct projection tests, extended real SignalR terminal parity tests, Vue lifecycle UI tests, spec/plan, and delivery report are authored in `delivery/phase-2k`. Adds read-only allowlisted `CombatSnapshot.EndReason` (`endReason`) for inactive combat only, clears ended `CurrentActorParticipantId` / participant `Current` / `Pending` across participant and non-participating Host observer projections, and renders explicit terminal outcomes with safe `Combat ended` fallback in `LobbyView.vue` while suppressing inactive combat actions. No new public route, mutation, rule, dice, persistence, or Single Player change was introduced. Independent local gates: server 581/581, client 59/59, builds and format PASS, Single Player 37/37 plus alias, JS 69/69, double exporter and formal HTML unchanged; protected assets and source manifest verified. See `reports/phase-2k-delivery.md`.

Phase 2J Server-Authoritative Combat Start (2026-12-01, final local delivery gate passed): candidate code, regression tests, spec/plan, and delivery report are implemented and independently validated on `delivery/phase-2j` from baseline `a215481ad1effe23a981aff225b00e37d35e3f47`. Exposes exactly five public combat routes (`melee-attack`, `respond`, `pass`, Host-only `GET encounters`, and Host-only `POST start`), resolves P1–P5 defects, provides a combat-ready `LobbyView.vue` initialization path, and preserves all Phase 2I A+B invariants and Single Player assets. Final parent audit additionally hardened exact next-state checkpoints, unknown Start commit outcomes, fingerprint precedence, and uncertain client retries. All local gates passed: server 568/568, client 51/51, build/format, Single Player 37/37 + alias, JS 69/69, conformance 19/10/21/19/48, double exporter/formal HTML, protected assets and source manifest. Next phase requires a new scoped design; no deferred feature is implicitly authorized. See `reports/phase-2j-delivery.md`.

Phase 2I A+B recovery (2026-11-24): candidate gates passed—server 526/526 and format, client 39/39/build, conformance 19/10/21/19/48, offline 37/37 plus alias, JS 69/69, approved exporter/formal HTML hashes, UTF-8 and scope. The earlier NuGet path1 failure did not reproduce; normal restore passed. The committed baseline spec has no OppositionCharacterIds property, and the candidate side-assignment seam was removed. Exactly three public combat routes remain; Combat Start is excluded. Simultaneous last-investigator/last-NPC defeat ends as investigators_defeated after exact damage consumption. The 44-file source manifest matches before/after; final diff, scope, and strict UTF-8 audits pass. No push or merge was performed; parent review is next. See reports/phase-2i-ab-delivery-recovery.md.

历史记录：Phase 2B 已完成 MultiplayerGameState realtime synchronization、Attach/reconnect recovery、viewer-safe GameSnapshot、CheckResolved semantic delivery，以及最小 Vue Check gameplay client。Phase 2A 的 deterministic Check/Dice contract 继续作为服务端权威规则来源。

本轮 Phase 2C audit 已完成并停止：下一条 deterministic gameplay slice 选择为 `HP / Damage State`；runner-up 为 `SAN Loss Resolution + SAN Loss Window`，因 scenario lifecycle 与 projection pressure 暂缓。下一步必须使用独立 implementation prompt。SAN、Stabilization、Healing、Combat、Firearms、Scenario/GameState migration、AI gameplay、Multiplayer AI Protocol、持久化 credential、DB、Redis、matchmaking 与 Azure SignalR 仍明确留待后续任务。

本轮只新增 `docs/PHASE2_RULE_SLICE_AUDIT.md` 及同步更新 current state/handoff；没有修改 production code、Single Player rule code、Multiplayer behavior 或 formal HTML。

历史记录：Phase 2D 已完成 HP/Damage C# conformance、canonical HP state、internal server damage mutation、owner-safe HP projection、realtime/reconnect snapshot recovery 和 read-only Vue HP display。没有 public damage endpoint，Host 不获得任意 HP 修改权限。

Phase 2E 已完成：JS-to-C# stabilization conformance、canonical dying episode/treatment state、internal coordinator dying-round/First Aid transitions、owner-safe stabilized projection/privacy、existing GameSnapshot realtime/reconnect coverage、read-only Vue stabilized display，以及 omitted internal CON roll 的 injected `IDiceRoller` fallback correction。详细 health records remains owner/server-internal only；non-owner receives `Health = null`，且没有新增 health action API 或 route。

Phase 2G 已由 Phase 2H aggregate gate 覆盖：`CombatSnapshot.lastDamage` 仍只接收 server projection 的六个安全字段。Lobby 只显示该摘要、现有 current actor/order 与已有 own Health，不推导 HP、伤害、Armor、defeat、turn 或 round。

Phase 2H 已完成：公开 Combat 路由严格为 melee attack、respond、pass 三条。玩家身份只来自 bearer session；Host 无 NPC gameplay bypass。`PlayerCombatIntentCoordinator` 只依赖 `IGameCoordinator` 与 `IInternalCombatResolutionCoordinator`，从 viewer projection 做安全预检，并把 canonical Begin/Resolve/Damage/Pass transition 作为最终权威。NPC policy 保持 server-private；最终成功响应是 fresh viewer-specific projection。

最终协议修复 `827cd33c93c07cb39bd5df31dde867db5e26451b` 保证三条 route 都先校验 bearer session 与 room membership，再检查 JSON media type/解析 body。早期拒绝只返回固定结构化 `code`；专用 combat invariant 只向客户端返回无 revision、无异常细节的 `combat_consistency_failure`，服务端仍保留错误日志。该修复没有新增 route、retry、rollback、dice、state transition 或 publication。

Task 8 delivery evidence confirms committed revision-ordered SignalR snapshots, viewer privacy, canonical partial-commit recovery, no whole-intent replay/reroll, and disconnect/reconnect revision neutrality. Vue 仅消费 projected actions/targets；stale 409 只刷新一次并要求重新选择，不自动重放 intent。

`827cd33c93c07cb39bd5df31dde867db5e26451b` post-fix aggregate gates：server `409/409`（0 failed/skipped，build 0 warnings/errors）、client `39/39` + build、focused server `30/30`、expanded protocol `63/63`、focused client `31/31`、format PASS、conformance `19/10/21/19/48`、Combat Damage double-export SHA `0036133BF2BF1F37CBEF7DC7707832C258DE869870B46C17ADCA748FE905CEE7`、Single Player authoritative `37/37` + legacy alias、JS syntax `69/69`、39 个 Phase 2H 文件 strict UTF-8 PASS、formal double-build SHA `0A635D94CDD7284B35433092C834D92BCAD44961C14E30DBD565AB48B7E14D4D` 且 inventory/diff 不变。协议修复未改 client dependency/lock file，因此本轮未重复 `npm ci`，沿用此前 Task 10 immutable clean install 证据；real API credentialed scripts 未运行且本阶段不要求。

下一步需待负责人完成 Phase 2J 构建与测试门禁验收。仍 deferred：public End/Damage/ResolveDamage/NPC routes、runtime NPC Pass、PvP、IntentId registry、Firearms/Impaling、weapon switching、movement/range、timeout/forfeit、AI gameplay、Scenario、persistence、DB、Redis、matchmaking 与 Azure SignalR。

未来 Team Status Visibility 只保留 policy 定义：`AlwaysVisible`（产品规则明确对所有玩家可见）、`Contextual`（按场景/交互/权限可见）、`Last Known Status`（玩家曾合法获知的最后状态，不等同于 live canonical truth）、`PlayerKnowledgeState`（按玩家记录已获知状态、范围与新鲜度）。Location、Communication、knowledge propagation 与 runtime `PlayerKnowledgeState` 尚未实现。

---

## Files To Read

首次接手：

1. `docs/HANDOFF.md`
2. `docs/CURRENT_STATE.md`
3. `docs/DESIGN_PRINCIPLES.md`
4. `docs/ARCHITECTURE.md`
5. `docs/MULTIPLAYER_PLAN.md`
6. `docs/DECISION_LOG.md`
7. `docs/REJECTED_IDEAS.md`
8. `docs/PRODUCT_VISION.md`
9. `docs/CONTEXT_MAP.md`
10. `KEYWORDS.md`

再读取 current Repository README/code/CI。

---

## Tests To Run

在 legacy/current baseline 上，以 Repository CI 为准。

当前 CI 包含：

- JS regression scripts；
- JS syntax checks；
- build-single-html；
- verify-single-html；
- deterministic double build；
- output diff check。

新 repo 建立后：

- existing Single Player tests 继续；
- Phase 1 增加 `dotnet build` / `dotnet test`；
- Vue Client 出现后增加 client build/tests。

---

## Questions Requiring User Decision / Future Validation

- reconnect grace period；
- custom OpenAI-compatible endpoint policy；
- Room idle expiry；
- duplicate nickname policy；
- Multiplayer snapshot schema name/version；
- action batching timing；
- future Sites frontend role；
- PostgreSQL 已选定 Phase 6A；Redis 不纳入当前路线；
- matchmaking/accounts/platform billing 暂缓，不属于当前产品交付。

---

## Historical Evidence Gap

目前没有足够可检索原始对话证据说明：

- 之前 Codex 具体哪一次实现为何不满意；
- 为什么明确转回网页版 ChatGPT 的具体原因。

不要自行编造。未来找到原对话后再补 `CONTEXT_MAP`。
