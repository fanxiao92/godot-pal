# 战斗求解器与战斗开局数据：设计规格

> 状态：**设计已定稿，待拆票实施**。工作基线为 `integration/m13-full-campaign-e2e`（m13 worktree）。
> 相关决策：[ADR-0014](../adr/0014-original-lcg-battle-random-and-snapshot-state.md)（原版随机数，随开局数据导出状态）、[ADR-0015](../adr/0015-battle-consumes-battle-setup-only.md)（战斗逻辑与表现分离，逻辑只认战斗开局数据）。术语见 [GLOSSARY.md](../../GLOSSARY.md) 的 *Battle Solving* 一节。

## 1. 为什么要做

M13 的 GPU E2E 推进太慢：每场战斗都必须在实机里打完，而现有的 `BattleTactics` 只是一套写死阈值的贪心规则，中后期战斗经常卡住。我们需要一个**通用**方案：

- 输入一场战斗的完整开局信息，离线搜索出一份能通过的逐轮指令；
- 实机拿到这份指令按顺序输入，结果必然和离线算出来的一样；
- 搜不到时，说清楚搜索了什么范围，并列出离成功最近的几次失败，用来指导调整 E2E 剧本（买药、换装备、练级）。

## 2. 已定决策

| # | 决策 |
|---|---|
| D1 | 删除 `BattleTactics`、`BattleTacticsSimulationTests` 和未提交的 `BattleThreatTrackerTests`，不保留回退路径 |
| D2 | **逻辑与表现分离**：战斗逻辑是纯 .NET 组件，在 Core 里只有一份，`Pal.Game` 表现层和求解器都只是它的调用方。逻辑的唯一输入是 **战斗开局数据**（`BattleSetup`），唯一输出是 **战斗结果**（`BattleResult`）加事件流；表现只消费事件流，并确认停顿点（ADR-0015） |
| D3 | 随机数改用原版 LCG，开局数据里带上开战时的随机数状态；开战时不重新播种（ADR-0014） |
| D4 | 只要求“在给定开局数据下确定能通过”，不要求最优解，也不要求换种子也能赢 |
| D5 | **战斗目标**由求解器统一处理（见 §5） |
| D6 | 求解器是一个纯 .NET 库 `src/Pal.BattleSolver`，命令行只是薄壳，统一从 `./pal.ps1 solve-battle` 调用；E2E 直接在进程内调用这个库 |
| D7 | 支持批量求解 |
| D8 | 近失诊断和“指定装备方案后重算”的入口本期做；LLM 循环下期做 |
| D9 | 新增项目内的 `e2e-verify` skill（收敛循环 + 战斗表现模式）；现有的 `verify` 改名为 `change-verify` |

## 3. 数据流

```mermaid
flowchart LR
    W["游戏世界"] -->|"构建"| S["BattleSetup"]
    S --> B["Battle（Core 唯一入口）"]
    B --> R["BattleResult"]
    R -->|"合并"| W
    S -->|"序列化"| J["battle-setup.json"]
    J -->|"反序列化"| S2["BattleSetup"]
    S2 --> SV["Pal.BattleSolver"]
    SV -->|"反复调用"| B
    SV --> P["战斗指令序列 + 求解报告"]
    P -->|"E2E 按序输入真实菜单"| W
```

- 实机：世界 → `BattleSetup` → Battle → `BattleResult` → 合并回世界。
- E2E 与求解器：世界 → `BattleSetup` → JSON → `BattleSetup` → 同一个 Battle 入口。

## 4. 战斗开局数据（BattleSetup）

**定义规则**：战斗逻辑需要什么，`BattleSetup` 就由什么组成。逻辑与表现、世界都分离，只读写从 `BattleSetup` 复制出来的私有副本，所以输入不可能漏字段。表现停顿点（法术演出段、濒死/友亡钩子、战后脚本）由实机在演出完成后确认，由离线调用方立即确认，不影响数值。

