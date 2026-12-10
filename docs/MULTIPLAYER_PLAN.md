# MULTIPLAYER_PLAN

## 1. 总原则

Multiplayer 采用 Progressive Migration。

```text
Stable Single Player
  ├─ continues independently
  └─ provides proven behavior/reference

Dedicated Multiplayer
  ├─ Vue Client
  └─ ASP.NET Core + SignalR Server
```

Multiplayer MUST NOT 通过全量重写 Single Player 来开始。

---

# 2. Pre-Phase — Repository Bootstrap

这是后续最新工作流决定，位于 Phase 1 之前。

目标：`mrricardo16/personal-toolbox-trpg-site`

任务只做：

- isolated workspace；
- clone/verify legacy source；
- import stable Single Player to new repo root；
- preserve build/tests/output；
- create authoritative docs；
- adapt CI；
- create private remote；
- verify clean baseline。

MUST NOT：

- 修改 old `personal-toolbox`；
- 开始 broad Vue/.NET rewrite；
- 实现 Room/gameplay；
- copy secret values。

---

# 3. Phase 1 — Multiplayer Foundation

## 3.1 Goal

证明：

> Room lifecycle + player identity + realtime synchronization + Host credential boundary 可以稳定工作。

Phase 1 不是 TRPG gameplay migration。

## 3.2 Server Foundation

目标能力：

- ASP.NET Core server skeleton；
- DI；
- test project；
- `IRoomStore`；
- `InMemoryRoomStore`；
- minimal `RoomSession`；
- `RoomPlayer`；
- `RoomSnapshot`；
- Room coordinator/service；
- SignalR RoomHub；
- server-side authorization boundary。

## 3.3 Room Lifecycle

包括：

- Create Room；
- Join Room；
- Leave Room；
- Host Close/End Room；
- max players；
- Ready；
- member connected/disconnected state；
- room status；
- room revision。

第一版保持简单，不建立复杂多状态 state machine。

## 3.4 Player Identity

必须有：

```text
PlayerId
PlayerSessionToken
```

InviteCode 只表示进入 Room 的许可，不是 identity token。

Session token 用于玩家身份与 reconnect，可存在 Client `sessionStorage`，与 API credential 完全不同。

## 3.5 SignalR

Phase 1 使用 SignalR 做 realtime Room updates。

```text
RoomHub
  ↓
Room Coordinator
  ↓
Room Store
```

Group 只用于 delivery routing；Snapshot 是恢复 authority source。

## 3.6 Reconnect

必须验证：

```text
Player B joins
  ↓
disconnect
  ↓
reconnect
  ↓
same PlayerId
  ↓
same Room
  ↓
latest RoomSnapshot
```

`Disconnect != Leave`

Host transient disconnect MUST NOT 立即销毁 Room/Credential。

Exact timeout/grace period：`OPEN QUESTION`。

## 3.7 Host Provided Credential

Phase 1 包括：

- Host provider config；
- model；
- endpoint；
- API key input；
- server-side API connection test；
- InMemoryCredentialStore；
- RoomId→credential lifecycle；
- Room close cleanup；
- secret leak tests。

Credential MUST NOT 出现在 Room DTO、Game state、broadcast、save、logs、client-visible exception、Git。

## 3.8 Minimal Multiplayer Client

技术：Vue 3 + Vite + TypeScript + SignalR Client。

最小 UI：

### Home
- Create Room
- Join Room

### Create Room
- nickname
- scenario/rules metadata as needed
- max players
- provider/model/endpoint
- API key

### Lobby
- room code
- members
- host marker
- ready state
- leave
- host end

Phase 1 MUST NOT 重建完整 Single Player gameplay UI。

## 3.9 First Codex Implementation Boundary

已生成的 Phase 1 start prompt 更严格：

### Commit 1
只创建 minimal ASP.NET Core server skeleton + test project。

### Commit 2
只创建 `IRoomStore`、`InMemoryRoomStore`、minimal Room model 和 store tests。

之后 STOP。

## 3.10 Phase 1 Definition of Done

最终至少满足：

```text
Host creates
Player B joins
Both see same room/member snapshot
B Ready -> A sees new revision
B disconnects/reconnects -> same PlayerId / Room
Room capacity enforced
Unauthorized host command rejected
Cross-room state isolated
Host closes Room -> Room removed
Host closes Room -> Credential removed
Credential absent from DTO/log/error
```

同时：existing Single Player CI green；.NET build/test green；Vue build green；SignalR integration test 覆盖真实 HubConnection path。

---

# 4. Phase 2 — Shared Game State

## 4.1 Goal

把 Multiplayer 从同步 Lobby 推进到 Server-owned canonical TRPG Game State。

