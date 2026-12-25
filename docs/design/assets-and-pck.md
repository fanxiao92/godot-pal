# 外部 `.pck` 与三层资产闭环

> **受众**：人类维护者 · **代码真源**：`tools/Pal.Extract`、`tools/Pal.Build`、`src/Pal.Game`（架构决策见 [ADR-0016](../adr/0016-three-layer-asset-closure-guardrails.md) 与 [ADR-0017](../adr/0017-canonical-external-pck-single-source-of-truth.md)）。

## 1. 单一真相源：双轨正交的资产体系

为彻底消除散文件缓存、旧版本兼容分支与版权泄漏风险，仓库将运行期与测试期资产收敛为**双轨正交**结构：

- **生产与实机 E2E 轨道（正式外部资产包）**：由 `make assets-pack` 从用户本地正版 98 柔情版原始归档离线转换生成的只读双包——`pal-assets.pck` 与 `pal-audio.pck`，统一挂载至虚拟根 `res://Assets`（原生清单位于 `res://Assets/Packs/pal-{assets,audio}.manifest.res`）。默认输出至 `.artifacts/asset-packs/`，永不入库、永不上传。
  - 顶层包清单、域内原生资源及各域清单使用 Godot 压缩二进制 `.res`（`RSCC`），含中英词表和消息、四类码位并集字库、头像、提示帧与昼夜调色板。可选 Theora `.ogv` 不变。旧包请用 `make assets-pack` 重建；战役闭环只认正式域路径，不以 `.tres` 或离线导出镜像替代。
- **离线无版权 CI 轨道（最小合成测试替身）**：`tests/Pal.Game.Tests` 中的 `SyntheticCampaignFixture` 纯代码合成覆盖全部 11 个必选资源域与完整 71 帧 `UiSprite` 契约的零版权数据集，并可复用生产打包器产出临时双 `.pck`，使 `ci prepare` 与 `ci game` 在无任何真实素材条件下走完与生产一致的加载与渲染路径。

## 2. 12 域离线打包管线与启动硬校验

### 12 域白名单

`PackExternalAssets` 强制执行 12 域白名单，拒绝任何非白名单目录或 `*.import` 散文件残留（fail-closed）：

- **`pal-assets.pck`**：10 个必选域（`World`、`Dialogue`、`Cutscenes`、`CampaignData`、`UiSprite`、`EffectSprite`、`FireEffects`、`FighterSprites`、`EnemySprites`、`ItemBitmaps`）+ 1 个条件可选域（`CutsceneVideos`，按本地是否存在源 `AVI` 决定）。
- **`pal-audio.pck`**：1 个必选域（`Audio`）。

正式制备目录和两个基础包都禁止 `.remap` 文件（含 `.res.remap`，不区分大小写）。即使原件和重映射目标都是合法 `RSCC`，运行时仍可能加载审计未检查的目标，所以未引用的文件、嵌套目录、只打单包以及嵌入模式下可选的基础包也不例外。制备审计、缓存就绪和嵌入复制检查源目录；基础包审计、状态检查和挂载检查包内目录名，不跟随重映射，也不为此解压资源。

限制不适用于 Godot 在嵌入导出时生成的重映射和 `pal-patch-*.pck` 补丁。运行时仍在加载域资源时检查重映射实际指向的文件是否为 `RSCC`，不以基础包的同名原件代替。

### 顶层清单与混版拒绝（[ADR-0019](../adr/0019-compressed-external-pack-manifests.md)）

两份基础包的整个索引都不得含 `.tres`（不分大小写）。打包前连未选中的基础域也要检查，但根级制备元数据目录 `Packs/` 和 `.stamps/` 不入包。每个基础包的原生 `PalAssetPackManifest` 须在自身规范路径，`PackKind` 与包名匹配，`PrepareSignature` 非空且两包一致。改扩展名、未压缩 `RSRC`、只更新一包而另一包仍是旧格式都不能通过。嵌入模式可只提供一个基础包，但不能借用嵌入清单。

