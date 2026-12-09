using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Pal.Core;
using Pal.Core.Battle;
using Pal.Game.Dialogue;
using Pal.Game.Map;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using Pal.Core.State;
using Pal.Core.Exploration;
using Pal.Core.Events;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Core.Legacy;
using Pal.Core.Audio;
using Pal.Game.Audio;
using Pal.Game.Battle;
using Pal.Game.UI;

namespace Pal.Game;

public partial class Main : Node2D
{
    private static readonly string[] DirectionActions =
        ["exploration_south", "exploration_west", "exploration_north", "exploration_east"];
    // Matches ExplorationKey order: primary/alternate pairs for each direction action.
    private static readonly Key[] DirectionKeys =
        [Key.Down, Key.S, Key.Left, Key.A, Key.Up, Key.W, Key.Right, Key.D];
    private ExplorationInput? input;
    private FirstMandatoryBattleSession? battle;
    private PalMapScene? mapScene;
    private NpcInteractionRequest? activeTrigger;
    private FirstMandatoryBattleTriggerRequest? firstBattleActiveTrigger;
    private bool awaitingFirstBattleDraw;
    private bool firstBattleRendererSubscribed;
    private OriginalBattleRandom? firstBattleRandom;
    // Configuration retains its ulong spelling; the original generator uses its low 32 bits.
    // Missing configuration seeds once at startup, outside the deterministic Core generator.
    private static OriginalBattleRandom CreateBattleRandom(ulong? seed)
    {
        uint initialSeed = seed is { } value ? unchecked((uint)value)
            : (uint)System.Random.Shared.NextInt64(1L << 32);
        return new OriginalBattleRandom(initialSeed);
    }
    private ulong? initialFirstBattleSeed;
    public OriginalBattleRandom? FirstBattleRandom => firstBattleRandom;
    private DynamicEventWorld? firstBattleWorld;
    private RoleLiveState? roleLiveState;
    // #213 exploration menu: the story-profile host binds the Core menu session over the shared
    // live owners; the open menu owns input and freezes exploration updates (uigame.c).
    private ExplorationMenuSession? menu;
    private PalMenuView? menuView;
    private bool menuOpenPressed;
    private readonly List<ExplorationMenuKey> pendingMenuKeys = new();
    // #217 shop (story-profile context): the Core shop session over the shared cash/inventory
    // owners; the open shop owns input and freezes exploration updates while the trigger call
    // parks inside PAL_BuyMenu/PAL_SellMenu (script.c 0x0026/0x0027).
    internal ExplorationShopSession? shop;
    internal PalShopView? shopView;
    internal Guid shopRequestId;
    private readonly List<ExplorationMenuKey> pendingShopKeys = new();
    private bool awaitingSceneDraw;
    private bool rendererSubscribed;
    private GameSceneConfiguration? configuration;
    private bool initializationAttempted;
    private bool exited;
    private PalAudioHost? audioHost;
    private uint audioLastTickMs;
    private DesktopSettingsStorage? desktopSettingsStorage;
    private DesktopSettings desktopSettings = DesktopSettings.Default;
    private int lastAppliedMenuSettingsRevision;
    private const int DefaultWindowedWidth = 1280;
    private const int DefaultWindowedHeight = 800;
    private bool appliedFullscreen;
    private Vector2I? savedWindowedPosition;
    private Vector2I? savedWindowedSize;
    public PalAudioHost? AudioHost => audioHost;
    public PalAudioHostSnapshot? AudioSnapshot => audioHost?.GetSnapshot();
    /// <summary>Atomic desktop-settings storage (<c>user://settings.json</c> by default), shared by M10-A11 audio and M10-A12 fullscreen.</summary>
    public DesktopSettingsStorage? DesktopSettingsStorage => desktopSettingsStorage;
    /// <summary>Current in-memory desktop settings (audio volumes/mutes + fullscreen).</summary>
    public DesktopSettings DesktopSettings => desktopSettings;
    /// <summary>Current persisted fullscreen preference hook for M10-A12.</summary>
    public bool Fullscreen => desktopSettings.Fullscreen;
    public string? Failure { get; private set; }
    public event Action<string>? Failed;
    /// <summary>Raised when the player confirms Quit Game in the System Menu; <see cref="GameStartup"/> handles process exit.</summary>
    public event Action? QuitRequested;
    /// <summary>Raised when the player confirms Return to Title in the System Menu.</summary>
    public event Action? ReturnToTitleRequested;
    /// <summary>True once the 0x004E lost-reload boundary parked the story call: business
    /// advancement stops while the registered defeat-reload request waits for its processing
    /// boundary or the run stays in its closable failure terminal, distinct from an
    /// unexpected <see cref="Failure"/>.</summary>
    public bool StoryLostTerminal { get; private set; }
    /// <summary>How many lost-reload requests this Main registered; the boundary registers
    /// exactly once per parked request (#148 Decision 28).</summary>
    public int StoryLostReloadDiagnostics { get; private set; }
    /// <summary>The located reason the defeat recovery closed in its failure terminal (#228;
    /// #148 Decision 30, Stories 44/45/48): null before any request failed and after a
    /// successful reload. Distinct from <see cref="Failure"/> (unexpected host errors) and
    /// from the formal menu's own save/load failure receipts — the three never collapse into
    /// one state.</summary>
    public string? StoryLostReloadFailure { get; private set; }
    // #228: the registered defeat-reload request's one-shot processing state. The request's
    // own committed boundary only marks it due; repeats, stale parked requests and old
    // session receipts never re-switch, and the failure terminal never auto-retries.
    private bool lostReloadDue;
    private bool lostReloadDone;
    private PlayerSaveStorage? storySaveStorage;
    /// <summary>The session's current recovery slot (#148 Decision 27): null in an independent
    /// context; only a completed save (#224) or a completed read (#227 — always this session's
    /// actually selected slot, never the payload's carried one) switches it. Browsing,
    /// rejection, write failure, read failure and cancellation never do.</summary>
    public int? CurrentRecoverySlot { get; private set; }
    /// <summary>The gameplay content identity this session's saves bind to (#221 matrix D1):
    /// the scene bundle hash folded with every verified resource hash, independent of
    /// run-specific resource paths so the same content in another directory keeps its identity
    /// and a different language package never misjudges gameplay identity (#148 Decision 15).</summary>
    public string? SaveContentIdentity { get; private set; }
    /// <summary>The formal chain's controlled storage adapter (tests read slots back through
    /// this exact production instance; no second save chain exists anywhere).</summary>
    public PlayerSaveStorage? SaveStorage => storySaveStorage;
    public Func<PalStoryBattleView> StoryBattleViewFactory { get; set; } = () => new PalStoryBattleView();