| 部分 | 内容 |
|---|---|
| 开局状态 | 出战队伍和队长；每个角色的等级、HP/MP、各项属性、状态、毒、已学法术、装备及装备效果寄存器；背包；金钱（`0x0088` 乾坤一掷、`0x001E` 会读）；物品、法术、敌人当前的脚本入口（会随剧情和战斗被改写） |
| 战斗配置 | 敌人编组、是否 Boss 战、战场、战败跳转、逃跑跳转、战斗来源（剧情还是随机遇敌）、战斗目标 |
| 随机数状态 | 原版 LCG 的当前种子值 |
| 数据版本 | 原版固定数据（脚本库、对象表、法术表、敌人模板等）的内容标识。这些数据只按版本引用，不复制进开局数据 |

- 战斗脚本目前访问的世界字段（`EffectiveSceneId`、`Find`、`GetSceneOnTeleport`）在重构时逐个处理：要么放进 `BattleSetup`，要么证明战斗中用不到后删除。
- 只影响画面的世界字段（调色板、屏幕备份、淡入、过场画布）不放进来，由演出层自己处理。
- **往返不变量**：`BattleSetup` 序列化再反序列化后，配合同一份指令序列，得到的 `BattleResult` 和动作轨迹哈希必须完全一致。

`BattleResult` 包括：结局（胜、负、逃，或脚本强制的结果）、走哪个分支、HP/MP、背包、金钱、脚本入口的变化、经验和成长、战后脚本的结果，以及完整的动作轨迹。

### 新旧并存入口（#424）

- [BattleSession](../../src/Pal.Core/Battle/BattleSession.cs) 只接受开局数据与独立的 [BattleDataRepository](../../src/Pal.Core/Battle/BattleDataRepository.cs) 版本包；`BattleSession.FromJson(setupJson, fixedDataJson)` 使用同一个入口。版本包的内容哈希包含脚本、对象、法术、敌人、商店零号表和实际使用的战场五元素修正切片；开局数据只保存版本标识。未知版本、篡改包和缺失必需输入结构会拒绝，并给出输入诊断。
- 当前毒等级只运输相对固定对象表发生变化的覆写（以及固定表没有的当前定义），恢复时再与版本包合成完整私有定义；不把未改固定等级复制进开局数据或逐动作状态。16个毒槽和当前脚本入口完整保留。
- 配置中的战场 ID 是开战时的当前值。旧触发会话在创建时已经绑定五元素修正切片，脚本后续改战场 ID 不会重绑该会话；此阶段捕获实际已经绑定的切片，并将其纳入版本包哈希，因此 ID 与切片可以来自不同绑定时刻。保持原绑定时机，不在导出时重新查表改变旧玩法。
- 脚本改队伍后，结果 `State.PartyRoleIds`/`LeaderRoleId` 表示当前脚本世界队伍；本场已经建成的 `Current.Players` 仍是本场出战阵容。全部角色状态保持独立，后续世界合并须分别处理两者。
- Debug 构建可显式传入 `--battle-export-directory .artifacts/<子目录>`，在真实开战边界只读捕获，并分别写入开局 JSON 和按内容哈希命名的固定版本包。路径组件、完整路径包含关系和链接检查将文件限制在仓库忽略目录；不上传、不提交导出数据。Release 不编译该参数、导出器和调试观察属性。
- #424 引入时保留旧实机路径；#427 的正式接入见下节。离线立即确认与实机等待表现完成使用相同数值规则；脚本闭包按实际固定内容和当前覆写验证，不把固定版本的可达性审计当作任意输入的普遍保证。

### 实机入口、私有脚本状态与一次合并（#427）

剧情战、冻结首战 Profile 的实机接线和世界战役在实际 `startBattle` 边界捕获 `BattleSetup`，由 `BattleSession` 持有独立的规则和可变 owner。Game 菜单查询该会话的合法指令，逐动作消费事件流，并在实际对话、移动、屏效或动画完成后确认表现停顿。表现端不以共享世界作为战斗数值来源；同一份导出的 Setup/Data 与同一指令可离线运行并比较完整 `BattleResult` 和事件哈希。

