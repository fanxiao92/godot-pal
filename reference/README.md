# reference/sdlpal

这是 [sdlpal](https://github.com/sdlpal/sdlpal) 的源码副本(浅克隆,已去掉 `.git` 和子模块),作为本项目的**引擎逻辑参考规格**。

- 许可证：GPLv3（见 `sdlpal/LICENSE`）。
- **仓内绝对只读边界**：`reference/sdlpal/` **永不编译、永不运行、永不产生构建产物**，任何 GPLv3 源码或产物永不链接、永不混入 `src/` C# 产品代码，也不随桌面发布包分发；我们只读它来理解原版引擎的逻辑，然后用 C# 重写。
- **仓外本机参考运行器（Reference Oracle）区分**：如需在本机以实机运行态做双端画面/状态/音频对照，请使用独立部署在**仓库之外**的预编译发行包或仓外独立构建，并通过本机环境变量 `PAL_REFERENCE_RUNNER_DIR` 指向（仅用于本机离线按需抽检与争议仲裁，不纳入 T0/T1/CI，且与本地 Godot 互斥串行；详见 [ADR-0012](../docs/adr/0012-local-reference-oracle-and-isolation.md)）。
- 战斗公式、脚本 opcode 语义、MKF 数据格式 —— 一切以这份 C 源码为准。

## 关键文件地图

用 C# 重写时,照下面这些文件:

| 文件 | 作用 | 对应我们的 |
|---|---|---|
| `script.c` | 字节码解释器(opcode VM) | 事件系统 + pal-extract 的反汇编器 |
| `battle.c` `fight.c` | 战斗系统、伤害公式 | 战斗系统 |
| `scene.c` | 场景(地图 + 精灵 + 事件) | 场景系统 |
| `map.c` | 瓦片地图 | 场景系统 / 地图渲染 |
| `play.c` | 探索主循环、行走、NPC 交互 | 场景系统 / 主循环 |
| `game.c` `global.c` | 游戏状态、全局数据表 | GameState |
| `ui.c` `uigame.c` `uibattle.c` `itemmenu.c` `magicmenu.c` | UI / 菜单 | 表现层 UI |
| `res.c` | 资源加载(MKF) | pal-extract |
| `yj1.c` | YJ1 / YJ2 解压算法(按实际数据格式选择) | pal-extract |
| `palette.c` `video.c` | 调色板、渲染 | 表现层渲染 |
| `text.c` `font.c` | 文字、字库 | pal-extract / 文字渲染 |
| `input.c` | 输入 | 外壳层输入 |
| `audio.c` `sound.c` `rixplay.cpp` `midi.c` | 音频 | 音频转换 / 外壳层 |
| `ending.c` | 结局 | 事件系统 |
| `aviplay.c` | AVI 过场播放 | 视频转换 / 外壳层 |
| `global.h` `common.h` | 核心数据结构定义 | 各处类型定义 |

`sdlpal/docs/` 里有 sdlpal 自己的文档。

## 如何恢复 / 更新

```sh
git clone --depth 1 https://github.com/sdlpal/sdlpal.git reference/sdlpal
rm -rf reference/sdlpal/.git
rm -rf reference/sdlpal/.github
```