    /// <summary>Configure once before entering the tree. The host owns this node, including on failure.
    /// Initialization occurs in _Ready; failed or removed scenes must be freed, not reused.</summary>
    public void Configure(GameSceneConfiguration selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (IsInsideTree() || configuration is not null || initializationAttempted || exited || Failure is not null)
            throw new InvalidOperationException("Configure the scene exactly once before entering the tree.");
        configuration = selection;
    }

    public void Configure(GameSceneConfiguration selection, ulong initialFirstBattleSeed)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (selection.BattleProfile is null)
            throw new ArgumentException("An initial first-battle seed requires a first-battle profile.", nameof(selection));
        Configure(selection);
        this.initialFirstBattleSeed = initialFirstBattleSeed;
    }

    public ExplorationState? Exploration => Battle?.Current ?? Interaction?.Current ?? dynamicSession?.Current ?? input?.Current;
    public NpcInteractionSession? Interaction { get; private set; }
    public FirstMandatoryBattleSession? Battle => battle;
    public string? SelectedLanguage { get; private set; }
    public PalTriggerDialogue? Dialogue { get; private set; }
    public PalDialogueDisplay? Display { get; private set; }
    /// <summary>The #213 exploration menu session bound to the story-profile host, or null on
    /// hosts without the formal shared live-state chain (supported context of this leaf).</summary>
    public ExplorationMenuSession? Menu => menu;
    public PalMenuView? MenuView => menuView;
    public ExplorationShopSession? Shop => shop;
    public PalShopView? ShopView => shopView;
    public RoleLiveState? RoleLiveState => roleLiveState;
    // Actual Main callback completion; display completion has its own production boundary.
    public event Action? UpdateCompleted;

    public override void _Ready()
    {
        if (initializationAttempted || exited || Failure is not null) return;
        initializationAttempted = true;
        string? selectedProfilePath = null, scenePath = null, staticProfilePath = null;
        try
        {
            var selected = configuration ?? throw new InvalidOperationException("Configure the scene before entering the tree.");
#if DEBUG
            if (selected.BattlePresentation is not null) { InitializeBattlePresentation(selected); return; }
#endif
            selectedProfilePath = selected.WorldManifest ?? selected.DynamicProfile ?? selected.StoryProfile;
            if (selected.WorldManifest is not null) { ValidateDefaultLaunchRequiredAssets(selected); InitializeWorld(selected); return; }
            if (selected.DynamicProfile is not null) { InitializeDynamic(selected); return; }
            if (selected.StoryProfile is not null) { InitializeStory(selected); return; }
            string root = selected.Root, profile = selected.Profile, language = selected.Language;
            selectedProfilePath = selected.BattleProfile ?? selected.DialogueProfile ?? selected.Profile;
            bool staticAcceptance = selected.StaticAcceptance;
            string? dialogueProfile = selected.DialogueProfile;
            string? battleProfile = selected.BattleProfile;
            PalNpcInteractionProfile? npc = null;
            CheckedFirstMandatoryBattleProfile? firstBattle = null;
            if (dialogueProfile is not null)
            {
                npc = NativeNpcInteractionProfile.Load(dialogueProfile);
                root = npc.StaticResources; profile = npc.StaticProfile;
            }
            else if (battleProfile is not null)
            {
                firstBattle = NativeFirstMandatoryBattleProfile.Load(battleProfile);
                root = firstBattle.StaticResources; profile = firstBattle.StaticProfile;
            }
            scenePath = root + "/Scenes/Scene.tscn";
            staticProfilePath = profile;
            var map = NativeSceneLoader.Load(root);
            CheckedExplorationProfile checkedProfile;
            FirstMandatoryBattleSession? preparedBattle = null;
            ExplorationInput? preparedInput = null;
            try
            {
                if (firstBattle is not null)
                {
                    (checkedProfile, preparedBattle) = NativeFirstMandatoryBattleProfile.ValidateStaticSelection(firstBattle, map);
                }
                else checkedProfile = NativeExplorationProfile.Load(profile, map.Data);
                if (staticAcceptance || npc is not null) ValidateStaticAcceptance(map.Data, checkedProfile);
                if (npc is not null)
                {
                    ValidateDialogueScene(map.Data, npc);
                    checkedProfile.SetPalette(map.Data, Palette(map.Data));
                }
                if (npc is null && preparedBattle is null) preparedInput = new ExplorationInput(new ExplorationSession(checkedProfile.Rules, checkedProfile.Leader));
                map.InitializeScene(preparedBattle?.Current.Plan ?? checkedProfile.Plan, checkedProfile.TextureFor);
            }
            catch { map.Free(); throw; }
            battle = preparedBattle;
            input = preparedInput;
            SelectedLanguage = language;
            mapScene = map;
            AddChild(map);
            if (npc is not null)
            {
                Display = new PalDialogueDisplay();
                Display.Failed += DisplayFailed;
                AddChild(Display);
                Dialogue = new PalTriggerDialogue(); AddChild(Dialogue);
                Display.ActivePaletteChanged += colors =>
                {
                    if (Failure is not null || exited) return;
                    checkedProfile.SetPalette(map.Data, colors);
                    map.UpdateScene(Exploration!.Plan);
                };
                // Ordinary dialogue blocks exploration. Redraw the retained current scene, not
                // the initial pose or a screenshot; the display removes its own overlay.
                Display.BackgroundRestoreRequested += () =>
                {
                    if (Failure is null && !exited) map.UpdateScene(Exploration!.Plan);
                };
                Dialogue.Initialize(Display, npc.EventsIndex, npc.DialogueDirectory, Palette(map.Data), map.Data, language);
                var entries = Dialogue.Session!.Entries.Where(e => e.OwnerType == "eventObject" && e.OwnerId == 60 && e.Slot == "wTriggerScript").ToArray();
                if (entries.Length != 1) throw new InvalidDataException("Independent dialogue requires one owner60 trigger entry");
                Interaction = new NpcInteractionSession(checkedProfile.Rules, checkedProfile.Leader, entries[0]);
                Display.UpdateCompleted += CompleteTrigger; // after adapter receipt/restoration
                RenderingServer.FramePostDraw += StartAfterSceneDraw;
                rendererSubscribed = true;
                GD.Print($"PAL_M3_DIALOGUE_ACCEPTANCE:scene4/map10; owner60/0188; language={language}; not normal scene story/free exploration");
            }
            GD.Print($"PAL_MAP_LOADED:{root}/Scenes/Scene.tscn");
            if (firstBattle is { Closure: not null, Resources: not null } real)
            {
                // #53 real host: the verified closure opens @09C3 through the production
                // dialogue/battle executor; the search-trigger transition rides the same
                // draw boundary as the story host.
                Display = new PalDialogueDisplay();
                Display.Failed += DisplayFailed;
                AddChild(Display);
                Dialogue = new PalTriggerDialogue(); AddChild(Dialogue);
                Display.ActivePaletteChanged += colors =>
                {
                    if (Failure is not null || exited) return;
                    checkedProfile.SetPalette(map.Data, colors);
                    map.UpdateScene(Exploration!.Plan);
                };
                Display.BackgroundRestoreRequested += () =>
                {
                    if (Failure is null && !exited) map.UpdateScene(Exploration!.Plan);
                };
                Dialogue.PaletteFromScene = Palette(map.Data);
                // The real call mutates one shared dynamic world (script verbs) while the battle
                // half runs the same verified content; the world is bound before initialization.
                // The @09C3 performance also mutates global objects outside the static bundle;
                // the closure-bound table extends the world's object set (ids stay unique).
                var staticIds = new System.Collections.Generic.HashSet<int>(Battle!.Rules.Objects.Select(o => (int)o.Id));
                var extendedRules = Battle.Rules.WithObjects(Battle.Rules.Objects
                    .Concat(real.Resources.GlobalObjects.Where(o => !staticIds.Contains(o.Id))));
                // Seed the validated battle declarations once; party order is explicit and
                // independent of how many role records the content declares.
                roleLiveState = new RoleLiveState(real.Resources.BattleContent.InitialRoles.Values.ToArray());
                var world = DynamicEventWorld.ForHost(extendedRules, Battle.Current.Leader,
                    map.Data.SceneId, map.Data.WScriptOnEnter, map.Data.WScriptOnTeleport,
                    roleLiveState, real.Resources.BattleContent.Players.Select(player => player.RoleId).ToArray(),
                    map.Data.Palette.PaletteId,
                    (string.IsNullOrWhiteSpace(map.Data.Palette.SelectedLighting) ? map.Data.Palette.Lighting : map.Data.Palette.SelectedLighting) == "night");
                Dialogue.FirstBattleWorld = world;
                firstBattleWorld = world;
                firstBattleRandom = CreateBattleRandom(initialFirstBattleSeed ?? selected.BattleSeed);
                Dialogue.PreviewSessionFactory = () =>
                {
                    var fork = firstBattleRandom.Fork();
                    try
                    {
                        return (new TriggerScriptSession(real.Resources.Events,
                            language == "zh-Hans" ? real.Resources.Chinese : real.Resources.English,
                            real.Resources.BattleContent, fork, world.CreateIsolatedCopy(),
                            Dialogue.Session!.Context.Color), fork);
                    }
                    catch { fork.Dispose(); throw; }
                };
                Dialogue.Initialize(Display, real.Resources, language, firstBattleRandom, map.Data);
#if DEBUG
                ObserveDialogueBattleSetupExport(Dialogue.Session!);
#endif
                if (!Battle.InitializeTrigger(Dialogue.Session!))
                    throw new InvalidOperationException("First battle trigger could not initialize its production world before exploration.");
                // The verified closure reuses the production story-battle machinery: the facade
                // carries the same checked exploration, scene, palette and settlement words, so
                // team18's real battle, hooks and settlement run through the identical host.
                var res = real.Resources;
                var triggerEntry = Dialogue.Session!.Entries.Single(e =>
                    e is { OwnerType: "eventObject", OwnerId: 28, Slot: "wTriggerScript", Kind: "trigger" } && e.SourceAddress == real.Closure.TriggerEntryAddress);
                story = new CheckedStoryProfile(real.StaticResources, real.StaticProfile, map.Data.BundleSha256,
                    "first-mandatory-battle verified closure", triggerEntry, res.Events,
                    language == "zh-Hans" ? res.Chinese : res.English, res.BattleContent, real.Closure.VerifiedRequirements,
                    checkedProfile, res.Font, res.Prompts.ToArray(),
                    res.Portraits.ToDictionary(x => x.Key, x => x.Value), Palette(map.Data), map.Data.Palette,
                    res.ResourceSha256.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal),
                    mapScenePackedScene(real.StaticResources), language == "zh-Hans" ? res.ChineseWords : res.EnglishWords);
                storyVisual = real.Visual;
                Display.UpdateCompleted += CompleteFirstBattleTrigger;
                RenderingServer.FramePostDraw += StartFirstBattleAfterSceneDraw;
                firstBattleRendererSubscribed = true;
                GD.Print($"PAL_M4_FIRST_BATTLE_REAL:scene2/map12; owner28/09C3; language={language}; closure verified; teams=[{string.Join(",", real.Closure.VerifiedBattleTeamIds)}]");
            }
            else if (firstBattle is not null) GD.Print($"PAL_M4_FIRST_BATTLE_CONTEXT:scene2/map12; owner28/09C3; language={language}; trigger closure unavailable");
            if (staticAcceptance) GD.Print("PAL_M3_STATIC_ACCEPTANCE:scene4/map10; events are not scheduled");
            GD.Print($"PAL_GAME_READY:{Pal.Core.Startup.Status}");
        }
        catch (Exception e)
        {
            Fail(StartupDiagnostics.Format(selectedProfilePath, scenePath, staticProfilePath, e.Message));
        }
    }

    private static ExplorationMenuKey DirectionMenuKey(int direction) => direction switch
    {
        0 => ExplorationMenuKey.Down,
        1 => ExplorationMenuKey.Left,
        2 => ExplorationMenuKey.Up,
        _ => ExplorationMenuKey.Right,
    };

    private static Color[] Palette(PalSceneData scene) => Enumerable.Range(0, 256).Select(i =>
        new Color(scene.Palette.Rgb[i * 3] / 255f, scene.Palette.Rgb[i * 3 + 1] / 255f, scene.Palette.Rgb[i * 3 + 2] / 255f)).ToArray();

    private static void ValidateDialogueScene(PalSceneData scene, PalNpcInteractionProfile profile)
    {
        var owner = scene.Objects.Single(o => o.Id == 60);
        if (scene.BundleSha256 != profile.BundleSha256 || scene.WScriptOnEnter != 0 || scene.WScriptOnTeleport != 0
            || owner.WTriggerScript != 0x0188 || owner.WTriggerMode != 3 || owner.WAutoScript != 0)
            throw new InvalidDataException("Independent dialogue scene/source/owner60 trigger identity mismatch");
        if (scene.Palette is not { PaletteId: 0, SelectedLighting: "day", Rgb.Length: 768 })
            throw new InvalidDataException("Independent dialogue requires native palette0/day with 256 colors");
    }

    private static void ValidateStaticAcceptance(PalSceneData scene, CheckedExplorationProfile profile)
    {
        if (scene.SceneId != 4 || scene.MapId != 10 || scene.Objects.Count != 32)
            throw new InvalidDataException("M3 static acceptance requires scene 4 / map 10 and all 32 original objects");
        var owner = scene.Objects.SingleOrDefault(item => item.Id == 60);
        if (owner == null || owner.X != 1216 || owner.Y != 1344 || owner.WSpriteNum != 207
            || owner.SState != 2 || owner.SVanishTime != 0)
            throw new InvalidDataException("M3 static acceptance owner 60 identity/initial state mismatch");
        if (profile.Leader.X != 1232 || profile.Leader.Y != 1336 || profile.Leader.Direction != 0
            || profile.Leader.Layer != 0 || profile.Leader.StepPhase != 0)
            throw new InvalidDataException("M3 static acceptance profile must use start (1232,1336), South0, layer0/phase0, role0");
    }

    public override void _Input(InputEvent @event)
    {
        if (Failure is not null || exited || @event is not InputEventKey key) return;
        // Global F11 borderless fullscreen toggle (M10-A12): works across all modes and never
        // repurposes Key.Alt (preserved as original kKeyMenu).
        if (key.Keycode == Key.F11)
        {
            if (key.Pressed)
            {
                if (!key.Echo) ToggleFullscreen();
                GetViewport().SetInputAsHandled();
            }
            return;
        }
#if DEBUG
        if (presentationRequest is not null)
        {
            try { HandleBattlePresentationKey(key); }
            catch (Exception error) { Fail("Battle presentation input failed: " + error.Message); }
            return;
        }
#endif
        if (Exploration is null) return;
        try
        {
            if (HandlePrivateBattleAnyKey(key)) return;
            if (HandleWorldInput(key)) return;
            if (HandleStoryBattleCommandKey(key)) return;
            for (int i = 0; i < DirectionKeys.Length; i++)
            {
                if (key.Keycode != DirectionKeys[i] || !key.IsAction(DirectionActions[i / 2])) continue;
                if (storyRequest is not null)
                {
                    // The active story battle owns direction keys: both horizontal and vertical
                    // arrows/WASD cycle the enemy-slot target highlight and never bleed into exploration.
                    if (key.Pressed && !key.Echo && StoryBattleMode is StoryBattlePresentation.TargetMenu
                        or StoryBattlePresentation.AllyTargetMenu or StoryBattlePresentation.MagicMenu or StoryBattlePresentation.ItemMenu)
                    {
                        storyCycle = i / 2 is 0 or 3 ? 1 : -1;
                        GetViewport().SetInputAsHandled();
                    }
                    // input.c: 'd' is kKeyDefend (uibattle.c 1166-1171: the main move menu
                    // commits the defend action directly; no target menu exists for it). The
                    // exploration east alias carries the same physical key, so the battle
                    // consumes it inside this branch — the standalone blocks below are
                    // unreachable for a direction-alias key.
                    else if (key.Pressed && !key.Echo && key.Keycode == Key.D
                        && StoryBattleMode == StoryBattlePresentation.AttackMenu)
                    {
                        storyDefend = true;
                        GetViewport().SetInputAsHandled();
                    }
                    return;
                }
                if (menu is { Mode: ExplorationMenuMode.ItemScript })
                {
                    // #215: the pending item script owns the frame (play.c blocks inside
                    // PAL_RunTriggerScript): direction presses never reach the frozen world and
                    // never queue menu keys; releases keep held-key state truthful for the resume.
                    if (key.Pressed) GetViewport().SetInputAsHandled();
                    else if (dynamicSession is { } dynamicRelease) dynamicRelease.Release((ExplorationKey)i);
                    else if (battle is { } battleRelease) battleRelease.Release((ExplorationKey)i);
                    else if (Interaction is { } interactionRelease) interactionRelease.Release((ExplorationKey)i);
                    else input!.Release((ExplorationKey)i);
                    return;
                }
                if (menu is { Mode: ExplorationMenuMode.MagicOnUse or ExplorationMenuMode.MagicOnSuccess })
                {
                    // #216: the pending magic cast's on-use/on-success script owns the frame
                    // (uigame.c blocks inside PAL_RunTriggerScript): direction presses never
                    // reach the frozen world and never queue menu keys; releases keep held-key
                    // state truthful for the resume.
                    if (key.Pressed) GetViewport().SetInputAsHandled();
                    else if (dynamicSession is { } dynamicRelease) dynamicRelease.Release((ExplorationKey)i);
                    else if (battle is { } battleRelease) battleRelease.Release((ExplorationKey)i);
                    else if (Interaction is { } interactionRelease) interactionRelease.Release((ExplorationKey)i);
                    else input!.Release((ExplorationKey)i);
                    return;
                }
                if (menu is { Mode: not ExplorationMenuMode.Closed })
                {
                    // The open menu owns direction presses (uigame.c menu loops); releases keep
                    // the exploration held-key state truthful for the post-close resume.
                    if (key.Pressed)
                    {
                        if (!key.Echo) pendingMenuKeys.Add(DirectionMenuKey(i / 2));
                        GetViewport().SetInputAsHandled();
                    }
                    else if (dynamicSession is { } dynamicRelease) dynamicRelease.Release((ExplorationKey)i);
                    else if (battle is { } battleRelease) battleRelease.Release((ExplorationKey)i);
                    else if (Interaction is { } interactionRelease) interactionRelease.Release((ExplorationKey)i);
                    else input!.Release((ExplorationKey)i);
                    return;
                }
                if (shop is { Mode: not ExplorationShopMode.Closed })
                {
                    // #217: the open shop owns direction presses (uigame.c menu loops); releases
                    // keep the exploration held-key state truthful for the post-close resume.
                    if (key.Pressed)
                    {
                        if (!key.Echo) pendingShopKeys.Add(DirectionMenuKey(i / 2));
                        GetViewport().SetInputAsHandled();
                    }
                    else if (dynamicSession is { } dynamicRelease) dynamicRelease.Release((ExplorationKey)i);
                    else if (battle is { } battleRelease) battleRelease.Release((ExplorationKey)i);
                    else if (Interaction is { } interactionRelease) interactionRelease.Release((ExplorationKey)i);
                    else input!.Release((ExplorationKey)i);
                    return;
                }
                if (dynamicSession is { } dynamic)
                {
                    if (key.Pressed) dynamic.Press((ExplorationKey)i, key.Echo);
                    else dynamic.Release((ExplorationKey)i);
                }
                else if (battle is { } firstBattle)
                {
                    if (key.Pressed) firstBattle.Press((ExplorationKey)i, key.Echo);
                    else firstBattle.Release((ExplorationKey)i);
                }
                else if (Interaction is { } interaction)
                {
                    if (key.Pressed) interaction.Press((ExplorationKey)i, key.Echo);
                    else interaction.Release((ExplorationKey)i);
                }
                else if (key.Pressed) input!.Press((ExplorationKey)i, key.Echo);
                else input!.Release((ExplorationKey)i);
                return;
            }
            // Windows reference EnableKeyRepeat=false; no held search repeater or fresh-press gate.
            if (key.Pressed && !key.Echo && IsConfirmKey(key))
            {
                if (menu is { Mode: ExplorationMenuMode.ItemScript })
                {
                    // #215: the item script's display owns Search while the run is pending; the
                    // press propagates to it untouched and never queues a menu confirm or reaches
                    // the frozen exploration search.
                    return;
                }
                else if (menu is { Mode: ExplorationMenuMode.MagicOnUse or ExplorationMenuMode.MagicOnSuccess })
                {
                    // #216: the magic cast's script display owns Search while a run is pending;
                    // the press propagates to it untouched and never queues a menu confirm or
                    // reaches the frozen exploration search.
                    return;
                }
                else if (menu is { Mode: not ExplorationMenuMode.Closed })
                {
                    // The open menu consumes Search as its confirm; the press never reaches the
                    // exploration search, so closing cannot leak into an NPC trigger (uigame.c).
                    pendingMenuKeys.Add(ExplorationMenuKey.Confirm);
                    GetViewport().SetInputAsHandled();
                }
                else if (shop is { Mode: not ExplorationShopMode.Closed })
                {
                    // #217: the open shop consumes Search as its confirm (uigame.c); the press
                    // never reaches the frozen exploration search.
                    pendingShopKeys.Add(ExplorationMenuKey.Confirm);
                    GetViewport().SetInputAsHandled();
                }
                else if (storyRequest is not null)
                {
                    // The paused role hook's dialogue display consumes input itself; a menu
                    // confirm must not queue behind the script (fight.c 768-880 pause).
                    if (StoryBattleMode == StoryBattlePresentation.HookDialogue) return;
                    battleConfirm = true;
                }
                else if (dynamicSession is { Phase: DynamicEventPhase.Exploring } dynamic) dynamic.PressSearch();
                else if (battle is not null) battle.PressSearch();
                else if (Interaction is { Phase: not NpcInteractionPhase.Trigger } npc) npc.PressSearch();
                else return;
                GetViewport().SetInputAsHandled();
            }
            // input.c: 'q' is kKeyFlee. Only the story battle's action menu consumes it; the
            // parked display never sees battle-frame input.
            if (key.Pressed && !key.Echo && key.Keycode == Key.Q && storyRequest is not null
                && StoryBattleMode == StoryBattlePresentation.AttackMenu)
            {
                storyFlee = true;
                GetViewport().SetInputAsHandled();
            }
            // input.c 66-70: the kKeyMenu family (Escape/Insert/Alt/KP_0) cancels the active
            // battle menu. Only the selecting menus consume it; the paused role-hook dialogue
            // display owns its own input and exploration never sees battle-frame keys.
            if (key.Pressed && !key.Echo && storyRequest is not null
                && IsCancelKey(key)
                && StoryBattleMode is StoryBattlePresentation.AttackMenu or StoryBattlePresentation.TargetMenu
                    or StoryBattlePresentation.AllyTargetMenu or StoryBattlePresentation.MagicMenu or StoryBattlePresentation.ItemMenu)
            {
                storyCancel = true;
                GetViewport().SetInputAsHandled();
            }
            // input.c 66-70 kKeyMenu (Escape/Insert/Alt/KP_0): play.c 551 opens the in-game menu
            // from the clean exploring state after that frame's scene update; the press applies
            // at the real update boundary and the guard re-checks the mode owner there.
            if (key.Pressed && !key.Echo && IsCancelKey(key)
                && shop is { Mode: not ExplorationShopMode.Closed })
            {
                // #217: the open shop consumes kKeyMenu as its cancel (uigame.c's menu loops);
                // the press never queues an exploration menu open behind the parked trigger.
                pendingShopKeys.Add(ExplorationMenuKey.Cancel);
                GetViewport().SetInputAsHandled();
            }
            if (key.Pressed && !key.Echo && IsCancelKey(key)
                && storyRequest is null && menu is not null && shop is not { Mode: not ExplorationShopMode.Closed })
            {
                if (menu.Mode is not (ExplorationMenuMode.Closed or ExplorationMenuMode.ItemScript
                    or ExplorationMenuMode.MagicOnUse or ExplorationMenuMode.MagicOnSuccess))
                {
                    pendingMenuKeys.Add(ExplorationMenuKey.Cancel);
                    GetViewport().SetInputAsHandled();
                }
                else if (menu.Mode == ExplorationMenuMode.Closed)
                {
                    menuOpenPressed = true;
                    GetViewport().SetInputAsHandled();
                }
            }
        }
        catch (Exception error) { Fail($"Exploration input failed: {error.Message}"); }
    }

    public override void _Process(double delta)
    {
#if DEBUG
        if (presentationRequest is not null)
        {
            if (Failure is not null || exited) return;
            try
            {
                if (!BattlePresentationCompleted && BattlePresentationPendingCheckpoint is null)
                {
                    ProcessBattlePresentation();
                    PresentPrivateBattleScreenEffects(BattleUpdateTick());
                    StepAudioHost();
                }
                HoldBattlePresentationCheckpoint();
                UpdateCompleted?.Invoke();
            }
            catch (Exception error) { Fail("Battle presentation update failed: " + error.Message); }
            return;
        }
#endif
        if (Failure is not null || exited || Exploration is null || mapScene is null) return;
        try
        {
            ResumeStoryDisplay();
            ObserveStoryLostTerminal();
            if (StoryLostTerminal)
            {
                // The failure terminal only advances its presentation (red fade) while the
                // registered request waits for its processing boundary; no event, battle or
                // exploration business runs and no reward path can trigger.
                AdvanceStoryRedFade(unchecked((uint)Time.GetTicksMsec()));
                AdvanceLostReload();
                UpdateCompleted?.Invoke();
                return;
            }
            if (ProcessStoryBattle()) { PresentPrivateBattleScreenEffects(unchecked((uint)Time.GetTicksMsec())); StepAudioHost(); UpdateCompleted?.Invoke(); return; }
            if (worldManifest is not null) { ProcessWorldScene(); PresentPrivateBattleScreenEffects(unchecked((uint)Time.GetTicksMsec())); StepAudioHost(); UpdateCompleted?.Invoke(); return; }
            if (dynamicSession is not null) { ProcessDynamicScene(); StepAudioHost(); UpdateCompleted?.Invoke(); return; }
            // The headless dummy renderer has no presented frame. Preserve the command/redraw
            // submission boundary across actual callbacks; graphical runs wait for FramePostDraw.
            if (awaitingSceneDraw && DisplayServer.GetName() == "headless") StartAfterSceneDraw();
            if (awaitingFirstBattleDraw && DisplayServer.GetName() == "headless") StartFirstBattleAfterSceneDraw();
            if (Failure is not null) return;
            // play.c PAL_GameLoop: the frame's update runs first, then kKeyMenu opens the menu;
            // while the menu is open the world stays frozen (PAL_InGameMenu blocks the loop). The
            // parked shop request freezes the same way (script.c blocks inside PAL_BuyMenu).
            bool changed = shop is { Mode: not ExplorationShopMode.Closed } || menu is { Mode: not ExplorationMenuMode.Closed } ? false
                : battle?.Update(unchecked((uint)Time.GetTicksMsec()))
                ?? Interaction?.Update(unchecked((uint)Time.GetTicksMsec()))
                ?? input!.Update(unchecked((uint)Time.GetTicksMsec()));
            // World-wired first-battle call: the parked scene waits and counted movements
            // advance one step per committed update tick (the same per-tick ownership the
            // dynamic host uses); the map only redraws when the exploration really changed.
            if (firstBattleWorld is { } world && Dialogue?.Session is { Phase: Pal.Core.Events.TriggerScriptPhase.WaitingForSceneWait or Pal.Core.Events.TriggerScriptPhase.WaitingForMovement } trigger)
            {
                // One world step per 100ms due tick (the dynamic host's cadence), independent
                // of exploration movement commits; the acknowledged park may advance into a
                // display, which is bound immediately.
                uint now = unchecked((uint)Time.GetTicksMsec());
                if (firstBattleScriptUpdates.TakeDue(now))
                {
                    world.AdvanceTriggerTick(trigger);
                    Dialogue!.BindPendingDisplays();
                    CompleteFirstBattleTrigger();
                }
            }
            // #224: the world tracks the committed exploration leader (the dynamic host does
            // this after every walk), and the save gate's boundary advances exactly once per
            // committed production update — both before any input application, so a confirmed
            // save's request and its capture share this same boundary (#148 Decision 7).
            if (storyWorld is not null && Interaction?.Current is { } committedState)
                storyWorld.PublishLeader(committedState.Leader);
            storySaveGate?.NotifyProductionUpdateCommitted();
            ApplyShopInput();
            if (Failure is not null) return;
            ApplyMenuInput();
            if (Failure is not null) return;
            if (shop is { Mode: not ExplorationShopMode.Closed } || menu is { Mode: not ExplorationMenuMode.Closed })
            { UpdateCompleted?.Invoke(); return; }
            if (changed) mapScene.UpdateScene(Exploration.Plan);
            // Presentation transitions (redraw/fadeScene/fadeOut) in the world-wired call:
            // redraw the retained scene, then receipt after the delay elapsed.
            CompleteFirstBattleTransition();
            if (activeTrigger is null && Interaction?.PendingTrigger is { } request)
            {
                activeTrigger = request;
                awaitingSceneDraw = true;
            }
            if (firstBattleActiveTrigger is null && Battle?.PendingTrigger is { } battleRequest)
            {
                firstBattleActiveTrigger = battleRequest;
                awaitingFirstBattleDraw = true;
            }
            // Exploration/dialogue observers consume every real Main callback; first-battle
            // observers only consume committed updates, leaving no-change/rejection unpublished.
            StepAudioHost();
            if (battle is null || changed) UpdateCompleted?.Invoke();
        }
        catch (Exception e) { Fail($"Exploration update failed: {e.Message}"); }
    }

    private void StartAfterSceneDraw()
    {
        if (Failure is not null || exited || !awaitingSceneDraw || activeTrigger is not { } request) return;
        awaitingSceneDraw = false;
        try
        {
            if (story is not null) Dialogue!.Start(request.FileId, request.EntryId, request.Caller, request.Id);
            else Dialogue!.Start(request.FileId, request.EntryId, request.Caller);
            if (story is not null && !Interaction!.BindTrigger(request.Id, Dialogue.Session!))
                throw new InvalidOperationException("Selected trigger call could not bind its search request.");
            CompleteTrigger(); // Also handles synchronous, no-wait completion.
        }
        catch (Exception e) { Fail($"NPC trigger failed: {e.Message}"); }
    }

    /// <summary>Starts the verified @09C3 call after the committed search update's draw.</summary>
    private void StartFirstBattleAfterSceneDraw()
    {
        if (Failure is not null || exited || !awaitingFirstBattleDraw || Battle?.PendingTrigger is not { } request) return;
        awaitingFirstBattleDraw = false;
        try
        {
            var entry = Dialogue!.Session!.Entries.Single(e =>
                e is { OwnerType: "eventObject", OwnerId: 28, Slot: "wTriggerScript", Kind: "trigger" } && e.SourceAddress == request.EntryAddress);
            Guid requestId = Battle.PendingRequestId;
            if (requestId == Guid.Empty)
                throw new InvalidOperationException("First battle search request has no origin.");
            Dialogue.Start(entry.FileId, entry.Id, request.OwnerId, requestId);
            if (!Battle.BindTrigger(requestId, Dialogue.Session!))
                throw new InvalidOperationException("First battle trigger call could not bind its search request.");
            CompleteFirstBattleTrigger(); // also handles synchronous, no-display completion
        }
        catch (Exception e) { Fail($"First battle trigger failed: {e.Message}"); }
    }

    private uint firstBattleTransitionDeadline;
    private readonly Pal.Core.Events.ScriptUpdateClock firstBattleScriptUpdates = new(100);
    private readonly Pal.Core.Events.ScriptUpdateClock checkedStoryScriptUpdates = new(100);

    private void CompleteFirstBattleTransition()
    {
        if (firstBattleWorld is null || Dialogue?.Session?.PendingTransition is not { } transition)
        {
            firstBattleTransitionDeadline = 0;
            return;
        }
        uint now = unchecked((uint)Time.GetTicksMsec());
        if (firstBattleTransitionDeadline == 0)
        {
            int delay = transition.Kind == "redraw" ? Math.Max(60, transition.Parameter) : 60;
            firstBattleTransitionDeadline = unchecked(now + (uint)delay);
            mapScene!.UpdateScene(Exploration!.Plan);
            return;
        }
        if (unchecked((int)(now - firstBattleTransitionDeadline)) < 0) return;
        firstBattleTransitionDeadline = 0;
        _ = Dialogue.Session.AcknowledgeTransition(transition.Id);
        // The call advanced past its transition; a newly parked display must be bound.
        Dialogue.BindPendingDisplays();
        CompleteFirstBattleTrigger();
    }

    private static PackedScene mapScenePackedScene(string staticResources) =>
        (PackedScene)ResourceLoader.Load(staticResources + "/Scenes/Scene.tscn", cacheMode: ResourceLoader.CacheMode.IgnoreDeep);

    private void CompleteFirstBattleTrigger()
    {
        if (Failure is not null || exited || firstBattleActiveTrigger is null
            || Dialogue?.Session is not { Phase: TriggerScriptPhase.Completed } session) return;
        // Core owns the call identity, current scene publication and return deadline. A
        // refused receipt must leave both the facade request and Main's active call intact.
        if (!Battle!.CompleteTrigger(Battle.PendingRequestId, session, unchecked((uint)Time.GetTicksMsec())))
            throw new InvalidOperationException("First battle trigger completion does not match the active search request.");
        firstBattleActiveTrigger = null;
        mapScene!.UpdateScene(Battle.Current.Plan);
    }

    private void CompleteTrigger()
    {
        if (Failure is not null || exited || activeTrigger is not { } request || Dialogue?.Session is not { Phase: TriggerScriptPhase.Completed } session) return;
        // This callback follows the adapter's receipt at the same actual display update, not
        // a later Main observation frame. Palette/background consumers have already completed.
        if (!Interaction!.CompleteTrigger(request.Id, session, unchecked((uint)Time.GetTicksMsec())))
            throw new InvalidOperationException("NPC trigger completion does not match the active search request");
        if (storyWorld is not null) mapScene!.UpdateScene(Interaction.Current.Plan);
        activeTrigger = null;
    }

    private void DisplayFailed(Exception error) => Fail($"Dialogue update failed: {error.Message}");

    /// <summary>Observes the failure branch's formal state: starts the red fade when the
    /// 0x004F transition lands, and registers the completed failure story's 0x004E request
    /// exactly once (#228; #148 Decision 28) — this boundary never rebuilds inside the
    /// script stack; <see cref="AdvanceLostReload"/> processes the request at the next
    /// production update boundary.</summary>
    private void ObserveStoryLostTerminal()
    {
        if (story is not null && storyRedStep < 0 && Dialogue?.Session?.FadedToRed == true)
        {
            storyRedStep = 0;
            storyRedStepAt = presentationNow;
        }
        if (StoryLostTerminal || Dialogue?.Session?.PendingLostReload is not { } request) return;
        StoryLostTerminal = true;
        StoryLostReloadDiagnostics++;
        lostReloadDue = false;
        lostReloadDone = false;
        StoryLostReloadFailure = null;
        string team = request.EnemyTeamId is { } enemyTeam ? enemyTeam.ToString(System.Globalization.CultureInfo.InvariantCulture) : "none";
        string music = Dialogue.Session.Music is { } state ? state.MusicId.ToString(System.Globalization.CultureInfo.InvariantCulture) : "unchanged";
        GD.Print($"PAL_LOST_RELOAD_REQUESTED:{request.Position}; team={team}; boss={request.IsBoss}; caller={Dialogue.Session.Caller}; music={music}; "
            + $"recoverySlot={(CurrentRecoverySlot is { } slot ? slot : 0)}; processing=next-production-boundary");
    }

    /// <summary>#228 (parent #148 Decisions 28–30, Stories 41–48): processes the registered
    /// defeat-reload request exactly once, at the committed production boundary after its
    /// registration — never re-entering the script stack that parked it. With a current
    /// recovery slot it runs the same #227 chain (real slot read, #223 validation against
    /// this context's content identity, candidate/commit through CommitLoadedSession; no
    /// defeat-specific deserializer): a completed switch retires the lost terminal with its
    /// red presentation and resumes the rebuilt session. Without a current slot — or when
    /// the file, the archive or the preparation fails — the run closes in this closable
    /// terminal with one located reason: the original session, the recovery slot and every
    /// live owner stay untouched, nothing is refilled, no new game is faked and nothing
    /// auto-retries.</summary>
    private void AdvanceLostReload()
    {
        if (lostReloadDone) return;
        if (!lostReloadDue)
        {
            // Decision 28: the request's own committed boundary only registered it; the
            // reload happens in the next production update.
            lostReloadDue = true;
            return;
        }
        lostReloadDone = true;
        if (CurrentRecoverySlot is not { } slot || storySaveStorage is null)
        {
            LostReloadFailed("no-current-slot");
            return;
        }
        byte[]? bytes;
        try { bytes = storySaveStorage.ReadSlot(slot); }
        catch (InvalidDataException error) { LostReloadFailed(error.Message); return; }
        if (bytes is null) { LostReloadFailed("slot-missing"); return; }
        PlayerSaveV2 save;
        try { save = PlayerSaveJson.Decode(bytes, SaveContentIdentity!); }
        catch (InvalidDataException error) { LostReloadFailed(error.Message); return; }
        try { CommitLoadedSession(slot, save); }
        catch (InvalidDataException error) { LostReloadFailed(error.Message); return; }
        // Decision 29: the same chain rebuilt the session over the saved snapshot; the
        // terminal, its red presentation and the failed world retire with the old session.
        StoryLostTerminal = false;
        storyRedStep = -1;
        storyRedStepAt = 0;
        story!.Exploration.SetPalette(mapScene!.Data, story.Palette.ToArray());
        mapScene.UpdateScene(Exploration!.Plan);
        GD.Print($"PAL_LOST_RELOAD_COMPLETED:slot={slot};savedTimes={storySaveCount};recoverySlot={CurrentRecoverySlot}");
    }

    private void LostReloadFailed(string reason)
    {
        // Story 44/48: one located reason in the closable terminal; the original session and
        // the current recovery slot stay exactly as they were (Stories 30/40).
        StoryLostReloadFailure = reason;
        GD.Print($"PAL_LOST_RELOAD_FAILED:reason={reason};recoverySlot={(CurrentRecoverySlot is { } kept ? kept : 0)};terminal=closable;no-retry");
    }

    protected void Fail(string message)
    {
        if (Failure is not null || exited) return;
        Failure = message;
        awaitingSceneDraw = false;
        ProcessMode = ProcessModeEnum.Disabled;
        SetProcess(false);
        SetProcessInput(false);
        DisconnectRuntime();
        ReleaseAudioHost();
        ReleaseWorld();
        ReleaseStory();
        ReleaseDynamic();
        ReleaseFirstBattleRandom();
        Failed?.Invoke(message);
    }

    private static bool IsHeadlessDisplay() =>
        DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase);

    private static bool IsConfirmKey(InputEventKey key) =>
        key.Keycode is Key.Enter or Key.Space or Key.KpEnter
        || (key.Keycode == Key.Ctrl && key.Location != KeyLocation.Right);

    private static bool IsCancelKey(InputEventKey key) =>
        key.Keycode is Key.Escape or Key.Insert or Key.Alt or Key.Kp0;

    private void ClearHeldExplorationDirections()
    {
        dynamicSession?.ClearHeldDirections();
        battle?.ClearHeldDirections();
        Interaction?.ClearHeldDirections();
        input?.ClearHeldDirections();
    }

    /// <summary>Toggles borderless fullscreen mode and atomically persists <see cref="DesktopSettings.Fullscreen"/>.</summary>
    public DesktopSettingsWriteResult ToggleFullscreen()
    {
        DesktopSettings updated = desktopSettings with { Fullscreen = !desktopSettings.Fullscreen };
        DesktopSettingsWriteResult write = UpdateDesktopSettings(updated);
        GD.Print($"PAL_FULLSCREEN_TOGGLED:fullscreen={desktopSettings.Fullscreen};persisted={write.Published}");
        return write;
    }

    private void ApplyFullscreenMode(bool fullscreen, bool forceOnStartup = false)
    {
        if (!forceOnStartup && appliedFullscreen == fullscreen)
            return;

        appliedFullscreen = fullscreen;
        if (IsHeadlessDisplay())
            return;

        if (fullscreen)
        {
            if (DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Windowed)
            {
                Vector2I currentSize = DisplayServer.WindowGetSize();
                if (currentSize.X > 320 && currentSize.Y > 200)
                    savedWindowedSize = currentSize;
                savedWindowedPosition = DisplayServer.WindowGetPosition();
            }
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Fullscreen);
        }
        else if (!forceOnStartup)
        {
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
            Vector2I targetSize = savedWindowedSize is { X: > 320, Y: > 200 } s
                ? s
                : new Vector2I(DefaultWindowedWidth, DefaultWindowedHeight);
            DisplayServer.WindowSetSize(targetSize);
            if (savedWindowedPosition is { } pos)
                DisplayServer.WindowSetPosition(pos);
        }
    }

    /// <summary>Applies and atomically persists updated <see cref="DesktopSettings"/> (audio + fullscreen).
    /// Shared entry point for System Menu audio changes (M10-A11) and F11 fullscreen persistence (M10-A12).</summary>
    public DesktopSettingsWriteResult UpdateDesktopSettings(DesktopSettings updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        desktopSettings = updated.Normalize();
        audioHost?.ApplySettings(desktopSettings);
        menu?.SyncSystemAudioSettings(ToMenuAudioSettings(desktopSettings));
        ApplyFullscreenMode(desktopSettings.Fullscreen);
        return desktopSettingsStorage?.Save(desktopSettings)
            ?? new DesktopSettingsWriteResult(false, "storage-not-initialized");
    }

    private static ExplorationSystemAudioSettings ToMenuAudioSettings(DesktopSettings settings) => new(
        MusicMuted: settings.MusicMuted,
        SoundMuted: settings.SoundMuted,
        MasterVolumePercent: settings.MasterVolumePercent,
        BgmVolumePercent: settings.BgmVolumePercent,
        SfxVolumePercent: settings.SfxVolumePercent);

    private static DesktopSettings ApplyMenuAudioSettings(DesktopSettings current, ExplorationSystemAudioSettings menuAudio) =>
        current with
        {
            MasterVolume = DesktopSettings.PercentToVolume(menuAudio.MasterVolumePercent),
            BgmVolume = DesktopSettings.PercentToVolume(menuAudio.BgmVolumePercent),
            SfxVolume = DesktopSettings.PercentToVolume(menuAudio.SfxVolumePercent),
            MusicMuted = menuAudio.MusicMuted,
            SoundMuted = menuAudio.SoundMuted,
        };

    private void InitializeAudioHost(AudioStateMachine stateMachine, string? audioManifestUri)
    {
        NativeAudioManifest? manifest = audioManifestUri is not null
            ? NativeAudioManifest.Load(audioManifestUri)
            : null;
        var host = new PalAudioHost();
        AddChild(host);
        host.ApplySettings(desktopSettings);
        host.Bind(stateMachine, manifest);
        audioHost = host;
        audioLastTickMs = unchecked((uint)Time.GetTicksMsec());
    }

    private void StepAudioHost()
    {
        if (audioHost is null) return;
        uint now = unchecked((uint)Time.GetTicksMsec());
        double deltaSeconds = Math.Max(0, unchecked((int)(now - audioLastTickMs))) / 1000.0;
        audioLastTickMs = now;
        audioHost.Sync(deltaSeconds);
    }

    private void ReleaseAudioHost()
    {
        if (audioHost is not null && GodotObject.IsInstanceValid(audioHost))
        {
            audioHost.GetParent()?.RemoveChild(audioHost);
            audioHost.Free();
        }
        audioHost = null;
        audioLastTickMs = 0;
    }

    private void DisconnectRuntime()
    {
#if DEBUG
        StopObservingDialogueBattleSetupExport();
#endif
        if (rendererSubscribed)
        {
            RenderingServer.FramePostDraw -= StartAfterSceneDraw;
            rendererSubscribed = false;
        }
        if (Display is not null)
        {
            Display.UpdateCompleted -= CompleteTrigger;
            Display.Failed -= DisplayFailed;
        }
    }

    private void ReleaseFirstBattleRandom()
    {
        if (Dialogue is not null) Dialogue.PreviewSessionFactory = null;
        firstBattleRandom?.Dispose(); firstBattleRandom = null;
    }

    public override void _ExitTree()
    {
        exited = true;
        DisconnectRuntime();
        ReleaseAudioHost();
        ReleaseWorld();
        ReleaseStory();
        ReleaseDynamic();
        ReleaseFirstBattleRandom();
        activeTrigger = null; firstBattleActiveTrigger = null; Interaction = null; input = null; battle = null; mapScene = null;
        if (firstBattleRendererSubscribed)
        {
            RenderingServer.FramePostDraw -= StartFirstBattleAfterSceneDraw;
            firstBattleRendererSubscribed = false;
        }
        Display = null; Dialogue = null; SelectedLanguage = null;
        firstBattleWorld = null; roleLiveState = null;
    }
}