## 4.2 New Multiplayer State

不要修改 Single Player Schema 8 承载 multiplayer runtime。

建立独立 Multiplayer model，例如：

```text
MultiplayerGameState v1
MultiplayerGameSnapshot v1
```

具体命名可调整。

## 4.3 Multiple Characters

从当前 `state.character` 演化为类似：

```text
Characters[PlayerId] -> Character
```

只属于 Multiplayer model。

## 4.4 Rule Migration Order

当前建议按垂直能力逐步迁：

1. core state/contracts/scenario activation；
2. Check + Dice；
3. HP/SAN consequences；
4. Scenario/Clue；
5. Combat；
6. Damage/Firearms。

顺序 MAY 根据实现依赖调整，但 MUST 保持 small step + parity。

## 4.5 Golden / Conformance

建立 test vector：

```json
{
  "initialState": {},
  "command": {},
  "randomSequence": [],
  "expectedState": {},
  "expectedEvents": []
}
```

同一 fixture 在 Existing JS reference 与 Server rule implementation 中比较。

不要求把 892 条 tests 逐条翻译成 C#。

## 4.6 Player Projection

Phase 2 必须正式实现：

```text
Canonical Game State
  ↓
Projection Service
  ↓
Player-visible Snapshot
```

隔离 hidden clues、secret rolls、hidden NPC info、director data、internal AI runtime。

---

# 5. Phase 3 — AI KP Multiplayer

## 5.1 Goal

```text
Players
  ↓
Room Action Coordinator
  ↓
Rules / pending checks
  ↓
AI Gateway
  ↓
Structured Proposal
  ↓
Server Validation
  ↓
Canonical Commit
  ↓
Player Projections
  ↓
Broadcast
```

## 5.2 AI Protocol Evolution

保留当前 AI Protocol 核心：requestId、baseRevision、structured changes、validation、transaction commit、stale response protection。

未来 payload 需要支持 multiple actors、active player(s)、shared world、room action context。

是否命名为 `AI Protocol 2.0`：`OPEN QUESTION`。

## 5.3 Action Scheduling

### Investigation

Server MAY queue individual actions、resolve mechanical-only actions、batch group declarations、select one world advance。

不应：`one player message = one full AI world advance`。

### Group Resolution

可以 collect actions 后只做 one AI world advance。具体 wait window / batching policy：`OPEN QUESTION`。

### Combat

由 Server Combat State → Current Actor → Command → Deterministic Resolution → AI Narrative → Next Turn。

---

# 6. Phase 4–5 — 已交付基线

Phase 4：模组导入与场景运行、战役 checkpoint/恢复、角色创建。
Phase 5：AI 上下文与叙事 UI、集成回归和多人浏览器验收。
Phase 5 已完成交付（基线 `de9fad9`，含 5A/5B 集成与 5C 浏览器验收；真实外部大模型质量与长程压测仍明确记录为后续补齐项，当前浏览器验收使用确定性合成 AI 网关）。既有单机回归（892 PASS / 0 FAIL）及存档兼容基线保持冻结完好。

Phase 6A 全部技术验收门禁已在基线 `3563c39` 全部通过（PASS），当前处于交付候选待合入与推送阶段（尚未推送至远程仓库）；待 Phase 6A 正式交付完成后，下一步进入 Phase 6B（本地检索基础设施）。

---

# 7. Phase 6 — PostgreSQL 与本地 RAG

当前产品目标：固定朋友群体的自托管多人 AI KP 跑团，不建设开放平台。
保持 Vue 3 + ASP.NET Core 8 + SignalR 模块化单体，延续服务器权威、玩家投影及确定性规则。

## 6A — 数据库基础设施

- 正式关系数据库选定 PostgreSQL，向量扩展 pgvector，EF Core + Npgsql；保留当前 SQLite 实现直到迁移验证完成。版本按实际 .NET 8 依赖兼容性和部署测试锁定。
- 先审查现有 EF Core 实体、SQLite checkpoint repository、存档格式、恢复流程及内存权威状态；只迁移确有持久化需求的数据，不把所有连接、队列和临时状态写入 DB。
- 规划战役/房间身份与角色、模组/场景/NPC/线索、权威状态与 checkpoint、事件、玩家知识、模型配置（无密钥）、知识文档/切片/索引、AI 调用统计。逻辑数据域不是强制一域一表。
- 明确主键、campaign/room 隔离、外键、revision、事务、事件顺序与幂等约束。先做最小兼容迁移和存档导入验证；备份旧库、校验数量与语义、失败可回退；禁止未经验证删除 SQLite 源数据。
- API key 不进入 checkpoint、向量索引、日志或客户端；保持现有 server-private credential 生命周期。
- 验收：PostgreSQL 空库初始化、现有存档迁移与恢复、并发/重复提交、断线重连、备份恢复、原有回归通过；不引入 Redis。

