---
status: Accepted
date: 2026-12-08
---

# ADR-0016：三层防遗漏资产闭环护栏架构

- **现状文档**：三层防遗漏资产闭环护栏现状见 [外部 `.pck` 与三层资产闭环](../design/assets-and-pck.md)
- **背景**：《仙剑奇侠传 1998 柔情版》（WIN95）包含 15 个 MKF 归档及引擎硬编码全局资产（`FBP`/`PAT`/`MUS`/`SOUNDS`/`RNG`/`MGO`/`DATA #9/#10/#12`）。仅靠人工核对容易遗漏准备或残余占位回退。

## 决策

建立三层互补、零版权泄漏的自动化资产护栏体系：

1. **层 A — 本地实料全量闭环审计（`#419` / `#456`）**：
   - 唯一静态真源 `tools/Pal.Extract/Win95AssetBaseline.cs` 声明全部 15 个 MKF 归档、伴生文件、DOS 豁免及固定结构归档（`DATA` 15 块、`SSS` 5 块、`PAT` 9 块、`RNG` 12 块）的逐块 `Audited`/`Exempt` 策略。
   - `CampaignClosureAuditor` 按「脚本/数据表显式引用 ∪ 硬编码全局清单」执行无 scope 100% 准备闭环校验：在 `make assets-pack` 写包前强制内嵌执行（审计失败则中止且不覆盖 `.pck`），同时支持通过纯 .NET GDPC 直读入口 `make assets-audit [ASSETS_PCK_DIR=<dir>]` 直接审计外部双 `.pck` 对 `PAL_RAW_DATA_DIR` 的闭环覆盖；输出严格脱敏（零版权文本、原始字节或本机绝对路径）。
2. **层 B — 零版权 CI 静态消费账本与编译期封禁（`#420` / `#458`）**：
   - `tools/Pal.Extract/AssetConsumptionRegistry.cs` 注册全 98 柔情版资产域、细粒度切片区间（`gpSpriteUI 0..70`、`DATA #10` 含混乱命中 `9..11`、`FBP 0/1/2`、硬编码全局资产）与 7 个正式 UI 视图；状态仅允许 `Consumed`（校验源码锚点实存且禁止指向 `Legacy/`、`Samples/` 或 `Editor/`）、`PlaceholderExempt`（强制绑定追踪 Issue，7 个正式 UI 视图零豁免）或 `ExcludedByBaseline`。
   - 与层 A `Win95AssetBaseline` 执行 100% 双向对齐校验；复用 `make check-ledger [ARGS="--update"]` 自动纳入 `make check-arch` 与 Linux CI。
3. **层 C — 运行时脱敏消费探针与 T3 E2E 必达契约（`#421` / `#457`）**：
   - `Pal.Game` 在渲染/播放出口埋设只读脱敏消费探针，E2E 模式下输出 `consumed-assets.json`（仅类别、整数 ID/帧号/计数，零版权内容）；单场景运行按 YAML 显式声明的 `consumedAssetsProfiles` 校验，全量运行（`make e2e` 或 `SCENARIO=all`）强制执行 `all`（`title` + `menu` + `battle`）硬门禁与 `gpSpriteUI` 帧点亮覆盖率检查，零静默降级绕过。

## 补充领域术语

本文涉及的“词表与消息表”“引擎硬编码全局资产”等领域术语统一维护于根目录 [GLOSSARY.md](../../GLOSSARY.md)。
