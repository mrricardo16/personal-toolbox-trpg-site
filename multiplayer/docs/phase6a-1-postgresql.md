# Phase 6A-1 — PostgreSQL Checkpoint Persistence Compatibility

> **状态更新说明（2026-12-09，已由基线 `3563c39` 验收结果替代）**：下文第 4–6 节中“尚未执行验证”、“未安装 `pgvector`”、“Phase 6A-2 仅设计未实现”等表述属于 Phase 6A-1 施工时的历史记录并予以原样保留。截至 `2026-12-09`，Phase 6A 全部技术验收项（6A-1 `207cb91`、离线迁移 CLI `17fa71f`、浏览器与双库备份恢复 `82eef76`、`pgvector 1.0.0` + `.NET`/EF Core 8 兼容探测 `3563c39`）均已通过独立 DC 门禁（后端去重 `1167/1167`、前端 `177/177` + 构建、浏览器 `15/15` 合成 AI），当前处于交付候选待合入/推送阶段；最新状态与环境依赖以根目录 [README.md](../../README.md)、[phase6a-migration.md](phase6a-migration.md)、[phase6a-pgvector.md](phase6a-pgvector.md) 及 `reports/phase-6a-*.md` 为准。

## 1. 目标与边界

本切片面向“熟人固定小团自托管 AI KP”长期路线，在不破坏现有默认 SQLite 行为与既有 HTTP / SignalR / Wire 契约的前提下，为联机服务端提供**显式 opt-in 的 PostgreSQL 战役检查点持久化实现**：

- **保留运行态权威在内存**：`RoomSession`、`MultiplayerGameState`、`IPlayerSessionStore`、`IInviteCodeRegistry`、`IPlayerConnectionRegistry`、`IRoomCredentialStore` 与 `RoomMutationDeliveryGate` 全部保持进程内存权威；AI API Key 与 session token 永不落库。
- **零外部平台扩张**：不引入 Redis、消息队列或云托管依赖；不新增推测性多表；不改动前端、Single Player 资产或根目录文档/报告。
- **完全复用 canonical 协议与校验链**：SQLite 与 PostgreSQL 共用 `ICampaignCheckpointRepository`、`CheckpointEnvelope`、`CheckpointCodec`、`CheckpointValidator`、`CanonicalCheckpointAdapter`、`CampaignPersistenceDbContext` 及共享行校验/映射逻辑 `CampaignCheckpointStorageSupport`。
- **零 `pgvector` / RAG / Embedding 依赖**：本切片仅实现检查点持久层兼容，不依赖 `vector` 扩展，也不实现 Phase 6B RAG 或 Phase 6C 知识库。

---

## 2. 配置与 Provider 选择规则

所有持久化配置统一位于 `CampaignPersistence` 配置节（支持环境变量双下划线 `CampaignPersistence__*`）：

| 配置项 | 适用 Provider | 默认值 / 约束 | 说明 |
| :--- | :--- | :--- | :--- |
| `CampaignPersistence:Provider` | 可选 | `sqlite` 或 `postgresql`（别名 `postgres`），不区分大小写 | 显式指定后端；未设置时按目标配置推导 |
| `CampaignPersistence:DatabasePath` | SQLite | 绝对本地文件路径，禁止 `;`、`\0`、`:memory:` | 仅配置此项时保持既有 SQLite 默认行为 |
| `CampaignPersistence:PostgresConnectionString` | PostgreSQL | 单行有效 Npgsql 连接串，必须含 `Host` 与 `Database` | 显式启用 PostgreSQL 检查点后端 |
| `CampaignPersistence:PostgresSchema` | PostgreSQL | `public`；须满足 `^[a-z_][a-z0-9_]{0,62}$` 且禁止 `pg_*` / `information_schema` | 隔离目标 Schema（支持测试与自托管分 schema） |
| `CampaignPersistence:MaxRetainedRevisionsPerCampaign` | SQLite / PostgreSQL | 默认 `8`，范围 `1..64` | 每个战役保留的最大历史 revision 数 |
| `CampaignPersistence:BusyTimeoutMilliseconds` | 仅 SQLite | 默认 `5000`，范围 `100..30000` | SQLite busy timeout |
| `CampaignPersistence:CommandTimeoutSeconds` | 仅 PostgreSQL | 默认 `15`，范围 `1..120` | PostgreSQL 单条命令超时 |

### Fail-Closed 与防歧义策略

