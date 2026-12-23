using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Godot;
using Pal.Core.Audio;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.Input;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Core.State;
using Pal.Game.Battle;
using Pal.Game.Cutscene;
using Pal.Game.Logging;
using Pal.Game.Profiles;
using Pal.Game.UI;

namespace Pal.Game;

/// <summary>M10-A4 (#332) world-manifest campaign runtime host wiring:
/// - PalCampaignData.tres loading (zero JSON/MKF) and 0x0034 storeZeroItems injection
/// - 0x0007 startBattle (PalStoryBattleView + BattleSession + settlement + hooks + resume)
/// - 0x0026/0x0027 showBuyMenu/showSellMenu (both trigger &amp; auto scripts, ExplorationShopSession + PalShopView)
/// - 0x004E requestReload (both trigger &amp; auto scripts, CurrentRecoverySlot restore or title/closable fallback).</summary>
public partial class Main
{
    private NativeCampaignData? worldCampaign;
    private AudioStateMachine? worldBattleAudio;

    // 0x0007 world battle state
    private TriggerBattleRequest? worldBattleRequest;
    private CheckedBattleVisualProfile? worldBattleVisual;
    private CheckedBattleVisualTeam? worldBattleTeam => worldBattleView?.ActiveTeam;
    private PalStoryBattleView? worldBattleView;
    private PalMobileBattleHud? mobileBattleHud;
    private readonly Queue<MobileBattleHudAction> pendingMobileBattleHudActions = new();
    private StoryEnemyIdleState[]? worldBattleEnemyIdle => worldBattleView?.EnemyIdle;
    private StoryBattlePoseClock worldBattlePoseClock;
    private StoryBattlePoseClock worldBattleOuterClock;
    private bool worldBattleOuterDue;
    private uint worldBattleNow;
    private StoryEnemyAttackPresentation? worldBattleEnemyPresentation;
    private StoryEnemyFriendlyFirePresentation? worldBattleEnemyFriendlyFirePresentation;
    private IStoryPlayerStrikePresentation? worldBattlePlayerPresentation;
    private StoryBattleActionPresentation? worldBattleAction;
    private readonly StoryBattleNumbers worldBattleNumbers = new();
    private bool worldBattleFeedbackBorn;
    private int worldBattleFeedbackBeforeHp;
    private int[] worldBattleFeedbackEnemiesBefore = [];
    private bool worldBattleSpellWasEnemy;
    private bool worldBattleCooperativeCast;
    private int worldBattleBaseScreenWave;
    private int worldBattleWavePhase;
    private Vector2? worldBattleFleeOrigin;
    private int worldBattleFleePartyIndex = -1;
    private bool worldBattleFleeEscaped;
    private List<StoryBattleSettlementPage>? worldBattleSettlementPages;
    private int worldBattleSettlementStage;
    private uint worldBattleSettlementShownAt;
    private bool worldBattleSettlementPresented;
    private enum WorldBattlePendingTargetCommand { Attack, Magic, CooperativeMagic, ThrowItem, UseItem }

    private int worldBattleTargetSlot;
    private int worldBattleAllySlot;
    private BattleHudCommand worldBattleDirection;
    private static readonly (int Word, string Label)[] MiscCommands =
        [(23, "USE"), (24, "THROW"), (58, "DEF"), (56, "AUTO"), (59, "FLEE")];
    private int worldBattleMiscIndex;
    private BattleCommandKind worldBattleItemKind = BattleCommandKind.UseItem;
    private IReadOnlyList<BattleCommandOption> worldBattlePendingOptions = [];
    private IReadOnlyList<BattleCommandOption> worldBattleItemOptions = [];
    private WorldBattlePendingTargetCommand worldBattlePendingCommand;
    private List<int> worldBattleMagicChoices = new();
    private List<int> worldBattleItemChoices = new();
    private int worldBattleMagicIndex;
    private int worldBattleItemIndex;
    private long worldBattleCustomFeedbackDuration;
    private int worldBattleEffectEnemyHeight;

    // 0x0026/0x0027 world shop state (reuses Main.shop / Main.shopView / Main.shopRequestId / Main.pendingShopInput)
    private bool worldShopIsAuto;
    private int[]? worldShopPartyRoles;

    // 0x004E world lost-reload state
    private TriggerLostReloadRequest? worldLostReloadRequest;
    private bool worldLostReloadPending;
    private bool worldLostReloadDue;
    private bool worldLostReloadDone;

    /// <summary>Loaded native PalCampaignData adapter in canonical world mode, or null if not configured.</summary>
    public NativeCampaignData? WorldCampaign => worldCampaign;
    /// <summary>True while a 0x0007 world battle is active.</summary>
    public bool WorldBattleActive => worldBattleRequest is not null;
    /// <summary>Active 0x0007 world battle lifecycle session, if any.</summary>
    public BattleSession? WorldBattle => worldBattleRequest?.Session;
    /// <summary>Current presentation phase of the active 0x0007 world battle.</summary>
    public StoryBattlePresentation? WorldBattleMode { get; private set; }
    /// <summary>Active battle view node during a 0x0007 world battle.</summary>
    public PalStoryBattleView? WorldBattleView => worldBattleView;
    /// <summary>Active Android dual-mode battle touch HUD during a 0x0007 world battle (null on Desktop).</summary>
    public PalMobileBattleHud? MobileBattleHud => mobileBattleHud;
    /// <summary>True when auto-battle is currently enabled in the active world battle.</summary>
    public bool WorldBattleAutoBattle => worldBattleRequest?.Session.Current.AutoBattle ?? false;
    /// <summary>Available battle-usable learned magic object IDs in the open MagicMenu.</summary>
    public IReadOnlyList<int> WorldBattleMagicChoices => worldBattleMagicChoices;
    /// <summary>Available battle-usable/throwable item object IDs in the open ItemMenu.</summary>
    public IReadOnlyList<int> WorldBattleItemChoices => worldBattleItemChoices;
    /// <summary>Currently highlighted index in MagicMenu.</summary>
    public int WorldBattleSelectedMagicIndex => worldBattleMagicIndex;
    /// <summary>Currently highlighted index in ItemMenu.</summary>
    public int WorldBattleSelectedItemIndex => worldBattleItemIndex;
    /// <summary>Currently highlighted enemy slot in TargetMenu.</summary>
    public int WorldBattleSelectedTargetSlot => worldBattleTargetSlot;
    /// <summary>Currently highlighted ally party index in AllyTargetMenu.</summary>
    public int WorldBattleSelectedAllySlot => worldBattleAllySlot;
    /// <summary>Total completed 0x0007 world battles in this host.</summary>
    public int WorldBattlesCompleted { get; private set; }
    public int StoryCashGranted { get; private set; }
    public int StoryExperienceGranted { get; private set; }
    /// <summary>Outcome of the most recently completed 0x0007 world battle.</summary>
    public ClassicBattlePhase? LastWorldBattleOutcome { get; private set; }
    /// <summary>Active spell presentation snapshot during world battle Feedback, if any.</summary>
    public StoryBattleSpellSnapshot? WorldBattleSpellSnapshot => worldBattleAction?.Spell;
    /// <summary>Active 0x0092 MagicCastSegment snapshot during world battle HookDialogue, if any.</summary>
    public StoryBattleCastSegmentSnapshot? WorldBattleCastSegmentSnapshot => worldBattleCursor?.Cast?.Current;
    /// <summary>Total completed spell VFX animations in world battles.</summary>
    public int WorldBattleSpellCompletions { get; private set; }
    /// <summary>Total completed 0x0092 MagicCastSegment animations in world battles.</summary>
    public int WorldBattleCastSegmentCompletions { get; private set; }
    /// <summary>Number of 0x004E lost-reload requests registered in canonical world mode.</summary>
    public int WorldLostReloadDiagnostics { get; private set; }
    /// <summary>Number of 0x004E lost-reload restores completed in canonical world mode.</summary>
    public int WorldLostReloadCompletions { get; private set; }
    /// <summary>Located failure reason if the latest 0x004E lost-reload could not restore.</summary>
    public string? WorldLostReloadFailure { get; private set; }

    private void InitializeWorldCampaign(GameSceneConfiguration selected, TriggerEventCollection? events = null)
    {
        worldCampaign = NativeCampaignData.Load(
            selected.CampaignData,
            selected.Language,
            selected.BattleEnemySprites,
            selected.BattleFighterSprites,
            selected.BattleFireSprites,
            selected.BattleEffectSprites,
            selected.ItemBitmaps,
            events,
            selected.BattleUiSprites);
        WorldBattlesCompleted = 0;
        LastWorldBattleOutcome = null;
        WorldBattleSpellCompletions = 0;
        WorldBattleCastSegmentCompletions = 0;
        WorldLostReloadDiagnostics = 0;
        WorldLostReloadCompletions = 0;
        WorldLostReloadFailure = null;
        ResetWorldCampaignSessionState();
    }

    private DynamicEventSession CreateWorldDynamicSession(
        DynamicEventWorld world,
        StaticSceneRules rules,
        NativeWorldManifest manifest,
        DialogueLanguagePackage language,
        IBattleRandom? random,
        CashLiveState cash,
        InventoryLiveState inventory,
        BattleEquipmentState equipment,
        PartyPoisonState poisons)
    {
        var campaign = worldCampaign;
        var session = new DynamicEventSession(
            world,
            rules,
            manifest.Events,
            language,
            random,
            cash,
            inventory,
            equipment,
            poisons,
            ResolveWorldObjectTable(manifest, campaign),
            storeZeroItems: campaign?.StoreZeroItems,
            battleContent: campaign?.BattleContent,
            magicTable: campaign?.CreateMagicTable(),
            enemyTemplates: campaign?.EnemyTemplates,
            battlefieldMagicEffectsResolver: campaign is null ? null : campaign.GetBattlefieldMagicEffects,
            loggerFactory: ActiveLoggerFactory)
        {
            MovementMode = configuration?.MovementMode ?? ExplorationMovementMode.Classic
        };
#if DEBUG
        if (configuration?.BattleExportDirectory is not null && campaign is not null)
            session.ScriptSessionCreated += trigger => ObserveBattleSetupExport(trigger, campaign, language);
#endif
        return session;
    }

    // =========================================================================
    // 0x004E requestReload (trigger, menu and auto scripts)
    // =========================================================================

    private void ObserveWorldLostReload()
    {
        var req = ActiveWorldTriggerScript?.PendingLostReload ?? dynamicSession?.PendingAutoLostReload;
        if (req is null || ReferenceEquals(req, worldLostReloadRequest)) return;

        worldLostReloadRequest = req;
        worldLostReloadPending = true;
        worldLostReloadDue = false;
        worldLostReloadDone = false;
        WorldLostReloadFailure = null;
        WorldLostReloadDiagnostics++;
        string team = req.EnemyTeamId is { } enemyTeam ? enemyTeam.ToString(CultureInfo.InvariantCulture) : "none";
        MainLog.WorldLostReloadRequested(logger, req.Position.ToString(), team, req.IsBoss, CurrentRecoverySlot is { } slot ? slot : 0);
    }

    private bool ProcessWorldLostReloadIfActive()
    {
        ObserveWorldLostReload();
        if (!worldLostReloadPending || worldLostReloadDone)
            return false;

        if (!worldLostReloadDue)
        {
            // Next-production-boundary contract: register on the first tick, process on the next.
            worldLostReloadDue = true;
            return true;
        }

        worldLostReloadDone = true;
        worldLostReloadPending = false;

        if (CurrentRecoverySlot is not { } slot || storySaveStorage is null || worldManifest is null)
        {
            HandleWorldLostReloadFailure("no-current-slot");
            return true;
        }

        byte[]? bytes;
        try { bytes = storySaveStorage.ReadSlot(slot); }
        catch (InvalidDataException error) { HandleWorldLostReloadFailure(error.Message); return true; }
        if (bytes is null) { HandleWorldLostReloadFailure("slot-missing"); return true; }

        PlayerSaveV2 save;
        try { save = PlayerSaveJson.Decode(bytes, worldManifest.SaveContentIdentity); }
        catch (InvalidDataException error) { HandleWorldLostReloadFailure(error.Message); return true; }

        try { CommitWorldLoadedSession(slot, save); }
        catch (InvalidDataException error) { HandleWorldLostReloadFailure(error.Message); return true; }

        WorldLostReloadCompletions++;
        WorldLostReloadFailure = null;
        worldLostReloadRequest = null;
        MainLog.WorldLostReloadCompleted(logger, slot, dynamicSession!.World.SceneId, worldSaveCount);
        return true;
    }