外层触发脚本在战斗期间保留原调用身份、返回入口和请求，世界 owner 保持冻结。只有本请求产生的真实完成结果，经过全部 owner 校验后才一次合并，并续接战败/逃跑分支、战后脚本或外层显示。提前、重复、跨请求或伪造的回执不写入世界；全角色域与本场参战阵容分别合并，不能用本场 roster 覆盖世界队伍。随机数对象保持原引用，只恢复完成结果的当前状态，不在开战或合并时重新播种。

checked Story 仅在真正 owned ACK 的调用作用域内，临时订阅第一次完整合并的 `WorldChanged` 通知：所有 owner、上下文和 RNG 写回后，在同步脚本续接捕获相邻下一战之前刷新原有探索 owner 的投影与碰撞规则。处理器先自解绑，`finally` 兜底移除；ACK 返回后仍刷新投影并提交绘制计划，覆盖续接脚本的后效，外层对白暂停时的下一次更新也使用该投影。投影保留当前对象窗口和选定入口的原静态 dispatch word，运行时对象的返回 WORD 单独保存，重触发仍走经过检查的作者入口。规则先验证计划再发布；没有长期世界事件订阅或战中 FullScene 刷新。

| 原战斗脚本读取的世界值 | 开局与战斗中的处理 | 完成后的归属 |
|---|---|---|
| 世界队伍、队长、完整角色数值、metadata、已学法术 | `BattleStateSnapshot` 复制完整角色域；`CombatRoleIds` 单独声明本场阵容；私有脚本增量同步生命周期 | 合并实际改变的角色和队伍；保留未变行与非出战成员，成长及习得法术供后续菜单使用 |
| 背包槽与占用、现金、毒槽/级别、装备寄存器、当前魔法伤害 | 复制到独立的库存、现金、毒、装备与角色 owner；先验证所需能力和输入域 | 校验全部目标后原位合并，不以只比较 HP/MP 代替完整结果 |
| 名字对象 friend/dying、敌/物品/法术/毒/装备脚本入口 | 私有脚本 bank 保留键、显式零和 slot 身份；返回写入调用时捕获的 owner | 保留 Name 0/FFFF、重复敌槽、跨文件返回、`LastCaller` 与外层 `ReturnEntry` |
| 有效/已加载场景、onEnter/onTeleport、地图及待切场请求 | `BattleScriptSnapshot` 复制 scene bank、场景地图与 pending 意图；按原脚本顺序更新 | 还原最后写入的场景事实和待处理请求，不仅比较最终场景 ID |
| 全局场景对象及活跃对象窗口 | 复制全局对象池的坐标、朝向、帧、状态、入口、消失与 idle counter，另存 active ID | 全局查找不收窄成当前窗口；更新同一对象 owner |
| leader/trail、队伍姿态/偏移、碰撞、帧号、chase、战场 | 复制值和碰撞刷新意图；私有 Basic 更新复用相同移动规则 | 有效 ACK 推进一个逻辑 tick；Game 独立 100ms 调度，晚到不补步，不新增战中 FullScene auto |
| CollectValue、全局 AutoBattle、当前 RNG、对白上下文及成功标志 | 显式进入脚本快照；全局 AutoBattle 与本场自动指令分别持有 | 回写原 owner；普通嵌套脚本与 owned hook/end 的上下文分别续接 |
| 音乐、stop/CD fallback、SFX | 纯值状态加 typed audio intent，由现有音频宿主播放 | 持久音乐事实一次合并；保持战后与外层续接顺序 |
| palette/night/NeedToFadeIn、shake/wave、屏幕备份/恢复与 RNG 意图 | 复制脚本可见事实，发出 typed visual intent；Game 私有画布、原生 LUT、播放器和 driver 消费 | 实际表现完成后确认；画布在外层继续前交还，历史 buffer 操作不重复重放 |

现代作者 JSON 仍只在 `players.nameObjectId` 声明初始名字。`ModernBattleContent.Parse` 按角色 ID 将明确声明的 0/FFFF/普通 WORD 一次绑定到初始 `NameWord`；不增加 role JSON 字段。typed content、原生资源和运行中的角色值保持自身权威，明确的 role Name 0 不从 player Name 37 回退。原生角色两条资源链运输全部 metadata 并独立复制五元素抗性数组；冻结 Legacy canonical 与 `fieldSources` 仍是原有投影范围，不声称旧 envelope hash 认证新增 metadata 的每个字段。