1. **未配置任何 `CampaignPersistence:*` 项**：不注册 `ICampaignCheckpointRepository`，服务保持无持久化运行模式（`GET /api/rooms/{roomId}/checkpoint` 返回 `enabled: false`），与现有基线完全一致。
2. **仅配置 `CampaignPersistence:DatabasePath`**：保持 SQLite 默认行为，完全兼容现有测试与 Phase 5C 浏览器验收 harness（`CampaignPersistence__DatabasePath`）。
3. **禁止静默回退与混合配置**：
   - 同时配置 `DatabasePath` 与 `PostgresConnectionString` -> 启动立即抛 `InvalidOperationException`。
   - `Provider=sqlite` 混配 `PostgresSchema` / `CommandTimeoutSeconds` 或缺少 `DatabasePath` -> 拒绝启动。
   - `Provider=postgresql` 混配 `BusyTimeoutMilliseconds` 或缺少 `PostgresConnectionString` -> 拒绝启动。
   - `PostgresSchema` 与连接串内 `SearchPath` 冲突，或 `SearchPath` 含逗号多 schema 回退 -> 拒绝启动。
   - 未知/空白 `Provider`、未知子键（防止拼写错误静默失效）或非法整数配置 -> 拒绝启动。
4. **敏感信息防护**：
   - `PostgresCampaignPersistenceOptions` 强制设置 `IncludeErrorDetail = false`、`PersistSecurityInfo = false`，将规范化连接串私有存储。
   - `ToString()`、配置解析异常、参数校验异常与 `ILogger` 告警日志均仅输出安全固定错误码与结构化标识（如 `Schema`、`CampaignId`），绝不输出连接串、密码、用户名、主机、路径、payload 或原始异常细节。

---

## 3. PostgreSQL Schema、事务 CAS 与 SQLSTATE 分类

### 3.1 表结构（与 SQLite 严格等价）

在目标 schema 中维护相同的 3 张表（`StorageSchemaVersion = 1`）：

- `persistence_schema_metadata (id INTEGER PK CHECK (id = 1), schema_version INTEGER, initialized_at_utc TEXT)`
- `campaign_checkpoints (campaign_id TEXT PK, room_id TEXT, schema_version INTEGER, checkpoint_revision BIGINT, game_revision BIGINT, room_revision BIGINT, scenario_id TEXT NULL, scenario_version INTEGER NULL, scenario_sha256 TEXT NULL, created_at_utc TEXT, updated_at_utc TEXT, payload_utf8 BYTEA, payload_sha256 TEXT, payload_bytes INTEGER)` + 索引 `ix_campaign_checkpoints_updated_at_utc (updated_at_utc DESC, campaign_id ASC)`
- `campaign_checkpoint_revisions (campaign_id TEXT, checkpoint_revision BIGINT, ..., PK (campaign_id, checkpoint_revision), FK (campaign_id) REFERENCES campaign_checkpoints(campaign_id) ON DELETE RESTRICT)`

### 3.2 启动安全与初始化策略

- `InitializeAsync()` **绝不自动创建数据库或 schema**，也**绝不修改已有表结构或陌生 schema**：
  - 目标 schema 不存在 -> fail-closed 返回 `StorageSchemaIncompatible`。
  - 目标 schema 存在且包含任意用户表 -> 仅校验 3 张必需表、全部必需列以及 `persistence_schema_metadata` 唯一记录（`id = 1, schema_version = 1`）；任意缺失或版本不符均 fail-closed 返回 `StorageSchemaIncompatible`，不做破坏性迁移。
  - 目标 schema 存在且为空（0 张表）-> 在事务内获取 schema 级 `pg_advisory_xact_lock`，原子创建 3 张表并写入 `schema_version = 1`。
- `SaveAsync` / `LoadLatestAsync` / `LoadRevisionAsync` / `ListCampaignsAsync` 每次操作前都会验证 schema 已就绪；对未初始化空 schema 均 fail-closed 返回 `StorageSchemaIncompatible`。

### 3.3 原子 CAS 与精确 SQLSTATE 分类

