# Phase 6A — SQLite → PostgreSQL 检查点离线迁移与运维手册

> 说明：本切片对应父级执行序列 **Phase 6A-3**（对应 [phase6a-1-postgresql.md](phase6a-1-postgresql.md) 第 5 节规划的最小安全无损迁移切片）。不新增任何 HTTP 端点，不改动默认无持久化或 SQLite 启动行为，不引入 `pgvector` / RAG 或前端变更。

---

## 1. 设计目标与安全不变量

1. **运维人手动执行的 CLI 子命令（非 HTTP 接口）**：
   - 复用现有服务端程序入口，通过显式子命令 `migrate-checkpoints` 进入离线迁移模式；执行完成后直接以明确退出码退出，不启动 Web 监听或 SignalR。
   - 正常启动服务（不带 `migrate-checkpoints` 首参）的默认无持久化模式、SQLite 默认行为（仅配置 `CampaignPersistence:DatabasePath`）以及 PostgreSQL 模式均保持 100% 不变。
2. **源库严格只读、零副作用**：
   - 必须提供**自包含离线 SQLite 备份副本**的绝对路径（`--source-backup <absolute-path>`）。
   - 若同路径存在 `-wal`、`-shm` 或 `-journal` 旁路文件，工具 fail-closed 拒绝执行（`migration_source_not_offline_backup`），防止误读正在写入或未 checkpoint 的活跃库。
   - 打开源库使用 `file:///...?mode=ro&immutable=1` + `SqliteOpenMode.ReadOnly` + `PRAGMA query_only = ON` + 单个 `DEFERRED` 只读事务快照，**绝不在源目录创建任何文件**，源备份文件字节与 SHA-256 全程不变。
3. **目标专用隔离 Schema 与防覆盖**：
   - 目标 PostgreSQL 凭据与配置**只能**来自环境变量或配置文件（`appsettings.json` / `appsettings.<Env>.json`），CLI 绝不接受连接串或密码参数（任何未知或凭据类参数立即以退出码 `2` 拒绝且**不回显参数值**）。
   - 必须显式配置专用非 `public` Schema（`CampaignPersistence:PostgresSchema` 或连接串单值 `SearchPath`），拒绝未设置 Schema（默认回退 `public`）、显式 `public`、`pg_*`、`information_schema`、非法标识符、不存在的 Schema（绝不自动建库或建 Schema）、包含无关外部表的 Schema，以及 SQLite/PostgreSQL 混合配置。
   - 目标 Schema 须为空专用 Schema（0 张表，仅在 `--apply` 且源库预检完全通过后调用 `PostgresCampaignCheckpointRepository.InitializeAsync()` 初始化）或已初始化为空（精确 3 张检查点表、`schema_version = 1`、0 行数据）。目标非空时 fail-closed 拒绝写入（`migration_target_not_empty`）。
4. **并发锁、单事务原子性与历史原样保留**：
   - `--apply` 在单一 PostgreSQL 事务内先获取 Schema 级 `pg_advisory_xact_lock`，再以确定性顺序执行 `LOCK TABLE "<schema>"."campaign_checkpoints", "<schema>"."campaign_checkpoint_revisions" IN EXCLUSIVE MODE`，并在锁内重新校验目标表为空，阻断并发 `SaveAsync` 或并发迁移任务造成静默竞态。
   - 全量 `campaign_checkpoints` 与 `campaign_checkpoint_revisions` 在同一事务中按原始列与原始 `payload_utf8` 字节流式插入，**不回放 `SaveAsync`，也不按目标 `MaxRetainedRevisionsPerCampaign` 裁剪既有历史**，完整保留所有 revision 编号、时间戳、`scenario_*`、`payload_sha256`、`payload_bytes` 与 `RoomMembership.Players[*].RecoveryVerifier`。