    private void HandleWorldLostReloadFailure(string reason)
    {
        WorldLostReloadFailure = reason;
        MainLog.WorldLostReloadFailed(logger, reason, CurrentRecoverySlot is { } kept ? kept : 0, worldTitleMenuEnabled ? "title-menu" : "closable-terminal");

        if (worldTitleMenuEnabled && worldTitleMenu is not null && worldCutscenePlayer is not null && worldCompositor is not null)
        {
            RebuildWorldToNewGameBaseline();
            worldTitleMenu = CreateWorldTitleMenuController(
                worldCutscenePlayer,
                worldCompositor,
                dynamicSession!.World.Audio,
                storySaveStorage);
            worldTitleMenu.EnterMainMenu();
            SyncWorldTitleMenuOverlay();
            worldTitleLastTickMs = unchecked((uint)Time.GetTicksMsec());
        }
        else
        {
            ClearHeldExplorationDirections();
            WorldLoadFailureTerminal = true;
            WorldLoadFailure = reason;
        }
    }

    // =========================================================================
    // 0x0026 / 0x0027 showBuyMenu / showSellMenu (both trigger & auto scripts)
    // =========================================================================

    private bool ProcessWorldShopIfActive()
    {
        if (dynamicSession is null) return false;
        try
        {
            if (shop is { Mode: not ExplorationShopMode.Closed })
            {
                ApplyDirectTouchToShop();
                var action = shop.Mode != ExplorationShopMode.Closed ? logicalInput.ConsumeMenuAction() : null;
                if (shop.Mode != ExplorationShopMode.SellList
                    && action is ExplorationMenuKey.PageUp or ExplorationMenuKey.PageDown or ExplorationMenuKey.Home or ExplorationMenuKey.End)
                    action = null;
                bool frameEndMenu = action == ExplorationMenuKey.Cancel && shop.Mode == ExplorationShopMode.BuyList
                    && worldShopIsAuto && dynamicSession.PendingAutoShopRequest is { IsBuy: true } request
                    && request.Id == shopRequestId && ActiveWorldTriggerScript is null && dynamicSession.PendingAutoTransition is null;
                if (action is { } key)
                    shop.Press(key);

                if (shop.Mode == ExplorationShopMode.Closed)
                {
                    bool acked = worldShopIsAuto
                        ? dynamicSession.AcknowledgeAutoShop(shopRequestId)
                        : ActiveWorldTriggerScript?.AcknowledgeShop(shopRequestId) == true;
                    if (!acked)
                        throw new InvalidOperationException("Closed world shop does not match the active request.");
                    shopRequestId = Guid.Empty;
                    worldShopIsAuto = false;
                    FreeWorldShopView();
                    if (Display is not null) BindDynamicDisplay();
                    MainLog.WorldShopClosed(logger);
                    // PAL_StartFrame still sees kKeyMenu after a direct auto buy list returns.
                    // Touch scripts clear it instead. Open once without queuing another key.
                    if (frameEndMenu && WorldMenuOpenableState())
                        ApplyWorldMenuInput(menuOpenPressed: true);
                }
                else
                {
                    PresentWorldShop();
                }
                return true;
            }

            TriggerShopRequest? pending = null;
            bool isAuto = false;
            if (ActiveWorldTriggerScript is { Phase: TriggerScriptPhase.WaitingForShop, PendingShopRequest: { } trigShop })
            {
                pending = trigShop;
            }
            else if (dynamicSession.PendingAutoShopRequest is { } autoShop)
            {
                pending = autoShop;
                isAuto = true;
            }

            if (pending is null) return false;

            EnsureWorldShopSession();
            ClearHeldExplorationDirections();
            if (pending.IsBuy) shop!.OpenBuy(pending.StoreId);
            else shop!.OpenSell();

            shopRequestId = pending.Id;
            worldShopIsAuto = isAuto;
            logicalInput.ClearEdges();

            if (dynamicFont is not null && worldPalette is not null)
            {
                shopView = new PalShopView(worldUiLutContext!) { ZIndex = 150 };
                shopView.BindResources(worldUiSpriteSheet);
                AddGameCanvasChild(shopView);
                PresentWorldShop();
            }
            MainLog.WorldShopOpened(logger, pending.IsBuy ? "buy" : "sell", pending.IsBuy ? pending.StoreId.ToString(CultureInfo.InvariantCulture) : "bag", isAuto);
            return true;
        }
        catch (InvalidDataException error)
        {
            logicalInput.ClearEdges();
            Fail($"World shop failed: {error.Message}");
            return true;
        }
    }

    private void EnsureWorldShopSession()
    {
        if (worldCampaign is null || worldCash is null || worldInventory is null || roleLiveState is null || dynamicSession is null)
            throw new InvalidDataException("World shop request requires --campaign-data with authored shop objects.");
        int[] currentParty = dynamicSession.World.PartyRoles.ToArray();
        if (shop is not null && worldShopPartyRoles is not null && worldShopPartyRoles.SequenceEqual(currentParty))
            return;
        worldShopPartyRoles = currentParty;
        shop = new ExplorationShopSession(
            worldCampaign.BattleContent.Stores,
            worldCampaign.BattleContent.ShopObjects,
            worldCash,
            worldInventory,
            roleLiveState,
            currentParty,
            worldCampaign.Words);
    }

    private void PresentWorldShop()
    {
        if (shopView is null || shop is null || dynamicFont is null || worldPalette is null) return;
        IReadOnlyDictionary<int, Pal.Game.Resources.PalSprite>? bitmaps = null;
        if (worldCampaign is { ItemBitmapsDirectory: not null })
        {
            IEnumerable<int> ids = shop.Mode is ExplorationShopMode.BuyList or ExplorationShopMode.BuyConfirm
                ? shop.BuyRowsView().Select(r => r.ObjectId)
                : shop.SellRowsView().Select(r => r.ObjectId);
            bitmaps = worldCampaign.LoadItemBitmapsForObjects(ids);
        }
        uint nowMs = (uint)Math.Max(0, Time.GetTicksMsec());
        shopView.Present(shop, dynamicFont, worldPalette, bitmaps, nowMs);
    }

    private void FreeWorldShopView()
    {
        if (shopView is not null && GodotObject.IsInstanceValid(shopView))
        {
            shopView.GetParent()?.RemoveChild(shopView);
            shopView.Free();
        }
        shopView = null;
    }

    // =========================================================================
    // 0x0007 startBattle (PalStoryBattleView + BattleSession)
    // =========================================================================

