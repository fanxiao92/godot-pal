using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Core.State;
using Pal.Game.Battle;
using Pal.Game.Cutscene;
using Pal.Game.Profiles;
using Pal.Game.UI;

namespace Pal.Game;

/// <summary>M10-A4 (#332) world-manifest campaign runtime host wiring:
/// - PalCampaignData.tres loading (zero JSON/MKF) and 0x0034 storeZeroItems injection
/// - 0x0007 startBattle (PalStoryBattleView + ClassicBattleLifecycleSession + settlement + hooks + resume)
/// - 0x0026/0x0027 showBuyMenu/showSellMenu (both trigger &amp; auto scripts, ExplorationShopSession + PalShopView)
/// - 0x004E requestReload (both trigger &amp; auto scripts, CurrentRecoverySlot restore or title/closable fallback).</summary>
public partial class Main
{
    private NativeCampaignData? worldCampaign;

    // 0x0007 world battle state
    private TriggerBattleRequest? worldBattleRequest;
    private CheckedBattleVisualProfile? worldBattleVisual;
    private CheckedBattleVisualTeam? worldBattleTeam;
    private PalStoryBattleView? worldBattleView;
    private StoryEnemyIdleState[]? worldBattleEnemyIdle;
    private StoryBattlePoseClock worldBattlePoseClock;
    private StoryBattlePoseClock worldBattleOuterClock;
    private bool worldBattleOuterDue;
    private uint worldBattleNow;
    private StoryEnemyAttackPresentation? worldBattleEnemyPresentation;
    private IStoryPlayerStrikePresentation? worldBattlePlayerPresentation;
    private StoryBattleSpellPresentation? worldBattleSpellPresentation;
    private StoryBattleMagicCastDriver? worldBattleCastSegmentDriver;
    private readonly StoryBattleNumbers worldBattleNumbers = new();
    private bool worldBattleFeedbackBorn;
    private int worldBattleFeedbackBeforeHp;
    private int[] worldBattleFeedbackEnemiesBefore = [];
    private ClassicBattleAction? worldBattleLastAction;
    private BattleSimulatedMagicEvent? worldBattleLastSimulatedMagic;
    private bool worldBattleSpellWasEnemy;
    private int worldBattleWavePhase;
    private ClassicBattleFleeAttempt? worldBattleLastFlee;
    private Vector2? worldBattleFleeOrigin;
    private int worldBattleFleePartyIndex = -1;
    private bool worldBattleFleeEscaped;
    private List<string>? worldBattleSettlementLines;
    private int worldBattleSettlementStage;
    private uint worldBattleSettlementShownAt;
    private bool worldBattleSettlementPresented;
    private enum WorldBattlePendingTargetCommand { Attack, Magic, ThrowItem, UseItem }

    private int worldBattleTargetSlot;
    private int worldBattleAllySlot;
    private int worldBattleCycle;
    private bool worldBattleConfirm;
    private bool worldBattleCancel;
    private bool worldBattleFlee;
    private bool worldBattleDefend;
    private bool worldBattleOpenMagic;
    private bool worldBattleOpenItem;
    private bool worldBattleAutoToggle;
    private WorldBattlePendingTargetCommand worldBattlePendingCommand;
    private int worldBattlePendingObjectId;
    private List<int> worldBattleMagicChoices = new();
    private List<int> worldBattleItemChoices = new();
    private int worldBattleMagicIndex;
    private int worldBattleItemIndex;
    private long worldBattleCustomFeedbackDuration;
    private int worldBattleEffectEnemyHeight;
    private int[] worldBattlePlayerMaxHps = [];

    // 0x0026/0x0027 world shop state (reuses Main.shop / Main.shopView / Main.shopRequestId / Main.pendingShopKeys)
    private bool worldShopIsAuto;
    private int[]? worldShopPartyRoles;

    // 0x004E world lost-reload state
    private TriggerLostReloadRequest? worldLostReloadRequest;
    private bool worldLostReloadPending;
    private bool worldLostReloadDue;
    private bool worldLostReloadDone;

    /// <summary>Loaded native PalCampaignData adapter in --world-manifest mode, or null if not configured.</summary>
    public NativeCampaignData? WorldCampaign => worldCampaign;
    /// <summary>True while a 0x0007 world battle is active.</summary>
    public bool WorldBattleActive => worldBattleRequest is not null;
    /// <summary>Active 0x0007 world battle lifecycle session, if any.</summary>
    public ClassicBattleLifecycleSession? WorldBattle => worldBattleRequest?.Lifecycle;
    /// <summary>Current presentation phase of the active 0x0007 world battle.</summary>
    public StoryBattlePresentation? WorldBattleMode { get; private set; }
    /// <summary>Active battle view node during a 0x0007 world battle.</summary>
    public PalStoryBattleView? WorldBattleView => worldBattleView;
    /// <summary>True when auto-battle is currently enabled in the active world battle.</summary>
    public bool WorldBattleAutoBattle => worldBattleRequest?.Lifecycle.Current.Combat.AutoBattle ?? false;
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
    /// <summary>Outcome of the most recently completed 0x0007 world battle.</summary>
    public ClassicBattlePhase? LastWorldBattleOutcome { get; private set; }
    /// <summary>Active spell presentation snapshot during world battle Feedback, if any.</summary>
    public StoryBattleSpellSnapshot? WorldBattleSpellSnapshot => worldBattleSpellPresentation?.Current;
    /// <summary>Active 0x0092 MagicCastSegment snapshot during world battle HookDialogue, if any.</summary>
    public StoryBattleCastSegmentSnapshot? WorldBattleCastSegmentSnapshot => worldBattleCastSegmentDriver?.Current;
    /// <summary>Total completed spell VFX animations in world battles.</summary>
    public int WorldBattleSpellCompletions { get; private set; }
    /// <summary>Total completed 0x0092 MagicCastSegment animations in world battles.</summary>
    public int WorldBattleCastSegmentCompletions { get; private set; }
    /// <summary>Number of 0x004E lost-reload requests registered in --world-manifest mode.</summary>
    public int WorldLostReloadDiagnostics { get; private set; }
    /// <summary>Number of 0x004E lost-reload restores completed in --world-manifest mode.</summary>
    public int WorldLostReloadCompletions { get; private set; }
    /// <summary>Located failure reason if the latest 0x004E lost-reload could not restore.</summary>
    public string? WorldLostReloadFailure { get; private set; }

    private void InitializeWorldCampaign(GameSceneConfiguration selected, TriggerEventCollection? events = null)
    {
        worldCampaign = selected.CampaignData is not null
            ? NativeCampaignData.Load(
                selected.CampaignData,
                selected.Language,
                selected.BattleEnemySprites,
                selected.BattleFighterSprites,
                selected.BattleFireSprites,
                selected.BattleEffectSprites,
                selected.ItemBitmaps,
                events,
                selected.BattleUiSprites)
            : null;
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
        return new DynamicEventSession(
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
            battlefieldMagicEffectsResolver: campaign is null ? null : campaign.GetBattlefieldMagicEffects);
    }

