# ADR-0014：多 git worktree 并行运行本地 Godot、独立只读 `.pck` 挂载与分级护栏锁

- **状态**：Accepted
- **日期**：2026-12-07
- **关联规格**：[父规格 #435](https://github.com/fanxiao92/godot-pal/issues/435)（实施子票 [#436](https://github.com/fanxiao92/godot-pal/issues/436)、[#437](https://github.com/fanxiao92/godot-pal/issues/437)、[#438](https://github.com/fanxiao92/godot-pal/issues/438)、[#439](https://github.com/fanxiao92/godot-pal/issues/439)）
- **演进关系**：演进 [ADR-0013](0013-segmented-gpu-e2e-driver-and-four-layer-gates.md) §2 中的“全局无条件串行锁”条款为“单 worktree 内串行、跨 worktree 隔离并发 + 分级全局护栏锁”（完整保留单条主线战役分段检查点串行接力）；完整维持 [ADR-0012](0012-local-reference-oracle-and-isolation.md) 中仓外 Reference Oracle 的独占互斥与合规隔离边界；复用 [ADR-0010](0010-windows-shell-export-and-external-pck-assets.md) 与 [ADR-0011](0011-external-asset-size-optimization.md) 的外部原生 `.pck` 资产包契约。

## 背景

在早期散文件资产缓存阶段（约 2.66 GB / 21 万+ 文件及频繁 Godot 资源导入），`./pal.ps1` 与各资源准备脚本通过单一全局排他锁和“本机存在任意 Godot 进程即中止”的硬阻断，避免导入缓存损坏与进程互踩。

随着 [ADR-0011](0011-external-asset-size-optimization.md) 落地，全量外部原生资产包（`pal-assets.pck` + `pal-audio.pck`，`FormatVersion = 2`）体积已降至约 77 MB，彻底剥离散文件 `.png`/`.ctex` 依赖。此时“无条件全局串行”成为多 git worktree 并行开发与验证的主要吞吐量瓶颈：

1. 不同 worktree 的工程文件与 `.artifacts/` 产物天然隔离，却仍被全局单锁和脚本内联全局进程检测强行串行化；
2. 即使放开全局单锁，不同 worktree 的同名 Godot 工程默认仍共用操作系统 `user://`（日志、默认存档槽、桌面设置、分段检查点临时存档）与着色器缓存，贸然并发会产生静默串扰；
3. 实机 GPU E2E 运行器此前默认走共享散文件缓存与 `src/Pal.Game/Assets/T3Real` 目录链接，并发运行时可能争抢共享缓存写入、金图基线写入、GPU 显存/调度或 Reference Oracle 物理桌面焦点。

## 决策

### 1. 以 git worktree 为并行隔离单位 + 进程级 `user://` 与着色器缓存隔离

- **Worktree 级引擎锁（`engine`）**：将全局单把引擎锁拆分为按规范化仓库根路径 SHA256 摘要命名的 worktree 级排他文件锁（跨平台 `[IO.FileShare]::None`）。同一 worktree 内保持严格串行（支持同进程及受信任父子进程 token 重入，同进程跨路径 fail-closed），不同 worktree 互不阻塞。
- **进程级 `user://` 与着色器缓存重定向**：统一前门在拉起 Godot / GdUnit / 资源准备 / 只读巡检子进程前，将用户数据与缓存环境变量（Windows：`APPDATA`、`LOCALAPPDATA`；Linux：`XDG_DATA_HOME`、`XDG_CONFIG_HOME`、`XDG_CACHE_HOME`）重定向至 `<worktree>/.artifacts/pal/user-home/`。重定向前显式固化 `PAL_CACHE_DIR`、`PAL_RAW_DATA_DIR`、`GODOT_BIN` 与 `PAL_TEST_GODOT` 等原路径，并将固定版导出模板链接至隔离目录，避免寻址退化。
- **便携自包含模式 fail-closed**：检测到 Godot 可执行文件同级存在 `_sc_` 或 `._sc_` 时立刻 fail-closed 报错并退出 `1`，防止自包含模式绕过环境变量隔离导致跨 worktree 写串扰。
- **解除脚本内联全局进程硬阻断，守住进程隐私底线**：11 个 `scripts/Prepare-*.ps1` 与 `scripts/Inspect-PalWorld.ps1` 统一接入当前 worktree 级引擎锁与 `user://` 隔离，不再因其他 worktree 自有 Godot 进程而无条件中止。保留仅查 `PID/Name` 的进程隐私边界，永不擅自结束未知 Godot 进程。

### 2. 每 worktree 独立只读全量 `.pck` 直接挂载

- **统一前门与运行器透传**：`./pal.ps1 test e2e --gpu` 支持显式 `--assets-pck-dir <dir>` 与环境变量 `PAL_ASSETS_PACK_DIR`，并自动识别 worktree 本地约定目录 `.artifacts/asset-packs`（仅当 `pal-assets.pck` 与 `pal-audio.pck` 同时存在时命中）。
- **零共享缓存写依赖**：命中有效外部 `.pck` 后，前门直接校验 GDPC 容器与 `FormatVersion = 2` 原生清单，跳过 `Initialize-T3Assets` 共享缓存准备与 `src/Pal.Game/Assets/T3Real` 目录链接覆写；测试挂载层（`GameProjectMount`）与实机入口（`GameStartup`）复用 `ExternalAssetPackPolicy` / `ExternalAssetPackMounter`，通过 Godot 原生 `ProjectSettings.LoadResourcePack(..., replaceFiles: true)` 直接挂载只读 `.pck`，跳过散文件临时压缩打包。
- **严格 fail-closed 与向后兼容**：显式传入 `--assets-pck-dir`（含空串）或 `PAL_ASSETS_PACK_DIR`（含纯空白）但目录不存在、缺必需基础包或清单版本不为 `2` 时，前门与运行器双端立刻 fail-closed，绝不静默回退；未显式指定且本地无完整 `.pck` 时，完全保持既有共享缓存路径兼容。

### 3. 分级全局护栏锁与固定加锁序

为防止跨 worktree 并行触发真实硬件与共享产物竞态，建立三层固定加锁序（Layer 1 → Layer 2 → Layer 3，避免死锁）：

| 层级 | 锁名称 | 作用范围 | 适用入口 | 行为契约 |
| :--- | :--- | :--- | :--- | :--- |
| **Layer 1** | `engine`（worktree 引擎锁） | 单 worktree 排他，跨 worktree 并行 | 全部 Godot / GdUnit / Prepare / Inspect 入口 | 同 worktree 并发冲突 fail-closed（带持锁元数据） |
| **Layer 2** | `gpuSlot`（GPU 并发槽位锁池） | 全局默认上限 `2`（`PAL_GPU_CONCURRENCY_LIMIT`，范围 `1..1024`） | **仅** `./pal.ps1 test e2e --gpu` | 满额立即 fail-closed 并列出当前占用者；headless / prepare / inspect 不占槽位 |
| **Layer 2** | `referenceOracle`（参考基准独占锁） | 全局独占，与全部 `gpuSlot` 双向严格互斥 | `scripts/Compare-ReferenceOracle.ps1` | 经短生命周期协调锁序列化检查：任一方持锁期间另一方进入立即 fail-closed |
| **Layer 3** | `goldenWrite`（视觉基线金图写锁） | 全局独占 | **仅** `./pal.ps1 test e2e --gpu --update-golden` | 常规只读金图比对不持锁、允许并发 |
| **Layer 3** | `cacheWrite`（共享缓存写锁） | 全局独占 | T3 共享缓存未命中写入 / 打包路径 | 共享缓存命中只读路径与外部 `.pck` 模式不持锁 |

## 备选方案与放弃原因

### 方案 B：维持无条件全局串行，仅通过加速单次测试缓解吞吐量（放弃）

- 无法释放多 worktree 并行开发与多代理协同验证的吞吐量，headless 回归与只读巡检仍会被不相关的实机 E2E 阻塞。

### 方案 C：允许单 worktree 内部启动多个并发 Godot 进程（如 `--parallel N` 沙盒投影）（放弃）

- 单 worktree 共享同一 `.godot/` 导入缓存、构建输出与 `.artifacts/` 默认路径，进程间文件锁与构建竞态复杂度高、排障成本大；以 git worktree 为最小并发粒度已足够覆盖并行任务场景且边界最清晰。

### 方案 D：跨 worktree 共享默认操作系统 `user://` 目录（放弃）

- 同名 Godot 工程会并发覆写 `godot.log`、默认存档槽、桌面设置与检查点临时存档，产生难以复现的静默状态污染。

## 后果与权衡

- **收益**：不同 git worktree 可安全并发运行 headless 游戏测试、资源准备测试、只读世界巡检及默认最多 2 路独立场景实机 GPU E2E；每个 worktree 仅需约 77 MB 本地只读 `.pck` 即可完全脱离共享散文件缓存与目录链接写依赖；Reference Oracle、共享缓存写入与 `--update-golden` 仍受确定性护栏保护。
- **代价与约束**：
  - 使用 Scoop 等默认自带 `_sc_` / `._sc_` 标记的便携版 Godot 会被主动拦截，需使用标准非自包含版固定版本 Godot（如 `./pal.ps1 godot install` 安装）；
  - 单 worktree 内仍保持严格串行，单条主线战役分段检查点（如 C1 `S0–S5`）全量验收仍须按序串行接力；
  - 并发场景下任一通道的崩溃、中止、超时或锁冲突仍严格遵循二态 `0/1` 与保全现场立即停止规则，门内不自动重试；
  - 版权与资产红线不变：全量 `.pck` 拷贝、Diagnostic Bundle、金图与截图仅存本地忽略目录或仓外目录，永不入库、永不上传。