- **Create（`expectedCheckpointRevision == 0`）**：在 `READ COMMITTED` 事务内执行 `SELECT ... FROM campaign_checkpoints WHERE campaign_id = @p0 FOR UPDATE`。若已存在则回滚返回 `AlreadyExists(existing.CheckpointRevision)`；若并发创建均未见行，EF Core 因外键顺序先插入 `campaign_checkpoints`，败者触发主表唯一约束冲突（`23505` + `TableName == "campaign_checkpoints"` + `ConstraintName` 为 `pk_campaign_checkpoints` 或 `campaign_checkpoints_pkey`），回滚后读出已提交 revision 返回 `AlreadyExists(currentRevision)`。
- **Update（`expectedCheckpointRevision > 0`）**：通过 `SELECT ... FOR UPDATE` 行锁串行化同战役更新。在 `READ COMMITTED` 下，等待事务会在胜者提交后立即读到最新已提交行：先执行 `VerifyStoredRowIntegrityQuick`，再比对 `CheckpointRevision == expectedCheckpointRevision`；不匹配则回滚返回 `StaleCheckpointRevision(currentRevision)`。
- **严格区分预期冲突与存储故障**：
  - 仅 `expectedCheckpointRevision == 0` 且命中 `campaign_checkpoints` 主键的 `23505` 归类为 `AlreadyExists`。
  - 历史表 `campaign_checkpoint_revisions` 上的唯一/触发器/检查/外键异常（`23505`、`23503`、`23514`、`23502`、`P0001` 等）、更新路径上的意外 `23505`、以及 pre-commit 故障均完整回滚并返回 `StorageUnavailable`（`CurrentCheckpointRevision = null`）。
  - schema 探测阶段的 `42P01` / `42703` / `3F000` 归类为 `StorageSchemaIncompatible`。
  - `XX001` / `XX002` 归类为 `DataCorrupted`。
  - 瞬态并发异常 `40001` / `40P01` / `55P03` 执行有界退避重试（最多 4 次）。
  - 客户端取消触发 `OperationCanceledException` 或 `57014`（且 `cancellationToken.IsCancellationRequested`）安全返回 `OperationCancelled`。

---

## 4. 依赖版本、限制与基础设施前置条件

### 4.1 依赖版本、首次门禁失败记录与限制

`Trpg.Multiplayer.Api.csproj` 保持目标框架 `net8.0` 与默认 C# 12 语言版本，当前锁定以下兼容依赖：

- `Microsoft.EntityFrameworkCore.Sqlite` `8.0.10`（保留原 EF Core 8.x 版本）
- `Npgsql` `8.0.9`（由原离线缓存版 `8.0.0` 升级锁定，用于修复 `NU1903` 高危安全告警 `GHSA-x9vc-6hfv-hg8c` / `CVE-2024-32655`，该漏洞在 `>= 8.0.3` 修复；由父级 DC 负责联网 NuGet 还原）
- `Npgsql.EntityFrameworkCore.PostgreSQL` `8.0.0`（保留原 EF Provider 版本，声明依赖 `Npgsql (>= 8.0.0)` 与 `Microsoft.EntityFrameworkCore.Relational (>= 8.0.0)`，未发现与 `Npgsql 8.0.9` / EF Core `8.0.10` 的具体不兼容）

**首次独立 DC 门禁结果与定向修正**：

1. **首次独立 DC 门禁失败**：
   - 还原阶段对直接引用 `Npgsql 8.0.0` 报出高危漏洞告警 **`NU1903`**（`GHSA-x9vc-6hfv-hg8c` / `CVE-2024-32655`）；
   - 构建阶段在 `Persistence/PostgresCampaignCheckpointRepository.cs(677,9)` 报出 **`CS9202`**（在 `async` 方法中声明 `Span<byte>` / `stackalloc` 局部 `ref` 变量需要 C# 13，与 `.NET 8` / C# 12 不兼容），构建提前终止。
2. **本次定向修正内容**：
   - 将 `AcquireSchemaInitAdvisoryLockAsync` 中的 SHA-256 锁键计算提取为同步辅助方法 `ComputeSchemaInitAdvisoryLockKey(string schema)`，改用普通安全 `byte[]`（`SHA256.HashData(byte[])`），保持既有 big-endian 64 位锁键语义不变，不修改目标框架或 C# 语言版本；
   - 将直接依赖 `Npgsql` 固定升级至 `8.0.9`，保留 `Microsoft.EntityFrameworkCore.Sqlite 8.0.10` 与 `Npgsql.EntityFrameworkCore.PostgreSQL 8.0.0`；
   - 复核附近 `async` 方法中的 `Span`/ref 用法（其余 `Span`/`stackalloc` 均位于同步方法中）及新增测试的 C# 12 编译兼容性，将 `CampaignPersistenceConfigurationTests.cs` 中的 `BuildConfig([])` 修正为 `BuildConfig(new Dictionary<string, string?>())`。

**已知限制与当前验证状态**：