直接确认/购物以及私有战中 reload/ending 保持明确的 unsupported 输入诊断，普通非战斗入口沿用原协议。Story 调色板只消费已绑定的原生 palette identity；没有绑定的 Story RNG manifest 或调色板会明确拒绝。像素、播放时钟与 GPU 资源由宿主持有，不进入 Core 结果或事件哈希。此处记录当前可执行能力，不替代 headless 接线、T3 像素和人工桌面观感的独立验证。

## 5. 战斗目标

| 场景 | 默认目标 | 求解器行为 |
|---|---|---|
| 剧情战，未配战败跳转 | 必须获胜 | 搜索胜法 |
| 剧情战，配了战败跳转 | 只要游戏能继续 | 不搜索，用最简单的合法打法打到结束；报告里写明实际走了胜利分支还是战败分支 |
| 随机遇敌 | 先求胜，不行再逃跑 | 先搜胜法，搜不到就输出逃跑指令。逃跑本身也要经过回放校验确认能逃掉 |

- 剧本可以强制指定目标为 `win` 或 `lose`，用于剧情要求走某一个分支的情况。
- 策划用强怪或回合中途加隐形 buff 的战斗，以及脚本强制判定结果的战斗，都由真实脚本自然算出来，求解器不做任何特殊处理。

## 6. 指令目录

- `BattleCommandCatalog` 下沉到 Core：输入当前战斗状态，枚举某个成员的全部合法指令，包括普攻、全体攻击、法术、合体技、使用物品、投掷、防御、逃跑。
- `Main.WorldCampaign` 中的菜单可选项也改为调用它，保证 UI 能选的和求解器能选的完全一样。
- 不变量：Catalog 枚举出的每一条指令，Session 都必须接受。

### 当前玩家指令入口与菜单路线

`BattleSession.QueryCommands(partyIndex)` 返回私有战斗 owner 的 `BattleCommandCatalog`，每项包含规范 `BattleCommand` 和目标阵营；`Select` 及便捷玩家方法只接受该目录中的值。世界菜单通过生命周期的同一查询与 `SelectPlayerCommand` 入口选择和提交。旧 `Select*` 的脚本、AI 和兼容调用域保持原规则。

| 指令 | 世界菜单实际输入 |
|---|---|
| 普攻 | 确认 → 按方向选择目录中的敌槽 → 确认 |
| 全体攻击 | 具备能力时按确认直接提交 |
| 法术 | `M` → 方向选择法术 → 确认；单体再选敌槽或队友，全体直接提交 |
| 合体技 | `C` → 单体选择敌槽后确认；全体直接提交 |
| 使用物品 | `I` → 方向选择物品 → 确认；单体选择队友，全体直接提交；仅可投物品保留旧的敌方投掷路线 |
| 投掷 | `T` → 方向选择物品（`THR` 标记）→ 确认；单体选择敌槽，全体直接提交 |
| 防御 | `D` |
| 逃跑 | `Q`（Boss 战仍可提交，执行必失败） |

目录只列已学且战斗可用、当前 MP 足够的法术，以及当前拥有且对应可用/可投标记成立的物品。`I` 按目录对物品分组，优先使用、无使用指令时投掷；`T` 显式列出所有投掷指令，双用途物品因此有两条路线。装备授予全体攻击与合体技覆盖由实际 combat owner 提供；合体技保留既有参与者和 HP 最低 1 的执行规则，不另加 MP 或收益过滤。

全体指令只使用规范目标 `-1`；普通单体物品和合体技不接受“强制全体”别名。空已学列表不产生玩家法术。上述约束只作用于正式玩家入口，旧底层宽松调用不变。敌方目标使用存活槽号，队友目标保留死亡成员；满血、零脚本或脚本失败不使指令自动非法。查询不执行脚本、不取随机数、不扣库存；战斗不新增 `AmountInUse` 或同轮最后一份物品预留。

