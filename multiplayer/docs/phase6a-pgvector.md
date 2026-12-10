# Phase 6A — pgvector .NET Compatibility Probe & Pre-Design

## 1. 目标与边界

本文件记录 Phase 6A 最后一个技术前置项——**`PostgreSQL 18.4 + pgvector + .NET 8 / Npgsql / EF Core 8` 仅测试侧兼容性探测与未来 RAG 存储前置约束**：

- **零生产依赖与运行时改动**：不修改 `Trpg.Multiplayer.Api.csproj`，不升级 `.NET 8` / `EF Core 8` / `Npgsql 8.0.9`，不修改现有检查点持久化（3 张表），正常服务启动与常规回归完全不要求 `pgvector` 扩展。
- **仅测试侧探测（Test-Only Probe）**：仅在 `Trpg.Multiplayer.Api.Tests` 中新增独立探测测试文件与测试专用锁定依赖，用于实证 .NET 与真实 `pgvector` 扩展的端到端互通。
- **禁止过早实现 RAG 或业务表**：本阶段不新增任何 RAG 业务表、分块/入库流程或检索接口，不提前进入 Phase 6B / Phase 6C 实现。

---

## 2. 原生官方 `pgvector` 版本、构建安装与实机验证记录

> **当前验证状态（2026-12-09，技术基线 `3563c39`）：全部 Phase 6A 技术验收已通过（PASS），当前交付候选待父级合入与推送（尚未推送至远程仓库）。** 详见最终脱敏门禁报告：[reports/phase-6a-pgvector-acceptance.md](../../reports/phase-6a-pgvector-acceptance.md)。

### 2.1 锁定上游版本与实测构建产物

- **上游仓库**：官方 `pgvector/pgvector`
- **锁定版本**：`v1.0.0`
- **锁定 Commit**：`5ffa949c3f286ec8fe3b37ec4c17dd24d2522afc`
- **构建工具链**：Windows x64 官方 MSVC x64 `nmake`（使用仓库自带 `Makefile.win`）+ Windows SDK `10.0.26100`
- **目标数据库版本**：本机已验证的 PostgreSQL `18.4`（x64）
- **已安装原生 `vector.dll` SHA-256**：`F925BD887A3A879E18D59DBE97B816E6922E1888C00C93EEA248A45E4AF8ECD2`

### 2.2 已执行的安装与隔离 Provisioning 约束（父级 DC 实测）

1. 在 `x64 Native Tools Command Prompt for VS` 环境中，检出官方 `pgvector` commit `5ffa949c3f286ec8fe3b37ec4c17dd24d2522afc`，设置 `PGROOT` 指向本机 PostgreSQL 18.4 安装根目录并执行官方 `nmake /F Makefile.win`。
2. **仅安装缺失的扩展文件**：只向 PostgreSQL 18.4 的 `lib/` 与 `share/extension/` 复制当前缺失的 `pgvector` 扩展产物（如 `vector.dll`、`vector.control`、`vector--*.sql`），不覆盖既有二进制，不改动 PostgreSQL 全局配置（如 `postgresql.conf` / `pg_hba.conf`）。
3. **严禁触碰既有或生产数据库**：不在默认 `5432` 服务或任何现有数据库中执行 `CREATE EXTENSION`。
4. 由父级 DC 在独立隔离的临时 PostgreSQL 18.4 实例（loopback 地址、非 `5432` 端口、专用一次性测试数据库）中显式执行 `CREATE EXTENSION vector;`，随后再运行测试侧探测。

---

## 3. 测试专用 .NET 依赖与安全探测调用

### 3.1 测试项目锁定依赖

仅向 `multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Trpg.Multiplayer.Api.Tests.csproj` 添加测试专用固定版本依赖（生产项目 `Trpg.Multiplayer.Api.csproj` 保持零变更）：

| 包名 | 固定版本 | 配套基线说明 |
| :--- | :--- | :--- |
| `Pgvector` | `0.3.2` | 提供 `Pgvector.Vector` 与 `NpgsqlDataSourceBuilder.UseVector()`；适配 `Npgsql 8.0.9` |
| `Pgvector.EntityFrameworkCore` | `0.2.2` | 官方文档指定的 EF Core 8 兼容线；适配 `Npgsql.EntityFrameworkCore.PostgreSQL 8.0.0` 与 `EF Core 8.0.10` |

> 已于 `2026-12-09` 由父级独立 DC 门禁完成联网 `dotnet restore` 与构建验证：依赖解析正常、零告警、`Trpg.Multiplayer.Api.csproj` 生产依赖与常规 SQLite/PostgreSQL 服务启动均零改动。

