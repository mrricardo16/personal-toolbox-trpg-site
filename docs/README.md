# Project Documentation Index

## Purpose

本目录是 TRPG AI 主持助手的 authoritative project summary。

```text
ChatGPT Project = 完整设计历史、讨论与被否决方案
Git / docs      = 当前已确认结论、动态状态、施工边界
Codex / Agent   = 读取 docs + current repository 后执行工程任务
```

Repository 动态事实仍必须在施工前重新验证。

---

# Recommended Reading Order

1. [HANDOFF.md](HANDOFF.md)
2. [CURRENT_STATE.md](CURRENT_STATE.md)
3. [DESIGN_PRINCIPLES.md](DESIGN_PRINCIPLES.md)
4. [ARCHITECTURE.md](ARCHITECTURE.md)
5. [MULTIPLAYER_PLAN.md](MULTIPLAYER_PLAN.md)
6. [DECISION_LOG.md](DECISION_LOG.md)
7. [REJECTED_IDEAS.md](REJECTED_IDEAS.md)
8. [PRODUCT_VISION.md](PRODUCT_VISION.md)
9. [CONTEXT_MAP.md](CONTEXT_MAP.md)
10. [../KEYWORDS.md](../KEYWORDS.md)

---

# Documents

## HANDOFF.md
5 分钟接手文档：Current Goal、Phase、baseline、architecture、principles、Do Not Do、next task、open questions。

## CURRENT_STATE.md
动态事实：version、Schema、Protocol、regression、output、current phase、completed/next、risks、technical debt。施工前 MUST 再从 Repository 验证。

## DESIGN_PRINCIPLES.md
不能轻易破坏的原则，包括 AI/程序职责、Player Intent、Server Authoritative、projection、credential、small migration、test preservation。

## ARCHITECTURE.md
当前已确定的 Single Player、AI Protocol、Save Schema、Multiplayer Client/Server、Authority、State Layers、SignalR、Persistence、Deployment、Repository 与 rule migration direction。

## MULTIPLAYER_PLAN.md
Phase 1–5 历史/当前交付边界、Phase 6–10 正式后续路线（PostgreSQL + pgvector、本地 RAG、长期记忆、AI KP、自托管）及暂缓范围。

## DECISION_LOG.md
ADR。尤其记录后续决定如何 supersede 旧方案。

## REJECTED_IDEAS.md
防止旧方案复活：full Vue rewrite、Browser Multiplayer authority、per-player AI、Phase 1 DB/Redis、Sites authoritative backend、full rule rewrite 等。

## PRODUCT_VISION.md
产品定义：项目是什么/不是什么、Single Player 价值、AI KP 定位、Multiplayer 愿景、BYOK、future roadmap、Project/Codex workflow。

## CONTEXT_MAP.md
用 date、conversation/file title、keywords 映射回 ChatGPT Project 历史，不依赖临时 turn/file citation。

## KEYWORDS.md
位于 `docs/`，作为 Codex Context Retrieval Index。

---

# Source Priority

## Implementation Facts

```text
Current Repository
>
CURRENT_STATE.md
>
old audit
>
old chat
```

## Design Decisions

```text
newer explicit ADR/docs
>
newer explicit conversation decision
>
older audit
>
older exploratory discussion
```

## Unknowns

无法确认时标记：

```text
OPEN QUESTION / NEED USER CONFIRMATION
```

不要自动生成折中方案。

---

# Current Documentation Status

本包初版生成于 2026-08-14（Dedicated Repository Bootstrap：迁移稳定 Single Player、适配 standalone CI、固化 Context Docs）。

**当前对齐状态（验收技术基线 `3563c39`，交付候选待合入与推送）**：

- Single Player v1.6.10（892 PASS / 0 FAIL，唯一入口 `outputs/trpg-dm-assistant.html`）保持独立完整。
- Multiplayer Phase 5 已完成交付（基线 `de9fad9`）；固定朋友群体自托管路线与 ADR-026/027 已纳入核心文档，社区、公开匹配、真人 KP 与平台账号/计费继续暂缓。
- **Phase 6A 全部技术验收项已在基线 `3563c39` 全部通过（PASS）**：包括 PostgreSQL 18.4 检查点兼容持久层（`207cb91`）、SQLite→PostgreSQL 无损离线迁移 CLI（`17fa71f`）、真实浏览器迁移/双库备份恢复验收（`82eef76`）以及 `pgvector 1.0.0` + `.NET`/EF Core 8 测试侧兼容探测（`3563c39`，`2026-12-09` PID `49080` exit `0` 耗时 `152.95s`）。最新实测门禁：后端去重 **1167/1167** 通过（离线 `1146` 通过/`21` 真实库跳过；隔离持久层 `80/80` 通过，含 `17` 项 PG 检查点 + `4` 项真实向量探测，新增 `18` 项向量用例 = `14` 护栏 + `4` 实测；仅测试项目引入 `Pgvector 0.3.2` / `Pgvector.EntityFrameworkCore 0.2.2`，生产依赖与正常 SQLite/PG 启动零改动）、前端 **177/177** + 构建通过（PID `11408`）、浏览器端到端 **15/15** 通过（合成 AI 网关，非真实大模型）。脱敏门禁报告位于 `reports/phase-6a-1-postgresql-acceptance.md`、`reports/phase-6a-migration-acceptance.md`、`reports/phase-6a-browser-backup-acceptance.md` 与 `reports/phase-6a-pgvector-acceptance.md`。
- 本机既有 `5432` PostgreSQL 服务全程保持 `Running` 且未受影响，临时隔离集群已停止清理；SQLite 保持可用，尚未迁移任何真实在线战役，亦未实施 RAG 业务表或嵌入模型落地。**当前处于 Phase 6A 交付候选阶段，待父级评审、合入并推送远端（尚未推送至远程仓库）**；正式交付完成后下一步进入 **Phase 6B**（本地检索基础设施）。
- 根目录 [../README.md](../README.md) 现已汇总新机器完整环境依赖、`.NET SDK`/`.slnx` 要求、安装、启动与全部 Phase 6A 门控验收指引，并完整保留单人版历史记录。**后续强制维护规则**：今后任何新增环境依赖、端口、配置项、安装步骤或验证命令均须同步维护至根目录 `README.md`。