    private bool ProcessWorldBattleIfActive()
    {
        if (dynamicSession is null && worldBattleRequest is null) return false;
        uint previousTick = worldBattleNow;
        uint now = worldBattleNow = BattleUpdateTick();

        if (worldBattleRequest is null)
        {
            if (dynamicSession is null || ActiveWorldTriggerScript is not { Phase: TriggerScriptPhase.WaitingForBattle, PendingBattle: { } pending })
                return false;
            if (worldCampaign is null)
                throw new InvalidDataException("World 0x0007 startBattle requires --campaign-data.");

            var world = dynamicSession.World;
            // 0x0053/0x0054 select the next palette without repainting exploration. Battle entry
            // consumes that selection unless the script is still holding the screen faded out.
            bool applyLighting = !world.NeedToFadeIn && world.NightPalette != worldAppliedNightPalette;
            var palette = applyLighting
                ? Rendering.PalIndexedTextureFactory.ToColors(LoadWorldPaletteRgbOrDefault(world.PaletteId, world.NightPalette))
                : worldPalette ?? worldManifest!.LoadPaletteColors(worldAppliedPaletteId, worldAppliedNightPalette);
            var manifest = worldCutsceneManifest
                ?? throw new InvalidDataException("World battle requires configured cutscene manifest.");
            Pal.Game.Resources.PalFbpImage battleBackground = manifest.LoadFbpImage(world.Battlefield)
                ?? throw new InvalidDataException(
                    $"World battle requires battlefield FBP {world.Battlefield} in configured cutscene manifest '{manifest.ManifestUri}'.");
            var visual = worldCampaign.BuildBattleVisualProfile(
                pending.Session.Current.Players.Select(player => player.RoleId).ToArray(),
                pending.EnemyTeamId,
                palette,
                battleBackground,
                equipment: worldEquipment,
                liveRoles: roleLiveState);
            BeginNativeBattlePresentation(pending, palette, visual, world.Audio, world.CutsceneCanvas, now);
            // The suspended menu draws above battle. PresentWorldMenu restores it on actual return.
            if (menuView is not null && ReferenceEquals(worldMenuScript?.PendingBattle, pending))
                menuView.Visible = false;
            if (applyLighting)
            {
                worldAppliedPaletteId = world.PaletteId;
                worldAppliedNightPalette = world.NightPalette;
                worldPalette = dynamicPalette = palette;
            }
            MainLog.WorldBattleStarted(logger, pending.EnemyTeamId, pending.IsBoss, string.Join(",", world.PartyRoles));
            return true;
        }

        var lifecycle = worldBattleRequest.Session;
        ConsumeBattleEvents(worldBattleRequest, worldBattleCursor!, worldBattleAudio);
        DrainPendingMobileBattleHudActions();
        if (WorldBattleMode != StoryBattlePresentation.Feedback)
        {
            var nextOuter = worldBattleOuterClock.Advance(now);
            if (worldBattleOuterDue || nextOuter != worldBattleOuterClock)
            {
                AdvanceWorldBattleEnemies();
                if (worldBattleBaseScreenWave > 0)
                    worldBattleWavePhase = (worldBattleWavePhase + 1) & 0xFF;
                worldBattleOuterDue = false;
                worldBattleOuterClock = StoryBattlePoseClock.Start(now);
            }
        }

        LogicalKey? battleAction = null;
        if (WorldBattleMode == StoryBattlePresentation.HookDialogue)
        {
            // StepBattlePause consumes logicalInput for ChoicePending / Display / waitForAnyKey / RngPlayback.
        }
        else if (WorldBattleMode is StoryBattlePresentation.Resolving or StoryBattlePresentation.Feedback or StoryBattlePresentation.RoundBoundary)
        {
            if (WorldBattleAutoBattle && (logicalInput.HasEdge(LogicalKey.Cancel) || logicalInput.HasEdge(LogicalKey.BattleAuto)))
            {
                SetWorldBattleAutoBattle(false);
            }
            logicalInput.ClearEdges();
        }
        else
        {
            battleAction = logicalInput.ConsumeBattleAction(acceptShortcuts: WorldBattleMode == StoryBattlePresentation.AttackMenu);
        }

        bool confirm = battleAction == LogicalKey.Confirm;
        bool cancel = battleAction == LogicalKey.Cancel;
        int cycle = battleAction switch
        {
            LogicalKey.Down or LogicalKey.Right => 1,
            LogicalKey.Up or LogicalKey.Left => -1,
            _ => 0,
        };
        bool fleeAction = battleAction == LogicalKey.BattleFlee;
        bool defendAction = battleAction == LogicalKey.BattleDefend;
        bool autoToggleAction = battleAction is LogicalKey.BattleAuto or LogicalKey.BattleRepeat;
        bool cooperativeAction = battleAction == LogicalKey.BattleCooperative;
        bool openMagicAction = battleAction == LogicalKey.BattleMagic;
        bool openItemAction = battleAction is LogicalKey.BattleUseItem or LogicalKey.BattleThrowItem;
        if (battleAction == LogicalKey.BattleUseItem)
            worldBattleItemKind = BattleCommandKind.UseItem;
        else if (battleAction == LogicalKey.BattleThrowItem)
            worldBattleItemKind = BattleCommandKind.ThrowItem;

        switch (WorldBattleMode)
        {
            case StoryBattlePresentation.MiscMenu:
                if (cycle != 0)
                    worldBattleMiscIndex = (worldBattleMiscIndex + cycle + MiscCommands.Length) % MiscCommands.Length;
                if (cancel)
                {
                    WorldBattleMode = StoryBattlePresentation.AttackMenu;
                    break;
                }
                if (!confirm) break;
                switch (MiscCommands[worldBattleMiscIndex].Word)
                {
                    case 23 or 24:
                        worldBattleItemKind = worldBattleMiscIndex == 0 ? BattleCommandKind.UseItem : BattleCommandKind.ThrowItem;
                        openItemAction = true;
                        break;
                    case 58: defendAction = true; break;
                    case 56: autoToggleAction = true; break;
                    case 59: fleeAction = true; break;
                }
                confirm = false;
                WorldBattleMode = StoryBattlePresentation.AttackMenu;
                goto case StoryBattlePresentation.AttackMenu;
            case StoryBattlePresentation.AttackMenu:
                if (lifecycle.Result is not null || lifecycle.Settlement is not null || lifecycle.PendingPause is { Kind: "battleEnd" })
                {
                    HandleWorldBattleVictoryBoundary();
                    return true;
                }
                if (WorldBattleCombat.Phase == ClassicBattlePhase.Resolving)
                {
                    WorldBattleMode = StoryBattlePresentation.Resolving;
                    break;
                }
                if (WorldBattleCombat.SelectingPlayerIndex is null)
                {
                    break;
                }
                if (battleAction is LogicalKey.Up or LogicalKey.Down or LogicalKey.Left or LogicalKey.Right)
                {
                    int actorIndex = WorldBattleCombat.SelectingPlayerIndex.Value;
                    var direction = battleAction switch
                    {
                        LogicalKey.Left => BattleHudCommand.Magic,
                        LogicalKey.Right => BattleHudCommand.CooperativeMagic,
                        LogicalKey.Down => BattleHudCommand.Misc,
                        _ => BattleHudCommand.Attack,
                    };
                    var directCatalog = lifecycle.QueryDirectIntent(actorIndex);
                    bool allowed = direction switch
                    {
                        BattleHudCommand.Attack or BattleHudCommand.Misc => true,
                        BattleHudCommand.Magic => directCatalog.CanCastMagic && directCatalog.Magics.Any(m => m.IsUsable),
                        BattleHudCommand.CooperativeMagic => directCatalog.CanCooperate,
                        _ => false,
                    };
                    if (allowed)
                        worldBattleDirection = direction;
                    break;
                }
                if (confirm)
                {
                    if (worldBattleDirection == BattleHudCommand.Misc)
                    {
                        worldBattleDirection = BattleHudCommand.Attack;
                        worldBattleMiscIndex = 0;
                        WorldBattleMode = StoryBattlePresentation.MiscMenu;
                        break;
                    }
                    openMagicAction |= worldBattleDirection == BattleHudCommand.Magic;
                    cooperativeAction |= worldBattleDirection == BattleHudCommand.CooperativeMagic;
                }
                if (confirm || cancel || fleeAction || defendAction || autoToggleAction
                    || openMagicAction || openItemAction || cooperativeAction)
                    worldBattleDirection = BattleHudCommand.Attack;
                if (fleeAction)
                {
                    SubmitWorldBattleFlee();
                    break;
                }
                if (defendAction)
                {
                    SubmitWorldBattleDefend();
                    break;
                }
                if (autoToggleAction)
                {
                    SetWorldBattleAutoBattle(!WorldBattleAutoBattle);
                    break;
                }
                if (cooperativeAction)
                {
                    int actor = WorldBattleCombat.SelectingPlayerIndex.Value;
                    OpenWorldBattleCommandTargets(lifecycle, lifecycle.QueryCommands(actor).Options
                        .Where(option => option.Command.Kind == BattleCommandKind.CooperativeMagic).ToArray());
                    break;
                }
                if (openMagicAction)
                {
                    var selectingMagic = WorldBattleCombat.SelectingPlayerIndex;
                    if (selectingMagic is int mIdx)
                    {
                        PopulateWorldBattleMagicChoices(lifecycle, mIdx);
                        if (worldBattleMagicChoices.Count > 0)
                        {
                            worldBattleMagicIndex = 0;
                            WorldBattleMode = StoryBattlePresentation.MagicMenu;
                        }
                    }
                    break;
                }
                if (openItemAction)
                {
                    PopulateWorldBattleItemChoices(lifecycle, WorldBattleCombat.SelectingPlayerIndex.Value);
                    if (worldBattleItemChoices.Count > 0)
                    {
                        worldBattleItemIndex = 0;
                        WorldBattleMode = StoryBattlePresentation.ItemMenu;
                    }
                    break;
                }
                if (cancel)
                {
                    if (WorldBattleAutoBattle)
                        SetWorldBattleAutoBattle(false);
                    else
                        CancelWorldBattleSelection();
                    break;
                }
                if (confirm)
                {
                    var selectingMember = WorldBattleCombat.SelectingPlayerIndex
                        ?? throw new InvalidOperationException("World battle attack menu has no selecting party member.");
                    OpenWorldBattleCommandTargets(lifecycle, lifecycle.QueryCommands(selectingMember).Options
                        .Where(option => option.Command.Kind is BattleCommandKind.Attack or BattleCommandKind.AttackAll).ToArray());
                }
                break;

            case StoryBattlePresentation.MagicMenu:
                if (cancel)
                {
                    WorldBattleMode = StoryBattlePresentation.AttackMenu;
                    break;
                }
                if (cycle != 0 && worldBattleMagicChoices.Count > 0)
                    worldBattleMagicIndex = (worldBattleMagicIndex + (cycle > 0 ? 1 : worldBattleMagicChoices.Count - 1)) % worldBattleMagicChoices.Count;
                if (confirm && worldBattleMagicChoices.Count > 0)
                {
                    var selecting = WorldBattleCombat.SelectingPlayerIndex
                        ?? throw new InvalidOperationException("World battle magic menu has no selecting party member.");
                    int magicObjId = worldBattleMagicChoices[worldBattleMagicIndex];
                    OpenWorldBattleCommandTargets(lifecycle, lifecycle.QueryCommands(selecting).Options
                        .Where(option => option.Command.Kind == BattleCommandKind.Magic && option.Command.ObjectId == magicObjId).ToArray());
                }
                break;

            case StoryBattlePresentation.ItemMenu:
                if (cancel)
                {
                    WorldBattleMode = StoryBattlePresentation.AttackMenu;
                    break;
                }
                if (cycle != 0 && worldBattleItemChoices.Count > 0)
                    worldBattleItemIndex = (worldBattleItemIndex + (cycle > 0 ? 1 : worldBattleItemChoices.Count - 1)) % worldBattleItemChoices.Count;
                if (confirm && worldBattleItemChoices.Count > 0)
                {
                    int itemObjId = worldBattleItemChoices[worldBattleItemIndex];
                    OpenWorldBattleCommandTargets(lifecycle, worldBattleItemOptions
                        .Where(option => option.Command.ObjectId == itemObjId).ToArray());
                }
                break;

            case StoryBattlePresentation.AllyTargetMenu:
                if (cancel)
                {
                    if (worldBattlePendingCommand == WorldBattlePendingTargetCommand.CooperativeMagic)
                    {
                        worldBattlePendingCommand = WorldBattlePendingTargetCommand.Attack;
                        WorldBattleMode = StoryBattlePresentation.AttackMenu;
                        break;
                    }
                    WorldBattleMode = worldBattlePendingCommand == WorldBattlePendingTargetCommand.Magic
                        ? StoryBattlePresentation.MagicMenu : StoryBattlePresentation.ItemMenu;
                    break;
                }
                if (cycle != 0)
                    worldBattleAllySlot = CycleWorldBattleTarget(worldBattleAllySlot, cycle);
                if (confirm)
                {
                    lifecycle.Select(worldBattlePendingOptions.Single(option => option.Command.TargetSlot == worldBattleAllySlot).Command);
                    worldBattlePendingCommand = WorldBattlePendingTargetCommand.Attack;
                    WorldBattleMode = WorldBattleCombat.Phase == ClassicBattlePhase.Selecting
                        ? StoryBattlePresentation.AttackMenu : StoryBattlePresentation.Resolving;
                }
                break;

            case StoryBattlePresentation.TargetMenu:
                if (cancel)
                {
                    WorldBattleMode = worldBattlePendingCommand switch
                    {
                        WorldBattlePendingTargetCommand.Magic => StoryBattlePresentation.MagicMenu,
                        WorldBattlePendingTargetCommand.ThrowItem => StoryBattlePresentation.ItemMenu,
                        _ => StoryBattlePresentation.AttackMenu,
                    };
                    if (WorldBattleMode == StoryBattlePresentation.AttackMenu)
                    {
                        worldBattlePendingCommand = WorldBattlePendingTargetCommand.Attack;
                    }
                    break;
                }
                if (cycle != 0)
                    worldBattleTargetSlot = CycleWorldBattleTarget(worldBattleTargetSlot, cycle);
                if (confirm)
                {
                    lifecycle.Select(worldBattlePendingOptions.Single(option => option.Command.TargetSlot == worldBattleTargetSlot).Command);
                    worldBattlePendingCommand = WorldBattlePendingTargetCommand.Attack;
                    WorldBattleMode = WorldBattleCombat.Phase == ClassicBattlePhase.Selecting
                        ? StoryBattlePresentation.AttackMenu : StoryBattlePresentation.Resolving;
                }
                break;

            case StoryBattlePresentation.Resolving:
            {
                if (lifecycle.PendingPause is not null && !HasBattleAction(worldBattleRequest, worldBattleCursor!))
                {
                    BeginWorldBattleHook();
                    break;
                }
                ClassicBattleAction? presented = null;
                BattleCooperativeMagicResult? cooperation = null;
                (BattleStealResult Result, Vector2 Position)? theft = null;
                ClassicBattleFleeAttempt? presentedFlee = null;
                BattleSimulatedMagicEvent? presentedSimulated = null;
                int[] playersBefore = [], enemiesBefore = [];
                while (WorldBattleCombat.Phase == ClassicBattlePhase.Resolving || HasBattleAction(worldBattleRequest, worldBattleCursor!))
                {
                    var before = WorldBattleCombat;
                    if (!ResolveBattleAction(worldBattleRequest, worldBattleCursor!, out before, out var previousAction)) break;
                    worldBattleView!.SyncEnemies(WorldBattleCombat);
                    playersBefore = before.Players.Select(m => m.Hp).ToArray();
                    enemiesBefore = before.Enemies.Select(s => s.Hp).ToArray();
                    var fleeCandidate = WorldBattleCombat.LastFleeAttempt;
                    if (fleeCandidate is not null && !ReferenceEquals(fleeCandidate, previousAction.LastFleeAttempt))
                    {
                        presentedFlee = fleeCandidate;
                        break;
                    }
                    var actionCandidate = WorldBattleCombat.LastAction;
                    if (actionCandidate is not null && !ReferenceEquals(actionCandidate, previousAction.LastAction))
                    {
                        presented = actionCandidate;
                        if (!ReferenceEquals(WorldBattleCombat.LastCooperativeMagic, previousAction.LastCooperativeMagic))
                            cooperation = WorldBattleCombat.LastCooperativeMagic;
                        if (actionCandidate.Attacker == ClassicBattleSide.Player
                            && WorldBattleCombat.LastStealResult is { EnemySlot: >= 0 } steal
                            && !ReferenceEquals(steal, previousAction.LastStealResult)
                            && steal.EnemySlot < worldBattleTeam!.EnemySlots.Count)
                            theft = (steal, worldBattleTeam.EnemySlots[steal.EnemySlot].EnemyPosition);
                        break;
                    }
                    var simCandidate = WorldBattleCombat.LastSimulatedMagic;
                    if (simCandidate is not null && !ReferenceEquals(simCandidate, previousAction.LastSimulatedMagic))
                    { presentedSimulated = simCandidate; break; }
                }
                if (presented is null && presentedFlee is null && presentedSimulated is null)
                {
                    worldBattleCursor!.PresentedCombat = null;
                    if (lifecycle.PendingPause is not null) { BeginWorldBattleHook(); break; }
                    if (lifecycle.Result is not null || lifecycle.Settlement is not null || lifecycle.PendingPause is { Kind: "battleEnd" })
                    {
                        HandleWorldBattleVictoryBoundary();
                        return true;
                    }
                    WorldBattleMode = StoryBattlePresentation.AttackMenu;
                    break;
                }
                if (presentedFlee is { } flee)
                {
                    worldBattleNumbers.BeginAction();
                    worldBattleFeedbackBorn = true;
                    var origins = worldBattleVisual!.PlayerOrigins(WorldBattleCombat.Players.Count);
                    worldBattleFleeEscaped = flee.Escaped;
                    worldBattleFleeOrigin = origins[flee.PartyIndex];
                    worldBattleFleePartyIndex = flee.PartyIndex;
                    worldBattleEnemyPresentation = null;
                    worldBattlePlayerPresentation = null;
                    worldBattleAction = null;
                    WorldBattleMode = StoryBattlePresentation.Feedback;
                    worldBattlePoseClock = StoryBattlePoseClock.Start(now);
                    break;
                }
                if (presentedSimulated is { } simulated)
                {
                    worldBattleNumbers.BeginAction();
                    worldBattleFeedbackBorn = true;
                    EnqueueWorldSimulatedMagicNumbers(simulated, now);
                    if (ResolveWorldMagicVisual(lifecycle, simulated.MagicObjectId) is { } simVisual)
                    {
                        worldBattleEnemyPresentation = null;
                        worldBattlePlayerPresentation = null;
                        worldBattleSpellWasEnemy = false;
                        var simulatedCombat = WorldBattleCombat;
                        worldBattleAction = new(now, tick => CreateWorldSpellPresentation(
                            simVisual, casterIsPlayer: true, targetSlot: simulated.TargetSlot, simulatedCombat, tick),
                            worldBattleVisual!.PlayerOrigins(simulatedCombat.Players.Count), playersBefore, enemiesBefore);
                        WorldBattleMode = StoryBattlePresentation.Feedback;
                        worldBattlePoseClock = StoryBattlePoseClock.Start(now);
                    }
                    else
                    {
                        worldBattleCursor!.PresentedCombat = null;
                        if (lifecycle.PendingPause is not null) BeginWorldBattleHook();
                        else HandleWorldBattleVictoryBoundary();
                    }
                    break;
                }
                var action = presented!;
                var combat = WorldBattleCombat;
                var playerOrigins = worldBattleVisual!.PlayerOrigins(combat.Players.Count);
                var magicVisualSpec = action.MagicObjectId is int magicObjectId
                    ? ResolveWorldMagicVisual(lifecycle, magicObjectId) : null;
                if (magicVisualSpec is not null || cooperation is not null || action.ItemObjectId is not null || theft is not null
                    || action is { Attacker: ClassicBattleSide.Player, FriendlyFire: true })
                {
                    worldBattleNumbers.BeginAction();
                    worldBattleFeedbackBorn = false;
                    worldBattleEnemyPresentation = null;
                    worldBattlePlayerPresentation = null;
                    worldBattleSpellWasEnemy = action.Attacker == ClassicBattleSide.Enemy;
                    worldBattleCooperativeCast = cooperation is not null;
                    worldBattleAction = new(now, magicVisualSpec is null ? null : tick => CreateWorldSpellPresentation(
                        magicVisualSpec, action.Attacker == ClassicBattleSide.Player,
                        action.AttackAll ? -1 : action.TargetIndex, combat, tick), playerOrigins,
                        playersBefore, enemiesBefore, combat, magicVisualSpec, cooperation,
                        worldBattleSpellWasEnemy ? worldBattleTeam!.EnemySlots[action.ActorIndex] : null, theft);
                    if (!worldBattleSpellWasEnemy) AdvanceWorldBattleEnemies();
                    WorldBattleMode = StoryBattlePresentation.Feedback;
                    worldBattlePoseClock = StoryBattlePoseClock.Start(now);
                    break;
                }
                bool enemyHitsPlayer = action.Attacker == ClassicBattleSide.Enemy && !action.FriendlyFire
                    && action.ActorIndex >= 0 && action.ActorIndex < worldBattleTeam!.EnemySlots.Count
                    && action.TargetIndex >= 0 && action.TargetIndex < combat.Players.Count;
                var actingEnemy = enemyHitsPlayer ? worldBattleTeam!.EnemySlots[action.ActorIndex] : null;
                worldBattleEnemyPresentation = actingEnemy is null ? null : new StoryEnemyAttackPresentation(
                    actingEnemy.IdleFrames, actingEnemy.MagicFrames, actingEnemy.AttackFrames, actingEnemy.ActWaitFrames,
                    playerOrigins[action.TargetIndex], actingEnemy.EnemyPosition,
                    playersBefore[action.TargetIndex], combat.Players[action.TargetIndex].Hp,
                    combat.Players[action.TargetIndex].MaxHp, action, worldBattleEnemyIdle![action.ActorIndex].Frame);
                bool enemyHitsEnemy = action.Attacker == ClassicBattleSide.Enemy && action.FriendlyFire
                    && action.ActorIndex >= 0 && action.ActorIndex < worldBattleTeam!.EnemySlots.Count
                    && action.TargetIndex >= 0 && action.TargetIndex < worldBattleTeam.EnemySlots.Count;
                if (enemyHitsEnemy)
                {
                    var attackerSlot = worldBattleTeam!.EnemySlots[action.ActorIndex];
                    var targetSlot = worldBattleTeam.EnemySlots[action.TargetIndex];
                    int frame0Height = targetSlot.EnemySprite?.Frames.FirstOrDefault(f => f.Index == 0)?.Height
                        ?? targetSlot.EnemySprite?.Frames.FirstOrDefault()?.Height
                        ?? 0;
                    worldBattleEnemyFriendlyFirePresentation = new StoryEnemyFriendlyFirePresentation(
                        action.ActorIndex, action.TargetIndex, attackerSlot.EnemyPosition, targetSlot.EnemyPosition, frame0Height);
                }
                else
                {
                    worldBattleEnemyFriendlyFirePresentation = null;
                }
                worldBattlePlayerPresentation = null;
                worldBattleAction = null;
                worldBattleCustomFeedbackDuration = 0;
                if (action.Attacker == ClassicBattleSide.Player && !action.TargetsAlly && !action.FriendlyFire)
                {
                    var validTargets = combat.LastActionTargets
                        .Where(r => r.TargetIndex >= 0 && r.TargetIndex < worldBattleTeam!.EnemySlots.Count)
                        .ToArray();
                    if (action.AttackAll && validTargets.Length > 0)
                    {
                        worldBattlePlayerPresentation = new StoryPlayerAttackAllPresentation(
                            playerOrigins[action.ActorIndex],
                            validTargets.Select(r => (Vector2)worldBattleTeam!.EnemySlots[r.TargetIndex].EnemyPosition).ToArray(),
                            validTargets.Select(r => r.TargetIndex).ToArray(),
                            validTargets.Select(r => enemiesBefore[r.TargetIndex]).ToArray(),
                            validTargets.Select(r => combat.Enemies[r.TargetIndex].Hp).ToArray(),
                            StoryEnemyAttackPresentation.RestFrame(combat.Players[action.ActorIndex].Hp, combat.Players[action.ActorIndex].MaxHp),
                            action.DualAttack, action.SecondStrike);
                    }
                    else if (action.TargetIndex >= 0 && action.TargetIndex < worldBattleTeam!.EnemySlots.Count)
                    {
                        worldBattlePlayerPresentation = new StoryPlayerAttackPresentation(
                            playerOrigins[action.ActorIndex],
                            worldBattleTeam!.EnemySlots[action.TargetIndex].EnemyPosition,
                            enemiesBefore[action.TargetIndex], combat.Enemies[action.TargetIndex].Hp,
                            StoryEnemyAttackPresentation.RestFrame(combat.Players[action.ActorIndex].Hp, combat.Players[action.ActorIndex].MaxHp));
                    }
                }
                worldBattleNumbers.BeginAction();
                if (worldBattleEnemyPresentation is null && worldBattlePlayerPresentation is null)
                {
                    worldBattleCustomFeedbackDuration = 4;
                    worldBattleFeedbackBorn = true;
                    EnqueueWorldHpDeltaNumbers(playersBefore, enemiesBefore, combat, playerOrigins, now);
                }
                else
                {
                    worldBattleFeedbackBorn = false;
                    worldBattleFeedbackBeforeHp = action.Attacker == ClassicBattleSide.Player
                        ? (action.TargetIndex >= 0 && action.TargetIndex < enemiesBefore.Length ? enemiesBefore[action.TargetIndex] : 0)
                        : (action.TargetIndex >= 0 && action.TargetIndex < playersBefore.Length ? playersBefore[action.TargetIndex] : 0);
                    worldBattleFeedbackEnemiesBefore = enemiesBefore;
                }
                WorldBattleMode = StoryBattlePresentation.Feedback;
                worldBattlePoseClock = StoryBattlePoseClock.Start(now);
                AdvanceWorldBattleGesture(0);
                break;
            }

            case StoryBattlePresentation.Feedback:
            {
                if (worldBattleAction is not null)
                {
                    if (worldBattleAction.Advance(now)) AdvanceWorldBattleEnemies();
                    if (!worldBattleFeedbackBorn && worldBattleAction.ResultVisible)
                    {
                        // fight.c:3980 backs up HP after cooperative payment. Keep the original
                        // panel snapshot for staging, but don't float the party's cost as damage.
                        EnqueueWorldHpDeltaNumbers(worldBattleCooperativeCast ? [] : worldBattleAction.PlayersBefore, worldBattleAction.EnemiesBefore,
                            WorldBattleCombat, worldBattleVisual!.PlayerOrigins(WorldBattleCombat.Players.Count), now);
                        worldBattleFeedbackBorn = true;
                    }
                    if (worldBattleBaseScreenWave + (worldBattleAction.Spell?.AddedWave ?? 0) > 0)
                        worldBattleWavePhase = (worldBattleWavePhase + 1) & 0xFF;
                    if (!worldBattleAction.IsCompleted) break;
                    if (worldBattleAction.HasSpell) WorldBattleSpellCompletions++;
                    worldBattleAction = null;
                    if (worldBattleSpellWasEnemy) AdvanceWorldBattleEnemies();
                    worldBattleSpellWasEnemy = false;
                }
                else
                {
                    var nextPose = worldBattlePoseClock.Advance(now);
                    if (nextPose == worldBattlePoseClock) break;
                    worldBattlePoseClock = nextPose;
                    if (worldBattleBaseScreenWave > 0)
                        worldBattleWavePhase = (worldBattleWavePhase + 1) & 0xFF;
                    long poses = worldBattleFleeOrigin is not null
                        ? (worldBattleFleeEscaped ? StoryPlayerEscapePresentation.Duration : StoryPlayerFleePresentation.Duration)
                        : worldBattleEnemyPresentation?.Duration
                            ?? worldBattleEnemyFriendlyFirePresentation?.Duration
                            ?? (worldBattlePlayerPresentation is not null ? StoryPlayerAttackPresentation.Duration : Math.Max(1, worldBattleCustomFeedbackDuration));
                    if (worldBattlePoseClock.Pose < poses)
                    {
                        AdvanceWorldBattleGesture(worldBattlePoseClock.Pose);
                        break;
                    }
                    if (worldBattleEnemyPresentation is not null || worldBattleEnemyFriendlyFirePresentation is not null)
                        AdvanceWorldBattleEnemies();
                    worldBattleEnemyFriendlyFirePresentation = null;
                }
                worldBattleCursor!.PresentedCombat = null;
                if (worldBattleFleeOrigin is not null) { worldBattleFleeOrigin = null; worldBattleFleeEscaped = false; }
                if (lifecycle.Result is not null || lifecycle.Settlement is not null || lifecycle.PendingPause is { Kind: "battleEnd" })
                {
                    HandleWorldBattleVictoryBoundary();
                    return true;
                }
                if (lifecycle.PendingPause is not null)
                {
                    BeginWorldBattleHook();
                    break;
                }
                worldBattleOuterDue = true;
                WorldBattleMode = WorldBattleCombat.Phase == ClassicBattlePhase.Selecting
                    ? StoryBattlePresentation.AttackMenu : StoryBattlePresentation.Resolving;
                break;
            }

            case StoryBattlePresentation.Settlement:
                bool settlementTap = IsMobilePlatform && ConsumePendingDirectTouchOrSkip();
                bool advanceSettlement = confirm || settlementTap;
                bool bossRewards = worldBattleRequest.IsBoss && worldBattleSettlementPages![worldBattleSettlementStage] is StoryBattleSettlementPage.Rewards;
                if (advanceSettlement || unchecked(now - worldBattleSettlementShownAt) >= (bossRewards ? 5500u : 3000u))
                {
                    MainLog.WorldBattleSettlementPageAdvanced(logger, worldBattleSettlementStage, advanceSettlement,
                        worldBattleSettlementShownAt, previousTick, now);
                    worldBattleSettlementStage++;
                    if (worldBattleSettlementStage < worldBattleSettlementPages!.Count)
                    {
                        worldBattleSettlementShownAt = now;
                        PresentWorldBattleSettlement();
                    }
                    else
                    {
                        worldBattleSettlementPages = null;
                        HandleWorldBattleVictoryBoundary();
                        return true;
                    }
                }
                break;

            case StoryBattlePresentation.HookDialogue:
                if (StepBattlePause(worldBattleRequest, worldBattleCursor!, now)) return true;
                if (HasBattleAction(worldBattleRequest, worldBattleCursor!))
                    WorldBattleMode = StoryBattlePresentation.Resolving;
                else HandleWorldBattleVictoryBoundary();
                break;
            case StoryBattlePresentation.RoundBoundary:
                ContinueBattleRound(worldBattleRequest, worldBattleCursor!);
                HandleWorldBattleVictoryBoundary();
                break;
        }        if (worldBattleView is not null && WorldBattleMode is { } activeMode)
        {
            PresentWorldBattleFrame(activeMode);
        }
        return true;
    }