5. **完整确定性清单（Full Deterministic Manifest）与提交后独立回读校验**：
   - 清单摘要（`sourceManifestSha256` / `targetManifestSha256`）按 `(campaign_id COLLATE "C" ASC)` 与 `(campaign_id COLLATE "C" ASC, checkpoint_revision ASC)` 长度前缀编码并覆盖**全部行元数据与校验摘要**（表类型、`campaign_id`、`room_id`、`schema_version`、`checkpoint_revision`、`game_revision`、`room_revision`、`scenario_id`/`scenario_version`/`scenario_sha256`、`created_at_utc`、`updated_at_utc`、`payload_sha256`、`payload_bytes`、排序后成员 `RecoveryVerifier` 摘要哈希以及总行数与总字节数），而非仅比对行数或单值哈希。
   - 事务提交后使用全新 `PostgresCampaignCheckpointRepository` 实例独立回读：执行 `ListCampaignsAsync`、逐条 `LoadLatestAsync` + `CanonicalCheckpointAdapter.Restore`、逐条 `LoadRevisionAsync`，并结合只读事务逐行校验 PostgreSQL 原始列与 `BYTEA` SHA-256，确认重建的 `targetManifestSha256` 与 `sourceManifestSha256` 完全一致。
6. **脱敏输出与失败零自动删除**：
   - 标准输出 / 标准错误与日志仅输出固定错误码、安全说明、计数、Schema 名称、清单 SHA-256 与提交状态；**绝不输出**连接串、密码、用户名、主机、文件路径、恢复证明（recovery proof）、恢复校验值（recovery verifier）、session token、AI Key、叙事/线索正文或原始异常细节。
   - 任何阶段失败均**绝不自动删除**目标 Schema、目标表或已有数据，并明确报告 `committed` 与 `commitState`（`not_attempted` / `rolled_back` / `committed` / `uncertain`）。

---

## 2. 精确 CLI 命令与环境变量

在 `multiplayer/server` 目录下执行（或对已发布二进制执行 `dotnet Trpg.Multiplayer.Api.dll migrate-checkpoints ...`）：

### 2.1 目标 PostgreSQL 环境变量（禁止混配 SQLite 键）

```powershell
# 确保当前 shell 未残留旧 SQLite 配置（混配会被 fail-closed 拒绝）
Remove-Item Env:CampaignPersistence__DatabasePath -ErrorAction SilentlyContinue
Remove-Item Env:CampaignPersistence__BusyTimeoutMilliseconds -ErrorAction SilentlyContinue

# 仅通过环境变量（或配置文件）提供 PostgreSQL 目标与专用非 public Schema
$env:CampaignPersistence__Provider = "postgresql"
$env:CampaignPersistence__PostgresConnectionString = "Host=127.0.0.1;Port=5432;Database=trpg_prod;Username=trpg_app;Password=<secret>"
$env:CampaignPersistence__PostgresSchema = "trpg_campaigns"
$env:CampaignPersistence__CommandTimeoutSeconds = "30"
```

### 2.2 命令行子命令与模式

```powershell
# 查看帮助（退出码 0）
dotnet run --project src/Trpg.Multiplayer.Api/Trpg.Multiplayer.Api.csproj -- migrate-checkpoints --help

# 1. 干跑预检（严格只读：校验 SQLite 快照 + 校验 PG 专用空 Schema，零写入）
dotnet run --project src/Trpg.Multiplayer.Api/Trpg.Multiplayer.Api.csproj -- migrate-checkpoints `
  --source-backup "E:\backups\trpg-campaigns-offline.sqlite" `
  --dry-run

# 2. 正式原子导入 + 提交后独立仓库回读验证
dotnet run --project src/Trpg.Multiplayer.Api/Trpg.Multiplayer.Api.csproj -- migrate-checkpoints `
  --source-backup "E:\backups\trpg-campaigns-offline.sqlite" `
  --apply

# 3. 仅验证（严格只读：比对源备份与目标 PG 的独立仓库回读结果与完整确定性清单）
dotnet run --project src/Trpg.Multiplayer.Api/Trpg.Multiplayer.Api.csproj -- migrate-checkpoints `
  --source-backup "E:\backups\trpg-campaigns-offline.sqlite" `
  --verify-only
```

### 2.3 退出码与 JSON 输出字段

- `0`：操作成功（或 `--help`）。
- `2`：CLI 参数非法、包含未允许/凭据类选项、配置缺失/混合或目标 Schema 不安全（未触碰目标库数据）。
- `1`：源库校验失败、目标非空/不兼容/不可用、事务回滚、验证不匹配或操作被取消（`Ctrl+C`）。