### 3.2 探测测试覆盖项与安全护栏

探测代码位于 `multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Persistence/PgvectorCompatibilityProbeTests.cs`，覆盖：

1. **连接串安全护栏单元测试（常驻运行，无需数据库）**：校验仅允许 loopback 主机（`127.0.0.1` / `localhost` / `::1`）、显式非 `5432` 端口、专用非系统数据库（拒绝 `postgres` / `template0` / `template1`）、单行无多主机，且报错不泄露密码。
2. **扩展存在性与参数维度往返**：查询 `pg_catalog.pg_extension` 确认 `vector` 扩展已由父级 DC 预先安装（测试永不执行 `CREATE EXTENSION` / `DROP EXTENSION`）；验证 `vector(4)` 与 `vector(1024)` 参数写入/读回与 `vector_dims()` 精确匹配，以及维度不匹配时触发 PostgreSQL `22xxx` 数据异常拒绝。
3. **合成嵌入精确余弦近邻排序**：使用打乱插入顺序的合成单位向量验证 `ORDER BY embedding <=> @query ASC` 返回精确顺序与余弦距离。
4. **EF Core 8 映射、SQL 翻译与查询**：通过 `UseNpgsql(dataSource, o => o.UseVector())` 与 `.CosineDistance(...)` 验证写入、`ToQueryString()` 含 `<=>` 服务端翻译及近邻回读。
5. **HNSW 余弦索引建表与查询**：在唯一测试 schema 内创建 `USING hnsw (embedding vector_cosine_ops)`，校验 `pg_am` / `pg_get_indexdef`，在事务内 `SET LOCAL enable_seqscan = off` + `SET LOCAL hnsw.ef_search = 64` 下以 `EXPLAIN` 验证命中 HNSW `Index Scan` 并返回预期 Top-3 近邻。

### 3.3 隔离与 Skip/Fail 契约

- 仅读取独立环境变量 **`TRPG_TEST_PGVECTOR_CONNECTION_STRING`**（不复用 `TRPG_TEST_POSTGRES_CONNECTION_STRING`）。
- 环境变量未设置或为空 -> 所有真实探测 `[PgvectorFact]` 诚实报告为 **`Skipped`**。
- 环境变量已设置但不符合安全护栏，或目标一次性库未安装 `vector` 扩展 -> **立即失败（Fail）**，绝不自动安装扩展。
- 每个真实测试创建并仅清理自己的唯一 schema（`trpg_p6a_vec_<guid>`），绝不删除扩展、绝不触碰 `public` 或其他 schema。

### 3.4 父级 DC 调用命令清单

在 `multiplayer/server` 目录下执行（由父级 DC 负责）：

```powershell
# 1. 还原、构建与格式校验（确认生产项目依赖无变化、测试项目恢复 Pgvector 0.3.2 / Pgvector.EntityFrameworkCore 0.2.2）
dotnet restore tests/Trpg.Multiplayer.Api.Tests/Trpg.Multiplayer.Api.Tests.csproj
dotnet build tests/Trpg.Multiplayer.Api.Tests/Trpg.Multiplayer.Api.Tests.csproj --no-restore
dotnet format src/Trpg.Multiplayer.Api/Trpg.Multiplayer.Api.csproj --verify-no-changes
dotnet format tests/Trpg.Multiplayer.Api.Tests/Trpg.Multiplayer.Api.Tests.csproj --verify-no-changes

# 2. 未设置环境变量时运行：安全护栏单元测试通过，4 条真实 pgvector 探测诚实 Skipped
Remove-Item Env:TRPG_TEST_PGVECTOR_CONNECTION_STRING -ErrorAction SilentlyContinue
dotnet test tests/Trpg.Multiplayer.Api.Tests/Trpg.Multiplayer.Api.Tests.csproj --no-build --filter "FullyQualifiedName~PgvectorCompatibilityProbeTests"

# 3. 针对父级 DC 独立隔离的 PG 18.4 + pgvector 一次性测试库运行真实探测
$env:TRPG_TEST_PGVECTOR_CONNECTION_STRING = "Host=127.0.0.1;Port=<non_5432_isolated_port>;Database=<disposable_pgvector_db>;Username=<test_user>;Password=<test_pass>"
dotnet test tests/Trpg.Multiplayer.Api.Tests/Trpg.Multiplayer.Api.Tests.csproj --no-build --filter "FullyQualifiedName~PgvectorCompatibilityProbeTests"
Remove-Item Env:TRPG_TEST_PGVECTOR_CONNECTION_STRING -ErrorAction SilentlyContinue
```