## 7. 求解器

- **回合推进**：束搜索（beam search），每一层是一整个回合。每个节点代表“开局数据 + 已经确定的指令前缀”，用的就是正式的 Battle 入口。
- **状态复用**：先实现“每次从头回放前缀”。如果之后要加状态克隆来提速，必须先有“克隆后续跑 ≡ 从头回放”的等价测试。
- **剪枝**：同等敌人的目标去重、同类消耗品中劣势的那个不考虑、每个成员只保留前 K 个候选指令。启用了哪些剪枝规则，全部写进报告的“搜索范围”。
- **停止条件**：找到第一个满足战斗目标的解就停（D4）。另有三个预算：节点数、耗时、最大回合数，任何一个用完也停。
- **报告结论只有三种**：`found`（找到）、`not_found_within_scope`（在声明范围内未找到）、`invalid_input`（输入有误）。永远不说“无解”。
- **近失诊断**（`not_found` 时给出）：评分最高的 3 次失败，每次都附完整指令和回放哈希，并列出：
  - 敌方剩余 HP；
  - 我方首次有人阵亡的回合；
  - 伤害缺口、续航缺口、资源耗尽回合、致命状态；
  - 数据中真实存在、可获得的候选装备，以及金钱。
- **what-if**：请求里可以指定装备替换方案，工具在同一份开局数据上重新求解。
- **批量**：输入一份清单（多份 `battle-setup.json`），每场输出一份报告，外加一份汇总。

## 8. E2E 接入

### 当前单场离线入口（#426）

```powershell
pwsh -NoProfile -NonInteractive -File ./pal.ps1 solve-battle --input '.artifacts/battles/battle-setup.json' --out '.artifacts/battles/solve-report.json'
```

固定内容默认从输入同目录的 `data-<sha256>.json` 读取，也可用 `--data` 显式指定。参数缺失或非法时在启动 .NET 前直接失败；有效参数先构建 CLI，构建失败立即停止，成功后调用同一求解库。stdout 只含求解报告 JSON；构建信息和可操作诊断走 stderr，并在本地忽略目录保留 `run-summary.json`，错误摘要不回显输入路径；进程失败另存实际 native exit。`found` 和 `not_found_within_scope` 退出 0，`invalid_input` 退出 1；报告不包含输入路径或异常原文。

`--goal` 覆盖 Setup 已存目标；无请求覆盖时尊重已存目标。Source/Loss 默认规则由无显式目标的 `BattleConfiguration` 构造器应用，JSON 往返保留已有目标。`ContinueGame` 接受胜利、脚本逃跑及具有战败分支的战败，并报告 Core 的实际后续地址。`WinOrEscape` 先按胜利搜索，尚有节点/耗时预算才进入逃跑阶段；该阶段自然得到的胜利也满足目标。

默认预算为束宽 16、节点 1000、耗时 5000ms、回合 30；可用对应 `--beam-width`、`--node-limit`、`--time-limit-ms`、`--round-limit` 覆盖。回合/耗时允许 0（验证输入后不搜索），其它预算至少 1；`--candidate-limit` 可选，默认不截断成员候选。节点计数是从开局重建的搜索前缀，包括部分回合的选人前缀；输入校验和独立最终回放不扣节点。两阶段共享节点/耗时，报告各阶段首停及累计节点。每次重建、指令、ACK/Advance 检查耗时，同一检查点耗时优先于节点。最终独立回放单独记录耗时，不受已消耗的搜索预算截断。

当前启用的剪枝只有报告声明的束宽、阶段指令过滤和可选成员候选上限；未实现同敌目标去重或消耗品支配剪枝。`ContinueGame` 只取当前目录的第一个非逃跑合法指令，不做束搜索。近失、what-if、批量由后续票接入。

### 正式实机消费（#429）