输出为固定字段的脱敏 JSON（成功写入 `stdout`，失败写入 `stderr`），包含：`command`、`mode`、`success`、`errorCode`、`message`、`committed`、`commitState`、`sourceUnchanged`、`verificationPassed`、`targetSchema`、`targetSchemaState`、`sourceCampaignCount`、`sourceRevisionCount`、`sourceTotalPayloadBytes`、`sourceManifestSha256`、`targetCampaignCount`、`targetRevisionCount`、`targetTotalPayloadBytes`、`targetManifestSha256`、`rollbackGuidance`。

---

## 3. 标准备份、迁移、切换（Cutover）与回滚流程

### 3.1 迁移前离线备份准备

1. **停止写入窗口**：停止使用原 SQLite 文件的联机服务端进程，确保无活跃房间正在保存检查点。
2. **生成自包含离线备份**：
   - 推荐方式：使用 SQLite `VACUUM INTO '<backup-path>';` 生成独立单文件一致性备份；或在服务端完全退出、确认无 `-wal` / `-shm` / `-journal` 文件后复制主 `.sqlite` 文件到独立备份目录。
   - 记录备份文件 SHA-256（例如 PowerShell `Get-FileHash -Algorithm SHA256 <backup-path>`），保留原 SQLite 文件与离线备份直至切换稳定。
3. **预先准备目标 PostgreSQL 专用 Schema**：
   - 在目标数据库中由 DBA/管理员手工创建专用空 Schema（例如 `CREATE SCHEMA trpg_campaigns;`）并授予应用账号相应权限；迁移工具绝不自动创建数据库或 Schema。

### 3.2 预检、导入与独立验证

1. 执行 `--dry-run`，确认退出码为 `0`、`committed: false`、`sourceUnchanged: true`、`targetSchemaState` 为 `empty_uninitialized` 或 `initialized_empty`，记录 `sourceManifestSha256`、`sourceCampaignCount`、`sourceRevisionCount`。
2. 执行 `--apply`，确认退出码为 `0`、`committed: true`、`commitState: "committed"`、`verificationPassed: true`，且 `targetManifestSha256 == sourceManifestSha256`。
3. （可选复核）核对源离线备份文件 SHA-256 与迁移前完全一致，且源备份目录未新增任何文件；如需随时二次审计，可执行 `--verify-only`。

### 3.3 服务切换（Cutover）与上线验收

1. 切换服务配置：移除 `CampaignPersistence__DatabasePath`（及 SQLite 专属参数），配置 `CampaignPersistence__Provider=postgresql`、`CampaignPersistence__PostgresConnectionString` 与 `CampaignPersistence__PostgresSchema=<dedicated_schema>`。
2. 启动服务端并检查 `/health` 返回 `200 OK`。
3. 使用既有战役的房主与成员**原始 recovery proof** 执行恢复验证，确认场景 pin、私有线索隔离与后续检查点保存均正常推进。

### 3.4 失败处置与回滚策略（重要）

1. **导入未提交失败（`commitState: "not_attempted"` 或 `"rolled_back"`）**：
   - PostgreSQL 事务已回滚，未写入任何检查点行，源 SQLite 备份未修改；工具不会自动删除目标表或 Schema。
   - 排查故障原因（如源备份损坏、目标非空、网络超时）后，可继续沿用原 SQLite 启动服务或按需清理空测试 Schema 后重试。
2. **提交结果不确定（`commitState: "uncertain"`）或提交后验证失败（`committed: true, verificationPassed: false`）**：
   - 工具不会自动删除目标数据；切勿盲目覆盖或直接切流量。
   - 先使用 `--verify-only` 检查目标状态；若确认目标处于异常或脏状态且**尚未开放 PostgreSQL 写入流量**，由运维人工审慎决定新建独立空 Schema 重跑导入。
3. **切换前（尚无任何新写入落入 PostgreSQL）回滚**：
   - 仅在 **PostgreSQL 尚未接受任何新检查点写入（包括恢复时的 recovery proof 轮换写入）之前**，将服务配置切回原 `CampaignPersistence:DatabasePath` 并重启即可安全回退到原 SQLite。
4. **切换后（PostgreSQL 已接受新写入）不可直接简单回退**：
   - 一旦服务端切到 PostgreSQL 并接受了新的检查点保存或成员恢复写入，**简单切回旧 SQLite 不会保留 PostgreSQL 上的新写入数据**，会导致进度回退或成员已轮换的 recovery proof 失效。
   - 切换后若需回退，必须先冻结写入窗口并执行**人工协同对账/导出合并（coordinated reconciliation）**，切勿假设直接改回配置即可无损回滚。

