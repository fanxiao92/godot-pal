# ADR-0016：三层防遗漏资产闭环护栏架构

- **状态**：已采纳（M14 `#413`、`#419`、`#420`、`#421`）
- **背景**：《仙剑奇侠传 1998 柔情版》（WIN95）包含 15 个 MKF 归档及引擎硬编码全局资产（`FBP`/`PAT`/`MUS`/`SOUNDS`/`RNG`/`MGO`/`DATA #9/#10/#12`）。仅靠人工核对容易遗漏准备或残余占位回退。

## 决策

建立三层互补、零版权泄漏的自动化资产护栏体系：

1. **层 A — 本地实料全量闭环审计（`#419`）**：
   - 唯一静态真源 `tools/Pal.Extract/Win95AssetBaseline.cs` 声明全部 15 个 MKF 归档、伴生文件、DOS 豁免及固定结构归档（`DATA` 15 块、`SSS` 5 块、`PAT` 9 块、`RNG` 12 块）的逐块 `Audited`/`Exempt` 策略。
   - `CampaignClosureAuditor`（`formatVersion: 2`）按「脚本/数据表显式引用 ∪ 硬编码全局清单」执行 100% 准备闭环校验；通过 `./pal.ps1 assets audit [--scope full|default]` 执行并在 `assets prepare --scope full` 末尾自动触发；输出严格脱敏（零版权文本、原始字节或本机绝对路径）。
2. **层 B — 零版权 CI 静态消费账本与编译期封禁（`#420`）**：
   - `tools/Pal.Extract/AssetConsumptionRegistry.cs` 注册全 98 柔情版资产域、细粒度切片区间（`gpSpriteUI 0..70`、`DATA #10` 含混乱命中 `9..11`、`FBP 0/1/2`、硬编码全局资产）与 7 个正式 UI 视图；状态仅允许 `Consumed`（校验源码锚点实存）、`PlaceholderExempt`（强制绑定追踪 Issue）或 `ExcludedByBaseline`。
   - 与层 A `Win95AssetBaseline` 执行 100% 双向对齐校验；复用 `./pal.ps1 test check-ledger [--update]` 自动纳入 `./pal.ps1 test check-arch` 与 Linux CI。
3. **层 C — 运行时脱敏消费探针与 T3 E2E 必达契约（`#421`）**：
   - `Pal.Game` 在渲染/播放出口埋设只读脱敏消费探针，E2E 模式下输出 `consumed-assets.json`（仅类别、整数 ID/帧号/计数，零版权内容），由 `./pal.ps1 test e2e` 结算门禁校验必达资产与 `gpSpriteUI` 帧点亮覆盖率。

## 补充领域术语

- **词表与消息表（Word Table & Message Table）**：原版将短词条（角色/物品/仙术/菜单项名称，存放于 `WORD.DAT`）与对白/描述正文（存放于 `M.MSG` + `SSS.MKF` 索引）分离存储，分别对应运行时只读词典与消息包。
- **引擎硬编码全局资产（Engine-Hardcoded Global Assets）**：不通过剧情脚本参数引用、而由原版引擎代码直接按固定编号读取的全局资源，包括 `DATA.MKF #9/#10/#12`、`FBP 0..4/59..77`、`PAT 0/1/3/4/5/8`、`MUS 2/3/4/5/9/17/25/26`、`SOUNDS 0/28/29/45/47/78/86`、`RNG 6/10/11` 与 `MGO 71/73/571/572/635`。