Story、首场强制战、World、policy/nonpolicy YAML 和 `walk_to` 遇战共用进程内正式求解器。指令经真实菜单输入，M/I/T/C 复用正式合法目录和敌我目标槽；不调用外部求解 CLI，也不保留旧策略或探索自动治疗回退。`autoBattleOnEncounter` 的旧输入标志不决定战斗分类，两种取值都走正式求解。

每场保存原 accepted request 及其实际 trigger owner。完成条件包括原请求已被正式消费、其呈现/战后 ACK 完成，以及实际完整 `BattleResult` 和 `EventHash` 与独立 fresh Core 回放一致；私有 `Result` 提前就绪不算完成。同更新同步开始相邻新请求时，仍核对原 owner 的原请求，再处理新 ID。YAML 每个 session 成功释放 Main 前还必须确认本 session 的所有 accepted 战斗已完成上述核对。

`found` 之外的算法结论或实际回放不一致都令该段失败。开局 Setup、固定 Data、原 action、报告和预期/实际结果保存在本机忽略目录，可离线复现。执行容量或宿主上限在求解前拒绝时，另存“未尝试：执行预算”和 `SolverAttempted=false` 元数据，不伪造算法结论；算法仍只有三个结论。

### 分类、回合与宿主时间范围

正式事件 `startBattle` 可显式声明 `battleSource: story|encounter`。这是新增分类元数据；原 `source: {index,opcode,operands}` 指令溯源对象不变。缺省仍为 Story，不从 World、walk 或自动战斗标志推断 Encounter。分类在正式 Session 接受 Setup 以前进入 Configuration，一次解析默认 Goal：Story 无 loss 分支为 Win，有 loss 分支为 ContinueGame，Encounter 为 WinOrEscape；action 的可选 `battleGoal` 只覆盖本次求解目标，不改写 accepted Setup。此运输不产生随机遇敌算法。

GPU 每场的宿主上限为 **250 个实际 Core 回合、首次 accepted 后 1 小时**，覆盖求解、独立回放、真实输入、完整反馈及战后 owned ACK。每个唯一请求只领取一次额度；实际请求仍保存原 accepted 时刻，较小 action 范围只能收紧它。`maxRounds` 可取 0–250，0 保留验证后不搜索的算法语义；`battleTimeoutMs` 必须为正且不超过 3600000。实际搜索默认声明束宽 16、节点 1000、最多 5000ms 且不超过整战剩余时间；250 是回合上界，不能称为完整遍历。

正式 Execution 在回合末状态/末毒和胜负检查之后先正常返回，再完成最后 action 事件记录及 owner 同步，才发布纯控制 `roundBoundary` pause；terminal 不被它阻挡。Game 在完整反馈结束后的下一次实际更新按确切 pause 序号 ACK，不增加 Basic 业务 tick。求解、独立回放及实际 driver 在回合上限均不越过该 marker，允许第 250 回合完整动作和必要结算，禁止启动第 251 回合的 TurnStart。未绑定正式 Execution 的 legacy Core 推进规则保持原样。

YAML 必须显式提供非负 `battleCapacity`，可在文档中作为**每个 phase 的默认值**，也可逐 phase 覆盖；同 phase 的全部 `ResolveSessions` 共用一个池。容量是作者声明的运行范围，不是实际战数，也不假定每个 walk 只有一战；不足时立即失败并保留新请求输入。每场单独计时，探索时间排除实际战时的并集；walk 只补本步开始后的战时差量，原 caller 硬截止仍有效。直接 driver 调用也必须传入有限 context，短 Game 调用仍显式保留原 15 秒等宿主范围。

phase、case 和原生 VSTest session 外层使用 checked 最坏声明范围及余量，且不缩短既有无战斗 GPU 上限；超过受支持 Int32 session 毫秒范围则拒绝。配置场景的 case ceiling 使用正式 adapter 的长整型接口，每个 phase 仍有前门传入的有效有限原生超时；filtered 配置 YAML 的不支持组合明确拒绝。compile/connect、CLI 15 秒、CI 15 分钟和短 Game 240 帧/60 秒保护均独立保留。

## 9. 战斗表现模式

