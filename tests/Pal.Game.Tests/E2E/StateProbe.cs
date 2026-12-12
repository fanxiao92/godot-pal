using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using Pal.Core;

namespace Pal.Game.Tests.E2E;

public sealed class ProbeSnapshot
{
    public int SchemaVersion { get; init; } = 1;
    public int Updates { get; init; }
    public bool PresentationActive { get; init; }
    public bool PresentationCompleted { get; init; }
    public string? PresentationCheckpoint { get; init; }
    public int PresentationUpdates { get; init; }
    public uint PresentationTicks { get; init; }
    public int PresentationActionSequence { get; init; }
    public string? PresentationEventHash { get; init; }
    public string? PresentationInputSource { get; init; }
    public string? PresentationSetupSource { get; init; }
    public string? PresentationEndCondition { get; init; }
    public string? Failure { get; init; }
    public string? Language { get; init; }
    public int? LeaderX { get; init; }
    public int? LeaderY { get; init; }
    public int? LeaderDirection { get; init; }
    public int? LeaderStepPhase { get; init; }
    public string? InteractionPhase { get; init; }
    public bool DialogueActive { get; init; }
    public string? DialoguePhase { get; init; }
    public int DialogueVisibleLength { get; init; }
    public string? MenuMode { get; init; }
    public string? MenuSystemIntent { get; init; }
    public int? MenuSelectedSaveSlot { get; init; }
    public int? RecoverySlot { get; init; }
    public bool Slot1Exists { get; init; }
    public bool Slot2Exists { get; init; }
    public bool Slot3Exists { get; init; }
    public bool Slot4Exists { get; init; }
    public bool Slot5Exists { get; init; }
    public bool BattleActive { get; init; }
    public string? BattleMode { get; init; }
    public int BattleEnemyCount { get; init; }
    public int BattleEnemyHpTotal { get; init; }
    public int BattlePlayerHpTotal { get; init; }
    public bool LostTerminal { get; init; }
    public string? LostReloadFailure { get; init; }
    public int LostReloadDiagnostics { get; init; }
    public int StoryRedFadeStep { get; init; }
    public int StoryCashGranted { get; init; }
    public int StoryExperienceGranted { get; init; }
    public string? DynamicPhase { get; init; }
    public bool DynamicTriggerActive { get; init; }
    public bool DynamicLastScriptSuccess { get; init; }
    public int? WorldSceneId { get; init; }
    public int? WorldMapId { get; init; }
    public bool WorldEnteringScene { get; init; }
    public int WorldSceneSwitches { get; init; }
    public int WorldMapReloads { get; init; }
    public bool WorldLoadFailureTerminal { get; init; }
    public int WorldPaletteId { get; init; }
    public bool WorldNightPalette { get; init; }
    public string? WorldTransitionKind { get; init; }
    public bool CompositorActive { get; init; }
    public int CompositorWaveLevel { get; init; }
    public int CompositorWavePhase { get; init; }
    public int CompositorShakeOffsetY { get; init; }
    public int CompositorFadeStep { get; init; } = -1;
    public bool CompositorHasBackup { get; init; }
    public bool CompositorIsShowingBackup { get; init; }
    public int CompositorBackupCount { get; init; }
    public int CompositorRestoreCount { get; init; }
    public int CompositorBgCommands { get; init; }
    public int CompositorFgCommands { get; init; }
    public int CompositorLutUpdates { get; init; }
    public bool AudioActive { get; init; }
    public int AudioBgmId { get; init; }
    public bool AudioBgmLoop { get; init; }
    public bool AudioIsPlaying { get; init; }
    public bool AudioBgmStreamLoaded { get; init; }
    public bool AudioBgmPlayerPlaying { get; init; }
    public string? AudioFadePhase { get; init; }
    public int AudioTotalSfxDispatched { get; init; }
    public int? AudioLastSfxId { get; init; }
    public bool AudioLastSfxLoaded { get; init; }
    // M9-B (#316) Title Menu, Cutscene/RNG, Ending, and Battle Spell VFX probes:
    public bool TitleActive { get; init; }
    public string? TitlePhase { get; init; }
    public string? TitleSelectedOption { get; init; }
    public int TitleSelectedLoadSlot { get; init; }
    public bool TitleHasLogoOrRng6 { get; init; }
    public bool TitleHasTitleSplash { get; init; }
    public bool TitleHasMainMenuFbp { get; init; }
    public string? TitleLastLoadError { get; init; }
    public bool TitleOverlayVisible { get; init; }
    public bool TitleVideoPlaying { get; init; }
    public bool CutsceneActive { get; init; }
    public bool CutsceneOverlayVisible { get; init; }
    public bool CutsceneVideoPlaying { get; init; }
    public int CutsceneActiveRngId { get; init; } = -1;
    public bool CutsceneRngPlaying { get; init; }
    public int CutsceneRngFramesPresented { get; init; }
    public int CutsceneFbpFramesPresented { get; init; }
    public bool CutsceneCanvasHasBackup { get; init; }
    public int CutsceneCanvasFirstPixel { get; init; }
    public int CutsceneCanvasBackupFirstPixel { get; init; }
    public int WorldPlayingRng { get; init; }
    public bool WorldPlayingRngFlag { get; init; }
    public int WorldScreenClearRevision { get; init; }
    public bool EndingActive { get; init; }
    public bool EndingCompleted { get; init; }
    public int EndingCompletedCount { get; init; }
    public bool EndingStopped { get; init; }
    public bool EndingWaitingForKey { get; init; }
    public int EndingStepsExecuted { get; init; }
    public int EndingSignalCount { get; init; }
    public int BattleBgColorShift { get; init; }
    public int BattleEnemyColorShift { get; init; }
    public int BattleWaveLevel { get; init; }
    public int BattleShakeOffsetY { get; init; }
    public int BattleFadeStep { get; init; } = -1;
    public int BattlePersistentBakeCount { get; init; }
    public int BattleSortedSpriteCount { get; init; }
    public bool BattleSortedSpritesOrdered { get; init; }
    public bool BattleHasMagicSprite { get; init; }
    public bool BattleHasSummonSprite { get; init; }
    public bool BattleHasPreMagicSprite { get; init; }
    public string? BattleCastSegmentPhase { get; init; }
    public int BattleDispatchedSfxCount { get; init; }
    // M10-B1 (#342) performance/memory/lifecycle probes (for B6 soak tests):
    public long PerfStaticMemoryBytes { get; init; }
    public long PerfOrphanNodeCount { get; init; }
    public long PerfNodeCount { get; init; }
    public long PerfVideoMemBytes { get; init; }
    public long PerfGcHeapBytes { get; init; }
    // M12-1 (#375) L2 World Campaign & Real Godot UI/Compositor Visibility Probes:
    public bool WorldBattleActive { get; init; }
    public string? WorldBattleMode { get; init; }
    public int WorldBattleEnemyCount { get; init; }
    public int WorldBattleEnemyHpTotal { get; init; }
    public int WorldBattlePlayerHpTotal { get; init; }
    public bool WorldBattleAutoBattle { get; init; }
    public int WorldBattleCompletedCount { get; init; }
    public string? WorldBattleLastOutcome { get; init; }
    public bool WorldConfirmActive { get; init; }
    public bool WorldConfirmSelectionIsYes { get; init; }
    public bool ShopActive { get; init; }
    public string? ShopMode { get; init; }
    public int ShopSelectedBuyItem { get; init; }
    public int ShopSelectedSellItem { get; init; }
    public int ShopConfirmIndex { get; init; }
    public int PartyCount { get; init; }
    public int? PartyLeaderRoleId { get; init; }
    public int PartyLeaderHp { get; init; }
    public int PartyLeaderMaxHp { get; init; }
    public int PartyLeaderMp { get; init; }
    public int PartyLeaderLevel { get; init; }
    public uint PartyCash { get; init; }
    public int PartyInventorySlots { get; init; }
    public bool UiTitleOverlayVisible { get; init; }
    public bool UiCutsceneVideoVisible { get; init; }
    public bool UiMenuViewVisible { get; init; }
    public bool UiConfirmDialogShown { get; init; }
    public bool UiBattleViewVisible { get; init; }
    public bool UiShopViewVisible { get; init; }
    public bool CompositorFinalDisplayVisible { get; init; }
    public int CompositorLutNonBlackCount { get; init; }
    public Dictionary<int, WorldObjectProbe>? WorldObjects { get; init; }

