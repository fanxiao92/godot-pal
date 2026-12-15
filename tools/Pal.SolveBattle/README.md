# 离线战斗求解

单场通过项目根目录前门执行：

```bash
make solve-battle ARGS="--input opening.json --out report.json"
make solve-battle ARGS="--input opening.json --equipment-plan plan.json --out what-if.json"
make solve-battle ARGS="--input opening.json --goal win --beam-width 16 --node-limit 4000 --time-limit-ms 5000 --round-limit 30 --candidate-limit 4 --summary --out report.json"
make solve-battle ARGS="--batch batch.json --out batch-reports"
```

固定数据默认从开局文件同目录的 `data-<sha256>.json` 读取，也可显式指定 `--data`。开局、固定数据、方案及生成报告都留在本地忽略目录，不能提交或上传。输出不含输入文件名或本机路径。

默认预算仍为束宽 16（`--beam-width`）、1000 节点（`--node-limit`）、5000 毫秒（`--time-limit-ms`）、30 回合（`--round-limit`），可选 `--candidate-limit` 限制每成员每回合候选数、`--summary` 向 stderr 输出单行 `[solve-summary]` 性能摘要（不可与 `--batch` 混用）。报告只声明其实际搜索范围；`not_found_within_scope` 不代表无解。默认目标使用开局里已存的来源、目标与分支配置；可用 `--goal` 显式覆盖。

未找到时，`nearMisses` 最多列三条真实执行的非目标终局或完整回合前缀，不复制轨迹凑数。按敌方剩余 HP 的负数降序排列；必须战败目标改用我方剩余 HP 的负数。同分按指令前缀的 ordinal 次序排列。每条含完整逐轮指令、同一 Core canonical 事件哈希、当时的随机数状态和事件数；完整回合前缀在 `roundBoundary` 确认前截取，不进入下一回合。

`damageShortfallHp` 表示端点真实敌方剩余 HP，不是预测需要增加的攻击力。`survivalShortfallHpLowerBound` 是每位首次阵亡成员各一 HP 的必要下界，不表示足够救活的治疗量。阵亡时状态和毒只表示现场事实，未证明因果。资源耗尽表示实际观察到的 MP 或物品数量从正数变为零；未观察到时为 null，不能解读为无限资源。回合 0 表示开局已阵亡。

`originalEquipment` 是实际导出开局的钱包与库存事实；`equipment` 是应用可选假设方案后的搜索输入。候选只来自真实 Item 记录，并且已在库存／角色身上，或出现在价格一致的真实 Store 报价中。商店报价不证明当前剧情能到达。`numericSummary` 是静态装备脚本投影，可能不包含条件分支和非面板后效；准确换装结果由真实脚本重放得到。

`plan.json` 是有顺序的换装事务数组，`roleId`、`slot`、`itemId` 三项必填，缺失会作为输入错误拒绝；槽位为 0–5，显式物品 0 表示卸下：

```json
[
  { "roleId": 0, "slot": 3, "itemId": 100 },
  { "roleId": 1, "slot": 5, "itemId": 200, "storeId": 2 }
]
```

默认只使用当前背包中可用的副本，不自动借用其他角色装备。同一物品重新穿戴仍执行真实脚本和效果清理；卸下也走正式装备清理。缺副本时，只有显式 `storeId` 才假设访问该真实商店，以其真实报价和已知足额现金买一份。未知库存／所需现金、角色不合资格、活动装备入口为 0、脚本未装到指定槽位等会拒绝方案。原开局与固定数据始终不变，真实脚本消耗后的 RNG、对象返回入口、毒、全部六角色／七效果寄存器及非面板后效进入新的开局，再由同一求解器搜索。

装备方案的解释范围单独声明：全方案共用最多 4096 次原脚本指令／虚拟表现推进、最多 16 层嵌套装备重算。交互式选择、存档／结束等外部输入不在此次离线换装范围。原装备 `declared` 模式保留；无声明模式仍只支持原有全零装备域，不会因方案静默启用效果寄存器。真实脚本产生的开局若不满足既有 Core 战斗输入域，也会有限拒绝。

超界仍返回三种既有结论之一 `invalid_input`，并给 `failureStage: equipment_plan` 与固定的 `failureReason`（如 `replay_step_limit`、`replay_nesting_limit`、`interactive_decision_outside_replay_scope`、`unsupported_effective_battle_setup`）；搜索尚未开始、节点数为零，不能把它称作战斗无解或物品数据错误。这些限制不改变原游戏规则、搜索预算或宿主时限。

批量清单格式：

```json
{
  "formatVersion": 1,
  "items": [
    { "input": "chapter/opening-a.json", "budget": { "roundLimit": 30 } },
    { "input": "chapter/opening-b.json", "goal": "Win", "equipmentPlan": [
      { "roleId": 0, "slot": 3, "itemId": 100 }
    ] }
  ]
}
```

每项的 `input` 和显式 `data` 相对清单所在目录解析；默认固定数据仍在各开局文件同目录。每场有独立预算和计时，不在不同项间共享搜索状态。输出 `battle-0001.json` 等逐场报告及 `summary.json`；汇总区分找到、未找到、输入无效，并列出未找到项的停止条件和最佳已观察卡点。坏项保留为输入无效，其他项继续；有无效项时退出码 1，否则为 0（含正常未找到）。已有同名批量产物会被拒绝覆盖。