- 游戏增加一个只在调试和 E2E 构建中开放的入口：读一份 `battle-setup.json`，直接进入战斗画面。正常发行包里没有这个入口。
- 开局数据可以手写或由模板生成，例如满级队伍、指定法术、敌人和战场。指令来自求解器，或者手写一份“依次释放待测法术”的序列。
- 判定只看表现：L1–L3 加 L4 画面审阅，可以锁定金图。报告里明确标注“表现验证，未走真实流程”，不算作玩法流程通过。

## 10. Skill 与文档

```text
.agents/skills/e2e-verify/
├── SKILL.md               # 浅封装：何时使用、收敛循环、模式选择、需要时读哪份引导
└── references/
    ├── battle.md          # 导出开局数据、调用求解器、战斗目标、读报告、搜不到时怎么调整剧本、战斗表现模式
    └── exploration.md     # 寻路、NPC/热区交互、确认框、商店、过场（从现有 ScriptedYamlPolicy 与 M12/M13 实践整理）
.agents/skills/change-verify/  # 由 verify 改名（已完成），T3 一节将改为交给 e2e-verify
```

**收敛循环的规则（写进 `e2e-verify`）**

- 先跑，再给失败分类（战斗 / 探索 / 引擎报错 / 画面），再修，然后继续跑。每轮重跑之前必须先写明这一轮改了什么。什么都没改就重跑，算作被禁止的自动重试。
- **每个问题最多修 3 次**：修好了就接着往下跑；3 次都失败，就停下转人工，并附上已经试过的方法。
- 崩溃、超时、未知退出：立即停止并保留现场，不计入那 3 次修复机会（遵守 AGENTS 硬约束 4）。
- 战斗打不过时只能改 E2E 剧本，而且只能用真实的玩家操作（买药、换装备、练级、调整队伍），**严禁**修改游戏数据、战斗逻辑或作弊。

**同步修改的文档**：`AGENTS.md` 加一条指针、`docs/testing/verification-matrix.md`、`docs/milestones/m13/plan.md`、`docs/README.md` 的导航、能力账本。

## 11. 实施票

> 已发布：规格 [#422](https://github.com/fanxiao92/godot-pal/issues/422)，子票 #423–#432（以 GitHub 上的 sub-issue 与原生依赖为准；其中原 S5 拆成 #427 / #428，下表为最初的草案）。

| 票 | 交付 | 依赖 |
|---|---|---|
| S1 | 在 Core 中实现原版 LCG，替换 `GodotBattleRandom`；重新生成受影响的金样 | — |
| S2 | 定义 `BattleSetup`/`BattleResult`；`startBattle` 改为“构建 Setup → 唯一入口 → 合并 Result”；战斗脚本不再访问世界；往返与确定性测试 | S1 |
| S3 | `BattleCommandCatalog` 下沉到 Core，`Main.WorldCampaign` 改为调用它；“枚举出的指令必被接受”测试 | S2 |
| S4 | `src/Pal.BattleSolver`：战斗目标、束搜索、回放校验、`found`/`not_found_within_scope` 报告、近失诊断、what-if、批量；`./pal.ps1 solve-battle` | S3 |
| S5 | E2E 接入：导出开局数据、进程内求解、按指令输入、遇敌接入；删除 `BattleTactics` 等旧代码；用 m13 卡住的战斗验证 | S4 |
| S6 | 战斗表现模式：调试/E2E 专用的开战入口、开局数据模板 | S2（可与 S4 并行） |
| S7 | 新建 `e2e-verify` skill 及两份 references；`change-verify` 的 T3 一节改为交给 `e2e-verify`；同步 AGENTS、验证矩阵、M13 计划、导航与账本 | S5、S6 |

本轮 #429 按后续范围用合成公开契约和当前正式入口验证；原暂停 M13 卡战复现及 Issue 评论明确排除，不将本轮结果称为已跑 M13 原战。

## 12. 边界

- `battle-setup.json`、求解报告和真实数据只放在本机的 git 忽略目录里：不入库、不上传；报告里不出现本机绝对路径。
- 仓内测试只用合成数据。
- 原版源码 `reference/sdlpal/` 只读，用作公式和语义的参照。
