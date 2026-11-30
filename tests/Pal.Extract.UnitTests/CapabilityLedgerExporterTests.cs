using Pal.Core.Events;
using Pal.Extract;
using Xunit;

namespace Pal.Extract.UnitTests;

public sealed class CapabilityLedgerExporterTests
{
    [Fact]
    public void RenderMarkdown_is_deterministic_LF_only_and_covers_all_165_opcodes()
    {
        string first = CapabilityLedgerExporter.RenderMarkdown();
        string second = CapabilityLedgerExporter.RenderMarkdown();

        Assert.Equal(first, second);
        Assert.DoesNotContain("\r\n", first);
        Assert.Contains("## 1. 能力覆盖总览", first);
        Assert.Contains("## 2. `reference/sdlpal` 核心模块对位索引", first);
        int activeCount = TriggerScriptSession.SupportedOpcodes.Keys
            .Union(DynamicEventSession.SupportedOpcodes.Keys)
            .Count();
        Assert.Contains($"## 3. 已接入运行时 Opcode 速览（{activeCount} 条）", first);
        Assert.Contains("## 4. 全量 Opcode 明细（165 条，按地址升序）", first);
        Assert.Contains("<details>", first);
        Assert.Contains("| `0x0000` | `end` |", first);
        Assert.Contains("| `0xFFFF` | `showDialog` |", first);
        Assert.Equal(165, OpcodeRegistry.ByOpcode.Count);
    }

    [Fact]
    public void SupportedOpcodes_align_with_OpcodeRegistry_verbs_and_executors()
    {
        foreach (var (code, cap) in TriggerScriptSession.SupportedOpcodes)
        {
            Assert.True(OpcodeRegistry.ByOpcode.TryGetValue(code, out var desc), $"Missing 0x{code:X4}");
            Assert.Equal(desc!.Op, cap.Verb);
            Assert.NotEqual(OpcodeExecutor.AutoSwitchOnly, desc.Executor);
        }

        foreach (var (code, cap) in DynamicEventSession.SupportedOpcodes)
        {
            Assert.True(OpcodeRegistry.ByOpcode.TryGetValue(code, out var desc), $"Missing 0x{code:X4}");
            Assert.Equal(desc!.Op, cap.Verb);
            Assert.NotEqual(OpcodeExecutor.TriggerSwitchOnly, desc.Executor);
        }
    }

    [Fact]
    public void M9_12_ledger_has_zero_missing_and_zero_partial_opcodes_or_modules()
    {
        string md = CapabilityLedgerExporter.RenderMarkdown();

        Assert.Contains("| 离线提取转写 (`Pal.Extract`) | 165 | 0 | 0 | 165 | 100.0% |", md);
        Assert.Contains("| `Pal.Core` `trigger` 执行器 | 164 | 0 | 0 | 164 | 100.0% |", md);
        Assert.Contains("| `Pal.Core` `auto` 执行器 | 156 | 0 | 0 | 156 | 100.0% |", md);
        Assert.Contains("✅ M9 脚本闭环 (164/164 trigger, 156/156 auto; 0 条未实现)", md);

        // No table row in the entire ledger should contain ❌ or ⚠️ (only the header/legend lines mention the symbols).
        foreach (string line in md.Split('\n'))
        {
            if (!line.StartsWith("| `", StringComparison.Ordinal)) continue;
            Assert.DoesNotContain("❌", line);
            Assert.DoesNotContain("⚠️", line);
        }

        // Verify key M9-upgraded opcodes are explicitly present with ✅ host wiring.
        Assert.Contains("| `0x0043` | `setMusic` | `Shared` | `Sequential` | ✅ | ✅ (Audio) | ✅ (Audio) | ✅ Main.Story + PalAudioHost", md);
        Assert.Contains("| `0x0045` | `setBattleMusic` | `Shared` | `Sequential` | ✅ | ✅ (Audio) | ✅ (Audio) | ✅ Main.Story + PalAudioHost", md);
        Assert.Contains("| `0x0047` | `playSound` | `Shared` | `Sequential` | ✅ | ✅ (Audio) | ✅ (Audio) | ✅ Main.Story + PalAudioHost", md);
        Assert.Contains("| `0x0077` | `stopMusic` | `Shared` | `Sequential` | ✅ | ✅ (Audio) | ✅ (Audio) | ✅ Main.Story + PalAudioHost", md);
        Assert.Contains("| `0x00A3` | `playCdMusic` | `Shared` | `Sequential` | ✅ | ✅ (Audio) | ✅ (Audio) | ✅ Main.Story + PalAudioHost", md);
        Assert.Contains("| `0x0092` | `showMagicCastAnimation` | `Shared` | `Sequential` | ✅ | ✅ (Battle) | ✅ (Battle) | ✅ PalStoryBattleView", md);
        Assert.Contains("| `0x008E` | `restoreScreen` | `TriggerSwitchOnly` | `Sequential` | ✅ | ✅ | — | ✅ PalOffscreenCompositor", md);
        Assert.Contains("| `0x003B` | `setDialog` | `TriggerSwitchOnly` | `Sequential` | ✅ | ✅ | — | ✅ PalTriggerDialogue + PalDialogueDisplay (含RngWord背景联动)", md);
        Assert.Contains("| `0x003C` | `setDialog` | `TriggerSwitchOnly` | `Sequential` | ✅ | ✅ | — | ✅ PalTriggerDialogue + PalDialogueDisplay (含RngWord背景联动)", md);
        Assert.Contains("| `0x003D` | `setDialog` | `TriggerSwitchOnly` | `Sequential` | ✅ | ✅ | — | ✅ PalTriggerDialogue + PalDialogueDisplay (含RngWord背景联动)", md);
    }
}