1. 本机 PostgreSQL 二进制为 **18.4**（晚于 Npgsql 8.0.x 初始发布时间）。本切片仅使用标准 SQL、`bytea`/`bigint`/`text`、`pg_catalog` 与 `FOR UPDATE` 行锁，不依赖 PG 18 专属特性，但**必须**由父级 DC 在独立隔离的 PG 18.4 临时库上运行全套真实集成测试以实证兼容。
2. 本次定向修正仅完成源码、项目依赖与 Phase 6A 文档修改，未在当前代理会话中执行 `dotnet restore/build/test/format` 或真实 PG 服务验证，**不宣称构建或测试已通过**；联网 NuGet 还原（拉取 `Npgsql 8.0.9`）与全部构建、格式校验及测试门禁由父级 DC 负责重新执行。

### 4.2 `pgvector` 独立基础设施前置条件（最终完成 6A 前必需）

当前主机仅存在 PostgreSQL 18.4 二进制（服务处于停止状态），**未安装 `pgvector` 服务端扩展二进制，也未缓存 `Pgvector` / `Pgvector.EntityFrameworkCore` NuGet 包**。

- Phase 6A-1 故意不依赖 `vector` 扩展，也不写入 `CREATE EXTENSION vector`。
- 在 Phase 6A 最终验收关闭以及启动 Phase 6B（RAG 检索）与 Phase 6C（知识库）之前，需作为**独立 6A 基础设施前置任务**完成：
  1. 为本机 PG 18.4 安装匹配 ABI 的 `pgvector` 扩展并验证 `CREATE EXTENSION IF NOT EXISTS vector;` 可在自有隔离库成功执行。
  2. 在授权联网窗口中锁定并缓存 `Pgvector` / `Pgvector.EntityFrameworkCore` 兼容包版本。
  3. 明确向量维度、索引类型（HNSW/IVFFlat）与独立 schema/表设计（不污染现有 3 张检查点表）。

---

## 5. 无损 SQLite → PostgreSQL 迁移设计与下一切片指引（Phase 6A-2，仅设计未实现）

本切片**不实现**迁移工具；以下为下一最小安全切片（Phase 6A-2）的设计约束，确保将既有 SQLite 战役无损导入 PostgreSQL 且全程可验证、可回滚。

### 5.1 核心不变量

1. **源库只读与先行备份**：
   - 迁移前先对源 SQLite 文件执行一致性离线备份（例如关闭写入后或通过 `VACUUM INTO` / SQLite Online Backup API 生成独立备份副本并记录源备份 SHA-256）。
   - 迁移读取器必须以 `SqliteOpenMode.ReadOnly` 打开源库，绝不写源库、不改 WAL、不删除旧文件。
2. **目标库空 schema 防覆盖**：
   - 先由 `PostgresCampaignCheckpointRepository.InitializeAsync()` 初始化目标 PostgreSQL schema（`schema_version = 1`）。
   - 迁移启动前校验目标 `campaign_checkpoints` 与 `campaign_checkpoint_revisions` 行数均为 `0`；目标非空时默认 fail-closed 拒绝写入，避免覆盖或混合数据。
3. **无损保留全部元数据、历史、校验和与恢复证明 verifier**：
   - 同时迁移 `campaign_checkpoints`（全部最新行）与 `campaign_checkpoint_revisions`（全部保留的历史 revision 行，完整保留原始 `checkpoint_revision` 编号、`created_at_utc`、`updated_at_utc`、`scenario_id`/`scenario_version`/`scenario_sha256`、`payload_utf8`、`payload_sha256`、`payload_bytes`）。
   - 对每一条最新行和历史行，导入前都调用 `CheckpointCodec.DecodeAndVerify(payload_utf8, payload_sha256)` 与行-envelope 一致性校验，确保 `RoomMembership.Players[*].RecoveryVerifier` 完好保留，且绝不含任何原始 recovery proof、session token 或 AI API Key。
   - 保持每条记录原始字节与 `payload_sha256` 原样导入，不重新序列化改写时间戳或字节流。

### 5.2 原子导入与独立 Proof Verifier

1. **预检与源清单摘要（Source Manifest）**：
   - 对源 SQLite 执行 `PRAGMA quick_check(1)` 与 schema version = 1 校验。
   - 校验所有最新行与历史行均通过完整 decode + SHA-256 + 跨列比对；对每个最新行执行 `CanonicalCheckpointAdapter.Restore` 干跑验证。
   - 生成确定性源清单摘要：总战役数、总历史 revision 数、以及按 `(campaign_id, checkpoint_revision)` 排序拼接的 `(table_kind, campaign_id, checkpoint_revision, payload_sha256, payload_bytes)` 汇总 SHA-256（不含任何业务文本或 verifier 明文）。