    private void BeginNativeBattlePresentation(TriggerBattleRequest pending, Color[] palette,
        CheckedBattleVisualProfile visual, AudioStateMachine audio, Pal.Core.Cutscene.IndexedCanvas64K canvas, uint now)
    {
        var maxHps = pending.Session.Current.Players.Select(player => player.MaxHp).ToArray();
        var playerNames = pending.Session.Current.Players.Select(player => player.RoleId).Select((roleId, idx) =>
        {
            var role = worldCampaign!.Data.Roles.FirstOrDefault(r => r.RoleId == roleId);
            return role is not null && role.NameWord > 0
                && worldCampaign.Words.TryGetValue(role.NameWord, out string? name) && !string.IsNullOrWhiteSpace(name)
                ? name : $"P{idx + 1}";
        }).ToArray();
        var view = StoryBattleViewFactory();
        try
        {
            if (worldCompositor is not null) view.AttachCompositor(worldCompositor);
            view.Initialize(
                palette,
                dynamicFont,
                worldCampaign!.Words,
                maxHps,
                visual,
                pending.EnemyTeamId,
                playerNames, worldCampaign);
        }
        catch { view.ReleaseTextures(); view.Free(); throw; }
        audio.EnterBattle();
        view.AttachAudio(audio);
        worldBattleAudio = audio;
        worldBattleRequest = pending;
        if (dynamicSession is not null) SyncShakeRequest(dynamicSession.World);
        worldBattleCursor = new(pending.Id, worldBattleScriptUpdates,
            dynamicSession?.World.CaptureBattleScreen() ?? new ScreenScriptFacts(), canvas)
        {
            ActivePaletteId = dynamicSession?.World.PaletteId ?? worldAppliedPaletteId,
            ActiveNightPalette = dynamicSession?.World.NightPalette ?? worldAppliedNightPalette,
            NeedToFadeIn = dynamicSession?.World.NeedToFadeIn ?? false
        };
        worldBattleVisual = visual;
        worldBattleView = view;
        view.SyncEnemies(pending.Session.Current);
        AdvanceWorldBattleEnemies(); AdvanceWorldBattleEnemies();
        worldBattleOuterClock = StoryBattlePoseClock.Start(now);
        worldBattleOuterDue = false;
        worldBattlePendingCommand = WorldBattlePendingTargetCommand.Attack;
        worldBattleMagicChoices.Clear(); worldBattleItemChoices.Clear();
        worldBattleMagicIndex = worldBattleItemIndex = worldBattleAllySlot = 0;
        worldBattleCustomFeedbackDuration = 0;
        worldBattleSettlementPresented = false;
        worldBattleSettlementPages = null;
        worldBattleTargetSlot = 0;
        worldBattleDirection = BattleHudCommand.Attack;
        logicalInput.ClearEdges();
        worldBattleFleeOrigin = null; worldBattleFleeEscaped = false;
        worldBattleEnemyPresentation = null; worldBattleEnemyFriendlyFirePresentation = null;
        worldBattlePlayerPresentation = null;
        worldBattleAction = null; worldBattleSpellWasEnemy = false;
        worldBattleBaseScreenWave = worldCampaign!.GetBattlefieldScreenWave(pending.Setup.Configuration.Battlefield);
        worldBattleWavePhase = 0;
        worldBattleNumbers.Clear();
        worldBattleFeedbackBorn = false;
        worldBattleFeedbackBeforeHp = 0;
        worldBattleFeedbackEnemiesBefore = [];
        WorldBattleMode = StoryBattlePresentation.AttackMenu;
        ClearHeldExplorationDirections();
        Display?.SetProcess(false);
        if (worldCompositor is not null) worldCompositor.Visible = true;
        AddGameCanvasChild(view);
        if (IsMobilePlatform && view.Compositor is not null)
        {
            FreeMobileBattleHud();
            mobileBattleHud = new PalMobileBattleHud(view.Compositor.Palette);
            mobileBattleHud.ActionRequested += HandleMobileBattleHudAction;
            AddGameCanvasChild(mobileBattleHud);
        }
        bool hideClassic = IsMobilePlatform && mobileBattleHud is not null && MobileSettings.TouchHudVisibility != Core.Settings.TouchHudVisibility.Hidden;
        view.Present(pending.Session.Current, WorldBattleMode.Value, view.EnemyIdle, highlightedEnemySlot: worldBattleTargetSlot,
            baseScreenWave: worldBattleBaseScreenWave, wavePhase: worldBattleWavePhase, hudTickMs: now,
            cooperativeMagicAvailable: pending.Session.QueryDirectIntent().CanCooperate,
            hideClassicHud: hideClassic);
        SyncMobileBattleHud(WorldBattleMode.Value);
    }