---

## 4. 有界内存、流式处理与显式限制及依据

为兼顾“熟人固定小团自托管”定位与单事务原子性安全，迁移器采用**流式单行读写 + 显式上限**：

- **流式负载内存占用有界**：读取源 SQLite 与写入目标 PostgreSQL 均通过 `DbDataReader` 逐行流式处理，同一时刻内存中最多仅驻留 **1 条检查点载荷**（上限 `CheckpointProtocol.MaxPayloadBytes = 1 MiB`），不将整库 `BLOB`/`BYTEA` 一次性加载进内存，也不使用 EF Core `ChangeTracker` 累积批量实体。
- **默认单事务上限（`CheckpointMigrationLimits.Default`）**：
  - 单条检查点载荷：`<= 1 MiB`（与 `CheckpointProtocol.MaxPayloadBytes` 一致）。
  - 最大战役数：`MaxCampaigns = 2,048`（内存中仅保存紧凑行元数据摘要，每条约数百字节，总量 < 1 MiB；远高于单次列表上限 `MaxListCampaignsCount = 256`）。
  - 单战役最大保留历史数：`MaxRevisionsPerCampaign = 256`（高于运行期上限 `MaxRetainedRevisionsPerCampaign = 64`，避免拒绝合法历史备份同时防止恶意构造）。
  - 总历史行数：`MaxTotalRevisionRows = 32,768`。
  - 全部行总载荷字节数：`MaxTotalPayloadBytes = 256 MiB`（用于约束单一原子 PostgreSQL 事务的 WAL 体积、独占表锁持有时间与命令超时风险）。
- 超出任一上限时在源预检阶段 fail-closed 返回 `migration_source_limit_exceeded`，不触碰目标 PostgreSQL。

### 已知非目标与限制

- 不支持对正在被服务端写入的活跃 SQLite 文件执行在线热迁移；必须先制作一致性离线备份。
- 不支持向已有数据的目标表增量合并或覆盖写入；仅支持空专用 Schema 一次性原子导入。
- 不自动创建数据库或 Schema，不安装/启用 `pgvector` 或 RAG 扩展。
- 源库与目标库均要求 `StorageSchemaVersion = 1` 且仅包含既有 3 张检查点表。

---

## 5. 父级 DC 独立验证命令清单

在 `multiplayer/server` 目录下执行：

```powershell
# 1. 还原、构建与格式校验
dotnet restore src/Trpg.Multiplayer.Api/Trpg.Multiplayer.Api.csproj
dotnet restore tests/Trpg.Multiplayer.Api.Tests/Trpg.Multiplayer.Api.Tests.csproj
dotnet build tests/Trpg.Multiplayer.Api.Tests/Trpg.Multiplayer.Api.Tests.csproj --no-restore
dotnet format src/Trpg.Multiplayer.Api/Trpg.Multiplayer.Api.csproj --verify-no-changes
dotnet format tests/Trpg.Multiplayer.Api.Tests/Trpg.Multiplayer.Api.Tests.csproj --verify-no-changes

# 2. 离线全量回归（real PG 测试在未设置环境变量时将诚实 Skipped）
Remove-Item Env:TRPG_TEST_POSTGRES_CONNECTION_STRING -ErrorAction SilentlyContinue
dotnet test tests/Trpg.Multiplayer.Api.Tests/Trpg.Multiplayer.Api.Tests.csproj --no-build

# 3. 针对独立隔离的临时 PostgreSQL 18.4 实例运行全部真实 PG 持久化与迁移测试
#    （每个测试自动创建并清理独立的 trpg_p6a_* schema，不触碰 public）
$env:TRPG_TEST_POSTGRES_CONNECTION_STRING = "Host=127.0.0.1;Port=<isolated_port>;Database=<disposable_test_db>;Username=<test_user>;Password=<test_pass>"
dotnet test tests/Trpg.Multiplayer.Api.Tests/Trpg.Multiplayer.Api.Tests.csproj --no-build --filter "FullyQualifiedName~Trpg.Multiplayer.Api.Tests.Persistence"
Remove-Item Env:TRPG_TEST_POSTGRES_CONNECTION_STRING
```