补丁可以不带清单；若提供，必须是对应 `res://Assets/Packs/pal-patch-*.manifest.res` 的 `RSCC`，种类为 `patch`，独立签名非空。自身旧文本清单不可与新清单并存或被当成缺省。此约束不禁止普通补丁 `.tres` 和仓内自有资源。

### 打包流程与三层发现策略

二进制域使用共享缓存根下的 `staging/<rawHash>-rscc-v1/`，与旧文本版本的 `staging/<rawHash>/` 并列。即使两个工作树使用同一原料，旧版也不能在新版审计后覆盖待打包目录。无需迁移或删除旧缓存；`rawHash`、`PrepareSignature`、`goldens/<rawHash>/` 和域级增量规则不变。

制备目录和双包审计均检查 `World`、`CampaignData`、`Cutscenes` 与 `Audio` 的必选域入口。前三者须在 `pal-assets.pck`，音频清单须在 `pal-audio.pck`；音轨齐全不能替代清单。若仅更新了其中一个包而另一包仍用旧格式，请用 `make assets-pack` 重建双包。

1. **原子打包**：`make assets-pack` 在本机内部暂存目录完成增量转换与 Godot headless 原生导入后，**强制执行实料准备闭环审计**；仅在审计 100% 通过后才原子写出最终 `.pck`。
2. **三层发现优先级（`ExternalAssetPackPolicy`）**：所有运行入口（导出客户端、编辑器开发、本地实机 GPU E2E）共用同一发现顺序，显式覆盖不合法时立刻 fail-closed，绝不跨层静默回退：
   - CLI `--assets-pck-dir <dir>`（生产 `GameStartup` 唯一合法命令行参数，由 `PAL0013` 编译期锁死）
   - 环境变量 `PAL_ASSETS_PACK_DIR`
   - 默认目录：导出客户端为可执行文件同级目录；开发与测试环境为 `<worktree>/.artifacts/asset-packs`
3. **启动 11 域硬校验与生产零回退**：`Main._Ready` 无条件核验 `res://Assets` 下全部 11 个必选资源域；缺失任一域、清单或签名异常立刻以统一诊断失败退出并给出 `make assets-pack` 修复指引，生产代码不存在静默占位回退。

## 3. 三层防遗漏资产闭环护栏

为防止 98 柔情版 15 个 MKF 归档及引擎硬编码全局资产在演进中出现遗漏或占位回流，系统建立了三层互补的自动化护栏：

| 层级 | 核心机制 | 运行环境 | 守卫目标 |
| --- | --- | --- | --- |
| **实料准备闭环审计** | `Win95AssetBaseline` + `CampaignClosureAuditor`（内嵌于 `make assets-pack`；亦可由 `make assets-audit` 纯 .NET 直读 GDPC 核验） | 本地（需 `PAL_RAW_DATA_DIR`） | 核对 15 个 MKF 归档、伴生文件及固定块 `Audited`/`Exempt` 策略，确保「脚本/数据表显式引用 ∪ 硬编码全局清单」100% 准备就绪；输出严格脱敏 |
| **零版权静态消费账本** | `AssetConsumptionRegistry`（经 `make check-ledger` 纳入 `make check-arch` 与 Linux CI） | CI / 本地（零版权素材） | 注册全资产域、细粒度切片区间与 7 个正式 UI 视图的消费锚点；校验锚点实存且不指向退役目录，7 个正式 UI 视图零豁免，并与实料准备基线 100% 双向对齐 |
| **运行时消费探针** | `Pal.Game` 只读脱敏消费探针（E2E 输出 `consumed-assets.json`） | 本地实机 GPU E2E（`make e2e`） | 仅记录类别、整数 ID/帧号与计数（零版权内容）；全量 E2E 强制执行 `all`（`title` + `menu` + `battle`）必达门禁与 `gpSpriteUI` 帧点亮覆盖率检查 |

此外，导出壳纵深防御（`export_presets.cfg` 与 `ShellPackageAuditor`）持续保证 `Assets`/`Samples`/`Editor` 永不混入导出的 Windows x64 纯引擎空壳包。