    private void HandleMobileBattleHudAction(MobileBattleHudAction action)
    {
        if (worldBattleRequest is null) return;
        pendingMobileBattleHudActions.Enqueue(action);
    }

    private void DrainPendingMobileBattleHudActions()
    {
        while (pendingMobileBattleHudActions.Count > 0)
        {
            var action = pendingMobileBattleHudActions.Dequeue();
            if (worldBattleRequest is null)
                break;
            ExecuteMobileBattleHudAction(action);
        }
    }

    private void ExecuteMobileBattleHudAction(MobileBattleHudAction action)
    {
        if (worldBattleRequest is null) return;
        switch (action.Kind)
        {
            case MobileBattleHudActionKind.SubmitAttack:
                SubmitWorldBattleAttack(action.TargetSlot);
                break;
            case MobileBattleHudActionKind.SubmitMagic:
                SubmitWorldBattleMagic(action.ObjectId, action.TargetSlot);
                break;
            case MobileBattleHudActionKind.SubmitCooperativeMagic:
                SubmitWorldBattleCooperativeMagic(action.TargetSlot);
                break;
            case MobileBattleHudActionKind.SubmitItem:
                SubmitWorldBattleItem(action.ObjectId, action.TargetSlot, action.IsThrow);
                break;
            case MobileBattleHudActionKind.SubmitDefend:
                SubmitWorldBattleDefend();
                break;
            case MobileBattleHudActionKind.SubmitFlee:
                SubmitWorldBattleFlee();
                break;
            case MobileBattleHudActionKind.SetAutoBattle:
                SetWorldBattleAutoBattle(action.AutoBattleEnabled);
                break;
            case MobileBattleHudActionKind.CancelSelection:
                CancelWorldBattleSelection();
                break;
        }
    }

    private void SyncMobileBattleHud(StoryBattlePresentation activeMode)
    {
        if (mobileBattleHud is null || worldBattleRequest is null || worldBattleView is null)
            return;

        bool visible = IsMobilePlatform
            && MobileSettings.TouchHudVisibility != Core.Settings.TouchHudVisibility.Hidden
            && activeMode is not (StoryBattlePresentation.Settlement or StoryBattlePresentation.HookDialogue);

        var catalog = QueryWorldBattleDirectIntent();
        var combat = WorldBattleCombat;
        var partyCards = new MobileBattlePartyCard[combat.Players.Count];
        for (int i = 0; i < combat.Players.Count; i++)
        {
            var member = combat.Players[i];
            int nameWord = worldCampaign is not null ? worldCampaign.ResolveRoleNameWord(member.RoleId) : 0;
            string name = nameWord > 0 && worldCampaign!.Words.TryGetValue(nameWord, out string? w) && !string.IsNullOrWhiteSpace(w)
                ? w : $"P{i + 1}";
            var statuses = new List<BattleStatus>();
            for (int s = 0; s < member.Statuses.Count && s <= (int)BattleStatus.DualAttack; s++)
            {
                if (member.Statuses[s] > 0)
                    statuses.Add((BattleStatus)s);
            }
            partyCards[i] = new MobileBattlePartyCard(
                PartyIndex: member.PartyIndex,
                RoleId: member.RoleId,
                Name: name,
                Hp: member.Hp,
                MaxHp: member.MaxHp,
                Mp: member.Mp,
                MaxMp: member.MaxMp,
                IsSelecting: combat.SelectingPlayerIndex == i && !combat.AutoBattle,
                IsDefending: member.IsDefending,
                IsPoisoned: member.PoisonColor.HasValue,
                IsDead: member.Hp <= 0,
                ActiveStatuses: statuses);
        }

        string ResolveBattleWord(int id) =>
            worldCampaign is not null && worldCampaign.Words.TryGetValue(id, out string? word) && !string.IsNullOrWhiteSpace(word)
                ? word : $"#{id}";

        mobileBattleHud.Present(
            catalog,
            partyCards,
            worldBattleView.EnemyTargetHotzones,
            worldBattleView.AllyTargetHotzones,
            ResolveBattleWord,
            dynamicFont,
            MobileSettings.TouchHudOpacity,
            MobileSettings.HapticsEnabled,
            visible);
    }

    // =========================================================================
    // Direct-intent battle host bridge (#666, shared by PC keyboard & #667 HUD)
    // =========================================================================

    /// <summary>Side-effect-free direct-intent query for the active world battle.</summary>
    public BattleDirectIntentCatalog QueryWorldBattleDirectIntent(int? partyIndex = null) =>
        worldBattleRequest?.Session.QueryDirectIntent(partyIndex) ?? BattleDirectIntentCatalog.Empty;

