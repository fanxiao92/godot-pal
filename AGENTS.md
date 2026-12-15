# Agent Instructions

1. **语言与工作区保全**：使用中文沟通（命令、标识符与原始诊断保留原文）。开工前核对当前仓库、分支、HEAD 与未提交改动；保留已有改动，遇重叠脏改动先暂停确认。
2. **授权边界**：提交、推送、合并、依赖/工具链升级、分支保护修改与远端写操作须获明确授权。
3. **版权与参考源边界**：真实原版/派生资源、外部 `.pck` 资产包、版权截图与本机私密路径永不入库、永不上传；`reference/sdlpal/` C 源码仅作只读规格参考（公式、opcode 与数据语义以此为准），不编译不运行；忠实移植与扩展分开说明。
4. **本地引擎并发隔离与进程隐私**：以 git worktree 为本地 Godot 并行隔离单位——单 worktree 内严格串行（worktree 级引擎锁 + 进程级 `user://`/着色器缓存隔离，`_sc_`/`._sc_` 自包含模式 fail-closed），跨 worktree 允许在分级全局护栏锁保护下隔离并发（真实 GPU E2E 默认配额 `2`，金图基线刷新与 Reference Oracle 仍全局互斥，详见 [ADR-0014](docs/adr/0014-multi-worktree-godot-concurrency-and-external-pck.md)）；正常执行直接依赖 `Makefile` / `Pal.Cli` 分级护栏锁，仅在锁超时或异常排障时做进程检查（仅读取 PID/Name，发现未知 Godot 进程先暂停确认归属，绝不擅自结束）。
5. **异常止损与验证不可互代**：统一入口为根目录 `Makefile`（底层委托 .NET 跨平台 `tools/Pal.Cli`）；同时核对退出码与 TRX/`run-summary.json`，门内不自动重试。遇崩溃、超时、中止或未知退出立即保留现场停止，不重跑或放宽断言。Unit、headless、GPU 像素与人工桌面观感不可互相替代；实机不过关严禁改数值/逻辑作弊。
6. **按需导航**：验证选层、T3 实机 E2E、纯 .NET 静态查询（`make inspect`）与离线求解（`make solve-battle`）先读 [docs/README.md](docs/README.md) 与 [e2e-verify](.agents/skills/e2e-verify/SKILL.md)；代码审查判断标准见 [CODING_STANDARDS.md](CODING_STANDARDS.md)。