    private bool HandleWorldCampaignInput(InputEventKey key)
    {
        // Active 0x0007 world battle owns all battle input (except HookDialogue where Display owns confirm).
        if (worldBattleRequest is not null)
        {
            if (WorldBattleMode == StoryBattlePresentation.HookDialogue)
            {
                for (int i = 0; i < DirectionKeys.Length; i++)
                {
                    if (key.Keycode != DirectionKeys[i] || !key.IsAction(DirectionActions[i / 2])) continue;
                    if (key.Pressed) GetViewport().SetInputAsHandled();
                    else dynamicSession?.Release((ExplorationKey)i);
                    return true;
                }
                return false;
            }

            for (int i = 0; i < DirectionKeys.Length; i++)
            {
                if (key.Keycode != DirectionKeys[i] || !key.IsAction(DirectionActions[i / 2])) continue;
                if (key.Pressed && !key.Echo
                    && WorldBattleMode is StoryBattlePresentation.TargetMenu
                        or StoryBattlePresentation.AllyTargetMenu
                        or StoryBattlePresentation.MagicMenu
                        or StoryBattlePresentation.ItemMenu)
                {
                    worldBattleCycle = i / 2 is 0 or 3 ? 1 : -1;
                    GetViewport().SetInputAsHandled();
                }
                else if (key.Pressed && !key.Echo && key.Keycode == Key.D && WorldBattleMode == StoryBattlePresentation.AttackMenu)
                {
                    worldBattleDefend = true;
                    GetViewport().SetInputAsHandled();
                }
                else if (key.Pressed && !key.Echo && key.Keycode == Key.A && WorldBattleMode == StoryBattlePresentation.AttackMenu)
                {
                    worldBattleAutoToggle = true;
                    GetViewport().SetInputAsHandled();
                }
                else if (!key.Pressed)
                {
                    dynamicSession?.Release((ExplorationKey)i);
                }
                else
                {
                    GetViewport().SetInputAsHandled();
                }
                return true;
            }

            if (key.Pressed && !key.Echo && IsConfirmKey(key))
            {
                worldBattleConfirm = true;
                GetViewport().SetInputAsHandled();
                return true;
            }
            if (key.Pressed && !key.Echo && key.Keycode == Key.Q && WorldBattleMode == StoryBattlePresentation.AttackMenu)
            {
                worldBattleFlee = true;
                GetViewport().SetInputAsHandled();
                return true;
            }
            if (key.Pressed && !key.Echo && key.Keycode == Key.M && WorldBattleMode == StoryBattlePresentation.AttackMenu)
            {
                worldBattleOpenMagic = true;
                GetViewport().SetInputAsHandled();
                return true;
            }
            if (key.Pressed && !key.Echo && key.Keycode == Key.I && WorldBattleMode == StoryBattlePresentation.AttackMenu)
            {
                worldBattleOpenItem = true;
                GetViewport().SetInputAsHandled();
                return true;
            }
            if (key.Pressed && !key.Echo && key.Keycode == Key.R && WorldBattleMode == StoryBattlePresentation.AttackMenu)
            {
                worldBattleAutoToggle = true;
                GetViewport().SetInputAsHandled();
                return true;
            }
            if (key.Pressed && !key.Echo && IsCancelKey(key))
            {
                if (WorldBattleMode is StoryBattlePresentation.AttackMenu or StoryBattlePresentation.TargetMenu
                    or StoryBattlePresentation.MagicMenu or StoryBattlePresentation.ItemMenu or StoryBattlePresentation.AllyTargetMenu)
                {
                    worldBattleCancel = true;
                    GetViewport().SetInputAsHandled();
                    return true;
                }
                if (WorldBattleAutoBattle && WorldBattleMode is StoryBattlePresentation.Resolving or StoryBattlePresentation.Feedback)
                {
                    worldBattleRequest.Lifecycle.DisableAutoBattle();
                    GetViewport().SetInputAsHandled();
                    return true;
                }
            }
            if (key.Pressed) GetViewport().SetInputAsHandled();
            return true;
        }

        // Active 0x0026/0x0027 shop: let Main._Input route Direction/Confirm/Cancel into pendingShopKeys.
        return false;
    }

    // =========================================================================
    // 0x004E requestReload (both trigger & auto scripts)
    // =========================================================================

    private void ObserveWorldLostReload()
    {
        var req = dynamicSession?.Trigger?.PendingLostReload ?? dynamicSession?.PendingAutoLostReload;
        if (req is null || ReferenceEquals(req, worldLostReloadRequest)) return;

        worldLostReloadRequest = req;
        worldLostReloadPending = true;
        worldLostReloadDue = false;
        worldLostReloadDone = false;
        WorldLostReloadFailure = null;
        WorldLostReloadDiagnostics++;
        string team = req.EnemyTeamId is { } enemyTeam ? enemyTeam.ToString(CultureInfo.InvariantCulture) : "none";
        GD.Print($"PAL_WORLD_LOST_RELOAD_REQUESTED:{req.Position}; team={team}; boss={req.IsBoss}; "
            + $"recoverySlot={(CurrentRecoverySlot is { } slot ? slot : 0)}; processing=next-production-boundary");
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
        GD.Print($"PAL_WORLD_LOST_RELOAD_COMPLETED:slot={slot};scene={dynamicSession!.World.SceneId};savedTimes={worldSaveCount}");
        return true;
    }