### 6A 当前进展与门禁状态（基线 `3563c39`，全部技术验收 PASS，交付候选待合入/推送）

- **已全部通过技术验收（`2026-12-09` 基线 `3563c39`）**：
  - PostgreSQL 18.4 检查点兼容持久层（`207cb91`，生产依赖锁定 `Npgsql 8.0.9`、`Npgsql.EntityFrameworkCore.PostgreSQL 8.0.0`、`Microsoft.EntityFrameworkCore.Sqlite 8.0.10`，保留默认无持久化与 SQLite，强制专用非 `public` Schema；见 `reports/phase-6a-1-postgresql-acceptance.md`）；
  - SQLite → PostgreSQL 离线只读无损迁移 CLI（`17fa71f`，`migrate-checkpoints --dry-run / --apply / --verify-only`；见 `reports/phase-6a-migration-acceptance.md`）；
  - 真实浏览器迁移与双库 `pg_dump`/`pg_restore` 恢复验收（`82eef76`，**15/15 断言通过**，使用确定性合成 AI 网关而非真实大模型，零未捕获页面错误；见 `reports/phase-6a-browser-backup-acceptance.md`）；
  - `pgvector 1.0.0` 与 `.NET` / EF Core 8 测试侧兼容探测（`3563c39`，`2026-12-09` 独立 DC 门禁 PID `49080` exit `0` 耗时 `152.95s`；见 `reports/phase-6a-pgvector-acceptance.md` 与 `multiplayer/docs/phase6a-pgvector.md`）：
    - `restore` / `build` / `format` 全 PASS；离线后端 **`1146` 通过 / `21` 真实库跳过**；隔离真实持久层 **`80/80` 通过 / `0` 跳过**（含 `17` 项 PG 检查点/迁移 + `4` 项真实向量探测）；**后端去重 `1167/1167` 通过**；
    - 新增 `18` 项向量用例（`14` 连接串安全护栏单测 + `4` 真实探测）：验证 PG `18.4` + `pgvector 1.0.0`（官方 commit `5ffa949c3f286ec8fe3b37ec4c17dd24d2522afc`，已安装 `vector.dll` SHA-256 `F925BD887A3A879E18D59DBE97B816E6922E1888C00C93EEA248A45E4AF8ECD2`）在隔离库 `CREATE EXTENSION` 成功、相同向量余弦距离精确 `0`、`4`/`1024` 维往返、精确余弦排序、EF Core 8 映射与 `<=>` 翻译、HNSW 实际索引查询；
    - 仅测试项目锁定 `Pgvector 0.3.2` / `Pgvector.EntityFrameworkCore 0.2.2`，生产依赖与正常 SQLite/PG 启动零改动；
  - 联机前端独立门禁（PID `11408` exit `0`）：**`177/177`** Vitest 单测通过 + 生产构建通过。
  - 本机既有 `5432` PostgreSQL 服务全程保持 `Running` 且未受影响，临时隔离集群已停止清理；尚未迁移任何真实在线战役，SQLite 继续保留，尚未实现任何 RAG 业务表或嵌入模型落地。
- **交付状态与下一步**：**Phase 6A 全部技术验收已 PASS，当前交付候选待父级独立评审、合入并推送远端（尚未推送至远程仓库）**；正式交付完成后即进入 **Phase 6B**。
- **后续文档维护强制规则**：Phase 6B 及之后任何新增环境依赖、端口、配置项/环境变量、安装步骤或门控验证命令，**必须同步维护更新根目录 `README.md`**。

## 6B — 本地检索基础设施

- PostgreSQL + pgvector 存储带来源、版本、权限与索引版本的向量；Embedding 默认本地运行（BGE-M3 为候选，先测中文召回、延迟、资源占用和维度/索引兼容性）。
- 规则、模组、战役记忆分域；先做 exact 检索基线，按规模与实测决定 HNSW/其他索引。关键词检索采用明确中文分词策略，评估混合检索与重排序，不强制额外向量服务。
- 索引可重建，原始文档和权威状态独立保留；增量更新、模型版本变更及删除要有一致性策略。
- 验收：固定中英文查询集的召回、延迟、隔离与重建测试；无跨战役串库。

## 6C — 模组与规则知识库

