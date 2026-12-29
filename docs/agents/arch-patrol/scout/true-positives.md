# Architecture Scout True Positives（识别器真题集）

> 硬预算：`<= 25 条`（以围栏外 `### ` 三级标题计数，`make check-arch` 强制拦截）。仅保留最具代表性的高杠杆样本；已被机械门禁永久拦截的模式应及时毕业淘汰。

## 录入格式

每条真题来源于经维护者放行并最终合入（且已产出实质架构或文档收益）的 `arch-patrol` 单，经校准 PR 审阅合入：

```markdown
### [STP-001] <简短模式名>
- **来源**：`#<issue>` / PR `#<pr>`（`YYYY-MM-DD`）
- **维度与信号**：<Code|Tests|Docs|Agent-Context> · <命中的关键信号>
- **为何高价值**：<为何维护者认可并合入>
- **护栏固化结果**：<已下沉至 Analyzer/check-arch/单测 | 暂不可机械化（保留巡检）>
```

## 当前真题条目

_暂无记录。首批 `arch-patrol` 单合入后，由校准 PR 自动提取高价值样本并经维护者确认入库。_
