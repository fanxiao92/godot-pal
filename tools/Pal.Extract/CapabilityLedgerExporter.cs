using System.Text;
using Pal.Core.Events;

namespace Pal.Extract;

/// <summary>Code-derived SDLPal alignment and opcode capability ledger generator (Scheme A, #275).
/// Reads OpcodeRegistry.ByOpcode + TriggerScriptSession.SupportedOpcodes + DynamicEventSession.SupportedOpcodes
/// directly at compile time, paired with a strongly-typed Pal.Game host manifest verified against repo paths.</summary>
public static class CapabilityLedgerExporter
{
    public sealed record ModuleAlignmentRow(
        string SdlPalModule,
        string Responsibility,
        string ExtractTypes,
        string CoreTypes,
        string GameTypes,
        string StageStatus,
        string[] RepoPathsToVerify);

    public sealed record GameHostOverride(
        int Opcode,
        string StatusText,
        string[] RepoPathsToVerify);

    public static IReadOnlyList<GameHostOverride> GameHostOverrides { get; } =
    [
        new(0x0005, "✅ Main.Dynamic/Main (PendingTransition)", ["src/Pal.Game/Scripts/Main.Dynamic.cs", "src/Pal.Game/Scripts/Main.cs"]),
        new(0x0007, "✅ Main.Story + PalStoryBattleView", ["src/Pal.Game/Scripts/Main.Story.cs", "src/Pal.Game/Scripts/Battle/PalStoryBattleView.cs"]),
        new(0x0009, "✅ Main.Dynamic/Main (AdvanceTriggerTick)", ["src/Pal.Game/Scripts/Main.Dynamic.cs", "src/Pal.Game/Scripts/Main.cs"]),
        new(0x0010, "✅ Main.Dynamic/Main (AdvanceTriggerTick)", ["src/Pal.Game/Scripts/Main.Dynamic.cs", "src/Pal.Game/Scripts/Main.cs"]),
        new(0x0026, "✅ Main.Story + PalShopView", ["src/Pal.Game/Scripts/Main.Story.cs", "src/Pal.Game/Scripts/UI/PalShopView.cs"]),
        new(0x0027, "✅ Main.Story + PalShopView", ["src/Pal.Game/Scripts/Main.Story.cs", "src/Pal.Game/Scripts/UI/PalShopView.cs"]),
        new(0x0035, "✅ PalOffscreenCompositor + Main.World (震屏)", ["src/Pal.Game/Scripts/Rendering/PalOffscreenCompositor.cs", "src/Pal.Game/Scripts/Main.World.cs"]),
        new(0x0036, "✅ Main.Cutscene + PalCutscenePlayer (RNG)", ["src/Pal.Game/Scripts/Main.Cutscene.cs", "src/Pal.Game/Scripts/Cutscene/PalCutscenePlayer.cs"]),
        new(0x0037, "✅ Main.Cutscene + PalCutscenePlayer (RNG)", ["src/Pal.Game/Scripts/Main.Cutscene.cs", "src/Pal.Game/Scripts/Cutscene/PalCutscenePlayer.cs"]),
        new(0x003B, "✅ PalTriggerDialogue + PalDialogueDisplay (含RngWord背景联动)", ["src/Pal.Game/Scripts/Dialogue/PalTriggerDialogue.cs", "src/Pal.Game/Scripts/Dialogue/PalDialogueDisplay.cs"]),
        new(0x003C, "✅ PalTriggerDialogue + PalDialogueDisplay (含RngWord背景联动)", ["src/Pal.Game/Scripts/Dialogue/PalTriggerDialogue.cs", "src/Pal.Game/Scripts/Dialogue/PalDialogueDisplay.cs"]),
        new(0x003D, "✅ PalTriggerDialogue + PalDialogueDisplay (含RngWord背景联动)", ["src/Pal.Game/Scripts/Dialogue/PalTriggerDialogue.cs", "src/Pal.Game/Scripts/Dialogue/PalDialogueDisplay.cs"]),
        new(0x003E, "✅ PalTriggerDialogue + PalDialogueDisplay", ["src/Pal.Game/Scripts/Dialogue/PalTriggerDialogue.cs", "src/Pal.Game/Scripts/Dialogue/PalDialogueDisplay.cs"]),
        new(0x0043, "✅ Main.Story + PalAudioHost (AudioStateMachine)", ["src/Pal.Game/Scripts/Main.Story.cs", "src/Pal.Game/Scripts/Audio/PalAudioHost.cs"]),
        new(0x0045, "✅ Main.Story + PalAudioHost (Battle BGM)", ["src/Pal.Game/Scripts/Main.Story.cs", "src/Pal.Game/Scripts/Audio/PalAudioHost.cs"]),
        new(0x0047, "✅ Main.Story + PalAudioHost (SFX)", ["src/Pal.Game/Scripts/Main.Story.cs", "src/Pal.Game/Scripts/Audio/PalAudioHost.cs"]),
        new(0x004E, "✅ Main.Story (PendingLostReload)", ["src/Pal.Game/Scripts/Main.Story.cs"]),
        new(0x004F, "✅ PalLutPaletteController + Main.Story (LUT红淡)", ["src/Pal.Game/Scripts/Rendering/PalLutPaletteController.cs", "src/Pal.Game/Scripts/Main.Story.cs"]),
        new(0x0050, "✅ PalLutPaletteController + Main.World (LUT淡出)", ["src/Pal.Game/Scripts/Rendering/PalLutPaletteController.cs", "src/Pal.Game/Scripts/Main.World.cs"]),
        new(0x0051, "✅ PalLutPaletteController + Main.World (LUT淡入)", ["src/Pal.Game/Scripts/Rendering/PalLutPaletteController.cs", "src/Pal.Game/Scripts/Main.World.cs"]),
        new(0x0053, "✅ PalLutPaletteController + Main.World (昼调色板)", ["src/Pal.Game/Scripts/Rendering/PalLutPaletteController.cs", "src/Pal.Game/Scripts/Main.World.cs"]),
        new(0x0054, "✅ PalLutPaletteController + Main.World (夜调色板)", ["src/Pal.Game/Scripts/Rendering/PalLutPaletteController.cs", "src/Pal.Game/Scripts/Main.World.cs"]),
        new(0x0059, "✅ Main.World (两阶段切场)", ["src/Pal.Game/Scripts/Main.World.cs"]),
        new(0x0071, "✅ PalOffscreenCompositor + Main.World (背景水波)", ["src/Pal.Game/Scripts/Rendering/PalOffscreenCompositor.cs", "src/Pal.Game/Scripts/Main.World.cs"]),
        new(0x0073, "✅ PalLutPaletteController + Main.World (交错切场淡变)", ["src/Pal.Game/Scripts/Rendering/PalLutPaletteController.cs", "src/Pal.Game/Scripts/Main.World.cs"]),
        new(0x0076, "✅ Main.Cutscene + PalCutscenePlayer (FBP)", ["src/Pal.Game/Scripts/Main.Cutscene.cs", "src/Pal.Game/Scripts/Cutscene/PalCutscenePlayer.cs"]),
        new(0x0077, "✅ Main.Story + PalAudioHost (停止BGM)", ["src/Pal.Game/Scripts/Main.Story.cs", "src/Pal.Game/Scripts/Audio/PalAudioHost.cs"]),
        new(0x0080, "✅ PalLutPaletteController + Main.World (昼夜切换)", ["src/Pal.Game/Scripts/Rendering/PalLutPaletteController.cs", "src/Pal.Game/Scripts/Main.World.cs"]),
        new(0x008B, "✅ PalLutPaletteController + Main.World (切调色板)", ["src/Pal.Game/Scripts/Rendering/PalLutPaletteController.cs", "src/Pal.Game/Scripts/Main.World.cs"]),
        new(0x008C, "✅ PalLutPaletteController + Main.World (纯色淡变)", ["src/Pal.Game/Scripts/Rendering/PalLutPaletteController.cs", "src/Pal.Game/Scripts/Main.World.cs"]),
        new(0x008E, "✅ PalOffscreenCompositor + Main.World (屏缓冲恢复)", ["src/Pal.Game/Scripts/Rendering/PalOffscreenCompositor.cs", "src/Pal.Game/Scripts/Main.World.cs"]),
        new(0x0092, "✅ PalStoryBattleView (WIN95施法演出)", ["src/Pal.Game/Scripts/Battle/PalStoryBattleView.cs"]),
        new(0x0096, "✅ Main.Cutscene + PalCutscenePlayer (WIN95具名)", ["src/Pal.Game/Scripts/Main.Cutscene.cs", "src/Pal.Game/Scripts/Cutscene/PalCutscenePlayer.cs"]),
        new(0x0099, "✅ Main.World (场景地图切换)", ["src/Pal.Game/Scripts/Main.World.cs"]),
        new(0x00A0, "✅ Main.Cutscene + PalCutscenePlayer (WIN95结局)", ["src/Pal.Game/Scripts/Main.Cutscene.cs", "src/Pal.Game/Scripts/Cutscene/PalCutscenePlayer.cs"]),
        new(0x00A3, "✅ Main.Story + PalAudioHost (CD/RIX BGM)", ["src/Pal.Game/Scripts/Main.Story.cs", "src/Pal.Game/Scripts/Audio/PalAudioHost.cs"]),
        new(0x00A4, "✅ Main.Cutscene + PalCutscenePlayer (WIN95具名)", ["src/Pal.Game/Scripts/Main.Cutscene.cs", "src/Pal.Game/Scripts/Cutscene/PalCutscenePlayer.cs"]),
        new(0x00A5, "✅ Main.Cutscene + PalCutscenePlayer (WIN95具名)", ["src/Pal.Game/Scripts/Main.Cutscene.cs", "src/Pal.Game/Scripts/Cutscene/PalCutscenePlayer.cs"]),
        new(0x00A6, "✅ PalOffscreenCompositor + Main.World (屏缓冲备份)", ["src/Pal.Game/Scripts/Rendering/PalOffscreenCompositor.cs", "src/Pal.Game/Scripts/Main.World.cs"]),
        new(0xFFFF, "✅ PalTriggerDialogue + PalDialogueDisplay", ["src/Pal.Game/Scripts/Dialogue/PalTriggerDialogue.cs", "src/Pal.Game/Scripts/Dialogue/PalDialogueDisplay.cs"])
    ];

