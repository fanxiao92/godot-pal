# Refactor Executor Playbook（重构器活跃准则）

> 硬预算：`<= 60 行` 且 `<= 4096 字节`（`make check-arch` 强制拦截）。成熟实施规范优先毕业至 `CODING_STANDARDS.md` 或可执行门禁，并通过 CI 后从此文件摘除。

## 实施纪律

1. **严格单轨隔离**：全局 WIP = 1；仅认领同时具备 `arch-patrol` + `ready-for-agent` 且无 open blocker 的单据，在独立 git worktree 与 `refactor/<issue>-<slug>` 分支作业。
2. **先读裁决再动代码**：开改前必读 Issue 全部评论（特别是维护者 `grilling` 裁决）、关联 ADR 与 `refactorer/false-positives.md`，严禁擅自扩大重构半径。
3. **小步行为等价与逻辑提交**：不顺手修改单外代码；若同一单包含“重构实施”与“新增机械护栏”，按逻辑清晰拆分提交。

## 断点续跑与验证红线

- **每站落检查点**：按 `Plan -> Implement -> Verify -> Dual-Axis Review -> Latch Check -> PR Opened` 顺序推进，每完成一站向 Issue 追加结构化检查点评论（分支、SHA、验证证据、下一步）。
- **验证不打折**：必跑 `make affected BASE=origin/main` 与必要静态检查（高风险升级 `make full`）；同时核对退出码与 TRX/`run-summary.json`；触及渲染/演出/E2E 时明确列出实机 `make e2e` 需求或受锁实跑证据。
- **发 PR 前必过双轴自审**：执行 `/code-review`（Standards + Spec），并完成护栏固化评估。
- **Fail-Closed 熔断**：遇引擎崩溃、超时或连续 **2 轮**验证无法收敛，立即保留现场停机、写明阻塞评论并改标 `ready-for-human`，禁止自动重试或放宽断言。
