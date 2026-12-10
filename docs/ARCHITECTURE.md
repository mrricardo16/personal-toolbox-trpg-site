# ARCHITECTURE

## 1. 文档定位

本文件只记录当前已经确定或明确倾向的 Architecture Direction，不重新设计系统。

Implementation Fact 与 Design Direction 必须分开。

---

# 2. Existing Single Player

## 2.1 Current Implementation Facts

截至 2026-08-14，Repository `mrricardo16/personal-toolbox/main` 的 `trpg-dm-assistant/`：

- APP_VERSION：`1.6.10`
- Save Schema：`8`
- AI Protocol：`1.3`
- Deterministic regression baseline：`892 PASS / 0 FAIL`
- Formal release artifact：`outputs/trpg-dm-assistant.html`
- Formal HTML size：`662681 bytes`

源码已按功能拆分，包括 `state.js`、`check-engine.js`、`scenario-engine.js`、`case-integrity.js`、`memory.js`、`ai-protocol.js`、`player-action-guard.js`、`saves.js`、`ui.js`、SAN/HP/Combat/Damage/Firearms 等模块。

### Critical clarification

```text
Single HTML release
≠
Single HTML source
```

正式 HTML 是 build artifact。现有 source 已经是多文件维护。

## 2.2 Current Source Coupling

现有 Single Player 主要依赖：

```text
fixed load order
+
shared global state
+
shared global functions/constants
+
late-file function wrapping / decoration
```

因此：

- rules 在逻辑上可复用；
- 当前 JS files 不能直接视为 clean domain packages；
- Multiplayer migration 应保护行为，不直接复制现有 runtime coupling。

## 2.3 Current Single Player Authority

Single Player 中 Browser 同时承担 UI、Game State、deterministic rules、AI orchestration 与 Save runtime owner。

这是当前稳定 Single Player 的合法实现。

Multiplayer 不继续沿用 Browser canonical authority。

---

# 3. Existing Engine Boundaries

## 3.1 AI Protocol

当前 AI Protocol 1.3 已经实现：

```text
Player Action
  ↓
AI request
  ↓
Structured response
  ↓
Protocol validation
  ↓
Prepare transaction
  ↓
Validate draft
  ↓
Commit
  ↓
revision++
```

关键语义：`protocolVersion`、`requestId`、`baseRevision`、`decision`、`check`、`stateChanges`、`campaignChanges`、`locationEffect`、`nodeProposal`、`endingProposal`、`actionSuggestions`。

Multiplayer MUST 保留：

> AI proposal → validation → transaction commit

Multiplayer MAY 未来升级 payload 支持 multi-actor/shared room，但 Phase 1 不改 AI Protocol。

## 3.2 Save Schema

Save Schema 8 是 Single Player Browser Snapshot Schema。

Multiplayer MUST NOT 直接向 Schema 8 加入：

- Room membership；
- connection state；
- PlayerSessionToken；
- credential；
- server runtime。

未来多人 snapshot SHOULD 独立版本化，例如 `MultiplayerGameSnapshot v1`。具体命名尚未实现。

## 3.3 Existing Rule Assets

高价值稳定资产：

- Scenario Engine；
- Scenario Integrity / Case Integrity；
- Check Engine；
- CoC Resolution；
- Consequence Contract；
- Failure Forward；
- SAN；
- HP / dying / recovery；
- Combat Opposed；
- Damage / Armor；
- Firearms / Impaling；
- Player Action Guard；
- API Response Resilience。

Multiplayer SHOULD 逐步迁移这些规则的语义到 Server，MUST NOT 一次性重写整套 rules。

---

# 4. Multiplayer Target Architecture

`FINAL DECISION`

```text
┌────────────────────────────────┐
│ Multiplayer Client             │
│ Vue 3 + Vite + TypeScript      │
│                                │
│ UI / local UI state            │
│ player input draft             │
│ REST client                    │
│ SignalR client                 │
│ server snapshot rendering      │
└───────────────┬────────────────┘
                │ HTTPS / SignalR
                ▼
┌────────────────────────────────┐
│ ASP.NET Core Server            │
│ REST API                       │
│ RoomHub                        │
│ Room Coordinator               │
│ Room Store                     │
│ Credential Store               │
│ Player Projection              │
│ Future Game Coordinator        │
│ Future Deterministic Rules     │
│ Future AI Gateway              │
└───────────────┬────────────────┘
                │
                ▼
          AI Provider(s)
```

---

# 5. Authority Boundary

## Client owns

