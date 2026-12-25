---
status: Accepted
date: 2026-12-25
---

# ADR-0019：正式基础包全索引禁用文本资源，顶层清单统一为压缩 `.res`

- 关联：#711、#714–#717；细化 [ADR-0017](0017-canonical-external-pck-single-source-of-truth.md) 的原生包契约，不改变 [ADR-0016](0016-three-layer-asset-closure-guardrails.md) 的三层分工。
- 现状与重建方式：[外部 `.pck` 与三层资产闭环](../design/assets-and-pck.md)。

## 背景

域资源已使用压缩二进制，顶层清单却仍由字符串拼接并用正则读取。字段看似正确不能证明脚本身份、资源类型或压缩格式。相同原料生成的旧包和新包还可能具有相同签名；只检查签名、只看被引用的文件或只查询挂载后的合并视图都会漏掉混版。

## 决策

1. `pal-assets.pck` 和 `pal-audio.pck` 各自提供唯一的 `res://Assets/Packs/pal-{assets,audio}.manifest.res`。由 Godot `ResourceSaver` 以 `Compress` 保存原生 `PalAssetPackManifest`，保留 `PackKind` 和非空 `PrepareSignature`，不输出 `FormatVersion`，不新增版本分支。写出时不增加根字段；输入若带 `AssetRoot`，只接受 `res://Assets`。两个基础包的签名逐字符一致。
2. 基础包全索引拒绝 `.tres` 和 `.remap`，不区分大小写，包括嵌套、无引用和 `Packs/` 条目。`--only` 只选输出，写包前检查所有存在的基础域；根级 `Packs/`、`.stamps/` 等非入包元数据仍排除。独立 `--prepared` 审计只以正式域 `.res` 为证据，不因旧文本旁存而改变投影语义。原有制备全树 `.remap` 禁令不变。
3. 先检查各自 GDPC 索引、规范键、标志、边界和 `RSCC`，不用嵌入包或先前挂载的清单补缺。运行时沿用有界压缩封装检查，再由 Godot 原生加载并验证类型和字段；不把离线解析器或 Zstd 依赖引入 `Pal.Core` / `Pal.Game`。状态、测试前门和正式闭环审计共用 `Pal.Extract` 的 `GodotBinaryResourceReader.ReadPackManifest` 解压并核对脚本和字段；通用读取器支持 `RSRC` 不代表正式包接受它。
4. 嵌入模式仍允许无覆盖、仅补丁或单基础包；提供的每个基础包必须独立合格，两个都提供时才比对签名。`pal-patch-*.pck` 可无清单，提供时只认自身规范 `.manifest.res`、`PackKind=patch` 和独立非空签名。自身旧 `.manifest.tres` 不得当作无清单；普通补丁资源、补丁覆盖、嵌入导出映射和仓内自有 `.tres` 不受基础包禁令影响。

## 取舍与验证边界

不保留文本读取兜底，也不通过改签名、改原料哈希或清空金图缓存标记格式。旧包、混版、伪装文本或未压缩清单均不就绪，须用 `make assets-pack` 重建双包。状态检查不等于全战役审计，合成数据验证也不等于真实素材验收。#717 的实料验证与体积测量仍待完成；历史体积不是本次结果。
