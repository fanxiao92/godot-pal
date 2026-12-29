# Architecture Scout False Positives（识别器错题集）

> 硬预算：`<= 25 条`（以围栏外 `### ` 三级标题计数，`make check-arch` 强制拦截）。超限时须先归并同类误报、将承重结论毕业至 `docs/adr/` 或淘汰已失效条目。

## 录入格式

每条错题来源于被维护者标记为 `wontfix` 或明确驳回的 `arch-patrol` 单，经校准 PR 审阅合入：

```markdown
### [SFP-001] <简短模式名>
- **来源**：`#<issue>`（`YYYY-MM-DD`）
- **Dedup-Key**：`<dimension>:<area>:<pattern-slug>`
- **误报原因**：<维护者给出的真实理由或设计约束>
- **规避判据**：<以后遇到何种条件直接跳过，不再提议>
- **毕业去向**：<留在本集 | 已沉淀为 ADR-NNNN / check-arch>
```

## 当前错题条目

_暂无记录。首轮分诊产生 `wontfix` 样本后，由校准 PR 自动提取并经维护者确认入库。_
