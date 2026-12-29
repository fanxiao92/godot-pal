# Agent Instructions

1. **语言与工作区保全**：使用中文沟通（命令、标识符与原始诊断保留原文）。开工前核对当前仓库、分支、HEAD 与未提交改动；保留已有改动，遇重叠脏改动先暂停确认。
2. **授权边界**：特性分支上验证通过后可按需 `git commit`、`git push` 及创建/更新 PR；**禁止未经明确授权**向 `main` 直接推送、执行 `--force` 强推、合并 PR、删除远端分支、修改分支保护或升级依赖/工具链。
3. **版权与参考源边界**：真实原版/派生资源、外部 `.pck` 资产包、版权截图与本机私密路径永不入库、永不上传；`reference/sdlpal/` C 源码仅作只读规格参考（公式、opcode 与数据语义以此为准），不编译不运行；忠实移植与扩展分开说明。
4. **本地引擎并发隔离与进程隐私**：统一通过 `Makefile` / `Pal.Build` 自动加锁运行本地 Godot（跨 worktree 并发配额与隔离机制见 [ADR-0014](docs/adr/0014-multi-worktree-godot-concurrency-and-external-pck.md)）；仅在锁超时或异常排障时做进程检查（仅读取 PID/Name，发现未知 Godot 进程先暂停确认归属，绝不擅自结束）。
5. **异常止损与验证不可互代**：统一入口为根目录 `Makefile`（底层委托 .NET 跨平台 `tools/Pal.Build`）；同时核对退出码与 TRX/`run-summary.json`，门内不自动重试。遇崩溃、超时、中止或未知退出立即保留现场停止，不重跑或放宽断言。Unit、headless、GPU 像素与人工桌面观感不可互相替代；实机不过关严禁改数值/逻辑作弊。
6. **提交、推送与合入**：按[验证指南](docs/testing.md)预览并执行影响计划，高风险全量；报告实跑、计划豁免和未验证项。影子报告不授权减测。合入前核对[主干故障与恢复记录](docs/ci-recovery.md)；主干异常即停普通合入，仅限明确授权的恢复修改，原问题处理且最新主干完整通过后才解除。
7. **按需导航**：
   - 系统全景与术语：见 [ARCHITECTURE.md](ARCHITECTURE.md)、[GLOSSARY.md](GLOSSARY.md) 与 [docs/README.md](docs/README.md)。
   - 验证选层与测试入口（增量选测、单测、无版权引擎测试、`make inspect`、`make solve-battle`）：见 [docs/testing.md](docs/testing.md) 与 [change-verify](.agents/skills/change-verify/SKILL.md)；本地实机 GPU E2E 见 [e2e-verify](.agents/skills/e2e-verify/SKILL.md)。
   - 代码审查判断标准：见 [CODING_STANDARDS.md](CODING_STANDARDS.md)。
   - 上下文防漂移审计（`AGENTS.md` 超软阈值、里程碑收尾、模型升级或规则冲突）：见 [context-audit](.agents/skills/context-audit/SKILL.md)。
   - 持续架构巡检与重构闭环（识别器、重构器、校准集与护栏固化）：见 [docs/agents/arch-patrol/README.md](docs/agents/arch-patrol/README.md)、[arch-scout](.agents/skills/arch-scout/SKILL.md) 与 [arch-refactor](.agents/skills/arch-refactor/SKILL.md)。

## Agent skills

### Issue tracker

Issues and specs for this repo are tracked in GitHub Issues (`fanxiao92/godot-pal`) via the `gh` CLI. See [docs/agents/issue-tracker.md](docs/agents/issue-tracker.md).

### Triage labels

Canonical five-role triage label vocabulary (`needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, `wontfix`). See [docs/agents/triage-labels.md](docs/agents/triage-labels.md).

### Domain docs

Single-context layout (`GLOSSARY.md` at repo root + `docs/adr/`). See [docs/agents/domain.md](docs/agents/domain.md).
