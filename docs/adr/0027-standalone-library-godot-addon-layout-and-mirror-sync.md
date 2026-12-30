---
status: Superseded
date: 2026-12-29
superseded_by: ADR-0028
---

# ADR-0027：独立子系统库 Godot Addon 单真源布局与空白冒烟工程构建前镜像同步机制

- **现状文档**：架构护栏与验证入口见 [ARCHITECTURE.md](../../ARCHITECTURE.md)、[GLOSSARY.md](../../GLOSSARY.md) 与 [docs/testing.md](../testing.md)
- **演进关系**：承接 [ADR-0023](0023-standalone-gameplay-library-layout-and-guardrails.md) 确立的 `Pal.Gameplay.*` 纯 .NET 独立库边界，以及 [ADR-0014](0014-multi-worktree-godot-concurrency-and-external-pck.md) 的 Worktree 级本地 Godot 并发隔离锁；原以 `Pal.Gameplay.GAS` 为首例建立独立子系统库 Godot Addon 与无头冒烟测试工程样板。自 2026-12-30 起，本决策已被 [ADR-0028](0028-standalone-library-delivery-and-unified-sample-demo.md) 全面取代：全部独立子系统库（含 `GAS`、`Inventory`、`Interaction`、`Narrative`）统一以纯 `.NET` Library 交付并由 Luban 与 `samples/Pal.Rpg.Demo/` 承担配表校验与交互验收，既有 `addons/pal_gameplay_gas/`、`tests/Pal.Gameplay.GAS.GodotTests/` 及相关 `gas-godot` / 镜像同步脚手架一并下线清理，不留历史特例。

## 决策

独立子系统库的 Godot 适配与编辑器工具链采用 **仓库顶层单真源 `addons/` + 物理隔离空白无头 Godot 冒烟工程 + 跨平台零软链 MSBuild 构建前镜像同步** 的架构：

1. **单真源 Godot Addon 布局（不另建独立 Godot 类库 `.csproj`）**：
   - 每个独立库的 Godot Resource 映射、静态校验器、无头试跑会话与 EditorPlugin 统一放在仓库顶层 `addons/<addon_name>/`（首库为 `addons/pal_gameplay_gas/`，命名空间 `Pal.Gameplay.GAS.Godot`）；
   - 顶层目录 `addons` 纳入 `RepoHygieneChecker` 白名单与 `ProjectGuardrailChecker` 受管范围；不另建独立的 Godot 类库 `.csproj`，避免 `.tres` 脚本路径脱离 `res://addons/...` 或出现双份源码漂移；
   - Godot 4.7 脚本配对的 `.cs.uid` 随源码保留在顶层真源目录下，随镜像自动同步至消费工程。
2. **物理隔离的空白无头 Godot 冒烟测试工程**：
   - 在 `tests/Pal.Gameplay.<Domain>.GodotTests/` 建立独立的 Godot 4.7.2 + GdUnit4 空白冒烟工程（首库为 `tests/Pal.Gameplay.GAS.GodotTests/`）；
   - `ProjectGuardrailChecker` 新增 `StandaloneLibraryGodotSmokeTest` 受管层级，机械强制该工程仅允许引用对应的单个纯核独立库（如 `src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj`）与编译期分析器 `tools/Pal.Analyzers`，严禁引用 `Pal.Game`、`Pal.Core`、`Pal.BattleSolver`、`Pal.Extract` 或其他独立子系统库，同时纯核库严格维持零 `GodotSharp` 与纯 `.NET` 依赖白名单；
   - 统一接入根目录 `Makefile` / `Pal.Build`（首入口 `make gas-godot` / `Pal.Build test gas-godot`），复用 ADR-0014 Worktree 级并发锁与独立用户数据目录，并纳入 `tests/affected-map.json` 增量影响分析与 CI 声明行/证明核对体系。
3. **跨平台零软链 MSBuild 构建前镜像同步（`SyncStandaloneAddonMirror`）**：
   - 在冒烟工程 `.csproj` 中声明受 `ProjectGuardrailChecker` 严格白名单校验的 `SyncStandaloneAddonMirror` Target（`BeforeTargets="BeforeBuild;CoreCompile"`），且通过 `<DefaultItemExcludes>` 排除镜像目录的静态评估期扫描；
   - 每次构建前使用纯声明式 MSBuild 任务（`<RemoveDir>`、`<MakeDir>`、`<Copy>`，禁用 `<Exec>` 与符号链接）将 `../../addons/<addon_name>/**/*` 完整镜像至 `.gitignore` 忽略的 `tests/Pal.Gameplay.<Domain>.GodotTests/addons/<addon_name>/`，随后在 Target 内动态将 `addons/<addon_name>/**/*.cs` 加入 `@(Compile)`；
   - 保证 Windows 默认禁用 git symlink 环境下，全新检出首次构建、删除旧文件后的增量构建、无头 CI 与人工在 Godot Editor 直接打开冒烟工程启用插件均可开箱即用且零脏文件入库。

## 备选方案（Considered Options）

- **在冒烟工程内提交 Git 符号链接指向顶层 `addons/`**：Windows 默认无开发者模式或管理员权限时 `git checkout` 会将符号链接退化为纯文本文件，破坏 Godot 加载与本地开箱体验，故放弃。
- **另建独立的 `src/Pal.Gameplay.GAS.Godot/` Godot 类库 `.csproj`**：会让 `[GlobalClass]` Resource 脚本脱离 `res://addons/<addon_name>/` 目录，导致 `.tres` 引用路径与 Godot Asset Library 插件分发布局不一致，且消费工程仍需复制 `plugin.cfg` 与脚本，故放弃。
- **将插件源码直接提交双份副本（顶层 `addons/` 与冒烟工程内各一份）**：必然引入双源漂移与人工同步负担，违背单真源原则，故放弃。

## 后果（Consequences）

- **正面**：
  - 全仓保持唯一插件源码真源，`.tres` 的 `res://addons/pal_gameplay_gas/...` 脚本路径在冒烟工程与未来消费游戏工程中完全一致；
  - Windows / Linux / macOS 零软链、零权限要求，首次构建与清理陈旧文件完全确定；
  - 空白冒烟工程从物理工程图与护栏层证明独立库不依赖游戏客户端或其他三库，且可作为 `Inventory`、`Interaction`、`Dialogue` 的直接样板。
- **权衡**：
  - 人工在 Godot Editor 首次打开全新检出的冒烟工程前，需先执行一次 `dotnet build`（或 `make gas-godot`）触发构建前镜像同步；
  - 修改镜像目录内文件会被下次构建覆盖，所有插件源码变更必须在顶层 `addons/<addon_name>/` 进行。