2. **单事务原子写入**：
   - 在单个 PostgreSQL 事务内先写入全部 `campaign_checkpoints` 行，再按 `(campaign_id, checkpoint_revision)` 写入全部 `campaign_checkpoint_revisions` 行。
   - 任何一行失败立即整批回滚，确保目标库不会出现半导入状态。
3. **导入后独立 Proof Verifier**：
   - 事务提交后，使用全新的 `PostgresCampaignCheckpointRepository` 实例回读目标库：
     - 核对 `ListCampaignsAsync` 与全表行数与源清单完全一致。
     - 逐条调用 `LoadLatestAsync` 与每条保留历史的 `LoadRevisionAsync`，校验 `payload_sha256`、`payload_bytes`、全部元数据列及 `RoomMembership.Players[*].RecoveryVerifier` 与源记录逐一相等。
     - 校验目标重建的 Manifest SHA-256 与源 Manifest SHA-256 完全一致。
   - 输出仅包含脱敏验证报告（表计数、战役/revision 数量、源/目标 Manifest SHA-256、通过状态），不记录连接串、路径或任何 payload/verifier 内容。

### 5.3 回滚策略

- **导入阶段失败**：PostgreSQL 事务自动回滚；源 SQLite 全程只读未修改。
- **验证阶段失败或切换后发现异常**：
  - 现有 SQLite 后端与源库文件保留至 PostgreSQL 充分验证通过，回滚只需将服务配置切回原 `CampaignPersistence:DatabasePath` 并重启。
  - 失败的目标 PostgreSQL schema 可直接清空/重建（例如 `DROP SCHEMA ... CASCADE` 后重建空 schema）再重跑导入。

### 5.4 推荐 Phase 6A-2 最小实现范围

- 新增内部 `SqliteToPostgresCheckpointMigrator`（含 `--dry-run` / `VerifyOnly` 与正式导入 + 自动 Proof Verifier）。
- 新增真实 SQLite -> PostgreSQL 迁移集成测试（由 `TRPG_TEST_POSTGRES_CONNECTION_STRING` 门控并诚实 SKIP）：覆盖多战役、多历史 revision、pinned scenario、private clues、recovery verifiers、导入后用 `WebApplicationFactory<Program>` 直接以 PostgreSQL 启动并完成 Host + Member 原始 recovery proof 恢复、以及篡改源行时导入前 fail-closed 零写入。
- 仍不新增额外业务表、不启用 `pgvector`、不移除 SQLite。

---

## 6. 父级 DC 验证命令清单

在 `multiplayer/server` 目录下执行（由父级 DC 负责运行）：

```powershell
# 1. 联网还原（由父级 DC 从 NuGet 拉取 Npgsql 8.0.9 并校验无 NU1903 告警）
dotnet restore src/Trpg.Multiplayer.Api/Trpg.Multiplayer.Api.csproj
dotnet restore tests/Trpg.Multiplayer.Api.Tests/Trpg.Multiplayer.Api.Tests.csproj

# 2. 构建与格式校验
dotnet build tests/Trpg.Multiplayer.Api.Tests/Trpg.Multiplayer.Api.Tests.csproj --no-restore
dotnet format src/Trpg.Multiplayer.Api/Trpg.Multiplayer.Api.csproj --verify-no-changes
dotnet format tests/Trpg.Multiplayer.Api.Tests/Trpg.Multiplayer.Api.Tests.csproj --verify-no-changes

# 3. 无 PostgreSQL 环境下的全量回归（real PG 测试将诚实报告为 Skipped）
dotnet test tests/Trpg.Multiplayer.Api.Tests/Trpg.Multiplayer.Api.Tests.csproj --no-build

# 4. 针对独立隔离的临时 PostgreSQL 18.4 数据库运行真实 PG 仓库与 HTTP 恢复测试
#    （每个测试自动创建并清理独立的 trpg_p6a_<guid> schema，不触碰 public）
$env:TRPG_TEST_POSTGRES_CONNECTION_STRING = "Host=127.0.0.1;Port=<isolated_port>;Database=<disposable_test_db>;Username=<test_user>;Password=<test_pass>"
dotnet test tests/Trpg.Multiplayer.Api.Tests/Trpg.Multiplayer.Api.Tests.csproj --no-build --filter "FullyQualifiedName~Trpg.Multiplayer.Api.Tests.Persistence"
Remove-Item Env:TRPG_TEST_POSTGRES_CONNECTION_STRING
```