    public static IReadOnlyList<ModuleAlignmentRow> ModuleAlignments { get; } =
    [
        new(
            "`script.c`",
            "字节码解释器 (trigger/auto)",
            "`OpcodeRegistry`, `EventArchive`",
            "`Events/TriggerScriptSession`, `Events/DynamicEventSession`, `Events/SharedScriptInterpreter`, `Events/CampaignWorldTypes`, `Events/TriggerEventCollection`, `Events/TriggerNamedContentProfile`",
            "`Dialogue/PalTriggerDialogue`, `Main.Story`, `Main.Dynamic`, `Main.World`",
            "{SCRIPT_COVERAGE}",
            [
                "tools/Pal.Extract/OpcodeRegistry.cs",
                "tools/Pal.Extract/EventArchive.cs",
                "src/Pal.Core/Events/TriggerScriptSession.cs",
                "src/Pal.Core/Events/DynamicEventSession.cs",
                "src/Pal.Core/Events/SharedScriptInterpreter.cs",
                "src/Pal.Core/Events/CampaignWorldTypes.cs",
                "src/Pal.Game/Scripts/Dialogue/PalTriggerDialogue.cs",
                "src/Pal.Game/Scripts/Main.Story.cs",
                "src/Pal.Game/Scripts/Main.Dynamic.cs",
                "src/Pal.Game/Scripts/Main.World.cs"
            ]),
        new(
            "`battle.c` / `fight.c`",
            "回合战斗、公式、AI、法术特效、结算",
            "`BattleDataProjector`, `BattleContextAuthor`, `BattleImageExporter`, `BattleEffectSpriteDecoder`",
            "`Battle/ClassicBattleSession`, `Battle/ClassicBattleLifecycleSession`, `Battle/ClassicBattleModels`, `Battle/BattleEquipmentState`, `Battle/BattleSession`, `Battle/BattleSetup`, `Battle/BattlePresentationPlan`, `State/PartyPoisonState`",
            "`Battle/PalStoryBattleView`, `Battle/StoryBattleNumbers`, `Battle/StoryBattlePoseClock`, `Battle/Story*AttackPresentation`, `Main.BattlePresentation`, `Main.BattlePresentationMode`",
            "✅ M4/M6/M8/M9 经典战斗闭环 + #422 逻辑/表现分离、离线求解器 (`Pal.BattleSolver`) 与 DEBUG/E2E 战斗表现模式",
            [
                "tools/Pal.Extract/BattleDataProjector.cs",
                "tools/Pal.Extract/BattleEffectSpriteDecoder.cs",
                "src/Pal.Core/Battle/ClassicBattleSession.cs",
                "src/Pal.Core/Battle/ClassicBattleLifecycleSession.cs",
                "src/Pal.Core/Battle/BattleSession.cs",
                "src/Pal.Core/Battle/BattleSetup.cs",
                "src/Pal.Core/Battle/BattlePresentationPlan.cs",
                "src/Pal.Core/State/PartyPoisonState.cs",
                "src/Pal.BattleSolver/BattleSolver.cs",
                "tools/Pal.SolveBattle/Program.cs",
                "src/Pal.Game/Scripts/Battle/PalStoryBattleView.cs",
                "src/Pal.Game/Scripts/Battle/StoryBattleNumbers.cs",
                "src/Pal.Game/Scripts/Main.BattlePresentation.cs",
                "src/Pal.Game/Scripts/Main.BattlePresentationMode.cs"
            ]),
        new(
            "`scene.c` / `map.c`",
            "瓦片地图、精灵绘制、碰撞",
            "`MapExporter`, `SceneExporter`, `SceneBundleExporter`, `WorldBundleExporter`, `SpriteDecoder`",
            "`Exploration/StaticSceneRules`, `Exploration/SceneMetadata`, `Events/DynamicEventSession`, `Events/CampaignWorldTypes`",
            "`Resources/PalMapScene`, `Resources/PalWorldManifest`, `Map/NativeSceneLoader`, `Map/NativeMapValidation`, `Main.World`",
            "✅ M8 全场景世界索引、两阶段切换与确定性卸载",
            [
                "tools/Pal.Extract/MapExporter.cs",
                "tools/Pal.Extract/WorldBundleExporter.cs",
                "src/Pal.Core/Exploration/StaticSceneRules.cs",
                "src/Pal.Core/Exploration/SceneMetadata.cs",
                "src/Pal.Game/Scripts/Resources/PalMapScene.cs",
                "src/Pal.Game/Scripts/Resources/PalWorldManifest.cs",
                "src/Pal.Game/Scripts/Map/NativeSceneLoader.cs",
                "src/Pal.Game/Scripts/Main.World.cs"
            ]),
        new(
            "`play.c`",
            "探索主循环、行走、NPC 交互",
            "—",
            "`Exploration/ExplorationSession`, `Exploration/ExplorationInput`, `Events/NpcInteractionSession`, `Events/DynamicEventSession`",
            "`Main`, `Main.Dynamic`, `Main.Story`, `Main.World`",
            "✅ M8 全场景探索、Search/Touch 调度与 auto 巡逻",
            [
                "src/Pal.Core/Exploration/ExplorationSession.cs",
                "src/Pal.Core/Exploration/ExplorationInput.cs",
                "src/Pal.Core/Events/NpcInteractionSession.cs",
                "src/Pal.Game/Scripts/Main.cs",
                "src/Pal.Game/Scripts/Main.World.cs"
            ]),
        new(
            "`game.c` / `global.c`",
            "全局状态、数据表、存档",
            "`DataGameData`, `DataTables`, `ObjectUnionTable`, `WorldBundleExporter`",
            "`State/RoleLiveState`, `State/InventoryLiveState`, `State/CashLiveState`, `Events/CampaignWorldTypes`, `Save/PlayerSaveContract`, `Save/PlayerSaveJson`, `Save/PlayerSaveRestorePlan`, `Save/PlayerSaveWorldRestorePlan`, `Save/ExplorationSaveGate`",
            "`PlayerSaveStorage`, `Main.Story`, `Main.World`",
            "✅ M8 正常新游戏、全局世界状态与 PlayerSaveV2 跨场景稀疏存档",
            [
                "tools/Pal.Extract/DataGameData.cs",
                "src/Pal.Core/State/RoleLiveState.cs",
                "src/Pal.Core/Save/PlayerSaveContract.cs",
                "src/Pal.Core/Save/PlayerSaveWorldRestorePlan.cs",
                "src/Pal.Game/Scripts/PlayerSaveStorage.cs",
                "src/Pal.Game/Scripts/Main.World.cs"
            ]),
        new(
            "`ui.c` / `uigame.c` / `itemmenu.c` / `magicmenu.c`",
            "探索菜单、状态、装备、物品、法术、商店",
            "`BallImageDecoder`, `DataTables`",
            "`Menu/ExplorationMenuSession`, `Menu/ExplorationShopSession`",
            "`UI/PalMenuView`, `UI/PalShopView`",
            "✅ 探索菜单/装备/物品/法术/商店/系统",
            [
                "src/Pal.Core/Menu/ExplorationMenuSession.cs",
                "src/Pal.Core/Menu/ExplorationShopSession.cs",
                "src/Pal.Game/Scripts/UI/PalMenuView.cs",
                "src/Pal.Game/Scripts/UI/PalShopView.cs"
            ]),
        new(
            "`text.c` / `font.c`",
            "对话框、控制符、点阵字库",
            "`DialogueLanguageExporter`, `DialogueFontExporter`, `DialogueImageExporter`",
            "`Dialogue/DialogueDisplaySession`, `Dialogue/DialogueTextTokenizer`, `Dialogue/DialogueLanguagePackage`",
            "`Dialogue/PalDialogueDisplay`, `Dialogue/PalDialoguePaletteSurface`",
            "✅ 中/英双语对话与点阵渲染",
            [
                "tools/Pal.Extract/DialogueLanguageExporter.cs",
                "src/Pal.Core/Dialogue/DialogueDisplaySession.cs",
                "src/Pal.Game/Scripts/Dialogue/PalDialogueDisplay.cs",
                "src/Pal.Game/Scripts/Dialogue/PalDialoguePaletteSurface.cs"
            ]),
        new(
            "`palette.c` / `video.c`",
            "调色板、淡入淡出、离屏波浪/屏缓冲、视口",
            "`PaletteDecoder`, `FbpImageDecoder`",
            "`Events/TriggerScriptSession`, `Events/DynamicEventWorld` (调色板/屏效/屏缓冲状态机)",
            "`Rendering/PalLutPaletteController`, `Rendering/PalOffscreenCompositor`, `Rendering/PalIndexedTextureFactory`, `Rendering/PalIndexedDrawLayer`, `Dialogue/PalDialoguePaletteSurface`",
            "✅ M9 路线 C 索引调色板 LUT、320×200 离屏波浪/屏缓冲与全 10 条屏效闭环",
            [
                "tools/Pal.Extract/PaletteDecoder.cs",
                "src/Pal.Game/Scripts/Rendering/PalLutPaletteController.cs",
                "src/Pal.Game/Scripts/Rendering/PalOffscreenCompositor.cs",
                "src/Pal.Game/Scripts/Rendering/PalIndexedTextureFactory.cs",
                "src/Pal.Game/Scripts/Rendering/PalIndexedDrawLayer.cs",
                "src/Pal.Game/Scripts/Dialogue/PalDialoguePaletteSurface.cs"
            ]),
        new(
            "`res.c` / `yj1.c`",
            "MKF 归档、YJ1/YJ2 解压",
            "`MkfArchive`, `Yj2Decoder`, `ArchiveInspector`",
            "—（墙后零 MKF）",
            "—（墙后零 MKF）",
            "✅ 离线提取全覆盖",
            [
                "tools/Pal.Extract/MkfArchive.cs",
                "tools/Pal.Extract/Yj2Decoder.cs",
                "tools/Pal.Extract/ArchiveInspector.cs"
            ]),
        new(
            "`input.c`",
            "键盘输入映射与防重入",
            "—",
            "`Exploration/ExplorationInput`",
            "`Main`",
            "✅ 方向/确认/取消/战斗快捷键",
            [
                "src/Pal.Core/Exploration/ExplorationInput.cs",
                "src/Pal.Game/Scripts/Main.cs"
            ]),
        new(
            "`audio.c` / `sound.c` / `rixplay.cpp`",
            "RIX 音乐、音效",
            "`AudioExporter`, `WavPcmCodec`",
            "`Audio/AudioStateMachine`, `Audio/RixSequencer`, `Audio/Opl2Synth`, `Audio/RixStreamPlayer`, `Events/TriggerScriptSession`",
            "`Audio/PalAudioHost`, `Resources/PalAudioManifest`, `Resources/PalRixTrack`, `Main.Story`",
            "✅ M9/ADR-0011 纯 .NET RIX/OPL2 实时合成、Sounds.mkf 压缩导出与全量音频运行时",
            [
                "tools/Pal.Extract/AudioExporter.cs",
                "tools/Pal.Extract/WavPcmCodec.cs",
                "src/Pal.Core/Audio/AudioStateMachine.cs",
                "src/Pal.Core/Audio/RixSequencer.cs",
                "src/Pal.Core/Audio/Opl2Synth.cs",
                "src/Pal.Core/Audio/RixStreamPlayer.cs",
                "src/Pal.Game/Scripts/Audio/PalAudioHost.cs",
                "src/Pal.Game/Scripts/Resources/PalAudioManifest.cs",
                "src/Pal.Game/Scripts/Resources/PalRixTrack.cs"
            ]),
        new(
            "`ending.c` / `aviplay.c` / `rngplay.c`",
            "RNG 过场动画、可选 AVI、标题主菜单与结局",
            "`RngMovieExtractor`, `CutsceneExporter`, `FbpImageDecoder`",
            "`Cutscene/IndexedCanvas64K`, `Cutscene/RngBytecodeDecoder`, `Cutscene/EndingSequenceSession`",
            "`Cutscene/PalCutscenePlayer`, `Cutscene/PalTitleMenuController`, `Cutscene/PalCutsceneVideoHelper`, `Resources/PalCutsceneManifest`, `Main.Cutscene`",
            "✅ M9 RNG/FBP/可选 AVI 过场、98 柔情版标题主菜单与 0x00A0 结局闭环",
            [
                "tools/Pal.Extract/RngMovieExtractor.cs",
                "tools/Pal.Extract/CutsceneExporter.cs",
                "src/Pal.Core/Cutscene/IndexedCanvas64K.cs",
                "src/Pal.Core/Cutscene/RngBytecodeDecoder.cs",
                "src/Pal.Core/Cutscene/EndingSequenceSession.cs",
                "src/Pal.Game/Scripts/Cutscene/PalCutscenePlayer.cs",
                "src/Pal.Game/Scripts/Cutscene/PalTitleMenuController.cs",
                "src/Pal.Game/Scripts/Cutscene/PalCutsceneVideoHelper.cs",
                "src/Pal.Game/Scripts/Resources/PalCutsceneManifest.cs",
                "src/Pal.Game/Scripts/Main.Cutscene.cs"
            ])
    ];

