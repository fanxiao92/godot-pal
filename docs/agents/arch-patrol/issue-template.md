# Arch Patrol 重构单模板（人机共用）

识别器（`arch-scout`）创建 GitHub Issue 时必须严格遵循本模板，固定附带标签 `arch-patrol` 与 `needs-triage`；维护者在 GitHub UI 手工提同类单时可使用 `.github/ISSUE_TEMPLATE/arch-refactor.yml`。

## 标题规范

```text
[Arch Patrol][<Dimension>] <简明问题与目标范围>
```

其中 `<Dimension>` 仅允许四选一：`Code` | `Tests` | `Docs` | `Agent-Context`。

## 正文模板

```markdown
<!-- arch-patrol-dedup: <dimension>:<area>:<pattern-slug> -->
<!-- arch-patrol-meta: {"dimension":"<code|tests|docs|agent-context>","baselineSha":"<40-char-sha>","confidence":"<high|medium>"} -->

## 1. 概览与腐坏维度

- **维度**：`Code` / `Tests` / `Docs` / `Agent-Context`
- **受影响范围**：`<目录/模块列表>`
- **触发信号**：`<高频变更热点 / 浅层包装 / 语义双写 / 文档失真 / 规则重复 等>`
- **关联 ADR / 术语检查**：`<无冲突 | 涉及 ADR-NNNN（说明原因）>`
- **是否复发**：`<首次发现 | 距 #<旧单号> 超过 30 天再次复发，强烈建议优先固化门禁>`

## 2. 硬证据（Evidence）

> 每条证据必须附精确 `file:line` 或可复现命令输出，禁止空泛评价。

- `<path/to/File.cs:L10-L45>`：`<具体事实>`
- `<path/to/Other.md:L12>`：`<具体事实>`

## 3. 现状摩擦与代价

用 `codebase-design`（module / interface / depth / seam / locality / leverage）或文档防漂移视角说明：为什么现在的结构会持续拖慢后续开发、抬高测试成本或误导人类/代理。

## 4. 建议重构方向（供 Grilling 拍板）

> 本节只给高层方向与备选权衡，不在人工拍板前锁死具体接口签名。

- **推荐方向**：`<1-3 句简明描述>`
- **待人工确认的权衡点（Grilling 入口）**：
  - `<权衡点 1>`
  - `<权衡点 2>`

## 5. 预期验证层级与风险

- **预期验证**：`<make check-arch | make affected BASE=origin/main | make ci-dotnet | make full | 需实机 make e2e（说明原因）>`
- **行为等价性与风险面**：`<纯行为等价 / 涉及公开接口（建议转 ready-for-human）>`

## 6. 护栏固化评估（Guardrail Latch）

- **能否下沉为机械门禁**：`是（Pal.Analyzers / ProjectGuardrailChecker / RepoHygieneChecker / 架构单测）` / `否（说明原因，留待后续巡检覆盖）`
- **建议门禁轮廓**：`<若选“是”，一句话说明拦什么、报什么错>`
```

## 分诊操作速查（供维护者）

- **认可并交由代理执行**：确认权衡后移除 `needs-triage`，添加 `ready-for-agent`（可在评论补充最终接口/范围裁决）。
- **需人工主导或涉及大域重构**：移除 `needs-triage`，添加 `ready-for-human`。
- **误报 / 不值得做**：留一句简明原因后添加 `wontfix` 并关闭（下轮校准将自动回收至 `scout/false-positives.md`）。
