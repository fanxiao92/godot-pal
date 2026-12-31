# TableData Agent Instructions

本目录承载 Release 2.0 **表驱动配置管线（TableData Pipeline）** 的 Schema 定义（`defines/`）、源表数据（`data/`）、无版权占位资源（`assets/`）与随仓导出产物（`output/json/`）。完整实操细节见 [docs/tabledata-authoring.md](../docs/tabledata-authoring.md)。

## 源表格式硬规则

1. **所有新增二维表格型源表一律使用 Excel（`.xlsx`），禁止新增 `.csv`**：
   - 数值表、主表、成长曲线、装备表、物品表、商店表、文案表与扁平字典注册表，新增时统一建立 `.xlsx`（遵循 Luban `##var` / `##type` / `##` 表头约定）。
   - 仅当数据结构属于复杂多态或深层嵌套树（如 `gas/effects/*.json`、`battle/encounters/*.json`、`battle/loot_pools/*.json`）时，才使用 `.json` 目录。
   - 仓内历史存量 `.csv`（如 `gameplay_tags.csv`、`cue_refs.csv`、`gas/attributes.csv`、`gas/attribute_sets.csv`、`rpg/item_categories.csv`、`battle/ai_policies.csv`）可按需维持或单独迁移，**不得**作为新建 `.csv` 的先例。
2. **脚本编辑 `.xlsx` 必须保证缓存值完整**：
   - Luban 读取 `.xlsx` 单元格的缓存计算值 `<v>`；使用 `openpyxl` 等脚本写入或修改 `.xlsx` 时，**禁止**留下无缓存值的公式单元格（优先直接写入显式数值字面量，或在表格软件保存并核对缓存值）。
   - 保留 `##var`、`##type`、`##` 表头结构与列序，数字列写原生数值类型而非数字字符串。
3. **Schema 与内容不变量**：
   - 闭集语义用 `<enum>` + 中文 `alias`（填表写中文别名，禁填裸数字）；开集分类走主表 + `ref` 外键。
   - 多列自然主键表统一使用 `mode="list"` + 联合唯一主键 `index="k1+k2"`，禁加无意义代理自增 ID。
   - 所有面向玩家的显示文本一律使用 `l10n.TbText` **稳定文本键**（`#ref=l10n.TbText`），禁止在业务表内联玩家文案。
   - 所有资源引用字段声明 `path=normal;*` 并指向 `tabledata/assets/` 下真实存在的无版权占位资源。
4. **导表与提交前必跑门禁**：
   - 修改任何源表或 `defines/*.xml` 后必须运行 `make tabledata-gen && make check-tabledata`（校验跨表外键、编码规范、双跑字节级确定性与零漂移），并按需运行 `make unit PROJECT=tabledata`。
   - 严禁手工直接修改 `tabledata/output/json/**` 或 `src/Pal.Gameplay.TableData/Generated/**`。
