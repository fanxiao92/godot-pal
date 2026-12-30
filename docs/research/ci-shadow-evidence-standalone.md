# 独立纯 .NET 子系统库影子准入证据基线（GameplayInventory / TableData）

> **受众**：人类维护者 · **用途**：为 `.github/ci-governance/shadow/GameplayInventory.json` 与 `.github/ci-governance/shadow/TableData.json` 提供受保护 `main` 侧可复核的内容指纹锚点（遵循 [docs/ci-shadow.md](../ci-shadow.md) 与 [ADR-0022](../adr/0022-ci-impact-and-main-recovery.md)）。本记录仅用于影子对照准入审查，**不直接授权减测或修改分支保护**。

## 1. 边界与依赖证明（LowRisk）

以下两个模块均符合 [ADR-0023](../adr/0023-standalone-gameplay-library-layout-and-guardrails.md) 纯 .NET 独立库边界，由 `ProjectGuardrailChecker`（`unit-boundary`）与 Roslyn 规则在预检及编译期强制锁定：

| 模块 | 生产项目 | 唯一消费者测试套件 | Godot / `Pal.Game` 依赖 | 映射规则 |
| --- | --- | --- | --- | --- |
| `GameplayInventory` | `src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj` | `inventory-unit`（`Pal.Gameplay.Inventory.UnitTests`） | 无（`GameClasses = []`） | `project-pal-gameplay-inventory`（`src/Pal.Gameplay.Inventory/**/*.cs`） |
| `TableData` | `src/Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj` | `tabledata-unit`（`Pal.Gameplay.TableData.UnitTests`） | 无（`GameClasses = []`） | `tabledata-core`（`src/Pal.Gameplay.TableData/**/*.cs`） |

## 2. 规则与映射验证（Rules）

- `tests/affected-map.json` 自检（`check-map`）校验全部 23 个解决方案项目与静态反向依赖闭包无漂移。
- `Pal.Build.Tests.AffectedSelectionTests.AffectedSelection_CoreSolverExtractFixturesAndGameCategories_SelectExactTargets` 覆盖 `GameplayInventory` 与 `TableData` 源码（含新增文件）及单测路径的精确 `L1` 纯 .NET 选测。

## 3. 历史回归与真实运行回顾（History & Miss Review）

- **审计窗口**：2026-12-25 至 2026-12-30 UTC（PR `#783` 合入后的 62 次 PR CI 运行与 13 次 `push main` 运行）。
- **代表性真实 PR**：
  - `GameplayInventory`：PR `#845`（核心合约与容器）、PR `#865`（原子 `TryExchange` 与纯内存状态快照，仅修改 `src/Pal.Gameplay.Inventory` 与 `tests/Pal.Gameplay.Inventory.UnitTests`）。
  - `TableData`：PR `#858`（Luban 配表管线与 `Pal.Gameplay.TableData`）、PR `#873`（`GasTableMapper` / `TableDatabase`）。
- **漏测台账核对**：截至 2026-12-30 UTC，仓库 `ci:selection-miss` 标签下开放 Issue 数为 **0**（`[]`）。

## 4. 真实定向过滤实跑基线（Filtered Run）

在干净基线提交 `af8b8447` 上执行真实定向单测并采集逐例 `testId` 与 `duration`：

- `GameplayInventory`（`inventory-unit`）：193 条用例全部 `Passed`（0 失败、0 跳过，含 48+ 条 `[InlineData]` 参数化用例），测试进程总耗时 `0.070 s`。
- `TableData`（`tabledata-unit`）：42 条用例全部 `Passed`（0 失败、0 跳过，含 21 条 `[InlineData]` 参数化用例），测试进程总耗时 `0.246 s`。
- **额外工作量估算（`moduleExtraWorkSec`）**：按 2026-12-25 至 12-30 真实 GitHub Actions `preflight` 平均耗时（~60 s）保守记为 `60.0 s`；对比全量 L3 累计用例耗时（~2,000 s+）与 `prepare`/`game` 引擎时间，纯 .NET 独立库单独投影净收益显著为正。