    public sealed record WorldObjectProbe(int State, int X, int Y);

    public static ProbeSnapshot Capture(Main main, int updates, int endingSignalCount = 0)
    {
        var exp = main.Exploration;
        var pendingDisplay = main.Dialogue?.Session?.PendingDisplay
            ?? main.ActiveWorldTriggerScript?.PendingDisplay;
        var displayPhase = pendingDisplay?.Display.Current.Phase
            ?? main.Display?.Current?.Phase;
        var visibleLen = pendingDisplay?.Display.Current.VisibleText.Length
            ?? main.Display?.Current?.VisibleText.Length ?? 0;
        bool dialogueActive = pendingDisplay is not null;
        var battle = main.StoryBattle;
        var battleDraw = main.WorldBattleView?.DrawSnapshot ?? main.StoryDrawSnapshot;
        var storage = main.SaveStorage;
        var comp = main.WorldCompositor ?? main.WorldBattleView?.Compositor ?? main.StoryBattleView?.Compositor;
        var audioSnap = main.AudioSnapshot;
        var lastSfx = audioSnap is { RecentSfxEvents.Count: > 0 } ? audioSnap.RecentSfxEvents[^1] : null;
        var titleSnap = main.TitleMenuSnapshot;
        var cutscene = main.WorldCutscenePlayer;
        var world = main.Dynamic?.World;
        var worldBattle = main.WorldBattle;
        var shop = main.Shop;
        int? leaderRoleId = world is { PartyRoles.Count: > 0 } ? world.PartyRoles[0] : null;
        var leaderRole = leaderRoleId is int lid && main.RoleLiveState is { } roleState && roleState.Roles.TryGetValue(lid, out var roleRec)
            ? roleRec
            : null;
        int lutNonBlack = 0;
        if (comp is not null)
        {
            var pal = comp.Palette.CopyActivePalette();
            for (int i = 0; i < pal.Length; i++)
            {
                if (pal[i].R != 0 || pal[i].G != 0 || pal[i].B != 0)
                    lutNonBlack++;
            }
        }
        bool titleOverlayVisible = main.WorldTitleMenuOverlay is { } titleOv
            && GodotObject.IsInstanceValid(titleOv) && titleOv.Visible;
        bool cutsceneVideoVisible = cutscene?.VideoPlayer is { } vp
            && GodotObject.IsInstanceValid(vp) && vp.Visible;
        bool menuViewVisible = main.MenuView is { } mv
            && GodotObject.IsInstanceValid(mv) && mv.Visible;
        bool confirmDialogShown = main.WorldConfirmDialogView is { } cv
            && GodotObject.IsInstanceValid(cv) && cv.Visible;
        bool battleViewVisible = (main.WorldBattleView is { } wbv && GodotObject.IsInstanceValid(wbv) && wbv.Visible)
            || (main.StoryBattleView is { } sbv && GodotObject.IsInstanceValid(sbv) && sbv.Visible);
        bool shopViewVisible = main.ShopView is { } sv
            && GodotObject.IsInstanceValid(sv) && sv.Visible;
        bool finalDisplayVisible = comp?.FinalDisplay is { } fd
            && GodotObject.IsInstanceValid(fd) && fd.Visible;
        bool sortedOrdered = true;
        if (battleDraw is { SortedSprites.Count: > 1 } draw)
        {
            for (int i = 1; i < draw.SortedSprites.Count; i++)
            {
                if (draw.SortedSprites[i].SortY < draw.SortedSprites[i - 1].SortY)
                {
                    sortedOrdered = false;
                    break;
                }
            }
        }

        return new ProbeSnapshot
        {
            Updates = updates,
#if DEBUG
            PresentationActive = main.IsBattlePresentation,
            PresentationCompleted = main.BattlePresentationCompleted,
            PresentationCheckpoint = main.BattlePresentationPendingCheckpoint,
            PresentationUpdates = main.BattlePresentationUpdates,
            PresentationTicks = main.BattlePresentationTicks,
            PresentationActionSequence = main.BattlePresentationActionSequence,
            PresentationEventHash = main.BattlePresentationSession?.EventHash,
            PresentationInputSource = main.BattlePresentationInputSource,
            PresentationSetupSource = main.BattlePresentationSetupSource,
            PresentationEndCondition = main.BattlePresentationEndCondition,
#endif
            Failure = main.Failure,
            Language = main.SelectedLanguage,
            LeaderX = exp?.Leader.X,
            LeaderY = exp?.Leader.Y,
            LeaderDirection = exp?.Leader.Direction,
            LeaderStepPhase = exp?.Leader.StepPhase,
            InteractionPhase = main.Interaction?.Phase.ToString(),
            DialogueActive = dialogueActive,
            DialoguePhase = displayPhase?.ToString(),
            DialogueVisibleLength = visibleLen,
            MenuMode = main.Menu?.Mode.ToString(),
            MenuSystemIntent = main.Menu?.SystemIntent.ToString(),
            MenuSelectedSaveSlot = main.Menu?.SelectedSaveSlot,
            RecoverySlot = main.CurrentRecoverySlot,
            Slot1Exists = storage?.SlotExists(1) ?? false,
            Slot2Exists = storage?.SlotExists(2) ?? false,
            Slot3Exists = storage?.SlotExists(3) ?? false,
            Slot4Exists = storage?.SlotExists(4) ?? false,
            Slot5Exists = storage?.SlotExists(5) ?? false,
            BattleActive = battle is not null,
            BattleMode = main.StoryBattleMode?.ToString(),
            BattleEnemyCount = battle?.Current.Enemies.Count ?? 0,
            BattleEnemyHpTotal = battle?.Current.Enemies.Sum(e => e.Hp) ?? 0,
            BattlePlayerHpTotal = battle?.Current.Players.Sum(p => p.Hp) ?? 0,
            LostTerminal = main.StoryLostTerminal,
            LostReloadFailure = main.StoryLostReloadFailure,
            LostReloadDiagnostics = main.StoryLostReloadDiagnostics,
            StoryRedFadeStep = main.StoryRedFadeStep,
            StoryCashGranted = main.StoryCashGranted,
            StoryExperienceGranted = main.StoryExperienceGranted,
            DynamicPhase = main.Dynamic?.Phase.ToString(),
            DynamicTriggerActive = main.Dynamic?.Trigger is not null || main.Dynamic?.PendingTrigger is not null,
            DynamicLastScriptSuccess = main.Dynamic?.LastScriptSuccess ?? false,
            WorldSceneId = main.Dynamic?.World?.SceneId,
            WorldMapId = main.ActiveScene?.MapId,
            WorldEnteringScene = main.Dynamic?.World?.EnteringScene ?? false,
            WorldSceneSwitches = main.WorldSceneSwitches,
            WorldMapReloads = main.WorldMapReloads,
            WorldLoadFailureTerminal = main.WorldLoadFailureTerminal,
            WorldPaletteId = main.WorldAppliedPaletteId,
            WorldNightPalette = main.WorldAppliedNightPalette,
            WorldTransitionKind = main.ActiveWorldTransition?.Spec.Kind.ToString(),
            CompositorActive = comp is not null,
            CompositorWaveLevel = comp?.WaveLevel ?? 0,
            CompositorWavePhase = comp?.WavePhase ?? 0,
            CompositorShakeOffsetY = comp?.ShakeOffsetY ?? 0,
            CompositorFadeStep = comp?.FadeStep ?? -1,
            CompositorHasBackup = comp?.HasBackup ?? false,
            CompositorIsShowingBackup = comp?.IsShowingBackup ?? false,
            CompositorBackupCount = comp?.BackupCount ?? 0,
            CompositorRestoreCount = comp?.RestoreCount ?? 0,
            CompositorBgCommands = comp?.BackgroundCommandCount ?? 0,
            CompositorFgCommands = comp?.ForegroundCommandCount ?? 0,
            CompositorLutUpdates = comp?.Palette.LutUpdateCount ?? 0,
            AudioActive = main.AudioHost is not null,
            AudioBgmId = audioSnap?.CurrentBgmId ?? 0,
            AudioBgmLoop = audioSnap?.BgmLoop ?? false,
            AudioIsPlaying = audioSnap?.IsPlaying ?? false,
            AudioBgmStreamLoaded = audioSnap?.BgmStreamLoaded ?? false,
            AudioBgmPlayerPlaying = audioSnap?.BgmPlayerPlaying ?? false,
            AudioFadePhase = audioSnap?.FadePhase.ToString(),
            AudioTotalSfxDispatched = (int)(audioSnap?.TotalSfxDispatched ?? 0),
            AudioLastSfxId = lastSfx?.SoundId,
            AudioLastSfxLoaded = lastSfx?.StreamLoaded ?? false,
            TitleActive = main.WorldTitleMenu is not null,
            TitlePhase = titleSnap?.Phase.ToString(),
            TitleSelectedOption = titleSnap?.SelectedOption.ToString(),
            TitleSelectedLoadSlot = titleSnap?.SelectedLoadSlot ?? 0,
            TitleHasLogoOrRng6 = titleSnap?.HasFbpLogoOrRng6 ?? false,
            TitleHasTitleSplash = titleSnap?.HasTitleSplashAssets ?? false,
            TitleHasMainMenuFbp = titleSnap?.HasMainMenuFbp ?? false,
            TitleLastLoadError = titleSnap?.LastLoadError,
            TitleOverlayVisible = main.WorldTitleMenuOverlay is { } titleOverlay
                && GodotObject.IsInstanceValid(titleOverlay)
                && titleOverlay.Visible,
            TitleVideoPlaying = main.WorldTitleMenu?.IsPlayingVideo ?? false,
            CutsceneActive = cutscene is not null,
            CutsceneOverlayVisible = cutscene?.IsOverlayVisible ?? false,
            CutsceneVideoPlaying = cutscene?.IsVideoPlaying ?? false,
            CutsceneActiveRngId = cutscene?.ActiveRngMovieId ?? -1,
            CutsceneRngPlaying = cutscene?.IsRngPlaying ?? false,
            CutsceneRngFramesPresented = cutscene?.RngFramesPresented ?? 0,
            CutsceneFbpFramesPresented = cutscene?.FbpFramesPresented ?? 0,
            CutsceneCanvasHasBackup = world?.CutsceneCanvas.HasBackup ?? false,
            CutsceneCanvasFirstPixel = world is not null ? world.CutsceneCanvas.Pixels[0] : 0,
            CutsceneCanvasBackupFirstPixel = world is { CutsceneCanvas.HasBackup: true } ? world.CutsceneCanvas.BackupPixels[0] : 0,
            WorldPlayingRng = world?.CurrentPlayingRng ?? 0,
            WorldPlayingRngFlag = main.Dynamic?.Trigger?.Context.PlayingRng ?? (world?.CutsceneCanvas.HasBackup ?? false),
            WorldScreenClearRevision = world?.ScreenClearRevision ?? 0,
            EndingActive = main.WorldEndingActive,
            EndingCompleted = main.WorldEndingCompleted,
            EndingCompletedCount = main.WorldEndingCompletedCount,
            EndingStopped = main.WorldEndingStopped,
            EndingWaitingForKey = cutscene?.WaitingForEndingKey ?? false,
            EndingStepsExecuted = cutscene?.EndingStepsExecuted ?? 0,
            EndingSignalCount = endingSignalCount,
            BattleBgColorShift = battleDraw?.BackgroundColorShift ?? 0,
            BattleEnemyColorShift = battleDraw?.EnemyColorShift ?? 0,
            BattleWaveLevel = battleDraw?.WaveLevel ?? 0,
            BattleShakeOffsetY = battleDraw?.ShakeOffsetY ?? 0,
            BattleFadeStep = battleDraw?.FadeStep ?? -1,
            BattlePersistentBakeCount = battleDraw?.PersistentBackgroundBakeCount ?? 0,
            BattleSortedSpriteCount = battleDraw?.SortedSprites.Count ?? 0,
            BattleSortedSpritesOrdered = sortedOrdered,
            BattleHasMagicSprite = battleDraw?.SortedSprites.Any(s => s.Kind == Battle.StoryBattleSpriteKind.Magic) ?? false,
            BattleHasSummonSprite = battleDraw?.SortedSprites.Any(s => s.Kind == Battle.StoryBattleSpriteKind.Summon) ?? false,
            BattleHasPreMagicSprite = battleDraw?.SortedSprites.Any(s => s.Kind == Battle.StoryBattleSpriteKind.PreMagic) ?? false,
            BattleCastSegmentPhase = battleDraw?.ActiveCastSegment?.Phase.ToString(),
            BattleDispatchedSfxCount = battleDraw?.DispatchedSfxIds.Count ?? 0,
            PerfStaticMemoryBytes = Convert.ToInt64(Math.Round(Performance.GetMonitor(Performance.Monitor.MemoryStatic))),
            PerfOrphanNodeCount = Convert.ToInt64(Math.Round(Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount))),
            PerfNodeCount = Convert.ToInt64(Math.Round(Performance.GetMonitor(Performance.Monitor.ObjectNodeCount))),
            PerfVideoMemBytes = Convert.ToInt64(Math.Round(Performance.GetMonitor(Performance.Monitor.RenderVideoMemUsed))),
            PerfGcHeapBytes = GC.GetTotalMemory(false),
            WorldBattleActive = main.WorldBattleActive,
            WorldBattleMode = main.WorldBattleMode?.ToString(),
            WorldBattleEnemyCount = worldBattle?.Current.Enemies.Count ?? 0,
            WorldBattleEnemyHpTotal = worldBattle?.Current.Enemies.Sum(e => e.Hp) ?? 0,
            WorldBattlePlayerHpTotal = worldBattle?.Current.Players.Sum(p => p.Hp) ?? 0,
            WorldBattleAutoBattle = main.WorldBattleAutoBattle,
            WorldBattleCompletedCount = main.WorldBattlesCompleted,
            WorldBattleLastOutcome = main.LastWorldBattleOutcome?.ToString(),
            WorldConfirmActive = main.WorldConfirmDialogActive,
            WorldConfirmSelectionIsYes = main.WorldConfirmSelectionIsYes,
            ShopActive = shop is { Mode: not Pal.Core.Menu.ExplorationShopMode.Closed },
            ShopMode = shop?.Mode.ToString(),
            ShopSelectedBuyItem = shop?.SelectedBuyItem ?? 0,
            ShopSelectedSellItem = shop?.SelectedSellItem ?? 0,
            ShopConfirmIndex = shop?.ConfirmIndex ?? 0,
            PartyCount = world?.PartyRoles.Count ?? 0,
            PartyLeaderRoleId = leaderRoleId,
            PartyLeaderHp = leaderRole?.Hp ?? 0,
            PartyLeaderMaxHp = leaderRole?.MaxHp ?? 0,
            PartyLeaderMp = leaderRole?.Mp ?? 0,
            PartyLeaderLevel = leaderRole?.Level ?? 0,
            PartyCash = main.WorldCash?.Cash ?? 0u,
            PartyInventorySlots = main.WorldInventory?.Slots.Count(s => s.ItemId != 0 && s.Amount > 0) ?? 0,
            UiTitleOverlayVisible = titleOverlayVisible,
            UiCutsceneVideoVisible = cutsceneVideoVisible,
            UiMenuViewVisible = menuViewVisible,
            UiConfirmDialogShown = confirmDialogShown,
            UiBattleViewVisible = battleViewVisible,
            UiShopViewVisible = shopViewVisible,
            CompositorFinalDisplayVisible = finalDisplayVisible,
            CompositorLutNonBlackCount = lutNonBlack,
            WorldObjects = main.Dynamic?.World?.AllObjects
                .ToDictionary(o => o.Id, o => new WorldObjectProbe(o.State, o.X, o.Y))
        };
    }

    public object? GetField(string field)
    {
        if (field.StartsWith("world.object.", StringComparison.Ordinal))
        {
            string[] parts = field.Split('.');
            if (parts.Length == 4 && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int objId)
                && WorldObjects is not null && WorldObjects.TryGetValue(objId, out var obj))
            {
                return parts[3] switch
                {
                    "state" => obj.State,
                    "x" => obj.X,
                    "y" => obj.Y,
                    _ => throw new ArgumentException($"Unknown world.object property '{parts[3]}' in '{field}'.", nameof(field))
                };
            }
            return null;
        }
        return field switch
        {
            "updates" => Updates,
            "presentation.active" => PresentationActive,
            "presentation.completed" => PresentationCompleted,
            "presentation.checkpoint" => PresentationCheckpoint,
            "presentation.updates" => PresentationUpdates,
            "presentation.ticks" => PresentationTicks,
            "presentation.actionSequence" => PresentationActionSequence,
            "presentation.eventHash" => PresentationEventHash,
            "presentation.inputSource" => PresentationInputSource,
            "presentation.setupSource" => PresentationSetupSource,
            "presentation.endCondition" => PresentationEndCondition,
            "failure" => Failure,
            "language" => Language,
            "leader.x" => LeaderX,
            "leader.y" => LeaderY,
            "leader.direction" => LeaderDirection,
            "leader.stepPhase" => LeaderStepPhase,
            "interaction.phase" => InteractionPhase,
            "dialogue.active" => DialogueActive,
            "dialogue.phase" => DialoguePhase,
            "dialogue.visibleLength" => DialogueVisibleLength,
            "menu.mode" => MenuMode,
            "menu.systemIntent" => MenuSystemIntent,
            "menu.selectedSaveSlot" => MenuSelectedSaveSlot,
            "recoverySlot" => RecoverySlot,
            "slot1.exists" => Slot1Exists,
            "slot2.exists" => Slot2Exists,
            "slot3.exists" => Slot3Exists,
            "slot4.exists" => Slot4Exists,
            "slot5.exists" => Slot5Exists,
            "battle.active" => BattleActive,
            "battle.mode" => BattleMode,
            "battle.enemyCount" => BattleEnemyCount,
            "battle.enemyHpTotal" => BattleEnemyHpTotal,
            "battle.playerHpTotal" => BattlePlayerHpTotal,
            "lostTerminal" => LostTerminal,
            "lostReloadFailure" => LostReloadFailure,
            "lostReloadDiagnostics" => LostReloadDiagnostics,
            "storyRedFadeStep" => StoryRedFadeStep,
            "storyCashGranted" => StoryCashGranted,
            "storyExperienceGranted" => StoryExperienceGranted,
            "dynamic.phase" => DynamicPhase,
            "dynamic.triggerActive" => DynamicTriggerActive,
            "dynamic.lastScriptSuccess" => DynamicLastScriptSuccess,
            "world.sceneId" => WorldSceneId,
            "world.mapId" => WorldMapId,
            "world.enteringScene" => WorldEnteringScene,
            "world.sceneSwitches" => WorldSceneSwitches,
            "world.mapReloads" => WorldMapReloads,
            "world.loadFailureTerminal" => WorldLoadFailureTerminal,
            "world.paletteId" => WorldPaletteId,
            "world.nightPalette" => WorldNightPalette,
            "world.transitionKind" => WorldTransitionKind,
            "compositor.active" => CompositorActive,
            "compositor.waveLevel" => CompositorWaveLevel,
            "compositor.wavePhase" => CompositorWavePhase,
            "compositor.shakeOffsetY" => CompositorShakeOffsetY,
            "compositor.fadeStep" => CompositorFadeStep,
            "compositor.hasBackup" => CompositorHasBackup,
            "compositor.isShowingBackup" => CompositorIsShowingBackup,
            "compositor.backupCount" => CompositorBackupCount,
            "compositor.restoreCount" => CompositorRestoreCount,
            "compositor.bgCommands" => CompositorBgCommands,
            "compositor.fgCommands" => CompositorFgCommands,
            "compositor.lutUpdates" => CompositorLutUpdates,
            "audio.active" => AudioActive,
            "audio.bgmId" => AudioBgmId,
            "audio.bgmLoop" => AudioBgmLoop,
            "audio.isPlaying" => AudioIsPlaying,
            "audio.bgmStreamLoaded" => AudioBgmStreamLoaded,
            "audio.bgmPlayerPlaying" => AudioBgmPlayerPlaying,
            "audio.fadePhase" => AudioFadePhase,
            "audio.totalSfxDispatched" => AudioTotalSfxDispatched,
            "audio.lastSfxId" => AudioLastSfxId,
            "audio.lastSfxLoaded" => AudioLastSfxLoaded,
            "title.active" => TitleActive,
            "title.phase" => TitlePhase,
            "title.selectedOption" => TitleSelectedOption,
            "title.selectedLoadSlot" => TitleSelectedLoadSlot,
            "title.hasLogoOrRng6" => TitleHasLogoOrRng6,
            "title.hasTitleSplash" => TitleHasTitleSplash,
            "title.hasMainMenuFbp" => TitleHasMainMenuFbp,
            "title.lastLoadError" => TitleLastLoadError,
            "title.overlayVisible" => TitleOverlayVisible,
            "title.videoPlaying" => TitleVideoPlaying,
            "cutscene.active" => CutsceneActive,
            "cutscene.overlayVisible" => CutsceneOverlayVisible,
            "cutscene.videoPlaying" => CutsceneVideoPlaying,
            "cutscene.activeRngId" => CutsceneActiveRngId,
            "cutscene.rngPlaying" => CutsceneRngPlaying,
            "cutscene.rngFramesPresented" => CutsceneRngFramesPresented,
            "cutscene.fbpFramesPresented" => CutsceneFbpFramesPresented,
            "cutscene.canvasHasBackup" => CutsceneCanvasHasBackup,
            "cutscene.canvasFirstPixel" => CutsceneCanvasFirstPixel,
            "cutscene.canvasBackupFirstPixel" => CutsceneCanvasBackupFirstPixel,
            "world.playingRng" => WorldPlayingRng,
            "world.playingRngFlag" => WorldPlayingRngFlag,
            "world.screenClearRevision" => WorldScreenClearRevision,
            "ending.active" => EndingActive,
            "ending.completed" => EndingCompleted,
            "ending.completedCount" => EndingCompletedCount,
            "ending.stopped" => EndingStopped,
            "ending.waitingForKey" => EndingWaitingForKey,
            "ending.stepsExecuted" => EndingStepsExecuted,
            "ending.signalCount" => EndingSignalCount,
            "battle.bgColorShift" => BattleBgColorShift,
            "battle.enemyColorShift" => BattleEnemyColorShift,
            "battle.waveLevel" => BattleWaveLevel,
            "battle.shakeOffsetY" => BattleShakeOffsetY,
            "battle.fadeStep" => BattleFadeStep,
            "battle.persistentBakeCount" => BattlePersistentBakeCount,
            "battle.sortedSpriteCount" => BattleSortedSpriteCount,
            "battle.sortedSpritesOrdered" => BattleSortedSpritesOrdered,
            "battle.hasMagicSprite" => BattleHasMagicSprite,
            "battle.hasSummonSprite" => BattleHasSummonSprite,
            "battle.hasPreMagicSprite" => BattleHasPreMagicSprite,
            "battle.castSegmentPhase" => BattleCastSegmentPhase,
            "battle.dispatchedSfxCount" => BattleDispatchedSfxCount,
            "perf.staticMemoryBytes" => PerfStaticMemoryBytes,
            "perf.orphanNodeCount" => PerfOrphanNodeCount,
            "perf.nodeCount" => PerfNodeCount,
            "perf.videoMemBytes" => PerfVideoMemBytes,
            "perf.gcHeapBytes" => PerfGcHeapBytes,
            "worldBattle.active" => WorldBattleActive,
            "worldBattle.mode" => WorldBattleMode,
            "worldBattle.enemyCount" => WorldBattleEnemyCount,
            "worldBattle.enemyHpTotal" => WorldBattleEnemyHpTotal,
            "worldBattle.playerHpTotal" => WorldBattlePlayerHpTotal,
            "worldBattle.autoBattle" => WorldBattleAutoBattle,
            "worldBattle.completedCount" => WorldBattleCompletedCount,
            "worldBattle.lastOutcome" => WorldBattleLastOutcome,
            "worldConfirm.active" => WorldConfirmActive,
            "worldConfirm.selectionIsYes" => WorldConfirmSelectionIsYes,
            "shop.active" => ShopActive,
            "shop.mode" => ShopMode,
            "shop.selectedBuyItem" => ShopSelectedBuyItem,
            "shop.selectedSellItem" => ShopSelectedSellItem,
            "shop.confirmIndex" => ShopConfirmIndex,
            "party.count" => PartyCount,
            "party.leaderRoleId" => PartyLeaderRoleId,
            "party.leaderHp" => PartyLeaderHp,
            "party.leaderMaxHp" => PartyLeaderMaxHp,
            "party.leaderMp" => PartyLeaderMp,
            "party.leaderLevel" => PartyLeaderLevel,
            "party.cash" => (long)PartyCash,
            "party.inventorySlots" => PartyInventorySlots,
            "ui.titleOverlayVisible" => UiTitleOverlayVisible,
            "ui.cutsceneVideoVisible" => UiCutsceneVideoVisible,
            "ui.menuViewVisible" => UiMenuViewVisible,
            "ui.confirmDialogShown" => UiConfirmDialogShown,
            "ui.battleViewVisible" => UiBattleViewVisible,
            "ui.shopViewVisible" => UiShopViewVisible,
            "compositor.finalDisplayVisible" => CompositorFinalDisplayVisible,
            "compositor.lutNonBlackCount" => CompositorLutNonBlackCount,
            _ => throw new ArgumentException($"Unknown probe field '{field}'.", nameof(field))
        };
    }

    /// <summary>Validates L2 model-vs-Godot-UI visibility invariants. Returns empty list when consistent.</summary>
    public IReadOnlyList<string> ValidateUiVisibilityInvariants()
    {
        var issues = new List<string>();
        if (TitleActive)
        {
            bool shouldShowTitleOverlay = (TitlePhase is "MainMenu" or "LoadSlotSelect") && !TitleVideoPlaying;
            if (shouldShowTitleOverlay && !UiTitleOverlayVisible)
                issues.Add($"L2 UI drift: title.phase={TitlePhase} (videoPlaying=false) expects ui.titleOverlayVisible=true, actual=false.");
            if (!shouldShowTitleOverlay && UiTitleOverlayVisible)
                issues.Add($"L2 UI drift: title.phase={TitlePhase} (videoPlaying={TitleVideoPlaying}) expects ui.titleOverlayVisible=false, actual=true.");
        }
        if (WorldConfirmActive && !UiConfirmDialogShown)
            issues.Add("L2 UI drift: worldConfirm.active=true expects ui.confirmDialogShown=true, actual=false.");
        if (!WorldConfirmActive && UiConfirmDialogShown)
            issues.Add("L2 UI drift: worldConfirm.active=false expects ui.confirmDialogShown=false, actual=true.");
        if ((WorldBattleActive || BattleActive) && !UiBattleViewVisible)
            issues.Add("L2 UI drift: battle active expects ui.battleViewVisible=true, actual=false.");
        if (ShopActive && !UiShopViewVisible)
            issues.Add("L2 UI drift: shop.active=true expects ui.shopViewVisible=true, actual=false.");
        if (CompositorActive && !CompositorFinalDisplayVisible)
            issues.Add("L2 UI drift: compositor.active=true expects compositor.finalDisplayVisible=true, actual=false.");
        return issues;
    }

    public bool Evaluate(string expression, out string diagnostic)
    {
        if (string.IsNullOrWhiteSpace(expression))
            throw new ArgumentException("Probe condition expression cannot be empty.", nameof(expression));

        // Support '||' (lower precedence than '&&') and '&&' compound expressions.
        if (expression.Contains("||", StringComparison.Ordinal))
        {
            var orParts = expression.Split("||", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var orDiags = new List<string>();
            bool any = false;
            foreach (var part in orParts)
            {
                if (Evaluate(part, out var d)) any = true;
                orDiags.Add(d);
            }
            diagnostic = string.Join(" || ", orDiags);
            return any;
        }

        // Support '&&' compound expressions.
        if (expression.Contains("&&", StringComparison.Ordinal))
        {
            var parts = expression.Split("&&", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var diags = new List<string>();
            bool all = true;
            foreach (var part in parts)
            {
                if (!Evaluate(part, out var d)) all = false;
                diags.Add(d);
            }
            diagnostic = string.Join(" && ", diags);
            return all;
        }

        string[] operators = ["==", "!=", ">=", "<=", ">", "<"];
        string? op = null;
        int idx = -1;
        foreach (var candidate in operators)
        {
            int found = expression.IndexOf(candidate, StringComparison.Ordinal);
            if (found > 0) { op = candidate; idx = found; break; }
        }
        if (op is null)
            throw new ArgumentException($"Unsupported probe expression '{expression}'. Expected '<field> <op> <value>'.");

        string field = expression[..idx].Trim();
        string rawExpected = expression[(idx + op.Length)..].Trim();
        object? actual = GetField(field);
        string actualText = actual is null ? "null" : Convert.ToString(actual, CultureInfo.InvariantCulture) ?? "null";

        bool result;
        if (rawExpected.Equals("null", StringComparison.OrdinalIgnoreCase))
        {
            result = op switch
            {
                "==" => actual is null,
                "!=" => actual is not null,
                _ => throw new ArgumentException($"Operator '{op}' is not valid with null in '{expression}'.")
            };
        }
        else if (actual is bool b && bool.TryParse(rawExpected, out bool expBool))
        {
            result = op switch
            {
                "==" => b == expBool,
                "!=" => b != expBool,
                _ => throw new ArgumentException($"Operator '{op}' is not valid for bool in '{expression}'.")
            };
        }
        else if ((actual is int || actual is long)
            && long.TryParse(rawExpected, NumberStyles.Integer, CultureInfo.InvariantCulture, out long expLong))
        {
            long actualLong = Convert.ToInt64(actual, CultureInfo.InvariantCulture);
            result = op switch
            {
                "==" => actualLong == expLong,
                "!=" => actualLong != expLong,
                ">=" => actualLong >= expLong,
                "<=" => actualLong <= expLong,
                ">" => actualLong > expLong,
                "<" => actualLong < expLong,
                _ => false
            };
        }
        else
        {
            string expectedUnquoted = rawExpected.Trim('"', '\'');
            result = op switch
            {
                "==" => string.Equals(actualText, expectedUnquoted, StringComparison.Ordinal),
                "!=" => !string.Equals(actualText, expectedUnquoted, StringComparison.Ordinal),
                _ => throw new ArgumentException($"Operator '{op}' requires numeric operands in '{expression}' (actual={actualText}).")
            };
        }

        diagnostic = $"{field} {op} {rawExpected} (actual={actualText}) => {(result ? "PASS" : "FAIL")}";
        return result;
    }

    /// <summary>Static dry-run validation for YAML condition/assert expressions (catches unsupported parens, bad operators, or unknown fields).</summary>
    public static void ValidateExpressionSyntax(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
            throw new ArgumentException("Probe condition expression cannot be empty.", nameof(expression));
        if (expression.IndexOfAny(['(', ')']) >= 0)
            throw new ArgumentException($"Unsupported parentheses in probe expression '{expression}'. StateProbe evaluates '&&' tighter than '||'.");

        var dummy = new ProbeSnapshot();
        foreach (string orPart in expression.Split("||", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (string part in orPart.Split("&&", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                string[] operators = ["==", "!=", ">=", "<=", ">", "<"];
                int idx = -1;
                string? op = null;
                foreach (var candidate in operators)
                {
                    int found = part.IndexOf(candidate, StringComparison.Ordinal);
                    if (found > 0) { op = candidate; idx = found; break; }
                }
                if (op is null)
                    throw new ArgumentException($"Unsupported probe expression '{part}' in '{expression}'. Expected '<field> <op> <value>'.");

                string field = part[..idx].Trim();
                string rawExpected = part[(idx + op.Length)..].Trim();
                if (string.IsNullOrWhiteSpace(rawExpected))
                    throw new ArgumentException($"Missing expected value in probe expression '{part}'.");
                _ = dummy.GetField(field);
            }
        }
    }
}