    public static string RenderMarkdown(string? repoRoot = null)
    {
        var descriptors = OpcodeRegistry.ByOpcode.Values
            .OrderBy(d => d.Opcode)
            .ToArray();
        var triggerSupport = TriggerScriptSession.SupportedOpcodes;
        var autoSupport = DynamicEventSession.SupportedOpcodes;
        var hostOverrides = GameHostOverrides.ToDictionary(o => o.Opcode);

        ValidateConsistency(descriptors, triggerSupport, autoSupport, hostOverrides, repoRoot);

        int total = descriptors.Length;
        int trigApplicable = descriptors.Count(d => d.Executor != OpcodeExecutor.AutoSwitchOnly);
        int autoApplicable = descriptors.Count(d => d.Executor != OpcodeExecutor.TriggerSwitchOnly);
        int trigFull = triggerSupport.Values.Count(c => c.Level == OpcodeSupportLevel.Full);
        int trigPartial = triggerSupport.Values.Count(c => c.Level == OpcodeSupportLevel.Partial);
        int autoFull = autoSupport.Values.Count(c => c.Level == OpcodeSupportLevel.Full);
        int autoPartial = autoSupport.Values.Count(c => c.Level == OpcodeSupportLevel.Partial);

        int trigMissing = trigApplicable - trigFull - trigPartial;
        double trigPct = Math.Round((trigFull + trigPartial) * 100.0 / trigApplicable, 1, MidpointRounding.AwayFromZero);
        int autoMissing = autoApplicable - autoFull - autoPartial;
        double autoPct = Math.Round((autoFull + autoPartial) * 100.0 / autoApplicable, 1, MidpointRounding.AwayFromZero);

        var activeDescriptors = descriptors
            .Where(d => triggerSupport.ContainsKey(d.Opcode) || autoSupport.ContainsKey(d.Opcode))
            .ToArray();
        int inactiveCount = total - activeDescriptors.Length;

        string scriptCoverageText = $"✅ M9 脚本闭环 ({trigFull + trigPartial}/{trigApplicable} trigger, {autoFull + autoPartial}/{autoApplicable} auto; {trigMissing + autoMissing} 条未实现)";

        var sb = new StringBuilder(32 * 1024);
        void Line(string text = "")
        {
            sb.Append(text);
            sb.Append('\n');
        }

        Line("<!-- AUTO-GENERATED BY `pal-extract export-capability-ledger` — DO NOT EDIT BY HAND -->");
        Line("<!-- Regenerate: pwsh -NoProfile -NonInteractive -File ./pal.ps1 test check-ledger --update -->");
        Line();
        Line("# `sdlpal` 对位与能力账本");
        Line();
        Line("> **状态**：本文件由代码真源（`OpcodeRegistry.ByOpcode`、`TriggerScriptSession.SupportedOpcodes`、`DynamicEventSession.SupportedOpcodes` 与受验宿主清单）自动生成。由 `./pal.ps1 test check-ledger` 在 T1 CI 执行零漂移门禁校验，严禁手改。");
        Line();
        Line("## 1. 能力覆盖总览");
        Line();
        Line("| 维度 | 已完整支持 (`✅`) | 受限/部分 (`⚠️`) | 未实现 (`❌`) | 适用总数 | 覆盖率 |");
        Line("|---|---:|---:|---:|---:|---:|");
        Line($"| 离线提取转写 (`Pal.Extract`) | {total} | 0 | 0 | {total} | 100.0% |");
        Line(FormattableString.Invariant($"| `Pal.Core` `trigger` 执行器 | {trigFull} | {trigPartial} | {trigMissing} | {trigApplicable} | {trigPct:0.0}% |"));
        Line(FormattableString.Invariant($"| `Pal.Core` `auto` 执行器 | {autoFull} | {autoPartial} | {autoMissing} | {autoApplicable} | {autoPct:0.0}% |"));
        Line();
        Line("图例：`✅` 已实现 · `⚠️` 条件受限/部分实现（括号注明边界） · `❌` 未实现 · `—` 原版该执行器不适用（`TriggerSwitchOnly`/`AutoSwitchOnly`）。");
        Line();
        Line("## 2. `reference/sdlpal` 核心模块对位索引");
        Line();
        Line("| `sdlpal` 模块 | 职责 | `Pal.Extract` (离线) | `Pal.Core` (纯逻辑) | `Pal.Game` (宿主/表现) | 阶段状态 |");
        Line("|---|---|---|---|---|---|");
        foreach (var row in ModuleAlignments)
        {
            string status = row.StageStatus == "{SCRIPT_COVERAGE}" ? scriptCoverageText : row.StageStatus;
            Line($"| {row.SdlPalModule} | {row.Responsibility} | {row.ExtractTypes} | {row.CoreTypes} | {row.GameTypes} | {status} |");
        }
        Line();
        Line($"## 3. 已接入运行时 Opcode 速览（{activeDescriptors.Length} 条）");
        Line();
        Line($"> Agent 规划运行时切片时先扫本节；未列出的 {inactiveCount} 条具名指令均处于「离线已转写、运行时未实现（`❌`）」，明细见第 4 节。");
        Line();
        Line("| Opcode | Op | Executor | Successor | `Pal.Extract` | `Core:trigger` | `Core:auto` | `Pal.Game` 宿主 |");
        Line("|---|---|---|---|---|---|---|---|");
        foreach (var d in activeDescriptors)
        {
            FormatRow(sb, d, triggerSupport, autoSupport, hostOverrides);
        }
        Line();
        Line($"## 4. 全量 Opcode 明细（{total} 条，按地址升序）");
        Line();
        Line("<details>");
        Line($"<summary>展开查看全部 {total} 条具名指令（含 {inactiveCount} 条尚未接入运行时的指令）</summary>");
        Line();
        Line("| Opcode | Op | Executor | Successor | `Extract` | `Core:trigger` | `Core:auto` | `Pal.Game` |");
        Line("|---|---|---|---|---|---|---|---|");
        foreach (var d in descriptors)
        {
            FormatRow(sb, d, triggerSupport, autoSupport, hostOverrides);
        }
        Line();
        Line("</details>");

        return sb.ToString();
    }