    private void HandleWorldLostReloadFailure(string reason)
    {
        WorldLostReloadFailure = reason;
        GD.Print($"PAL_WORLD_LOST_RELOAD_FAILED:reason={reason};recoverySlot={(CurrentRecoverySlot is { } kept ? kept : 0)};"
            + $"mode={(worldTitleMenuEnabled ? "title-menu" : "closable-terminal")}");

        if (worldTitleMenuEnabled && worldTitleMenu is not null && worldCutscenePlayer is not null && worldCompositor is not null)
        {
            RebuildWorldToNewGameBaseline();
            worldTitleMenu = new PalTitleMenuController(
                worldCutscenePlayer,
                worldCompositor,
                dynamicSession!.World.Audio,
                slot =>
                {
                    try { return storySaveStorage?.ReadSlot(slot) is not null; }
                    catch (InvalidDataException) { return false; }
                },
                paletteLoader: LoadWorldPaletteRgbOrDefault);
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
                foreach (ExplorationMenuKey key in pendingShopKeys)
                    shop.Press(key);
                pendingShopKeys.Clear();

                if (shop.Mode == ExplorationShopMode.Closed)
                {
                    bool acked = worldShopIsAuto
                        ? dynamicSession.AcknowledgeAutoShop(shopRequestId)
                        : dynamicSession.Trigger?.AcknowledgeShop(shopRequestId) == true;
                    if (!acked)
                        throw new InvalidOperationException("Closed world shop does not match the active request.");
                    shopRequestId = Guid.Empty;
                    worldShopIsAuto = false;
                    FreeWorldShopView();
                    if (Display is not null) BindDynamicDisplay();
                    GD.Print("PAL_WORLD_SHOP_CLOSED:script resumes on the next update");
                }
                else
                {
                    PresentWorldShop();
                }
                return true;
            }

            TriggerShopRequest? pending = null;
            bool isAuto = false;
            if (dynamicSession.Trigger is { Phase: TriggerScriptPhase.WaitingForShop, PendingShopRequest: { } trigShop })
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
            pendingShopKeys.Clear();

            if (dynamicFont is not null && worldPalette is not null)
            {
                shopView = new PalShopView { ZIndex = 150 };
                AddChild(shopView);
                PresentWorldShop();
            }
            GD.Print($"PAL_WORLD_SHOP_OPENED:{(pending.IsBuy ? "buy" : "sell")};store={(pending.IsBuy ? pending.StoreId.ToString(CultureInfo.InvariantCulture) : "bag")};auto={isAuto}");
            return true;
        }
        catch (InvalidDataException error)
        {
            pendingShopKeys.Clear();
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
        shopView.Present(shop, dynamicFont, worldPalette, bitmaps);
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
    // 0x0007 startBattle (PalStoryBattleView + ClassicBattleLifecycleSession)
    // =========================================================================

    private bool ProcessWorldBattleIfActive()
    {
        if (dynamicSession is null) return false;
        uint now = worldBattleNow = unchecked((uint)Time.GetTicksMsec());

        if (worldBattleRequest is null)
        {
            if (dynamicSession.Trigger is not { Phase: TriggerScriptPhase.WaitingForBattle, PendingBattle: { } pending })
                return false;
            if (worldCampaign is null)
                throw new InvalidDataException("World 0x0007 startBattle requires --campaign-data.");

            var world = dynamicSession.World;
            var palette = worldPalette ?? worldManifest!.LoadPaletteColors(worldAppliedPaletteId, worldAppliedNightPalette);
            Pal.Game.Resources.PalFbpImage? battleBackground = null;
            if (worldCutsceneManifest is not null)
            {
                battleBackground = worldCutsceneManifest.LoadFbpImage(world.Battlefield)
                    ?? throw new InvalidDataException(
                        $"World battle requires battlefield FBP {world.Battlefield} in configured cutscene manifest '{worldCutsceneManifest.ManifestUri}'.");
            }
            var visual = worldCampaign.BuildBattleVisualProfile(
                world.PartyRoles,
                pending.EnemyTeamId,
                palette,
                battleBackground,
                equipment: worldEquipment,
                liveRoles: roleLiveState);
            var team = visual.Teams[pending.EnemyTeamId];
            var maxHps = world.PartyRoles.Select(roleId => roleLiveState!.Roles[roleId].MaxHp).ToArray();
            var playerNames = world.PartyRoles.Select((roleId, idx) =>
            {
                var role = worldCampaign.Data.Roles.FirstOrDefault(r => r.RoleId == roleId);
                return role is not null && role.NameWord > 0
                    && worldCampaign.Words.TryGetValue(role.NameWord, out string? name)
                    && !string.IsNullOrWhiteSpace(name)
                    ? name
                    : $"P{idx + 1}";
            }).ToArray();

            var view = StoryBattleViewFactory();
            try
            {
                if (worldCompositor is not null)
                    view.AttachCompositor(worldCompositor);
                view.Initialize(palette, dynamicFont, worldCampaign.Words, maxHps, visual, pending.EnemyTeamId, playerNames);
            }
            catch
            {
                view.ReleaseTextures();
                view.Free();
                throw;
            }

            pending.Lifecycle.AttachAudio(world.Audio, startBattleMusic: true);
            view.AttachAudio(world.Audio);

            worldBattleRequest = pending;
            worldBattleVisual = visual;
            worldBattleTeam = team;
            worldBattleView = view;
            worldBattlePlayerMaxHps = maxHps;
            worldBattleEnemyIdle = team.EnemySlots.Select(slot => new StoryEnemyIdleState(slot.IdleFrames, slot.IdleAnimSpeed)).ToArray();
            AdvanceWorldBattleEnemies();
            AdvanceWorldBattleEnemies();
            worldBattleOuterClock = StoryBattlePoseClock.Start(now);
            worldBattleOuterDue = false;
            worldBattleConfirm = false;
            worldBattleCancel = false;
            worldBattleFlee = false;
            worldBattleDefend = false;
            worldBattleOpenMagic = false;
            worldBattleOpenItem = false;
            worldBattleAutoToggle = false;
            worldBattlePendingCommand = WorldBattlePendingTargetCommand.Attack;
            worldBattlePendingObjectId = 0;
            worldBattleMagicChoices.Clear();
            worldBattleItemChoices.Clear();
            worldBattleMagicIndex = 0;
            worldBattleItemIndex = 0;
            worldBattleAllySlot = 0;
            worldBattleCustomFeedbackDuration = 0;
            worldBattleSettlementPresented = false;
            worldBattleSettlementLines = null;
            worldBattleTargetSlot = 0;
            worldBattleCycle = 0;
            worldBattleLastAction = null;
            worldBattleLastSimulatedMagic = null;
            worldBattleSpellWasEnemy = false;
            worldBattleWavePhase = 0;
            worldBattleLastFlee = null;
            worldBattleFleeOrigin = null;
            worldBattleFleeEscaped = false;
            worldBattleEnemyPresentation = null;
            worldBattlePlayerPresentation = null;
            worldBattleSpellPresentation = null;
            worldBattleCastSegmentDriver = null;
            worldBattleNumbers.Clear();
            worldBattleFeedbackBorn = false;
            worldBattleFeedbackBeforeHp = 0;
            worldBattleFeedbackEnemiesBefore = [];
            WorldBattleMode = StoryBattlePresentation.AttackMenu;
            ClearHeldExplorationDirections();

            Display?.SetProcess(false);
            if (worldCompositor is not null) worldCompositor.Visible = true;
            AddChild(view);
            view.Present(pending.Lifecycle.Current.Combat, WorldBattleMode.Value, worldBattleEnemyIdle, highlightedEnemySlot: worldBattleTargetSlot);
            GD.Print($"PAL_WORLD_BATTLE_STARTED:team={pending.EnemyTeamId};boss={pending.IsBoss};party=[{string.Join(",", world.PartyRoles)}]");
            return true;
        }

        var lifecycle = worldBattleRequest.Lifecycle;
        if (WorldBattleMode != StoryBattlePresentation.Feedback)
        {
            var nextOuter = worldBattleOuterClock.Advance(now);
            if (worldBattleOuterDue || nextOuter != worldBattleOuterClock)
            {
                AdvanceWorldBattleEnemies();
                worldBattleOuterDue = false;
                worldBattleOuterClock = StoryBattlePoseClock.Start(now);
            }
        }

        bool confirm = worldBattleConfirm; worldBattleConfirm = false;
        bool cancel = worldBattleCancel; worldBattleCancel = false;

        switch (WorldBattleMode)
        {
            case StoryBattlePresentation.AttackMenu:
                if (lifecycle.Completion is not null || lifecycle.VictorySettlement is not null || lifecycle.PendingBattleEndScript is not null)
                {
                    HandleWorldBattleVictoryBoundary();
                    return true;
                }
                if (lifecycle.Current.Combat.Phase == ClassicBattlePhase.Resolving)
                {
                    WorldBattleMode = StoryBattlePresentation.Resolving;
                    break;
                }
                if (lifecycle.Current.Combat.SelectingPlayerIndex is null)
                {
                    break;
                }
                if (worldBattleFlee)
                {
                    worldBattleFlee = false;
                    var selectingFlee = lifecycle.Current.Combat.SelectingPlayerIndex
                        ?? throw new InvalidOperationException("World battle flee menu has no selecting party member.");
                    lifecycle.SelectFlee(selectingFlee);
                    WorldBattleMode = lifecycle.Current.Combat.Phase == ClassicBattlePhase.Resolving
                        ? StoryBattlePresentation.Resolving : StoryBattlePresentation.AttackMenu;
                    break;
                }
                if (worldBattleDefend)
                {
                    worldBattleDefend = false;
                    var selectingDefend = lifecycle.Current.Combat.SelectingPlayerIndex
                        ?? throw new InvalidOperationException("World battle defend menu has no selecting party member.");
                    lifecycle.SelectDefend(selectingDefend);
                    WorldBattleMode = lifecycle.Current.Combat.Phase == ClassicBattlePhase.Resolving
                        ? StoryBattlePresentation.Resolving : StoryBattlePresentation.AttackMenu;
                    break;
                }
                if (worldBattleAutoToggle)
                {
                    worldBattleAutoToggle = false;
                    lifecycle.SelectAutoBattle();
                    WorldBattleMode = lifecycle.Current.Combat.Phase == ClassicBattlePhase.Resolving
                        ? StoryBattlePresentation.Resolving : StoryBattlePresentation.AttackMenu;
                    break;
                }
                if (worldBattleOpenMagic)
                {
                    worldBattleOpenMagic = false;
                    var selectingMagic = lifecycle.Current.Combat.SelectingPlayerIndex;
                    if (selectingMagic is int mIdx && lifecycle.CanCastMagic(mIdx))
                    {
                        PopulateWorldBattleMagicChoices(lifecycle, mIdx);
                        if (worldBattleMagicChoices.Count > 0)
                        {
                            worldBattleMagicIndex = 0;
                            worldBattleCycle = 0;
                            WorldBattleMode = StoryBattlePresentation.MagicMenu;
                        }
                    }
                    break;
                }
                if (worldBattleOpenItem)
                {
                    worldBattleOpenItem = false;
                    PopulateWorldBattleItemChoices();
                    if (worldBattleItemChoices.Count > 0)
                    {
                        worldBattleItemIndex = 0;
                        worldBattleCycle = 0;
                        WorldBattleMode = StoryBattlePresentation.ItemMenu;
                    }
                    break;
                }
                if (cancel)
                {
                    lifecycle.CancelSelection();
                    break;
                }
                if (confirm)
                {
                    var selectingMember = lifecycle.Current.Combat.SelectingPlayerIndex
                        ?? throw new InvalidOperationException("World battle attack menu has no selecting party member.");
                    if (lifecycle.Current.Combat.Players[selectingMember].CanAttackAll)
                    {
                        lifecycle.SelectAttackAll(selectingMember);
                        WorldBattleMode = lifecycle.Current.Combat.Phase == ClassicBattlePhase.Selecting
                            ? StoryBattlePresentation.AttackMenu : StoryBattlePresentation.Resolving;
                        break;
                    }
                    var enemies = lifecycle.Current.Combat.Enemies;
                    worldBattlePendingCommand = WorldBattlePendingTargetCommand.Attack;
                    worldBattlePendingObjectId = 0;
                    worldBattleTargetSlot = Enumerable.Range(0, enemies.Count).First(slot => enemies[slot].Hp > 0);
                    WorldBattleMode = StoryBattlePresentation.TargetMenu;
                }
                break;

            case StoryBattlePresentation.MagicMenu:
                if (cancel)
                {
                    worldBattleCycle = 0;
                    WorldBattleMode = StoryBattlePresentation.AttackMenu;
                    break;
                }
                if (worldBattleCycle != 0 && worldBattleMagicChoices.Count > 0)
                {
                    worldBattleMagicIndex = (worldBattleMagicIndex + (worldBattleCycle > 0 ? 1 : worldBattleMagicChoices.Count - 1)) % worldBattleMagicChoices.Count;
                    worldBattleCycle = 0;
                }
                if (confirm && worldBattleMagicChoices.Count > 0)
                {
                    var selecting = lifecycle.Current.Combat.SelectingPlayerIndex
                        ?? throw new InvalidOperationException("World battle magic menu has no selecting party member.");
                    int magicObjId = worldBattleMagicChoices[worldBattleMagicIndex];
                    var magicObj = ResolveWorldObjectTable(worldManifest, worldCampaign)?.GetMagic(magicObjId);
                    int magicNum = magicObj?.MagicId ?? magicObjId;
                    var magicTable = dynamicSession.Trigger?.MagicTable;
                    BattleMagicRecord? magicRec = magicTable is not null && magicTable.TryGet(magicNum, out var rec) ? rec : null;
                    int costMp = magicRec?.CostMp ?? 0;
                    if (lifecycle.Current.Combat.Players[selecting].Mp < costMp)
                        break;

                    bool isDefensive = magicRec is not null
                        ? (BattleMagicType)magicRec.Type is BattleMagicType.ApplyToPlayer or BattleMagicType.ApplyToParty or BattleMagicType.Trance
                        : magicObj is { IsUsableToEnemy: false };
                    bool applyAll = magicObj?.IsApplyToAll == true
                        || (magicRec is not null && (isDefensive
                            ? (BattleMagicType)magicRec.Type is BattleMagicType.ApplyToParty or BattleMagicType.Trance
                            : (BattleMagicType)magicRec.Type != BattleMagicType.Normal));

                    if (applyAll)
                    {
                        lifecycle.SelectMagic(selecting, magicObjId, targetSlot: -1);
                        WorldBattleMode = lifecycle.Current.Combat.Phase == ClassicBattlePhase.Selecting
                            ? StoryBattlePresentation.AttackMenu : StoryBattlePresentation.Resolving;
                    }
                    else if (isDefensive)
                    {
                        worldBattlePendingCommand = WorldBattlePendingTargetCommand.Magic;
                        worldBattlePendingObjectId = magicObjId;
                        worldBattleAllySlot = selecting;
                        WorldBattleMode = StoryBattlePresentation.AllyTargetMenu;
                    }
                    else
                    {
                        var enemies = lifecycle.Current.Combat.Enemies;
                        worldBattlePendingCommand = WorldBattlePendingTargetCommand.Magic;
                        worldBattlePendingObjectId = magicObjId;
                        worldBattleTargetSlot = Enumerable.Range(0, enemies.Count).First(slot => enemies[slot].Hp > 0);
                        WorldBattleMode = StoryBattlePresentation.TargetMenu;
                    }
                }
                break;

            case StoryBattlePresentation.ItemMenu:
                if (cancel)
                {
                    worldBattleCycle = 0;
                    WorldBattleMode = StoryBattlePresentation.AttackMenu;
                    break;
                }
                if (worldBattleCycle != 0 && worldBattleItemChoices.Count > 0)
                {
                    worldBattleItemIndex = (worldBattleItemIndex + (worldBattleCycle > 0 ? 1 : worldBattleItemChoices.Count - 1)) % worldBattleItemChoices.Count;
                    worldBattleCycle = 0;
                }
                if (confirm && worldBattleItemChoices.Count > 0)
                {
                    var selecting = lifecycle.Current.Combat.SelectingPlayerIndex
                        ?? throw new InvalidOperationException("World battle item menu has no selecting party member.");
                    int itemObjId = worldBattleItemChoices[worldBattleItemIndex];
                    var itemObj = ResolveWorldObjectTable(worldManifest, worldCampaign)?.GetItem(itemObjId);
                    bool isThrow = itemObj is { IsThrowable: true, IsUsable: false };
                    bool applyAll = itemObj?.IsApplyToAll == true;

                    if (applyAll)
                    {
                        lifecycle.SelectItem(selecting, itemObjId, targetSlot: -1, isThrow: isThrow);
                        WorldBattleMode = lifecycle.Current.Combat.Phase == ClassicBattlePhase.Selecting
                            ? StoryBattlePresentation.AttackMenu : StoryBattlePresentation.Resolving;
                    }
                    else if (isThrow)
                    {
                        var enemies = lifecycle.Current.Combat.Enemies;
                        worldBattlePendingCommand = WorldBattlePendingTargetCommand.ThrowItem;
                        worldBattlePendingObjectId = itemObjId;
                        worldBattleTargetSlot = Enumerable.Range(0, enemies.Count).First(slot => enemies[slot].Hp > 0);
                        WorldBattleMode = StoryBattlePresentation.TargetMenu;
                    }
                    else
                    {
                        worldBattlePendingCommand = WorldBattlePendingTargetCommand.UseItem;
                        worldBattlePendingObjectId = itemObjId;
                        worldBattleAllySlot = selecting;
                        WorldBattleMode = StoryBattlePresentation.AllyTargetMenu;
                    }
                }
                break;

            case StoryBattlePresentation.AllyTargetMenu:
                if (cancel)
                {
                    worldBattleCycle = 0;
                    WorldBattleMode = worldBattlePendingCommand == WorldBattlePendingTargetCommand.Magic
                        ? StoryBattlePresentation.MagicMenu : StoryBattlePresentation.ItemMenu;
                    break;
                }
                if (worldBattleCycle != 0)
                {
                    int count = lifecycle.Current.Combat.Players.Count;
                    worldBattleAllySlot = (worldBattleAllySlot + (worldBattleCycle > 0 ? 1 : count - 1)) % count;
                    worldBattleCycle = 0;
                }
                if (confirm)
                {
                    var selecting = lifecycle.Current.Combat.SelectingPlayerIndex
                        ?? throw new InvalidOperationException("World battle ally target menu has no selecting party member.");
                    if (worldBattlePendingCommand == WorldBattlePendingTargetCommand.Magic)
                        lifecycle.SelectMagic(selecting, worldBattlePendingObjectId, worldBattleAllySlot);
                    else
                        lifecycle.SelectItem(selecting, worldBattlePendingObjectId, worldBattleAllySlot, isThrow: false);
                    worldBattlePendingCommand = WorldBattlePendingTargetCommand.Attack;
                    worldBattlePendingObjectId = 0;
                    WorldBattleMode = lifecycle.Current.Combat.Phase == ClassicBattlePhase.Selecting
                        ? StoryBattlePresentation.AttackMenu : StoryBattlePresentation.Resolving;
                }
                break;

            case StoryBattlePresentation.TargetMenu:
                if (cancel)
                {
                    worldBattleCycle = 0;
                    WorldBattleMode = worldBattlePendingCommand switch
                    {
                        WorldBattlePendingTargetCommand.Magic => StoryBattlePresentation.MagicMenu,
                        WorldBattlePendingTargetCommand.ThrowItem => StoryBattlePresentation.ItemMenu,
                        _ => StoryBattlePresentation.AttackMenu,
                    };
                    if (WorldBattleMode == StoryBattlePresentation.AttackMenu)
                    {
                        worldBattlePendingCommand = WorldBattlePendingTargetCommand.Attack;
                        worldBattlePendingObjectId = 0;
                    }
                    break;
                }
                if (worldBattleCycle != 0)
                {
                    var enemies = lifecycle.Current.Combat.Enemies;
                    for (int step = 0; step < enemies.Count; step++)
                    {
                        worldBattleTargetSlot = (worldBattleTargetSlot + (worldBattleCycle > 0 ? 1 : enemies.Count - 1)) % enemies.Count;
                        if (enemies[worldBattleTargetSlot].Hp > 0) break;
                    }
                    worldBattleCycle = 0;
                }
                if (confirm)
                {
                    var selecting = lifecycle.Current.Combat.SelectingPlayerIndex
                        ?? throw new InvalidOperationException("World battle target menu has no selecting party member.");
                    switch (worldBattlePendingCommand)
                    {
                        case WorldBattlePendingTargetCommand.Magic:
                            lifecycle.SelectMagic(selecting, worldBattlePendingObjectId, worldBattleTargetSlot);
                            break;
                        case WorldBattlePendingTargetCommand.ThrowItem:
                            lifecycle.SelectItem(selecting, worldBattlePendingObjectId, worldBattleTargetSlot, isThrow: true);
                            break;
                        default:
                            lifecycle.SelectAttack(selecting, worldBattleTargetSlot);
                            break;
                    }
                    worldBattlePendingCommand = WorldBattlePendingTargetCommand.Attack;
                    worldBattlePendingObjectId = 0;
                    WorldBattleMode = lifecycle.Current.Combat.Phase == ClassicBattlePhase.Selecting
                        ? StoryBattlePresentation.AttackMenu : StoryBattlePresentation.Resolving;
                }
                break;

            case StoryBattlePresentation.Resolving:
            {
                if (lifecycle.Current.Combat.PendingRoleHook is not null)
                {
                    BeginWorldBattleHook();
                    break;
                }
                ClassicBattleAction? presented = null;
                ClassicBattleFleeAttempt? presentedFlee = null;
                BattleSimulatedMagicEvent? presentedSimulated = null;
                int[] playersBefore = [], enemiesBefore = [];
                while (lifecycle.Current.Combat.Phase == ClassicBattlePhase.Resolving)
                {
                    var before = lifecycle.Current.Combat;
                    playersBefore = before.Players.Select(m => m.Hp).ToArray();
                    enemiesBefore = before.Enemies.Select(s => s.Hp).ToArray();
                    if (!lifecycle.ResolveNextAction())
                        throw new InvalidOperationException("World battle action owner did not resolve an action.");
                    var fleeCandidate = lifecycle.Current.Combat.LastFleeAttempt;
                    if (fleeCandidate is not null && !ReferenceEquals(fleeCandidate, worldBattleLastFlee))
                    {
                        presentedFlee = fleeCandidate;
                        worldBattleLastFlee = fleeCandidate;
                        break;
                    }
                    var actionCandidate = lifecycle.Current.Combat.LastAction;
                    if (actionCandidate is not null && !ReferenceEquals(actionCandidate, worldBattleLastAction))
                    {
                        presented = actionCandidate;
                        worldBattleLastAction = actionCandidate;
                        break;
                    }
                    var simCandidate = lifecycle.Current.Combat.LastSimulatedMagic;
                    if (simCandidate is not null && !ReferenceEquals(simCandidate, worldBattleLastSimulatedMagic))
                    {
                        presentedSimulated = simCandidate;
                        worldBattleLastSimulatedMagic = simCandidate;
                        break;
                    }
                }
                if (presented is null && presentedFlee is null && presentedSimulated is null)
                {
                    if (lifecycle.Completion is not null || lifecycle.VictorySettlement is not null || lifecycle.PendingBattleEndScript is not null)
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
                    var origins = worldBattleVisual!.PlayerOrigins(lifecycle.Current.Combat.Players.Count);
                    worldBattleFleeEscaped = flee.Escaped;
                    worldBattleFleeOrigin = origins[flee.PartyIndex];
                    worldBattleFleePartyIndex = flee.PartyIndex;
                    worldBattleEnemyPresentation = null;
                    worldBattlePlayerPresentation = null;
                    worldBattleSpellPresentation = null;
                    WorldBattleMode = StoryBattlePresentation.Feedback;
                    worldBattlePoseClock = StoryBattlePoseClock.Start(now);
                    break;
                }
                if (presentedSimulated is { } simulated)
                {
                    var combatSim = lifecycle.Current.Combat;
                    var simVisual = ResolveWorldMagicVisual(lifecycle, simulated.MagicObjectId);
                    worldBattleNumbers.BeginAction();
                    worldBattleFeedbackBorn = true;
                    EnqueueWorldSimulatedMagicNumbers(simulated, now);
                    if (simVisual is not null)
                    {
                        EnsureWorldBattleFireSpritesLoaded(simVisual);
                        worldBattleEnemyPresentation = null;
                        worldBattlePlayerPresentation = null;
                        worldBattleSpellWasEnemy = false;
                        worldBattleSpellPresentation = CreateWorldSpellPresentation(
                            simVisual, casterIsPlayer: true, targetSlot: simulated.TargetSlot, combatSim, now);
                        WorldBattleMode = StoryBattlePresentation.Feedback;
                        worldBattlePoseClock = StoryBattlePoseClock.Start(now);
                    }
                    else if (lifecycle.Completion is not null || lifecycle.VictorySettlement is not null || lifecycle.PendingBattleEndScript is not null)
                    {
                        HandleWorldBattleVictoryBoundary();
                        return true;
                    }
                    else
                    {
                        WorldBattleMode = combatSim.Phase == ClassicBattlePhase.Selecting
                            ? StoryBattlePresentation.AttackMenu : StoryBattlePresentation.Resolving;
                    }
                    break;
                }
                var action = presented!;
                var combat = lifecycle.Current.Combat;
                var playerOrigins = worldBattleVisual!.PlayerOrigins(combat.Players.Count);
                if (action.MagicObjectId is int magicObjectId
                    && ResolveWorldMagicVisual(lifecycle, magicObjectId) is { } magicVisualSpec)
                {
                    worldBattleNumbers.BeginAction();
                    worldBattleFeedbackBorn = true;
                    EnqueueWorldHpDeltaNumbers(playersBefore, enemiesBefore, combat, playerOrigins, now);
                    EnsureWorldBattleFireSpritesLoaded(magicVisualSpec);
                    worldBattleEnemyPresentation = null;
                    worldBattlePlayerPresentation = null;
                    worldBattleSpellWasEnemy = action.Attacker == ClassicBattleSide.Enemy;
                    worldBattleSpellPresentation = CreateWorldSpellPresentation(
                        magicVisualSpec,
                        casterIsPlayer: action.Attacker == ClassicBattleSide.Player,
                        targetSlot: action.AttackAll ? -1 : action.TargetIndex,
                        combat,
                        now);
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
                    worldBattlePlayerMaxHps[action.TargetIndex], action, worldBattleEnemyIdle![action.ActorIndex].Frame);
                worldBattlePlayerPresentation = null;
                worldBattleSpellPresentation = null;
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
                            StoryEnemyAttackPresentation.RestFrame(combat.Players[action.ActorIndex].Hp, worldBattlePlayerMaxHps[action.ActorIndex]),
                            action.DualAttack, action.SecondStrike);
                    }
                    else if (action.TargetIndex >= 0 && action.TargetIndex < worldBattleTeam!.EnemySlots.Count)
                    {
                        worldBattlePlayerPresentation = new StoryPlayerAttackPresentation(
                            playerOrigins[action.ActorIndex],
                            worldBattleTeam!.EnemySlots[action.TargetIndex].EnemyPosition,
                            enemiesBefore[action.TargetIndex], combat.Enemies[action.TargetIndex].Hp,
                            StoryEnemyAttackPresentation.RestFrame(combat.Players[action.ActorIndex].Hp, worldBattlePlayerMaxHps[action.ActorIndex]));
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
                if (worldBattleSpellPresentation is not null)
                {
                    worldBattleSpellPresentation.Advance(now);
                    if (worldBattleSpellPresentation.Current.AddedWave > 0)
                        worldBattleWavePhase = (worldBattleWavePhase + 1) & 0xFF;
                    if (!worldBattleSpellPresentation.IsCompleted) break;
                    bool wasEnemySpell = worldBattleSpellWasEnemy;
                    worldBattleSpellPresentation = null;
                    worldBattleSpellWasEnemy = false;
                    WorldBattleSpellCompletions++;
                    if (wasEnemySpell) AdvanceWorldBattleEnemies();
                    if (lifecycle.Completion is not null || lifecycle.VictorySettlement is not null || lifecycle.PendingBattleEndScript is not null)
                    {
                        HandleWorldBattleVictoryBoundary();
                        return true;
                    }
                    if (lifecycle.Current.Combat.PendingRoleHook is not null)
                    {
                        BeginWorldBattleHook();
                        break;
                    }
                    worldBattleOuterDue = true;
                    WorldBattleMode = lifecycle.Current.Combat.Phase == ClassicBattlePhase.Selecting
                        ? StoryBattlePresentation.AttackMenu : StoryBattlePresentation.Resolving;
                    break;
                }
                var nextPose = worldBattlePoseClock.Advance(now);
                if (nextPose == worldBattlePoseClock) break;
                worldBattlePoseClock = nextPose;
                long poses = worldBattleFleeOrigin is not null
                    ? (worldBattleFleeEscaped ? StoryPlayerEscapePresentation.Duration : StoryPlayerFleePresentation.Duration)
                    : worldBattleEnemyPresentation?.Duration
                        ?? (worldBattlePlayerPresentation is not null ? StoryPlayerAttackPresentation.Duration : Math.Max(1, worldBattleCustomFeedbackDuration));
                if (worldBattlePoseClock.Pose < poses)
                {
                    AdvanceWorldBattleGesture(worldBattlePoseClock.Pose);
                    break;
                }
                if (worldBattleEnemyPresentation is not null) AdvanceWorldBattleEnemies();
                if (worldBattleFleeOrigin is not null) { worldBattleFleeOrigin = null; worldBattleFleeEscaped = false; }
                if (lifecycle.Completion is not null || lifecycle.VictorySettlement is not null || lifecycle.PendingBattleEndScript is not null)
                {
                    HandleWorldBattleVictoryBoundary();
                    return true;
                }
                if (lifecycle.Current.Combat.PendingRoleHook is not null)
                {
                    BeginWorldBattleHook();
                    break;
                }
                worldBattleOuterDue = true;
                WorldBattleMode = lifecycle.Current.Combat.Phase == ClassicBattlePhase.Selecting
                    ? StoryBattlePresentation.AttackMenu : StoryBattlePresentation.Resolving;
                break;
            }

            case StoryBattlePresentation.Settlement:
                if (confirm || unchecked(now - worldBattleSettlementShownAt) >= (worldBattleRequest.IsBoss ? 5500u : 3000u))
                {
                    worldBattleSettlementStage++;
                    if (worldBattleSettlementStage < worldBattleSettlementLines!.Count)
                    {
                        worldBattleSettlementShownAt = now;
                        PresentWorldBattleSettlement();
                    }
                    else
                    {
                        worldBattleSettlementLines = null;
                        HandleWorldBattleVictoryBoundary();
                        return true;
                    }
                }
                break;

            case StoryBattlePresentation.HookDialogue:
                if (dynamicSession.Trigger?.PendingTransition is { MagicCastSegment: { } castSpec } castTransition)
                {
                    if (worldBattleCastSegmentDriver is null || worldBattleCastSegmentDriver.TransitionRequestId != castTransition.Id)
                    {
                        worldBattleCastSegmentDriver = new StoryBattleMagicCastDriver(
                            castTransition.Id, castSpec, lifecycle.Current.Combat.Players.Count, now);
                    }
                    else
                    {
                        worldBattleCastSegmentDriver.Advance(now);
                    }
                    worldBattleView!.Present(
                        lifecycle.Current.Combat,
                        WorldBattleMode.Value,
                        worldBattleEnemyIdle!,
                        highlightedEnemySlot: worldBattleTargetSlot,
                        castSegmentPresentation: worldBattleCastSegmentDriver.Current);
                    if (worldBattleCastSegmentDriver.IsCompleted)
                    {
                        Guid ackId = castTransition.Id;
                        worldBattleCastSegmentDriver = null;
                        if (!dynamicSession.Trigger.AcknowledgeTransition(ackId))
                            throw new InvalidOperationException("World 0x0092 MagicCastSegment acknowledgement was not owned by the active trigger.");
                        WorldBattleCastSegmentCompletions++;
                        if (Display is not null) BindDynamicDisplay();
                    }
                    return true;
                }
                if (Display is not null) BindDynamicDisplay();
                if (dynamicSession.Trigger is { RunningBattleHook: null, RunningBattleEndScript: null })
                {
                    if (Display is not null)
                    {
                        Display.ZIndex = 0;
                        Display.SetProcess(false);
                    }
                    if (lifecycle.Completion is not null || lifecycle.VictorySettlement is not null || lifecycle.PendingBattleEndScript is not null)
                    {
                        HandleWorldBattleVictoryBoundary();
                        return true;
                    }
                    worldBattleOuterDue = true;
                    WorldBattleMode = lifecycle.Current.Combat.Phase == ClassicBattlePhase.Selecting
                        ? StoryBattlePresentation.AttackMenu : StoryBattlePresentation.Resolving;
                }
                break;
        }

        if (worldBattleView is not null && WorldBattleMode is { } activeMode)
        {
            PresentWorldBattleFrame(activeMode);
        }
        return true;
    }