Client MAY own：页面/view、tab、modal、animation、form draft、unsent text、connection indicator、session token storage。

Client MUST NOT own canonical：HP、SAN、Dice、Check result、Combat order、Clues、Scenario progress、Room membership authority、AI committed result。

## Server owns

Server MUST own：RoomId、Invite validation、Host identity、PlayerId、membership、ready、Room status/revision、Game canonical state、Character mapping、Scene/Location、Clues/Items、NPC state、Check target/result、RNG、HP/SAN、Combat/Turn/Damage、Scenario progress、validated AI result、projection policy、authorization。

部分 Game fields Phase 1 尚未实现，但 authority target 已确定。

## AI owns

AI owns language-level responsibilities：narrative、NPC dialogue、scene description、natural-language interpretation、structured proposal generation。

AI MUST NOT own canonical state or deterministic mechanics。

## Player owns

Player owns intent、roleplay statement、action choice、character decisions；不拥有最终 result/world truth。

---

# 6. State Layers

## Canonical Game State

Server-owned 可信共享世界：characters、campaign、scenario progression、clues、NPC state、HP/SAN、combat、rule outcomes。

## Room State

RoomId、InviteCode、HostPlayerId、members、ready、max players、status、provider metadata、revision。

## Server Runtime State

active request、action queue、disconnect lease、retry state、raw provider result、hidden diagnostics、pending secret result。

## Credential State

Server-private：`RoomId -> API Credential`。不属于 Room/Game snapshot。

## Player Projection

Server 根据 player identity、revealed information、permissions 生成可发送 snapshot。

## Client UI State

仅影响 presentation，不影响 canonical logic。

---

# 7. Room / SignalR Architecture

推荐：

```text
RoomHub
  ↓
IRoomCoordinator
  ↓
IRoomStore
```

Hub SHOULD thin。SignalR Group 仅做 delivery routing，不作为 Room membership source of truth。

Phase 1 realtime semantics 包括 AttachSession、JoinRoom、SetReady、LeaveRoom、RequestRoomSnapshot，以及 RoomSnapshot、MemberJoined/Left、ConnectionChanged、ReadyChanged、RoomClosed、CommandRejected。

具体 method/event 名称 MAY 调整，语义不变。

Reconnect 必须以 PlayerSessionToken 恢复身份，并重新获取 latest RoomSnapshot；不能只依赖遗漏事件重放。

---

# 8. Credential Architecture

Initial Multiplayer：Host Provided API / BYOK。

Credential MUST：

- 通过 Server request 提交；
- 存在 Server-private memory；
- 与 Room model 分离；
- 不进入 Client response/broadcast/save/log/Git；
- Room 真正结束时删除；
- process restart 清空可接受。

Transient disconnect MUST NOT 立即删除 credential。

---

# 9. AI Provider Boundary

当前方向保持轻量：

```text
AI Gateway / IAiProvider
  ↓
Provider settings
  ↓
Credential reference
```

初始目标支持 DeepSeek + configurable OpenAI-compatible endpoint/model。

每场战役固定生成式 KP provider/model/人格；禁止自动跨模型路由。房主明确迁移时记录配置版本。MUST NOT 预先建立复杂 provider plugin marketplace。

Server 接收自定义 outbound endpoint 时必须处理 SSRF/security boundary。具体 allowlist policy 是 implementation/security decision，当前未最终定稿。

---

# 10. Persistence

Phase 1 的 Memory Only 是历史阶段决策；Phase 5 已交付（`de9fad9`），其 EF Core + SQLite 检查点实现继续完整保留。