    public BattleDirectIntentResult SubmitWorldBattleAttack(int targetSlot = -1)
    {
        if (!TryGetDirectBattleSession(out var session, out int selecting, out var failure))
            return failure;
        return FinalizeDirectBattleResult(session.TrySubmitAttack(selecting, targetSlot));
    }

    public BattleDirectIntentResult SubmitWorldBattleMagic(int magicObjectId, int targetSlot = -1)
    {
        if (!TryGetDirectBattleSession(out var session, out int selecting, out var failure))
            return failure;
        return FinalizeDirectBattleResult(session.TrySubmitMagic(selecting, magicObjectId, targetSlot));
    }

    public BattleDirectIntentResult SubmitWorldBattleCooperativeMagic(int targetSlot = -1)
    {
        if (!TryGetDirectBattleSession(out var session, out int selecting, out var failure))
            return failure;
        return FinalizeDirectBattleResult(session.TrySubmitCooperativeMagic(selecting, targetSlot));
    }

    public BattleDirectIntentResult SubmitWorldBattleItem(int itemObjectId, int targetSlot = -1, bool isThrow = false)
    {
        if (!TryGetDirectBattleSession(out var session, out int selecting, out var failure))
            return failure;
        return FinalizeDirectBattleResult(session.TrySubmitItem(selecting, itemObjectId, targetSlot, isThrow));
    }

    public BattleDirectIntentResult SubmitWorldBattleDefend()
    {
        if (!TryGetDirectBattleSession(out var session, out int selecting, out var failure))
            return failure;
        return FinalizeDirectBattleResult(session.TrySubmitDefend(selecting));
    }

    public BattleDirectIntentResult SubmitWorldBattleFlee()
    {
        if (!TryGetDirectBattleSession(out var session, out int selecting, out var failure))
            return failure;
        return FinalizeDirectBattleResult(session.TrySubmitFlee(selecting));
    }

    public BattleDirectIntentResult SetWorldBattleAutoBattle(bool enabled)
    {
        if (worldBattleRequest is null)
            return new(BattleDirectIntentStatus.NotSelecting, "No active world battle.");
        var session = worldBattleRequest.Session;
        if (!enabled)
        {
            if (session.Result is not null || session.Settlement is not null)
                return new(BattleDirectIntentStatus.Finished, "Battle has already finished.");
            if (session.PendingPause is { Category: not BattlePauseCategory.RoundBoundary })
            {
                if (worldBattleCursor is not null)
                    worldBattleCursor.CancelAutoAttack = true;
                return new(BattleDirectIntentStatus.Accepted);
            }
            var disabled = session.TrySetAutoBattle(false);
            if (disabled.Accepted && WorldBattleMode == StoryBattlePresentation.AttackMenu)
                worldBattleDirection = BattleHudCommand.Attack;
            return disabled;
        }

        if (WorldBattleMode is not (StoryBattlePresentation.AttackMenu or StoryBattlePresentation.MiscMenu
            or StoryBattlePresentation.MagicMenu or StoryBattlePresentation.ItemMenu
            or StoryBattlePresentation.TargetMenu or StoryBattlePresentation.AllyTargetMenu))
            return new(BattleDirectIntentStatus.NotSelecting, "Auto-battle can only be enabled during command selection.");
        return FinalizeDirectBattleResult(session.TrySetAutoBattle(true));
    }

    public BattleDirectIntentResult CancelWorldBattleSelection()
    {
        if (worldBattleRequest is null)
            return new(BattleDirectIntentStatus.NotSelecting, "No active world battle.");

        switch (WorldBattleMode)
        {
            case StoryBattlePresentation.MiscMenu:
            case StoryBattlePresentation.MagicMenu:
            case StoryBattlePresentation.ItemMenu:
                worldBattlePendingCommand = WorldBattlePendingTargetCommand.Attack;
                WorldBattleMode = StoryBattlePresentation.AttackMenu;
                return new(BattleDirectIntentStatus.Accepted);
            case StoryBattlePresentation.AllyTargetMenu:
                if (worldBattlePendingCommand == WorldBattlePendingTargetCommand.CooperativeMagic)
                {
                    worldBattlePendingCommand = WorldBattlePendingTargetCommand.Attack;
                    WorldBattleMode = StoryBattlePresentation.AttackMenu;
                }
                else
                {
                    WorldBattleMode = worldBattlePendingCommand == WorldBattlePendingTargetCommand.Magic
                        ? StoryBattlePresentation.MagicMenu : StoryBattlePresentation.ItemMenu;
                }
                return new(BattleDirectIntentStatus.Accepted);
            case StoryBattlePresentation.TargetMenu:
                WorldBattleMode = worldBattlePendingCommand switch
                {
                    WorldBattlePendingTargetCommand.Magic => StoryBattlePresentation.MagicMenu,
                    WorldBattlePendingTargetCommand.ThrowItem => StoryBattlePresentation.ItemMenu,
                    _ => StoryBattlePresentation.AttackMenu,
                };
                if (WorldBattleMode == StoryBattlePresentation.AttackMenu)
                    worldBattlePendingCommand = WorldBattlePendingTargetCommand.Attack;
                return new(BattleDirectIntentStatus.Accepted);
            case StoryBattlePresentation.AttackMenu:
                worldBattleDirection = BattleHudCommand.Attack;
                return worldBattleRequest.Session.TryCancelSelection();
            default:
                return new(BattleDirectIntentStatus.NotSelecting, "Battle is not currently selecting a command.");
        }
    }

    private bool TryGetDirectBattleSession(out BattleSession session, out int selecting, out BattleDirectIntentResult failure)
    {
        if (worldBattleRequest is null)
        {
            session = null!;
            selecting = -1;
            failure = new(BattleDirectIntentStatus.NotSelecting, "No active world battle.");
            return false;
        }
        session = worldBattleRequest.Session;
        if (session.Result is not null)
        {
            selecting = -1;
            failure = new(BattleDirectIntentStatus.Finished, "Battle has already finished.");
            return false;
        }
        if (session.PendingPause is not null)
        {
            selecting = -1;
            failure = new(BattleDirectIntentStatus.Paused, "A presentation receipt or choice is pending.");
            return false;
        }
        if (session.Current.Phase != ClassicBattlePhase.Selecting || session.Current.SelectingPlayerIndex is not int idx)
        {
            selecting = -1;
            failure = new(BattleDirectIntentStatus.NotSelecting, "Battle is not currently selecting a command.");
            return false;
        }
        selecting = idx;
        failure = default;
        return true;
    }

    private BattleDirectIntentResult FinalizeDirectBattleResult(BattleDirectIntentResult result)
    {
        if (!result.Accepted)
            return result;
        worldBattleDirection = BattleHudCommand.Attack;
        worldBattlePendingCommand = WorldBattlePendingTargetCommand.Attack;
        WorldBattleMode = WorldBattleCombat.Phase == ClassicBattlePhase.Resolving
            ? StoryBattlePresentation.Resolving : StoryBattlePresentation.AttackMenu;
        return result;
    }

    private void PresentWorldBattleFrame(StoryBattlePresentation activeMode)
    {
        var combat = WorldBattleCombat;
        if (activeMode == StoryBattlePresentation.Settlement)
        {
            PresentWorldBattleSettlement();
            return;
        }
        StoryEnemyAttackSnapshot? enemySnap = null;
        StoryEnemyFriendlyFireSnapshot? enemyFriendlyFireSnap = null;
        StoryPlayerAttackSnapshot? playerSnap = null;
        StoryPlayerFleeSnapshot? fleeSnap = null;
        IReadOnlyList<StoryPlayerFleeSnapshot>? escapeSnap = null;
        int? feedbackWord = null;
        if (activeMode == StoryBattlePresentation.Feedback)
        {
            if (worldBattleFleeOrigin is { } fleeOriginPos)
            {
                if (worldBattleFleeEscaped)
                    escapeSnap = StoryPlayerEscapePresentation.At(worldBattlePoseClock.Pose, combat.Players);
                else
                {
                    fleeSnap = StoryPlayerFleePresentation.At(worldBattlePoseClock.Pose, fleeOriginPos, worldBattleFleePartyIndex);
                    if (worldBattlePoseClock.Pose >= StoryPlayerFleePresentation.LabelPose)
                        feedbackWord = PalStoryBattleView.EscapeFailWord;
                }
            }
            else if (worldBattleEnemyPresentation is not null)
            {
                enemySnap = worldBattleEnemyPresentation.At(worldBattlePoseClock.Pose);
            }
            else if (worldBattleEnemyFriendlyFirePresentation is not null)
            {
                enemyFriendlyFireSnap = worldBattleEnemyFriendlyFirePresentation.At(worldBattlePoseClock.Pose);
            }
            else if (worldBattlePlayerPresentation is not null)
            {
                playerSnap = worldBattlePlayerPresentation.At(worldBattlePoseClock.Pose, worldBattleEffectEnemyHeight);
            }

            if (fleeSnap is null && worldBattleAction is null && combat.LastAction is { } action)
            {
                bool playerHit = worldBattlePlayerPresentation is not null && worldBattlePoseClock.Pose >= 7;
                bool enemyEnqueue = worldBattleEnemyPresentation is { } enemy && worldBattlePoseClock.Pose >= enemy.ImpactPose - 1;
                if (!worldBattleFeedbackBorn && (playerHit || enemyEnqueue))
                {
                    var origins = worldBattleVisual!.PlayerOrigins(combat.Players.Count);
                    if (playerHit && action.AttackAll)
                    {
                        foreach (var record in combat.LastActionTargets)
                        {
                            if (record.TargetIndex < 0 || record.TargetIndex >= worldBattleTeam!.EnemySlots.Count) continue;
                            Vector2 target = worldBattleTeam.EnemySlots[record.TargetIndex].EnemyPosition;
                            target.Y = Math.Max(10, target.Y - 115);
                            int beforeHp = record.TargetIndex < worldBattleFeedbackEnemiesBefore.Length
                                ? worldBattleFeedbackEnemiesBefore[record.TargetIndex] : 0;
                            worldBattleNumbers.EnqueueAction(beforeHp, record, target, worldBattleNow, pending: true);
                        }
                        worldBattleFeedbackBorn = true;
                    }
                    else
                    {
                        Vector2 target = playerHit
                            ? worldBattleTeam!.EnemySlots[action.TargetIndex].EnemyPosition
                            : origins[action.TargetIndex];
                        target.Y = Math.Max(10, target.Y - (playerHit ? 115 : 75));
                        worldBattleNumbers.EnqueueAction(worldBattleFeedbackBeforeHp, action, target, worldBattleNow, pending: true);
                        worldBattleFeedbackBorn = true;
                    }
                }
                if ((worldBattlePlayerPresentation is not null && worldBattlePoseClock.Pose >= 8)
                    || enemySnap is { ResultVisible: true })
                {
                    worldBattleNumbers.RevealPending();
                }
            }
        }
        int? resolvedFeedbackWord = fleeSnap is null ? worldBattleNumbers.LabelAt(worldBattleNow) : feedbackWord;
        BattleHudCommand activeHudCmd = activeMode switch
        {
            StoryBattlePresentation.AttackMenu => worldBattleDirection,
            StoryBattlePresentation.MiscMenu => BattleHudCommand.Misc,
            StoryBattlePresentation.MagicMenu => BattleHudCommand.Magic,
            StoryBattlePresentation.ItemMenu => BattleHudCommand.Item,
            StoryBattlePresentation.TargetMenu or StoryBattlePresentation.AllyTargetMenu => worldBattlePendingCommand switch
            {
                WorldBattlePendingTargetCommand.Magic => BattleHudCommand.Magic,
                WorldBattlePendingTargetCommand.CooperativeMagic => BattleHudCommand.CooperativeMagic,
                WorldBattlePendingTargetCommand.UseItem or WorldBattlePendingTargetCommand.ThrowItem => BattleHudCommand.Item,
                _ => BattleHudCommand.Attack,
            },
            _ => BattleHudCommand.Attack,
        };
        bool hideClassic = IsMobilePlatform
            && mobileBattleHud is not null
            && MobileSettings.TouchHudVisibility != Core.Settings.TouchHudVisibility.Hidden
            && activeMode is not (StoryBattlePresentation.Settlement or StoryBattlePresentation.HookDialogue);

        var presentedMode = activeMode;
        int highlightedEnemy = worldBattleTargetSlot;
        int highlightedAlly = worldBattleAllySlot;
        if (hideClassic && mobileBattleHud?.CurrentSnapshot?.TargetSelection is { IsAllTargets: false } mobileTarget)
        {
            if (mobileTarget.TargetsAlly)
            {
                presentedMode = StoryBattlePresentation.AllyTargetMenu;
                highlightedAlly = mobileTarget.SelectedTargetSlot;
            }
            else
            {
                presentedMode = StoryBattlePresentation.TargetMenu;
                highlightedEnemy = mobileTarget.SelectedTargetSlot;
            }
        }

        worldBattleView!.Present(
            combat,
            presentedMode,
            worldBattleEnemyIdle!,
            enemyPresentation: enemySnap,
            playerPresentation: playerSnap,
            numberDigits: worldBattleNumbers.At(worldBattleNow),
            feedbackWord: resolvedFeedbackWord,
            highlightedEnemySlot: highlightedEnemy,
            fleePresentation: fleeSnap,
            escapePresentation: escapeSnap,
            spellPresentation: activeMode == StoryBattlePresentation.Feedback ? worldBattleAction?.Spell : null,
            actionPoses: activeMode == StoryBattlePresentation.Feedback ? worldBattleAction?.Poses : null,
            loot: activeMode == StoryBattlePresentation.Feedback ? worldBattleAction?.Loot : null,
            baseScreenWave: worldBattleBaseScreenWave,
            wavePhase: worldBattleWavePhase,
            commandMenuLabel: BuildWorldBattleCommandMenuLabel(activeMode),
            highlightedAllySlot: highlightedAlly,
            activeCommand: activeHudCmd,
            enemyFriendlyFirePresentation: enemyFriendlyFireSnap, hudTickMs: worldBattleNow,
            cooperativeMagicAvailable: worldBattleRequest?.Session.QueryDirectIntent().CanCooperate ?? false,
            hideClassicHud: hideClassic);
        SyncMobileBattleHud(activeMode);
    }

