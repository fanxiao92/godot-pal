# 配表实操约定（TableData Authoring Guide）

> **受众**：人类维护者与数值策划 · **真源入口**：[tabledata/AGENTS.md](../tabledata/AGENTS.md)、[tabledata/luban.conf](../tabledata/luban.conf)、[tabledata/defines/](../tabledata/defines/base.xml)、[src/Pal.Gameplay.TableData/](../src/Pal.Gameplay.TableData/TableDataLoader.cs)。

本指南仅记录仓内已落地并经自动化测试验证的**表驱动配置管线（TableData Pipeline）**实操约定，所有示例均可直接在仓内对应文件查证。

## 1. 目录布局与常用命令

- **Schema 定义**：`tabledata/defines/*.xml`（当前划分 [base.xml](../tabledata/defines/base.xml)、[gas.xml](../tabledata/defines/gas.xml)、[rpg.xml](../tabledata/defines/rpg.xml)、[battle.xml](../tabledata/defines/battle.xml)）。
- **源表目录**：`tabledata/data/`（与 Release 1.0 版权资产目录 `data/` 物理隔离）。
- **无版权占位资源根**：`tabledata/assets/`（Luban 原生 `path=normal;*` 校验根，存放轻文本 `.tres` 占位文件）。
- **提交入库的生成物**：强类型 C# 代码落盘于 `src/Pal.Gameplay.TableData/Generated/`，导出 JSON 落盘于 `tabledata/output/json/`，统一规范为 UTF-8 无 BOM + LF。

```sh
make tabledata-gen             # 随仓跨平台 Luban 导表并规范化编码与换行
make check-tabledata           # 独立双跑字节级确定性 + 与已提交产物零漂移门禁
make tabledata-setup-git-diff  # 一键配置本机仓库 .xlsx 文本化 git diff 与缓存
make unit PROJECT=tabledata    # 运行 Pal.Gameplay.TableData 纯 .NET 单元测试
```

## 2. `.xlsx` 与 JSON 源表分工（默认优先 Excel，不再新增 CSV）

按数据形态选择源表格式，**所有新增二维表格型源表一律使用 `.xlsx`（Excel）而非 `.csv`**，仅复杂多态或深层嵌套结构使用 `.json` 目录（代理约束见 [tabledata/AGENTS.md](../tabledata/AGENTS.md)）：

| 源表格式 | 适用形态 | 仓内真实示例 |
| --- | --- | --- |
| **`.xlsx`（默认 / 预期）** | 所有新增二维表格型源表：主表、装备/物品/成长/数值表、文案表、公式推演表与含 `#comment` 备注的字典表 | [l10n/texts.xlsx](../tabledata/data/l10n/texts.xlsx)、[gas/abilities.xlsx](../tabledata/data/gas/abilities.xlsx)、[rpg/items.xlsx](../tabledata/data/rpg/items.xlsx)、[rpg/equipments.xlsx](../tabledata/data/rpg/equipments.xlsx)、[rpg/character_growth.xlsx](../tabledata/data/rpg/character_growth.xlsx)、[rpg/shops.xlsx](../tabledata/data/rpg/shops.xlsx)、[battle/enemies.xlsx](../tabledata/data/battle/enemies.xlsx) |
| **JSON 目录** | 嵌套对象、多态条件/动作树（`$type`）、规则列表 | [gas/effects/](../tabledata/data/gas/effects/effect_poison_dot.json)、[battle/loot_pools/](../tabledata/data/battle/loot_pools/loot_bandit_chief.json)、[battle/encounters/](../tabledata/data/battle/encounters/encounter_bandit_chief_boss.json) |
| **历史存量 CSV（仅兼容保留，禁止新增）** | 早期创建的少量扁平字典主表，后续新增表格统一用 `.xlsx` | [gameplay_tags.csv](../tabledata/data/gameplay_tags.csv)、[cue_refs.csv](../tabledata/data/cue_refs.csv)、[gas/attributes.csv](../tabledata/data/gas/attributes.csv)、[gas/attribute_sets.csv](../tabledata/data/gas/attribute_sets.csv)、[rpg/item_categories.csv](../tabledata/data/rpg/item_categories.csv)、[battle/ai_policies.csv](../tabledata/data/battle/ai_policies.csv) |

**`.xlsx` 公式约定**：Luban 读取单元格的缓存计算值 `<v>`，本地 `textconv` 同时展示公式 `<f>` 与 `[cached=...]`；任何手工或脚本生成的 `.xlsx` 公式单元格须同时写入公式与缓存值，策划在表格软件中保存时会自动更新缓存值。

## 3. 本地 `textconv` 与双层 `.xlsx` 差异审阅

- 根目录 [.gitattributes](../.gitattributes) 将 `*.xlsx` 标记为 `binary diff=xlsx`（不走 Git LFS，防止换行符破坏二进制工作簿）。
- 首次克隆或新建 worktree 后运行 `make tabledata-setup-git-diff`，自动为本机仓库写入 `diff.xlsx.textconv`（指向纯 `.NET` 的 `Pal.Build tabledata textconv`）与 `diff.xlsx.cachetextconv=true`。
- 随后 `git diff` 即可逐 Sheet 查看非空行、公式与缓存值（如 `=100+(C5-1)*25 [cached=125]`）以及 `#comment` 列改动；GitHub Web PR 侧则直接审阅随仓提交的 `tabledata/output/json/*.json` 纯文本差异，并由 `make check-tabledata` 保证源表与产物零漂移。

## 4. 闭集 `<enum>` 中文 `alias` vs 开集分类注册表 `ref`