### 3.5 实机独立 DC 验收结果（基线 `3563c39`，`2026-12-09`）

- **后端与 `pgvector` 独立门禁**：`2026-12-09`，PID `49080`，exit `0`，耗时 `152.95s`（`restore` / `build` / `format` 全 PASS）。
  - 离线全量回归：**`1146` 通过，`0` 失败，`21` 项真实库测试诚实跳过**（17 项 PG 检查点/迁移 + 4 项真实 `pgvector` 探测）。
  - 隔离真实持久层套件：**`80` 通过，`0` 失败，`0` 跳过**（覆盖全部 21 项真实库用例与重叠的离线持久层单测）；**后端去重合计 `1167/1167` 通过**。
  - 新增 **`18`** 项向量探测用例（`14` 项连接串安全护栏单测 + `4` 项真实向量探测）：验证独立隔离 PostgreSQL `18.4` 库中 `CREATE EXTENSION vector` 成功（`extversion = 1.0.0`）、相同向量精确余弦距离为 `0`、`vector(4)`/`vector(1024)` 往返与维度校验、精确余弦近邻排序、EF Core 8 映射与 `<=>` SQL 翻译、以及 HNSW（`vector_cosine_ops`）实际 `Index Scan` 查询。
- **前端与浏览器基线**：独立前端门禁 PID `11408`（exit `0`）通过 **`177/177`** Vitest 单测与生产构建；Phase 6A 真实浏览器迁移与双库备份恢复验收已通过 **`15/15`** 断言（使用确定性合成 AI 网关，非真实外部大模型，见 [reports/phase-6a-browser-backup-acceptance.md](../../reports/phase-6a-browser-backup-acceptance.md)）。
- **隔离与交付边界**：本机既有 `5432` PostgreSQL 服务全程保持 `Running` 且未受影响，临时隔离集群已停止清理；尚未迁移任何真实在线战役，亦未落地任何 RAG 业务表或嵌入模型代码。当前 `3563c39` 仅完成技术验收并处于 Phase 6A 交付候选待合入/推送状态（不宣称远端已推送）；待正式交付完成后再启动 Phase 6B。今后任何新增依赖、端口、配置或验证步骤须同步维护至根目录 [README.md](../../README.md)。

---

## 4. 未来 Phase 6B / 6C 检索与向量存储设计约束（仅前置设计，未实现）

以下设计用于约束后续 Phase 6B（RAG 检索）与 Phase 6C（知识库/长期记忆），**本阶段不落表、不编码实现**：

1. **精确检索优先（Exact-First Retrieval）**：
   - 先基于确定性结构化边界过滤（如战役 ID、剧本版本、NPC/玩家可见性边界、权威实体标签、关键词/全文精确匹配），严禁让向量相似度越权泄漏隐藏线索或跨战役记忆。
   - 在熟人固定小团、单战役候选规模较小（数百至数千片段）的场景下，优先在过滤后的小候选集上使用精确余弦距离计算（`<=>`），仅在实测延迟确有需要时启用近似索引，避免过早引入召回损耗。
2. **Embedding 模型候选：`BGE-M3`（1024 维，非最终选型）**：
   - 当前将 **`BGE-M3`（1024-d，cosine）** 作为优先评估候选（中英文跑团文本质量稳定，且本次探测已覆盖 `vector(1024)` 参数往返）。
   - **明确说明**：`BGE-M3` 仅为当前候选，**并非最终锁定选型**；最终是否采用 `BGE-M3` 或其他多语言 Embedding、维度大小、本地部署 vs API 调用、归一化与切块策略均留待 Phase 6B 基准评测后再正式定稿。
3. **独立未来 RAG Schema 与索引隔离**：
   - 未来 RAG / 知识库向量表必须部署在**独立的专用 schema**（与现有检查点 schema 及 3 张检查点表 `persistence_schema_metadata`、`campaign_checkpoints`、`campaign_checkpoint_revisions` 完全解耦），避免向量索引重建影响检查点主路径。
   - 索引表需记录模型标识、版本号与维度元数据；采用固定维度 `vector(D)`，按需创建 `HNSW`（`vector_cosine_ops`）以支持增量写入与免离线训练；更换 Embedding 模型时通过独立新表/重建索引平滑切换。
   - 本阶段严格不创建任何 RAG 业务表、Embedding 客户端或检索服务。