    private BattleMagicVisualSpec? ResolveWorldMagicVisual(BattleSession lifecycle, int magicObjectId)
    {
        if (worldBattleVisual is not null && worldBattleVisual.MagicVisuals.TryGetValue(magicObjectId, out var prepared))
            return prepared;
        if (worldCampaign?.ProjectMagicVisual(magicObjectId) is { } projected)
            return projected;
        return lifecycle.ProjectMagicVisual(magicObjectId);
    }

    private void EnqueueWorldHpDeltaNumbers(
        int[] playersBefore,
        int[] enemiesBefore,
        ClassicBattleView combat,
        IReadOnlyList<Vector2I> playerOrigins,
        uint now)
    {
        int playerCount = Math.Min(playersBefore.Length, Math.Min(combat.Players.Count, playerOrigins.Count));
        for (int i = 0; i < playerCount; i++)
        {
            int delta = combat.Players[i].Hp - playersBefore[i];
            if (delta == 0) continue;
            Vector2 pos = playerOrigins[i];
            pos.Y = Math.Max(10, pos.Y - 75);
            worldBattleNumbers.Enqueue(
                (ushort)Math.Min(ushort.MaxValue, Math.Abs(delta)),
                pos - new Vector2(9, 0),
                delta < 0 ? StoryNumberColor.Blue : StoryNumberColor.Yellow,
                now,
                pending: false);
        }
        int enemyCount = Math.Min(enemiesBefore.Length, Math.Min(combat.Enemies.Count, worldBattleTeam!.EnemySlots.Count));
        for (int s = 0; s < enemyCount; s++)
        {
            int delta = combat.Enemies[s].Hp - enemiesBefore[s];
            if (delta == 0) continue;
            Vector2 pos = worldBattleTeam.EnemySlots[s].EnemyPosition;
            pos.Y = Math.Max(10, pos.Y - 115);
            worldBattleNumbers.Enqueue(
                (ushort)Math.Min(ushort.MaxValue, Math.Abs(delta)),
                pos - new Vector2(9, 0),
                delta < 0 ? StoryNumberColor.Blue : StoryNumberColor.Yellow,
                now,
                pending: false);
        }
    }

    private void EnqueueWorldSimulatedMagicNumbers(BattleSimulatedMagicEvent simulated, uint now)
    {
        if (worldBattleTeam is null) return;
        foreach (var (slot, damage) in simulated.DamageBySlot)
        {
            if (damage == 0 || slot < 0 || slot >= worldBattleTeam.EnemySlots.Count) continue;
            Vector2 pos = worldBattleTeam.EnemySlots[slot].EnemyPosition;
            pos.Y = Math.Max(10, pos.Y - 115);
            worldBattleNumbers.Enqueue(
                (ushort)Math.Min(ushort.MaxValue, Math.Abs(damage)),
                pos - new Vector2(9, 0),
                damage > 0 ? StoryNumberColor.Blue : StoryNumberColor.Yellow,
                now,
                pending: false);
        }
    }

    private static RuntimeObjectUnionTable? ResolveWorldObjectTable(NativeWorldManifest? manifest, NativeCampaignData? campaign) =>
        manifest?.ObjectTable is { Records.Count: > 0 } ? manifest.ObjectTable : campaign?.ObjectTable ?? manifest?.ObjectTable;

    private void PopulateWorldBattleMagicChoices(BattleSession lifecycle, int partyIndex)
    {
        worldBattleMagicChoices.Clear();
        worldBattleMagicChoices.AddRange(lifecycle.QueryCommands(partyIndex).Options
            .Where(option => option.Command.Kind == BattleCommandKind.Magic).Select(option => option.Command.ObjectId).Distinct());
    }

    private void PopulateWorldBattleItemChoices(BattleSession lifecycle, int partyIndex)
    {
        worldBattleItemChoices.Clear();
        worldBattleItemOptions = lifecycle.QueryCommands(partyIndex).Options
            .Where(option => option.Command.Kind is BattleCommandKind.UseItem or BattleCommandKind.ThrowItem)
            .GroupBy(option => option.Command.ObjectId).SelectMany(group =>
            {
                // I retains its established use-first / throw-only route. T exposes every throw,
                // including dual-purpose items, without re-reading or reinterpreting item flags.
                var kind = worldBattleItemKind == BattleCommandKind.ThrowItem ? BattleCommandKind.ThrowItem
                    : group.Any(option => option.Command.Kind == BattleCommandKind.UseItem) ? BattleCommandKind.UseItem : BattleCommandKind.ThrowItem;
                return group.Where(option => option.Command.Kind == kind);
            }).ToArray();
        worldBattleItemChoices.AddRange(worldBattleItemOptions.Select(option => option.Command.ObjectId).Distinct());
    }

    private void OpenWorldBattleCommandTargets(BattleSession lifecycle, IReadOnlyList<BattleCommandOption> options)
    {
        if (options.Count == 0) return;
        var first = options[0];
        worldBattlePendingOptions = options;
        worldBattlePendingCommand = first.Command.Kind switch
        {
            BattleCommandKind.Magic => WorldBattlePendingTargetCommand.Magic,
            BattleCommandKind.CooperativeMagic => WorldBattlePendingTargetCommand.CooperativeMagic,
            BattleCommandKind.UseItem => WorldBattlePendingTargetCommand.UseItem,
            BattleCommandKind.ThrowItem => WorldBattlePendingTargetCommand.ThrowItem,
            _ => WorldBattlePendingTargetCommand.Attack
        };
        if (first.Target is BattleCommandTarget.AllEnemies or BattleCommandTarget.AllAllies or BattleCommandTarget.None)
        {
            lifecycle.Select(first.Command);
            WorldBattleMode = WorldBattleCombat.Phase == ClassicBattlePhase.Selecting
                ? StoryBattlePresentation.AttackMenu : StoryBattlePresentation.Resolving;
        }
        else if (first.Target == BattleCommandTarget.Ally)
        {
            worldBattleAllySlot = options.Any(option => option.Command.TargetSlot == first.Command.PartyIndex)
                ? first.Command.PartyIndex : first.Command.TargetSlot;
            WorldBattleMode = StoryBattlePresentation.AllyTargetMenu;
        }
        else
        {
            worldBattleTargetSlot = first.Command.TargetSlot;
            WorldBattleMode = StoryBattlePresentation.TargetMenu;
        }
    }

    private int CycleWorldBattleTarget(int current, int delta)
    {
        int[] slots = worldBattlePendingOptions.Select(option => option.Command.TargetSlot).ToArray();
        int index = Array.IndexOf(slots, current);
        return slots[(index + (delta > 0 ? 1 : slots.Length - 1)) % slots.Length];
    }

    private string? BuildWorldBattleCommandMenuLabel(StoryBattlePresentation activeMode)
    {
        if (activeMode == StoryBattlePresentation.MiscMenu)
        {
            var command = MiscCommands[worldBattleMiscIndex];
            return worldCampaign!.Words.TryGetValue(command.Word, out string? label) ? label : command.Label;
        }
        if (activeMode == StoryBattlePresentation.MagicMenu && worldBattleMagicChoices.Count > 0)
        {
            int magicId = worldBattleMagicChoices[Math.Clamp(worldBattleMagicIndex, 0, worldBattleMagicChoices.Count - 1)];
            string name = worldCampaign?.Words.TryGetValue(magicId, out string? w) == true ? w : $"M{magicId}";
            return $"MAG:{name}";
        }
        if (activeMode == StoryBattlePresentation.ItemMenu && worldBattleItemChoices.Count > 0)
        {
            int itemId = worldBattleItemChoices[Math.Clamp(worldBattleItemIndex, 0, worldBattleItemChoices.Count - 1)];
            string name = worldCampaign?.Words.TryGetValue(itemId, out string? w) == true ? w : $"I{itemId}";
            var kind = worldBattleItemOptions.First(option => option.Command.ObjectId == itemId).Command.Kind;
            return $"{(kind == BattleCommandKind.ThrowItem ? "THR" : "ITM")}:{name}";
        }
        if (activeMode == StoryBattlePresentation.AllyTargetMenu)
            return $"ALLY:{worldBattleAllySlot + 1}";
        if (activeMode == StoryBattlePresentation.TargetMenu && worldBattlePendingCommand == WorldBattlePendingTargetCommand.CooperativeMagic)
            return "COOP";
        return null;
    }

    private void BeginWorldBattleHook()
    {
        if (EnterBattleRoundBoundary(worldBattleRequest!, worldBattleCursor!)) return;
        WorldBattleMode = StoryBattlePresentation.HookDialogue;
        if (Display is not null)
        {
            Display.ZIndex = 200;
            Display.SetProcess(true);
        }

        if (Display is not null) BindDynamicDisplay();
    }

    private void BeginWorldBattleEndScript()
    {
        WorldBattleMode = StoryBattlePresentation.HookDialogue;
        if (Display is not null)
        {
            Display.ZIndex = 200;
            Display.SetProcess(true);
        }

        if (Display is not null) BindDynamicDisplay();
    }

    private void HandleWorldBattleVictoryBoundary()
    {
        var lifecycle = worldBattleRequest!.Session;
        if (!worldBattleSettlementPresented && lifecycle.Settlement is { } victory)
        {
            worldBattleSettlementPresented = true;
            worldBattleSettlementPages = BuildWorldSettlementPages(victory);
            if (worldBattleSettlementPages.Count > 0)
            {
                worldBattleSettlementStage = 0;
                worldBattleSettlementShownAt = worldBattleNow;
                WorldBattleMode = StoryBattlePresentation.Settlement;
                PresentWorldBattleSettlement();
                return;
            }
        }
        if (lifecycle.PendingPause is not null)
        {
            BeginWorldBattleEndScript();
            return;
        }
        if (lifecycle.Result is { } completion)
        {
            CompleteWorldBattle(completion);
            return;
        }
        worldBattleOuterDue = true;
        WorldBattleMode = WorldBattleCombat.Phase == ClassicBattlePhase.Selecting
            ? StoryBattlePresentation.AttackMenu : StoryBattlePresentation.Resolving;
    }