- 导入 PDF/Markdown/TXT/JSON，保留现有结构化模组导入契约；解析场景、NPC、线索、触发条件、结局与来源，经房主审核后激活。
- 确定性规则仍以代码为权威；RAG 仅提供解释、参考与上下文，不直接修改状态。
- 检索必须按模组版本、战役、信息权限及已揭示条件过滤；KP 私有资料与玩家投影分离，不能将隐藏资料或原始检索结果直接广播。
- 增强 AiNarrativeContextBuilder，设定 token 预算、去重、截断与检索失败降级；验证真实模型的模组遵循与防剧透。

---

# 8. Phase 7 — 长期记忆与世界状态

- 事件原文、时间线、checkpoint、NPC 人格/关系/动机、未解决线索与摘要；记忆是派生读模型，不能替代 canonical truth。
- 延续 PlayerKnowledgeState、AlwaysVisible、Contextual、Last Known Status 既有设计；记录事实来源、获知者、范围和新鲜度。
- 近期原文 + 当前权威状态 + 相关历史召回 + 模组检索；摘要可重建，不覆盖原始记录；失败/删除/版本变更后可重建索引。
- 验收：跨天重启恢复、百轮后重要事实召回、历史冲突处理、跨玩家/战役隔离、token 输入有界。

---

# 9. Phase 8 — AI KP Agent

- 增强现有 AiNarrativeRuntimeOrchestrator、AiCompletionGateway、proposal validator 与 scheduler；不重写后端，不强制引入 Python、LangChain 或 LangGraph。
- 每场战役固定单一生成式 KP provider/model/人格配置；不自动路由到其他模型。模型变更仅允许房主明确迁移并记录版本；本地 Embedding 不参与叙事。
- 玩家 intent → 权威快照/检索 → KP 决策 → 白名单类型化工具或结构化提案 → 服务端规则校验及幂等提交 → 真实结果回传 → 同一 KP 叙事 → 玩家专属投影。
- 工具调用设置次数、耗时和 token 上限；并发、超时、stale revision、失败与重试不得导致重复掷骰或状态提交。保留多人行动批处理与确定性战斗轮次。
- 逐步扩展自主 NPC 行为、动态事件与剧情节奏，不允许模型直接写数据库、伪造骰点或绕过权限。对公开叙事进行揭示条件检查。
- 验收：真实模型多轮工具闭环、错误工具参数、重复请求、取消、模型故障、玩家自主权与信息泄露测试。

---

# 10. Phase 9 — 规则与跑团体验补完

- 根据 Phase 2–5 已实现能力和真实跑团反馈补足 CoC 规则（含待迁移 SAN/枪械等，先核实现状），沿用 Single Player conformance。
- 秘密行动、私密信息、多人行动协调、NPC 交互、场景/线索板、战役管理和叙事质量；保持 viewer-specific projection。
- 先完成真实跑团阻塞项，再增加低优先级体验功能。

---

# 11. Phase 10 — 自托管交付与长程验收

- 默认一台房主电脑或私有服务器，Docker Compose 或等效一键启动：ASP.NET Core/SignalR + Vue dist、PostgreSQL/pgvector、本地 Embedding；云端 BYOK LLM。
- 朋友通过浏览器及邀请加入，支持 HTTPS 或受控私有网络；不要求各玩家安装数据库。保持连接凭据、访问边界、持久卷与备份恢复。
- 以 3–6 人为初期建议验收规模；长程测试目标 500 轮（先 100 轮基线再扩大），检查剧情/NPC 一致性、重要事实召回、规则回归、权限、重启恢复、延迟和 API 成本；阈值按实测基线明确，不把目标写成已达成。
- 完成可重复安装、恢复手册、配置模板、真实跑团验收后发布朋友自用版本。

---

# 12. 当前范围外

公开房间、社区、陌生人匹配、好友、平台账号与计费、真人 KP、模组市场、排行榜、云存档、Redis/backplane、多实例 scale-out 均不纳入 Phase 6–10 或发布门槛。保留必要的邀请、玩家身份恢复与本地模组管理。未来只有出现明确新需求才重新评估；不为它们预建抽象。

# 13. 待工程验证事项

- PostgreSQL 18.4 / Npgsql 8.0.9 检查点持久层、离线迁移、浏览器备份恢复以及 `pgvector 1.0.0` + `.NET`/EF Core 8 兼容探测均已在基线 `3563c39` 完成本地技术实证（PASS），当前仅待正式交付合入与推送；此后按序进入 Phase 6B 工程验证，且每次新增依赖/端口/配置/安装/验证步骤均须同步维护根目录 `README.md`。
- 本地 Embedding 模型、中文分词、向量维度、检索与索引策略。
- 长程记忆的召回与预算、玩家知识隔离及真实模型质量/成本基线。
- 断线租期、房间闲置策略、多人批处理策略等按现有实现和实测调整。
- 私有远程接入方式、备份频率及恢复演练。