- **闭集语义用 `<enum>` + 中文 `alias`（按需加 `flags="1"`）**：当代码逻辑需要针对固定枚举值做分支（如 [gas.xml](../tabledata/defines/gas.xml) 的 `DurationPolicy`/`AbilityFlags`、[rpg.xml](../tabledata/defines/rpg.xml) 的 `ItemRarity`/`ItemFlags`、[battle.xml](../tabledata/defines/battle.xml) 的 `EnemyRank`/`EncounterHook`），定义 Luban `<enum>` 并配置中文 `alias`。填表直接写 `普通`、`可消耗|可交易|战斗可用` 等可读别名，严禁填写裸数字。
- **开集数据分类用独立主表 + `ref` 外键（或 `TbGameplayTag`）**：当业务分类会随内容扩充且不希望改动 C# 枚举定义时，建立开集注册表并在业务表走外键校验。例如 [rpg.xml](../tabledata/defines/rpg.xml) 中 `TbItem.category_id` 使用 `string#ref=rpg.TbItemCategory` 引用 [item_categories.csv](../tabledata/data/rpg/item_categories.csv)，新增分类只需加一行数据并重跑 `make tabledata-gen`，无需改 C# 代码。

## 5. 复合联合主键（无代理自增 ID）

具有自然多列主键的数据表禁止引入无意义的自增代理 `id` 列，统一使用 Luban `mode="list"` 配合联合唯一索引 `index="k1+k2"`：

- 仓内范例：[rpg.xml](../tabledata/defines/rpg.xml) 中 `TbCharacterGrowth` 声明 `mode="list" index="character_id+level"`，对应源表 [character_growth.xlsx](../tabledata/data/rpg/character_growth.xlsx)。
- Luban 离线强校验 `(character_id, level)` 组合唯一（重复组合立即报错并定位表名与键值），生成强类型双键查表 `TbCharacterGrowth.Get(string character_id, int level)`；运行期经 [TableDatabase.cs](../src/Pal.Gameplay.TableData/TableDatabase.cs) 暴露 fail-closed 的 `GetCharacterGrowth(characterId, level)`、`TryGetCharacterGrowth(...)` 与按等级升序返回的 `GetCharacterGrowthCurve(characterId)`。

## 6. 稳定文本键（`l10n.TbText`）与文案解析

- 所有面向玩家的显示文案（名称、描述、战斗横幅等）在业务表中一律存储**稳定文本键（Stable Text Key）**并声明 `string#ref=l10n.TbText`，单真源主表为 [l10n/texts.xlsx](../tabledata/data/l10n/texts.xlsx)。
- 禁止在业务表直接内联中文显示文本（枚举 `alias` 与 `#comment` 备注列除外）。
- 运行期统一通过 [ITextResolver](../src/Pal.Gameplay.TableData/ITextResolver.cs)（`TableDatabase.ResolveText(key, lang)`）按语言取值；缺失键、不支持的语言或空白文本均 fail-closed 抛异常。

## 7. 资源路径校验（`path=normal;*`）与 `res://` 规范化

- 所有引用资源的表字段均声明 `string#path=normal;*`（如 `TbCueRef.asset_path`、`TbItem.icon_path`、`TbEnemy.sprite_path`、`TbEncounter.backdrop_path`），并填写相对 `tabledata/assets/` 根的 POSIX 相对路径（如 `icons/placeholder_herb.tres`、`enemies/placeholder_chief.tres`）。
- Luban 导表时离线校验文件真实存在；运行期通过 [AssetPathHelper.ToGodotResPath](../src/Pal.Gameplay.TableData/AssetPathHelper.cs) 转换为规范 `res://` 路径，并拒绝绝对路径、反斜杠、控制字符与 `..` 遍历。

## 8. 显式 `ToSpec()` 映射与多态递归外键

Luban 生成类仅作为不可变表数据承载层；面向核心子系统或后续战斗开局消费时，在 `Pal.Gameplay.TableData` 中提供显式、fail-closed 的 `ToSpec()` 映射，隔离表结构与运行期契约：

- **GAS 规格投影**：[GasTableMapper.ToSpec](../src/Pal.Gameplay.TableData/GasTableMapper.cs)（`db.ToGasSpec()`）将标签、属性、属性集、多态效果与能力投影为 [GasCatalogSpec](../src/Pal.Gameplay.TableData/GasCatalogSpec.cs)，并二次调用 `Pal.Gameplay.GAS` 自带离线校验器完成闭环兜底。
- **战斗遭遇与 `EncounterDirector` 6 钩子只读 DTO 投影**：[BattleEncounterMapper.ToSpec](../src/Pal.Gameplay.TableData/BattleEncounterMapper.cs)（`db.ToBattleEncounterCatalog()` / `db.ToBattleEncounterSpec(encounterId)`）将敌人、掉落池、遭遇编组与 `EncounterDirector` 6 个确定性触发钩子规则（`OnBattleStart`、`OnRoundStart`、`OnRoundEnd`、`OnHpBelow`、`OnBeforeAction`、`OnUnitDefeated`，含纯状态条件、`Once` 标记与 `EncounterLogicActionSpec` / `EncounterPresentationActionSpec` 显式二分）投影为不可变只读 [BattleEncounterSpec](../src/Pal.Gameplay.TableData/BattleEncounterSpec.cs) DTO，且所有多态条件与动作内部的 `EffectId`、`AbilityId`、`TagId`、`EnemyId`、`ItemId`、`LootPoolId`、`CueId`、`TextKey` 均同时受 Luban 离线递归外键校验与 `ToSpec()` 防御性校验双重保护。