    private List<StoryBattleSettlementPage> BuildWorldSettlementPages(ClassicBattleVictorySettlement victory)
    {
        var words = worldCampaign!.Words;
        string Label(int native, int fallback) => words.GetValueOrDefault(native, words[fallback]);
        string level = Label(48, ExplorationMenuSession.LevelWord);
        string up = Label(32, PalStoryBattleView.LevelUpWord);
        string Stat(string track) => track switch
        {
            "health" => Label(49, ExplorationMenuSession.HpWord),
            "magic" => Label(50, ExplorationMenuSession.MpWord),
            "attack" => Label(51, ExplorationMenuSession.AttackPowerWord),
            "magicPower" => Label(52, ExplorationMenuSession.MagicPowerWord),
            "defense" => Label(53, ExplorationMenuSession.DefenseWord),
            "dexterity" => Label(54, ExplorationMenuSession.DexterityWord),
            "flee" => Label(55, ExplorationMenuSession.FleeRateWord),
            _ => throw new InvalidDataException($"Unknown battle growth track '{track}'."),
        };
        var pages = new List<StoryBattleSettlementPage>();
        if (victory.ExperienceGranted > 0)
            pages.Add(new StoryBattleSettlementPage.Rewards(Label(30, PalStoryBattleView.ExpWord), victory.ExperienceGranted,
                Label(9, PalStoryBattleView.CashWord), victory.CashGranted, words.GetValueOrDefault(10, "")));
        foreach (var growth in victory.Growth)
        {
            string name = growth.NameWord > 0 && words.TryGetValue(growth.NameWord, out string? liveName)
                ? liveName : words[worldCampaign.ResolveRoleNameWord(growth.RoleId)];
            if (growth.BeforeLevelUp is { } before && growth.AfterLevelUp is { } after)
            {
                pages.Add(new StoryBattleSettlementPage.LevelUp(name + level + up,
                [
                    new(level, before.Level, after.Level),
                    new(Stat("health"), before.Hp, after.Hp, before.MaxHp, after.MaxHp),
                    new(Stat("magic"), before.Mp, after.Mp, before.MaxMp, after.MaxMp),
                    new(Stat("attack"), before.Attack, after.Attack),
                    new(Stat("magicPower"), before.MagicPower, after.MagicPower),
                    new(Stat("defense"), before.Defense, after.Defense),
                    new(Stat("dexterity"), before.Dexterity, after.Dexterity),
                    new(Stat("flee"), before.FleeRate, after.FleeRate),
                ]));
            }
            foreach (var gain in growth.HiddenGains)
                pages.Add(new StoryBattleSettlementPage.HiddenGain(name + Stat(gain.Track) + up, gain.Amount));
            foreach (int magic in growth.LearnedMagics)
            {
                // Use the authored object WORD, not a menu's synthetic Magic{id} placeholder.
                string spell = worldCampaign.Data.GetWord(magic, SelectedLanguage ?? "zh-Hans");
                if (string.IsNullOrWhiteSpace(spell)) spell = words[ExplorationMenuSession.MagicEntryWord];
                pages.Add(new StoryBattleSettlementPage.LearnedMagic(name, Label(33, PalStoryBattleView.LearnedMagicWord), spell));
            }
        }
        return pages;
    }

    private void PresentWorldBattleSettlement()
    {
        worldBattleView!.Present(
            WorldBattleCombat,
            StoryBattlePresentation.Settlement,
            worldBattleEnemyIdle!,
            highlightedEnemySlot: worldBattleTargetSlot,
            settlementPage: worldBattleSettlementPages![worldBattleSettlementStage],
            baseScreenWave: worldBattleBaseScreenWave,
            wavePhase: worldBattleWavePhase);
    }

    private void CompleteWorldBattle(BattleResult completion)
    {
        if (worldBattleCursor?.FadeToRed is { IsCompleted: false })
        {
            BeginWorldBattleEndScript();
            return;
        }
        var request = worldBattleRequest!;
#if DEBUG
        if (presentationRequest is not null)
        {
            if (!ReferenceEquals(request, presentationRequest) || !request.Session.OwnsResult(completion))
                throw new InvalidOperationException("Battle presentation completion is not owned by its accepted session.");
            BattlePresentationResult = completion;
            presentationLastActionSequence = worldBattleCursor?.ActionSequence ?? 0;
            worldBattleAudio?.ExitBattle();
            ClearWorldBattleState();
            CompleteBattlePresentationSequence();
            return;
        }
#endif
        if (completion.Outcome == ClassicBattlePhase.Won)
        {
            StoryCashGranted += completion.CashGranted;
            StoryExperienceGranted += completion.ExperienceGranted;
        }

        var screenCursor = worldBattleCursor!;
        worldPresentedScreenBufferRevision = Math.Max(worldPresentedScreenBufferRevision, screenCursor.BufferRevision);
        if (screenCursor.FadeToRed is { } presentedRed)
        {
            // This exact result's screen fact is about to be installed. A later outer opcode
            // creates another spec identity and retains its own normal presentation.
            worldAppliedFadeToRedSpec = screenCursor.LastFadeToRedSpec;
            worldFadeToRedSession = presentedRed;
            worldFadeToRedLastTickMs = screenCursor.RedLastTick;
        }
        screenCursor.Cutscenes?.Dispose();
        screenCursor.Cutscenes = null;
        FreeWorldBattleView();
        if (worldCompositor is not null)
        {
            worldCompositor.Visible = true;
            if (worldPalette is not null)
                worldCompositor.Palette.SetPalette(worldPalette);
        }
        ClearWorldBattleState();

        void CaptureCommittedScreen()
        {
            // Consume presentation time once at result publication, before Continue can arm another effect.
            dynamicSession!.World.WorldChanged -= CaptureCommittedScreen;
            // battle.c:1849: restore the settled persisted world track with loop=true and 1.0s fade
            // after battle script words commit and before the outer script resumes.
            dynamicSession.World.Audio.ExitBattle();
            ResumePresentedScreenAnimation(dynamicSession.World, screenCursor);
            // Only receipt an actual 0x008B at publication, before the outer script can issue another.
            if (screenCursor.AppliedSetPalette && dynamicSession.World.PendingPaletteApply is { } applied)
                dynamicSession.World.AcknowledgePaletteApply(applied.Revision);
            if (screenCursor.FadeToRed is not null)
                worldAppliedFadeToRedSpec = dynamicSession.World.LastFadeToRedSpec;
        }
        dynamicSession!.World.WorldChanged += CaptureCommittedScreen;
        try
        {
            if (ActiveWorldTriggerScript?.AcknowledgeBattle(request.Id, completion,
                    screenCursor.CanvasChanged ? screenCursor.Canvas : null,
                    screenCursor.PresentedAudio) != true)
                throw new InvalidOperationException("World battle completion was not owned by the active trigger.");
        }
        finally
        {
            dynamicSession.World.WorldChanged -= CaptureCommittedScreen;
        }

        WorldBattlesCompleted++;
        LastWorldBattleOutcome = completion.Outcome;
        Display?.SetProcess(true);
        if (Display is not null) BindDynamicDisplay();
        SyncWorldConfirmState();
        ObserveWorldLostReload();
        RenderWorldScene();
        MainLog.WorldBattleCompleted(logger, request.EnemyTeamId, completion.Outcome.ToString(), completion.ExperienceGranted, completion.CashGranted);
    }

    private void AdvanceWorldBattleEnemies()
    {
        if (worldBattleEnemyIdle is null) return;
        foreach (var idle in worldBattleEnemyIdle) idle.Advance();
    }

    private void AdvanceWorldBattleGesture(int pose)
    {
        if (worldBattlePlayerPresentation is not null)
        {
            int target = WorldBattleCombat.LastAction!.TargetIndex;
            if (pose == 4 && worldBattleTeam!.EnemySlots[target].EnemySprite is { } sprite)
            {
                var frame = sprite.Frames.FirstOrDefault(f => f.Index == worldBattleEnemyIdle![target].Frame);
                worldBattleEffectEnemyHeight = frame?.Height ?? 0;
            }
            if (pose == 13) AdvanceWorldBattleEnemies();
            AdvanceWorldBattleEnemies();
        }
        else if (worldBattleEnemyPresentation is { } enemy)
        {
            long tail = enemy.Duration - 5;
            int actor = WorldBattleCombat.LastAction!.ActorIndex;
            if (pose < tail) worldBattleEnemyIdle![actor].SetFrame(enemy.At(pose).EnemyFrame);
            else AdvanceWorldBattleEnemies();
        }
    }

    private void FreeMobileBattleHud()
    {
        pendingMobileBattleHudActions.Clear();
        if (mobileBattleHud is not null && GodotObject.IsInstanceValid(mobileBattleHud))
        {
            mobileBattleHud.ActionRequested -= HandleMobileBattleHudAction;
            mobileBattleHud.GetParent()?.RemoveChild(mobileBattleHud);
            mobileBattleHud.Free();
        }
        mobileBattleHud = null;
    }

    private void FreeWorldBattleView()
    {
        FreeMobileBattleHud();
        if (worldBattleView is not null && GodotObject.IsInstanceValid(worldBattleView))
        {
            worldBattleView.GetParent()?.RemoveChild(worldBattleView);
            worldBattleView.ReleaseTextures();
            worldBattleView.Free();
        }
        worldBattleView = null;
    }

    private void ClearWorldBattleState()
    {
        pendingMobileBattleHudActions.Clear();
        pendingDirectTouchTap = null;
        worldBattleAudio = null;
        worldBattleCursor?.Cutscenes?.Dispose();
        worldBattleCursor = null;
        worldBattleRequest = null;
        worldBattleVisual = null;
        worldBattleEnemyPresentation = null;
        worldBattleEnemyFriendlyFirePresentation = null;
        worldBattlePlayerPresentation = null;
        worldBattleAction = null;
        worldBattleNumbers.Clear();
        worldBattleFeedbackBorn = false;
        worldBattleFeedbackBeforeHp = 0;
        worldBattleFeedbackEnemiesBefore = [];
        worldBattleSpellWasEnemy = false;
        worldBattleBaseScreenWave = 0;
        worldBattleWavePhase = 0;
        worldBattleFleeOrigin = null;
        worldBattleFleePartyIndex = -1;
        worldBattleFleeEscaped = false;
        worldBattleSettlementPages = null;
        worldBattleSettlementStage = 0;
        worldBattleSettlementPresented = false;
        worldBattleTargetSlot = 0;
        worldBattleAllySlot = 0;
        worldBattleItemKind = BattleCommandKind.UseItem;
        worldBattlePendingOptions = [];
        worldBattleItemOptions = [];
        worldBattlePendingCommand = WorldBattlePendingTargetCommand.Attack;
        worldBattleMagicChoices.Clear();
        worldBattleItemChoices.Clear();
        worldBattleMagicIndex = 0;
        worldBattleItemIndex = 0;
        worldBattleCustomFeedbackDuration = 0;
        WorldBattleMode = null;
    }

    private void ResetWorldCampaignSessionState()
    {
        worldPresentedScreenBufferRevision = 0;
        FreeWorldBattleView();
        ClearWorldBattleState();
        FreeWorldShopView();
        shop = null;
        shopRequestId = Guid.Empty;
        worldShopIsAuto = false;
        worldShopPartyRoles = null;
        logicalInput.ClearEdges();
        worldLostReloadRequest = null;
        worldLostReloadPending = false;
        worldLostReloadDue = false;
        worldLostReloadDone = false;
        if (worldCompositor is not null && GodotObject.IsInstanceValid(worldCompositor))
            worldCompositor.Visible = true;
    }

    private void ReleaseWorldCampaign()
    {
        ResetWorldCampaignSessionState();
        worldCampaign = null;
    }
}