    private void PresentWorldBattleFrame(StoryBattlePresentation activeMode)
    {
        var combat = worldBattleRequest!.Lifecycle.Current.Combat;
        if (activeMode == StoryBattlePresentation.Settlement)
        {
            PresentWorldBattleSettlement();
            return;
        }
        StoryEnemyAttackSnapshot? enemySnap = null;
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
            else if (worldBattlePlayerPresentation is not null)
            {
                playerSnap = worldBattlePlayerPresentation.At(worldBattlePoseClock.Pose, worldBattleEffectEnemyHeight);
            }

            if (fleeSnap is null && worldBattleSpellPresentation is null && combat.LastAction is { } action)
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
            StoryBattlePresentation.MagicMenu => BattleHudCommand.Magic,
            StoryBattlePresentation.ItemMenu => BattleHudCommand.Item,
            StoryBattlePresentation.TargetMenu or StoryBattlePresentation.AllyTargetMenu => worldBattlePendingCommand switch
            {
                WorldBattlePendingTargetCommand.Magic => BattleHudCommand.Magic,
                WorldBattlePendingTargetCommand.UseItem or WorldBattlePendingTargetCommand.ThrowItem => BattleHudCommand.Item,
                _ => BattleHudCommand.Attack,
            },
            _ => BattleHudCommand.Attack,
        };
        worldBattleView!.Present(
            combat,
            activeMode,
            worldBattleEnemyIdle!,
            enemyPresentation: enemySnap,
            playerPresentation: playerSnap,
            numberDigits: worldBattleNumbers.At(worldBattleNow),
            feedbackWord: resolvedFeedbackWord,
            highlightedEnemySlot: worldBattleTargetSlot,
            fleePresentation: fleeSnap,
            escapePresentation: escapeSnap,
            spellPresentation: activeMode == StoryBattlePresentation.Feedback ? worldBattleSpellPresentation?.Current : null,
            wavePhase: worldBattleWavePhase,
            commandMenuLabel: BuildWorldBattleCommandMenuLabel(activeMode),
            highlightedAllySlot: worldBattleAllySlot,
            activeCommand: activeHudCmd);
    }

    private BattleMagicVisualSpec? ResolveWorldMagicVisual(ClassicBattleLifecycleSession lifecycle, int magicObjectId)
    {
        if (worldBattleVisual is not null && worldBattleVisual.MagicVisuals.TryGetValue(magicObjectId, out var prepared))
            return prepared;
        if (worldCampaign?.ProjectMagicVisual(magicObjectId) is { } projected)
            return projected;
        return lifecycle.ProjectBoundMagicVisual(magicObjectId);
    }

    private void EnsureWorldBattleFireSpritesLoaded(BattleMagicVisualSpec spec)
    {
        if (worldCampaign is null || worldBattleView is null) return;
        var visited = new HashSet<int>();
        void LoadRecursive(BattleMagicVisualSpec? current)
        {
            if (current is null || !visited.Add(current.MagicObjectId)) return;
            if (current.Type != BattleMagicType.Summon && current.Effect >= 0)
            {
                if (worldCampaign.LoadFireEffectSprite(current.Effect) is { } sprite)
                    worldBattleView.RegisterFireEffectSprite(current.Effect, sprite);
            }
            if (current.FollowUpVisual is not null)
                LoadRecursive(current.FollowUpVisual);
        }
        LoadRecursive(spec);
    }

    private StoryBattleSpellPresentation CreateWorldSpellPresentation(
        BattleMagicVisualSpec spec,
        bool casterIsPlayer,
        int targetSlot,
        ClassicBattleView combat,
        uint startedAtMs)
    {
        var playerPositions = worldBattleVisual!.PlayerOrigins(combat.Players.Count).Select(p => (Vector2)p).ToArray();
        var enemyPositions = new Vector2[combat.Enemies.Count];
        for (int i = 0; i < combat.Enemies.Count; i++)
        {
            enemyPositions[i] = i < worldBattleTeam!.EnemySlots.Count
                ? worldBattleTeam.EnemySlots[i].EnemyPosition
                : worldBattleTeam.EnemySlots[0].EnemyPosition + new Vector2(i * 28, (i % 2) * 14);
        }

        int ResolveFireFrames(int effectId)
        {
            if (worldBattleVisual.FireEffectSprites.TryGetValue(effectId, out var prepared))
                return Math.Max(1, prepared.Frames.Count);
            if (worldCampaign?.LoadFireEffectSprite(effectId) is { } loaded)
                return Math.Max(1, loaded.Frames.Count);
            return 1;
        }

        int spriteFrames = spec.Type == BattleMagicType.Summon
            ? (worldBattleVisual.SummonSprites.TryGetValue(spec.SummonSpriteChunkIndex, out var summonSprite)
                ? Math.Max(1, summonSprite.Frames.Count) : 1)
            : ResolveFireFrames(spec.Effect);

        return new StoryBattleSpellPresentation(
            spec,
            casterIsPlayer,
            targetSlot,
            spriteFrames,
            playerPositions,
            enemyPositions,
            startedAtMs,
            baseScreenWave: 0,
            fireFrameCountResolver: ResolveFireFrames);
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

    private void PopulateWorldBattleMagicChoices(ClassicBattleLifecycleSession lifecycle, int partyIndex)
    {
        worldBattleMagicChoices.Clear();
        int roleId = lifecycle.Current.Combat.Players[partyIndex].RoleId;
        if (!lifecycle.Current.Roles.TryGetValue(roleId, out var role)) return;
        var objTable = ResolveWorldObjectTable(worldManifest, worldCampaign);
        foreach (int magicId in role.Magics)
        {
            if (magicId <= 0 || worldBattleMagicChoices.Contains(magicId)) continue;
            var magicObj = objTable?.GetMagic(magicId);
            if (magicObj is not null && !magicObj.IsUsableInBattle) continue;
            worldBattleMagicChoices.Add(magicId);
        }
    }

    private void PopulateWorldBattleItemChoices()
    {
        worldBattleItemChoices.Clear();
        if (worldInventory is null) return;
        var objTable = ResolveWorldObjectTable(worldManifest, worldCampaign);
        foreach (var slot in worldInventory.Slots)
        {
            if (slot.ItemId <= 0 || slot.Amount <= 0) continue;
            var itemObj = objTable?.GetItem(slot.ItemId);
            if (itemObj is not null && !itemObj.IsUsable && !itemObj.IsThrowable) continue;
            worldBattleItemChoices.Add(slot.ItemId);
        }
    }

    private string? BuildWorldBattleCommandMenuLabel(StoryBattlePresentation activeMode)
    {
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
            return $"ITM:{name}";
        }
        if (activeMode == StoryBattlePresentation.AllyTargetMenu)
            return $"ALLY:{worldBattleAllySlot + 1}";
        return null;
    }

    private void BeginWorldBattleHook()
    {
        WorldBattleMode = StoryBattlePresentation.HookDialogue;
        if (Display is not null)
        {
            Display.ZIndex = 200;
            Display.SetProcess(true);
        }
        dynamicSession!.Trigger!.StartBattleHook();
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
        dynamicSession!.Trigger!.StartBattleEndScript();
        if (Display is not null) BindDynamicDisplay();
    }

    private void HandleWorldBattleVictoryBoundary()
    {
        var lifecycle = worldBattleRequest!.Lifecycle;
        if (!worldBattleSettlementPresented && lifecycle.VictorySettlement is { } victory)
        {
            worldBattleSettlementPresented = true;
            worldBattleSettlementLines = BuildWorldSettlementLines(victory);
            if (worldBattleSettlementLines.Count > 0)
            {
                worldBattleSettlementStage = 0;
                worldBattleSettlementShownAt = worldBattleNow;
                WorldBattleMode = StoryBattlePresentation.Settlement;
                PresentWorldBattleSettlement();
                return;
            }
        }
        if (lifecycle.PendingBattleEndScript is not null)
        {
            BeginWorldBattleEndScript();
            return;
        }
        if (lifecycle.Completion is { } completion)
        {
            CompleteWorldBattle(completion);
            return;
        }
        worldBattleOuterDue = true;
        WorldBattleMode = lifecycle.Current.Combat.Phase == ClassicBattlePhase.Selecting
            ? StoryBattlePresentation.AttackMenu : StoryBattlePresentation.Resolving;
    }

    private List<string> BuildWorldSettlementLines(ClassicBattleVictorySettlement victory)
    {
        var words = worldCampaign!.Words;
        string WordOr(int id, string fallback) => words.TryGetValue(id, out string? v) ? v : fallback;
        var lines = new List<string>();
        if (victory.ExperienceGranted > 0)
            lines.Add($"{WordOr(PalStoryBattleView.ExpWord, "EXP")}:{victory.ExperienceGranted} {WordOr(PalStoryBattleView.CashWord, "CASH")}:{victory.CashGranted}");
        var members = worldBattleRequest!.Lifecycle.Current.Combat.Players;
        foreach (var growth in victory.Growth)
        {
            int member = 0;
            for (int i = 0; i < members.Count; i++)
                if (members[i].RoleId == growth.RoleId) { member = i + 1; break; }
            if (member == 0) continue;
            if (growth.LevelAfter > growth.LevelBefore)
                lines.Add($"{WordOr(PalStoryBattleView.LevelUpWord, "LVUP")}:{member}:{growth.LevelAfter}");
            foreach (int magic in growth.LearnedMagics)
                lines.Add($"{WordOr(PalStoryBattleView.LearnedMagicWord, "LEARN")}:{member}:{magic}");
        }
        return lines;
    }

    private void PresentWorldBattleSettlement()
    {
        worldBattleView!.Present(
            worldBattleRequest!.Lifecycle.Current.Combat,
            StoryBattlePresentation.Settlement,
            worldBattleEnemyIdle!,
            highlightedEnemySlot: worldBattleTargetSlot,
            settlementLine: worldBattleSettlementLines![worldBattleSettlementStage]);
    }

    private void CompleteWorldBattle(ClassicBattleLifecycleSession.CompletionReceipt completion)
    {
        var request = worldBattleRequest!;
        if (completion.Outcome == ClassicBattlePhase.Won)
        {
            StoryCashGranted += completion.CashGranted;
            StoryExperienceGranted += completion.ExperienceGranted;
        }

        FreeWorldBattleView();
        if (worldCompositor is not null)
        {
            worldCompositor.Visible = true;
            if (worldPalette is not null)
                worldCompositor.Palette.SetPalette(worldPalette);
        }
        ClearWorldBattleState();

        request.Lifecycle.NotifyBattleExited();
        if (!dynamicSession!.Trigger!.AcknowledgeBattle(request.Id, completion))
            throw new InvalidOperationException("World battle completion was not owned by the active trigger.");

        WorldBattlesCompleted++;
        LastWorldBattleOutcome = completion.Outcome;
        Display?.SetProcess(true);
        if (Display is not null) BindDynamicDisplay();
        SyncWorldConfirmState();
        ObserveWorldLostReload();
        RenderWorldScene();
        GD.Print($"PAL_WORLD_BATTLE_COMPLETED:team={request.EnemyTeamId};outcome={completion.Outcome};exp={completion.ExperienceGranted};cash={completion.CashGranted}");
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
            int target = worldBattleRequest!.Lifecycle.Current.Combat.LastAction!.TargetIndex;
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
            int actor = worldBattleRequest!.Lifecycle.Current.Combat.LastAction!.ActorIndex;
            if (pose < tail) worldBattleEnemyIdle![actor].SetFrame(enemy.At(pose).EnemyFrame);
            else AdvanceWorldBattleEnemies();
        }
    }

    private void FreeWorldBattleView()
    {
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
        worldBattleRequest = null;
        worldBattleVisual = null;
        worldBattleTeam = null;
        worldBattleEnemyIdle = null;
        worldBattleEnemyPresentation = null;
        worldBattlePlayerPresentation = null;
        worldBattleSpellPresentation = null;
        worldBattleCastSegmentDriver = null;
        worldBattleNumbers.Clear();
        worldBattleFeedbackBorn = false;
        worldBattleFeedbackBeforeHp = 0;
        worldBattleFeedbackEnemiesBefore = [];
        worldBattleLastAction = null;
        worldBattleLastSimulatedMagic = null;
        worldBattleSpellWasEnemy = false;
        worldBattleWavePhase = 0;
        worldBattleLastFlee = null;
        worldBattleFleeOrigin = null;
        worldBattleFleePartyIndex = -1;
        worldBattleFleeEscaped = false;
        worldBattleSettlementLines = null;
        worldBattleSettlementStage = 0;
        worldBattleSettlementPresented = false;
        worldBattleTargetSlot = 0;
        worldBattleAllySlot = 0;
        worldBattleCycle = 0;
        worldBattleConfirm = false;
        worldBattleCancel = false;
        worldBattleFlee = false;
        worldBattleDefend = false;
        worldBattleOpenMagic = false;
        worldBattleOpenItem = false;
        worldBattleAutoToggle = false;
        worldBattlePendingCommand = WorldBattlePendingTargetCommand.Attack;
        worldBattlePendingObjectId = 0;
        worldBattleMagicChoices.Clear();
        worldBattleItemChoices.Clear();
        worldBattleMagicIndex = 0;
        worldBattleItemIndex = 0;
        worldBattleCustomFeedbackDuration = 0;
        worldBattlePlayerMaxHps = [];
        WorldBattleMode = null;
    }

    private void ResetWorldCampaignSessionState()
    {
        FreeWorldBattleView();
        ClearWorldBattleState();
        FreeWorldShopView();
        shop = null;
        shopRequestId = Guid.Empty;
        worldShopIsAuto = false;
        worldShopPartyRoles = null;
        pendingShopKeys.Clear();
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