`FINAL DIRECTION`（2026-12-07；Phase 6A 技术验收全部通过于 `3563c39`，交付候选待合入/推送）：Phase 6A 正式数据库为 PostgreSQL + pgvector，使用 EF Core/Npgsql。截至 `2026-12-09`（基线 `3563c39`），Phase 6A 全部技术验收项均已通过本地独立 DC 门禁：显式 opt-in 的 PostgreSQL 18.4 检查点持久层（生产依赖保持 `Npgsql 8.0.9`、`Npgsql.EntityFrameworkCore.PostgreSQL 8.0.0`、`Microsoft.EntityFrameworkCore.Sqlite 8.0.10` 不变，严格隔离专用非 `public` Schema）、离线只读无损迁移 CLI（`migrate-checkpoints`）、双库 `pg_dump`/`pg_restore` 与真实浏览器恢复验收（15/15 合成 AI），以及原生 `pgvector 1.0.0`（commit `5ffa949c3f286ec8fe3b37ec4c17dd24d2522afc`，`vector.dll` SHA-256 `F925BD887A3A879E18D59DBE97B816E6922E1888C00C93EEA248A45E4AF8ECD2`）与 `.NET` / EF Core 8 兼容探测（仅测试项目锁定 `Pgvector 0.3.2` / `Pgvector.EntityFrameworkCore 0.2.2`，后端去重 1167/1167、前端 177/177 + 构建通过，详见 `reports/phase-6a-*.md`）。正常 SQLite / PostgreSQL 启动与检查点存储均不依赖 `pgvector`；SQLite 与无持久化默认模式继续保留；本机既有 `5432` 服务保持 `Running` 未受影响，临时隔离集群已清理，尚未迁移真实在线战役，亦未落地 RAG 业务表或嵌入模型。待 Phase 6A 正式合入并推送交付后，下一步启动 Phase 6B 本地检索基础设施。权威状态、checkpoint、事件流水与 RAG 派生索引严格分离；事件/状态提交维持 revision、事务和幂等约束。临时连接和队列可继续保留内存。密钥不得进入存档、索引、日志或客户端。

知识域分为规则、模组、战役记忆；本地 Embedding、中文关键词检索及混合检索按实测选型；原始文档和事件可用于重建索引。检索按 campaign、模组版本及知识权限隔离。不得让 LLM 或 RAG 直接更新权威状态。

不引入 Redis、独立向量数据库或多实例架构作为当前默认方案。

---

# 11. Deployment

## Single Player

继续：`src + build -> outputs/trpg-dm-assistant.html`，保持独立发布和回归。

## 私有 Multiplayer

目标形态（未来 Phase 10 朋友自托管交付）：房主电脑或私有服务器运行模块化单体 ASP.NET Core + SignalR + Vue dist、PostgreSQL/pgvector 和本地 Embedding；生成式 LLM 通过云端 BYOK API，单战役固定模型。Docker Compose 或等效一键启动，持久卷与备份恢复；朋友使用浏览器和受控 HTTPS/私有网络加入。

当前交付边界：已提供本机与受控局域网运行指引（见根目录 `README.md`；**后续新增环境依赖、端口、配置、安装或验证步骤必须同步维护至根目录 `README.md`**），生产级反向代理、TLS/HTTPS 与一键部署包装尚未正式交付，不宣称公网暴露就绪。ChatGPT Sites 不作为 authoritative Multiplayer Server。当前不建设公共平台或多实例集群。

---

# 12. Repository Architecture

后续最新 bootstrap 决策：

1. 当前稳定 source 仍在 `mrricardo16/personal-toolbox/trpg-dm-assistant/`；
2. Phase 1 code 前先隔离到新 private repo：`mrricardo16/personal-toolbox-trpg-site`；
3. 新 repo 初始 root 保留 Single Player 的 `README/src/build/outputs/reports`；
4. 后续新增 `docs/`、`multiplayer/`、dedicated CI；
5. old `personal-toolbox` MUST 保持 untouched。

这条后续决定 SUPERSEDES Architecture Audit 中“Phase 1 stable 后再迁独立 repo”的旧时点。

截至本次 consolidation，新 remote 尚未创建/不可见。

---

# 13. Rule Migration Direction

```text
Existing JS behavior
  ↓
Golden / Conformance Fixture
  ↓
Explicit input/output rule
  ↓
Server implementation
  ↓
Parity verification
```

目标不是复刻 global/monkey-patch 结构，而是保留规则语义。

---

# 14. Explicit Non-Goals

Phase 5 已交付（`de9fad9`）；Phase 6A 全部技术验收项已在基线 `3563c39` 全部通过（PASS），当前处于交付候选待合入/推送状态（尚未推送至远程仓库），在 Phase 6A 正式交付完成前不提前启动 Phase 6B/6C（本地 RAG / Embedding / 知识库）。当前产品聚焦固定朋友群体自托管，不默认引入 Redis、Azure SignalR、Kubernetes、Accounts、OAuth、Matchmaking、Billing、Cloud Save、真人 KP、社区或全量重写 Single Player。

## HP / Damage Migration Boundary

`CocHpDamageEngine` is a pure deterministic C# rule component fed by canonical positive damage and a server-side CON roll. `GameCoordinator.ApplyDamageAsync` is server-internal only, serializes per room, commits canonical state and revision before calling realtime delivery. `GameProjection` exposes health only to the character owner; browser clients render projection fields and contain no HP rule or mutation command.

## Phase 2E Health Stabilization Boundary

