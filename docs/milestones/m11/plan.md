# M11 实施计划 · Windows x64 纯引擎便携发行包与空壳出包 CI

M11 交付 Windows x64 纯引擎便携发行包（`.zip`，解压即用）、本机外部原生 `.pck` 资产打包与运行时挂载契约，以及独立零版权空壳出包 CI（`.github/workflows/package.yml`）。由自动化零版权审计、无头冒烟、本机真实外部 `.pck` 端到端验收与维护者桌面双击签收共同收口。各实施票记录实际进度与证据。[M11 PRD #355](https://github.com/fanxiao92/godot-pal/issues/355) · [核心决策 #353](https://github.com/fanxiao92/godot-pal/issues/353#issuecomment-7334684833) · [终稿拆分 #354](https://github.com/fanxiao92/godot-pal/issues/354#issuecomment-7334857683) · [规划地图 #350](https://github.com/fanxiao92/godot-pal/issues/350)

## 里程碑完成条件

1. **纯引擎空壳与零版权审计。** `./pal.ps1 package win64` 在本地与 `windows-latest` CI 均产出 `godot-pal-<version>-win-x64-engine.zip`（含单顶层目录、`Pal.Game.exe`、`Pal.Game.console.exe`、`Pal.Game.pck`、`data_Pal.Game_windows_x86_64/`、`README-ASSETS.txt`）及 `SHA256SUMS.txt`、`pck-manifest.txt`。纯 .NET `GDPC`/Zip 审计硬断言零命中 `Assets/`、`Samples/`、`*.mkf`、`*.slf`、`m.msg`、`word.dat`、`*.ogg`/`*.wav`/`*.ogv`，且空壳 `Pal.Game.pck < 10 MB`。
2. **三项无头可执行冒烟。** 经 `Pal.Game.console.exe`（带显式超时）验证：① 默认无参 fail-closed（退出码 `1`，stderr 包含预期缺资产诊断，绝不弹窗阻塞）；② 非法参数 fail-closed（退出码 `1`）；③ `--version` 匹配 `4.7.2.stable.mono.official.ed1daf0bf`（退出码 `0`）。
3. **本机外部原生 `.pck` 打包与挂载。** `./pal.ps1 assets pack --scope full` 基于本机已准备的 `T3Real` 共享缓存，解析 `*.png.import` 将对应 `.godot/imported/*.ctex` 一并打入，产出 `pal-assets.pck` 与 `pal-audio.pck`（各含原生 `.tres` 清单 `FormatVersion = 1`）。独立导出客户端按 `--assets-pck-dir` → `PAL_ASSETS_PACK_DIR` → 仅 `exe` 同级一层顺序挂载必需双包及可选升序 `pal-patch-*.pck`，任一必需包缺失或版本不匹配即 fail-closed；桌面双击缺资产时经 `OS.HasFeature("template") && !IsHeadless()` 门控弹出 `OS.Alert` 后退出码 `1`。
4. **独立空壳出包 CI 绿灯。** `.github/workflows/package.yml`（不纳入 `main` 必需合并门禁）通过 `pull_request` 路径过滤冒烟或 `workflow_dispatch` 手动触发实跑绿灯，核对 Artifact（`.zip`、`SHA256SUMS.txt`、`pck-manifest.txt`）零版权合规。真实打 `v*` Tag 发布 GitHub Release 为维护者签收后的可选发版动作，不阻塞实施票关闭。
5. **全仓护栏与人工桌面签收。** `./pal.ps1 test check-arch`、能力账本零漂移、`Test-UnitBoundary`、`Test-PowerShellSyntax`、`PalFrontDoor.Tests`、`Test-RepoHygiene` 全绿；维护者在脱离仓库的独立目录完成下方 D1–D4 桌面双击签收并在 PRD 填写最终结论。

## 工程与版权契约

- **架构与版权红线**：延续 [架构总览](../../../ARCHITECTURE.md) 与 [Agent 指令](../../../AGENTS.md)。云端仓库、CI 日志与发布产物零原版 MKF、零 `T3Real` 派生资产；运行时墙后零 MKF/零离线 JSON；`src/Pal.Core` 保持纯 .NET、零 Godot 与文件 I/O 依赖；继续执行 `RS0030`、`PAL0001`–`PAL0007` 与[能力账本](../../generated/capabilities-ledger.md)零漂移；严禁修改 `src/Pal.Game/Scripts/Resources/` 既有 `.tres` 绑定（新增清单资源类须独立新增文件）。
- **挂载与版本校验**：外部 `.pck` 挂载的启用门控（仅 `OS.HasFeature("template")` 导出客户端默认启用，编辑器与 GdUnit 保持读工作区 `res://Assets/T3Real`）、双必需包 + 升序 `pal-patch-*.pck` 清单 `FormatVersion = 1` 强校验、显式覆盖无效时 fail-closed 不回退以及桌面 `OS.Alert` 无头隔离契约，统一遵循 [ADR-0010](../../adr/0010-windows-shell-export-and-external-pck-assets.md)。
- **`./pal.ps1` 统一前门**：新增 `./pal.ps1 godot install-templates`、`./pal.ps1 assets pack [--scope full] [--out <dir>] [--only assets|audio|all]`、`./pal.ps1 package win64 [--version <ver>] [--out <dir>]`；底层脚本命名避开 `Prepare-*.ps1`（兼容 `PalFrontDoor.Tests`），默认产物统一落 `.artifacts/`（兼容 `Test-UnitBoundary`）。
- **领域术语与验证**：`GLOSSARY.md` 保持纯粹聚焦原版仙剑领域模型不改动；验证档位与护栏见[验证矩阵](../../testing/verification-matrix.md)。

## 实施票与直接依赖

选票时以 GitHub 原生 `blocked_by` 关系为准，直接前置全部完成后即可开工。M11-6 在同一集成候选上汇总端到端挂载验收与全仓护栏核查，交付脱敏报告供维护者签收。

| 实施票 | 交付内容 | 直接前置（票号） |
| --- | --- | --- |
| [M11-0 #356](https://github.com/fanxiao92/godot-pal/issues/356) | 落盘 `docs/milestones/m11/plan.md`、`docs/adr/0010-windows-shell-export-and-external-pck-assets.md` 与文档导航入口。 | 无，PRD 获批发布后开始 |
| [M11-1 #357](https://github.com/fanxiao92/godot-pal/issues/357) | 运行时外部 `.pck` 挂载、原生 `.tres` 清单 `FormatVersion=1` 强校验与 `OS.Alert` 缺资产弹窗。 | #356 |
| [M11-2 #358](https://github.com/fanxiao92/godot-pal/issues/358) | 新增 `./pal.ps1 godot install-templates`（静态 SHA512）与零本机路径 `src/Pal.Game/export_presets.cfg`。 | #356 |
| [M11-3 #359](https://github.com/fanxiao92/godot-pal/issues/359) | 新增本机无头资产打包 `./pal.ps1 assets pack`（含 `.godot/imported/*.ctex` 与清单 `.tres`）。 | #357 |
| [M11-4 #360](https://github.com/fanxiao92/godot-pal/issues/360) | 新增 `./pal.ps1 package win64` 空壳导出、纯 .NET `GDPC`/Zip 零版权审计与三项无头冒烟。 | #357、#358 |
| [M11-5 #361](https://github.com/fanxiao92/godot-pal/issues/361) | 新增独立 `.github/workflows/package.yml` 空壳出包 CI 与 `v*` Tag 自动发布流水线。 | #360 |
| [M11-6 #362](https://github.com/fanxiao92/godot-pal/issues/362) | 在同一集成候选上完成外部 `.pck` 端到端挂载验收与全仓护栏核查，交付脱敏报告供人工桌面签收。 | #359、#360、#361 |

## 人工桌面双击签收清单

M11-6 自动化集成验收通过后，由维护者在同一集成候选上完成以下 4 项实操并在 [PRD #355](https://github.com/fanxiao92/godot-pal/issues/355) 评论填写最终签收结论。真实原始／派生资产、版权截图与本机私密路径仅保存在本地，GitHub 仅记录脱敏文字与指标。

| 编号 | 人工桌面实操项 | 预期结果 |
| --- | --- | --- |
| D1 | 将空壳 `.zip` 解压到**仓库外**独立目录，直接双击 `Pal.Game.exe` | 弹出 `OS.Alert` 清晰提示缺少必需 `.pck`、目标放置路径、`PAL_ASSETS_PACK_DIR` / `--assets-pck-dir` 与 `./pal.ps1 assets pack` 命令，确认后干净退出，无崩溃弹窗 |
| D2 | 将本机 `./pal.ps1 assets pack --scope full` 产出的 `pal-assets.pck` 与 `pal-audio.pck` 放入 `Pal.Game.exe` 同级目录，再次双击 `Pal.Game.exe` | 无报错弹窗，正常播放片头并进入「新的故事」「旧的回忆」标题，画面与音乐正常 |
| D3 | 从标题进入「新的故事」并验证桌面交互 | 移动、对白、音乐正常；`F11` 全屏往返与整数缩放正常；存档与设置正常写入 `user://`（`%APPDATA%\Godot\app_userdata\godot-pal\`）且重启可恢复 |
| D4 | 维护者最终签收 | 核对 `package.yml` 实跑 Artifact 与零版权清单无异常，在 PRD 填写签收结论（如需正式发布，另行按需打 `v*` Tag） |

## 范围边界

含原版或派生版权资产的云端打包、Linux x64 / macOS 导出、系统安装器（MSI/NSIS）与代码签名、脱离仓库的独立图形化转换器/启动器、现存 LRA 工程票、M10 收尾仓库卫生、二阶段玩法/QoL 扩展及 M10 已知 P2 微差均不在 M11 范围内，沿用路线图约定。