    public static void Export(string outputPath, string? repoRoot = null)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("Output path must not be empty.", nameof(outputPath));
        string markdown = RenderMarkdown(repoRoot);
        string fullOut = Path.GetFullPath(outputPath);
        string? dir = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(fullOut, markdown, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void FormatRow(
        StringBuilder sb,
        OpcodeDescriptor d,
        IReadOnlyDictionary<int, OpcodeCapability> triggerSupport,
        IReadOnlyDictionary<int, OpcodeCapability> autoSupport,
        IReadOnlyDictionary<int, GameHostOverride> hostOverrides)
    {
        bool hasTrig = triggerSupport.TryGetValue(d.Opcode, out var trigCap);
        bool hasAuto = autoSupport.TryGetValue(d.Opcode, out var autoCap);
        string trigCol = d.Executor == OpcodeExecutor.AutoSwitchOnly ? "—"
            : hasTrig ? trigCap!.FormatCell() : "❌";
        string autoCol = d.Executor == OpcodeExecutor.TriggerSwitchOnly ? "—"
            : hasAuto ? autoCap!.FormatCell() : "❌";
        string gameCol = hostOverrides.TryGetValue(d.Opcode, out var host) ? host.StatusText
            : (hasTrig || hasAuto) ? "✅ Core状态直通" : "❌";
        sb.Append($"| `0x{d.Opcode:X4}` | `{d.Op}` | `{d.Executor}` | `{d.Successor}` | ✅ | {trigCol} | {autoCol} | {gameCol} |\n");
    }

    private static void ValidateConsistency(
        OpcodeDescriptor[] descriptors,
        IReadOnlyDictionary<int, OpcodeCapability> triggerSupport,
        IReadOnlyDictionary<int, OpcodeCapability> autoSupport,
        IReadOnlyDictionary<int, GameHostOverride> hostOverrides,
        string? repoRoot)
    {
        var byCode = descriptors.ToDictionary(d => d.Opcode);
        ValidateExecutorSupport(byCode, triggerSupport, "TriggerScriptSession.SupportedOpcodes", OpcodeExecutor.AutoSwitchOnly);
        ValidateExecutorSupport(byCode, autoSupport, "DynamicEventSession.SupportedOpcodes", OpcodeExecutor.TriggerSwitchOnly);

        foreach (var (code, _) in hostOverrides)
        {
            if (!byCode.ContainsKey(code))
                throw new InvalidDataException($"GameHostOverrides contains unknown opcode 0x{code:X4}.");
            if (!triggerSupport.ContainsKey(code) && !autoSupport.ContainsKey(code))
                throw new InvalidDataException($"GameHostOverrides 0x{code:X4} is not supported by either trigger or auto executor.");
        }

        if (!string.IsNullOrWhiteSpace(repoRoot))
        {
            string fullRoot = Path.GetFullPath(repoRoot);
            foreach (var host in GameHostOverrides)
                VerifyRepoPaths(fullRoot, $"host override 0x{host.Opcode:X4}", host.RepoPathsToVerify);
            foreach (var row in ModuleAlignments)
            {
                VerifyRepoPaths(fullRoot, $"alignment row '{row.SdlPalModule}'", row.RepoPathsToVerify);
                VerifyBacktickedTypes(fullRoot, row.SdlPalModule, "tools/Pal.Extract", row.ExtractTypes);
                VerifyBacktickedTypes(fullRoot, row.SdlPalModule, "src/Pal.Core", row.CoreTypes);
                VerifyBacktickedTypes(fullRoot, row.SdlPalModule, "src/Pal.Game/Scripts", row.GameTypes);
            }
        }
    }

    private static void VerifyBacktickedTypes(string fullRoot, string moduleLabel, string baseRelDir, string cellText)
    {
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(cellText, "`([^`]+)`"))
        {
            string token = m.Groups[1].Value.Trim();
            if (string.IsNullOrEmpty(token) || token.Contains('*')) continue;
            if (token == "Events/DynamicEventWorld") continue; // record declared inside CampaignWorldTypes.cs
            string candidate = Path.Combine(fullRoot, baseRelDir, token.Replace('/', Path.DirectorySeparatorChar) + ".cs");
            if (!File.Exists(candidate))
                throw new InvalidDataException($"Capability ledger alignment '{moduleLabel}' references missing C# file for `{token}`: {baseRelDir}/{token}.cs");
        }
    }

    private static void ValidateExecutorSupport(
        Dictionary<int, OpcodeDescriptor> byCode,
        IReadOnlyDictionary<int, OpcodeCapability> support,
        string sourceName,
        OpcodeExecutor forbiddenExecutor)
    {
        foreach (var (code, cap) in support)
        {
            if (!byCode.TryGetValue(code, out var desc))
                throw new InvalidDataException($"{sourceName} contains unknown opcode 0x{code:X4}.");
            if (!string.Equals(desc.Op, cap.Verb, StringComparison.Ordinal))
                throw new InvalidDataException($"{sourceName} 0x{code:X4} verb '{cap.Verb}' differs from OpcodeRegistry '{desc.Op}'.");
            if (desc.Executor == forbiddenExecutor)
                throw new InvalidDataException($"{sourceName} 0x{code:X4} is marked {forbiddenExecutor} in OpcodeRegistry.");
        }
    }

    private static void VerifyRepoPaths(string fullRoot, string ownerLabel, string[] relPaths)
    {
        foreach (var relPath in relPaths)
        {
            if (!File.Exists(Path.Combine(fullRoot, relPath)))
                throw new InvalidDataException($"Capability ledger {ownerLabel} references missing repository path: {relPath}");
        }
    }
}