`CocHealthStabilizationEngine` is the server-side deterministic implementation of the JS dying-round and First Aid semantics, covered by the committed VM-exported conformance fixture. Canonical `CharacterHealthState` owns the dying episode, checks, stabilization, dead condition, treatment history, and damage invalidation. `GameCoordinator` exposes only server-internal stabilization transitions; both use the existing per-room lock, commit one revision, and publish the existing viewer-safe `GameSnapshot` only after commit. An omitted internal CON roll uses the injected `IDiceRoller` fallback; commands do not accept public rolls.

The owner projection adds only the simplified `stabilized` boolean alongside the existing HP/status booleans. Non-owners receive `Health = null`. Dying checks, treatment records, raw rolls/targets, source IDs, event keys, reason fields, and other provenance are never serialized or broadcast. Reconnect uses the existing `GameSnapshot` recovery path, and Vue renders the stabilized field read-only without health actions, API methods, or routes.

## Phase 2G Combat Damage Projection Boundary

`CombatSnapshot.LastDamage` is a nullable, viewer-safe server projection. Its corresponding client `CombatDamageSnapshot` contains only exchange identity, owner/target participant identities, semantic outcome, net damage, and defeated state. It does not expose raw dice, damage profile, weapon, Armor, HP before/after, opponent vitality, internal disposition/result state, histories, source, or provenance.

The Vue client treats this snapshot as display-only: it renders semantic labels using the existing projected participant list and retains the established monotonic GameSnapshot revision acceptance. The browser performs no Combat Damage calculation or mutation and adds no Combat Damage route, API method, action control, input, or handler. Existing own-only Health projection remains the sole HP display boundary.

## Phase 2H Player Combat Intent Boundary

The public Multiplayer Combat surface contains exactly three authenticated `POST` intents: melee attack, respond, and pass. There is no public Start, End, Damage, ResolveDamage, NPC actor/pass, firearm, or weapon-authority route. Player identity comes from the bearer session and cannot be supplied by the request body; Host identity grants no gameplay superuser capability.

Each public intent authenticates the bearer session and verifies room membership before validating the JSON media type or reading the request body. Early failures use fixed structured JSON codes. Dedicated coordinator/state/commit invariant exceptions remain inside the single outer room mutation gate, are logged server-side, and map to a fixed 500 `combat_consistency_failure` response without revision, exception text, stack, or internal type; returned consistency failures use the same non-retryable boundary. Generic exceptions are not broadly swallowed.

`PlayerCombatIntentCoordinator` is a thin application coordinator with exactly two dependencies: `IGameCoordinator` for viewer-specific projections and `IInternalCombatResolutionCoordinator` for canonical transitions. It does not read `IGameStateStore`, roll dice, calculate legality/damage/turn order, publish realtime events, or access persistence/AI services.

The orchestration boundary is:

```text
viewer projection prevalidation
→ canonical Begin / Resolve / Damage / Pass revalidation and commit
→ transition-owned ordered viewer-safe publication
→ fresh viewer-specific projection returned to HTTP
```

NPC defender policy is typed, snapshotted, server-private, and consumed only from `BeginOpposedExchangeResult.State`. Pending damage is selected only from the exact `ResolvePendingExchangeResult.State` disposition and returned revision. A human defender commits Begin only and receives the exact projected response affordance only as that defender's owner.

Each committed internal transition is independently canonical. If a later transition fails, earlier commits remain reconnectable and are not rolled back or replayed as one intent. Post-RNG invariant failures are non-retryable; stale requests cannot duplicate mutation, dice, exchange IDs, revisions, or publication. Disconnect and reconnect do not resolve/pass/advance/damage and do not change Game revision.

The Vue client owns only selection and submission UI. Action availability, eligible targets, and response choices come from `CombatViewerActionsSnapshot`; the client does not implement dice, target legality, defender ownership, opposed resolution, damage/HP mutation, or turn/round advancement. Stale conflicts refresh authoritative state once without automatic replay.

### Future Team Status Visibility Policy (Documentation Only)

Future team status visibility is classified as:

- `AlwaysVisible`: intentionally visible to every player by product rule.
- `Contextual`: visible only under the current scene, interaction, or permission context.
- `Last Known Status`: the last status legitimately disclosed to a player, retained as knowledge rather than live canonical truth.
- `PlayerKnowledgeState`: per-player knowledge of disclosed status/facts, scope, and freshness.

Location, Communication, knowledge propagation, and runtime `PlayerKnowledgeState` are not implemented. This policy does not authorize a new route, action, or client-owned canonical state.
