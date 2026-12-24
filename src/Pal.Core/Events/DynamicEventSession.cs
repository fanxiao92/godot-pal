using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pal.Core.Audio;
using Pal.Core.Battle;
using Pal.Core.Cutscene;
using Pal.Core.State;
using Pal.Core.Exploration;
using Pal.Core.Dialogue;

namespace Pal.Core.Events;

/// <summary>Mutable event-object word (script.c LPEVENTOBJECT subset): the dynamic fields the
/// #52 slice changes at runtime. Static identity (sprite, frames) stays with the initial record.</summary>
public sealed class DynamicEventObject(SceneObject initial)
{
    public int Id { get; } = initial.Id;
    public int X { get; internal set; } = initial.X;
    public int Y { get; internal set; } = initial.Y;
    public int Layer { get; internal set; } = initial.Layer;
    public int Direction { get; internal set; } = initial.Direction;
    public int CurrentFrame { get; internal set; } = initial.CurrentFrame;
    public int State { get; internal set; } = initial.State;
    public int VanishTime { get; internal set; } = initial.VanishTime;
    public int TriggerMode { get; internal set; } = initial.TriggerMode;
    public int TriggerEntry { get; internal set; } = initial.TriggerEntry;
    public int AutoEntry { get; internal set; } = initial.AutoEntry;
    // script.c wScriptIdleFrameCountAuto: one counter per object, shared by the auto
    // end-redirect/goto limits and the auto frame wait; reset on fall-through.
    public int AutoIdleCount { get; internal set; }
    // script.c nScriptIdleFrame: the trigger counter for 0x0002/0x0003, independent of the auto
    // counter; the trigger gate pre-increments while below the limit and resets on fall-through.
    // Owned by the event object (the reference's pEvtObj field) and therefore per caller.
    public int TriggerIdleCount { get; internal set; }
    public SceneSprite? Sprite { get; internal set; } = initial.Sprite;
    public int SpriteFramesAuto { get; internal set; } = initial.SpriteFramesAuto;
    // PAL_NPCWalkOneStep: only directional three-frame sprites use a four-step gait.
    internal int StepFrameCount => Initial.SpriteFrames switch { 0 => SpriteFramesAuto, 3 => 4, var n => n };
    internal SceneObject Initial { get; } = initial;
}

public enum DynamicEventPhase { Exploring, Trigger, Returning }

/// <summary>Semantic action label for a searchable exploration event object (TriggerMode 1..3).</summary>
public enum ExplorationInteractKind
{
    Talk = 0,
    Open = 1,
    Investigate = 2,
}

/// <summary>Read-only snapshot of the currently searchable event object within PAL_Search range.</summary>
public sealed record SearchTargetCandidate(
    int ObjectId,
    int WorldX,
    int WorldY,
    int Layer,
    int TriggerMode,
    int SpriteHeight,
    ExplorationInteractKind InteractKind);

public sealed record DynamicEventTriggerRequest(Guid Id, string FileId, string EntryId, int Caller, int SourceAddress);

/// <summary>The mutable world a dynamic-scene trigger script mutates (script.c/scene.c/play.c
/// subset). It owns the exploration session; the host never mutates objects directly.</summary>
public sealed partial class DynamicEventWorld
{
    private const int MaxScenes = 300;
    private static readonly string[] HiddenExperienceKeys =
        ["health", "magic", "attack", "magicPower", "defense", "dexterity", "flee"];

    private readonly IReadOnlyList<DynamicEventObject> allObjects;
    private readonly Dictionary<int, DynamicEventObject> objectById;
    private IReadOnlyList<DynamicEventObject> activeObjects;
    private readonly Dictionary<int, DynamicSceneEntry> scenes = new();
    private readonly Dictionary<int, System.Tuple<int, int>> sceneScripts = new();
    private readonly Dictionary<(int ObjectId, int SlotIndex), int> objectScripts = new();
    private readonly PartyTrailSlot[] partyTrail = new PartyTrailSlot[5];
    private readonly List<PartyMemberPose> partyMemberPoses = new();
    private readonly Dictionary<int, int> explicitPartyFrames = new();
    private readonly Dictionary<int, int> playerSpriteNumbers = new();
    private Dictionary<int, int>? spritesBeforeDeferredChange;
    private readonly List<TriggerSoundRequest> soundRequests = new();
    private readonly List<TriggerMagicCastAnimationRequest> magicCastAnimationRequests = new();
    private readonly List<ScreenBufferOperation> screenBufferOperations = new();
    private int paletteApplyRevision;
    private int screenBufferRevision;
    private readonly bool isCampaignWorld;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<DynamicEventWorld> _logger;

    /// <summary>Event objects belonging to the currently active scene (in legacy single-scene mode, all objects).</summary>
    public IReadOnlyList<DynamicEventObject> Objects => activeObjects;
    /// <summary>Global campaign EVENTOBJECT pool across all scenes (1-based IDs).</summary>
    public IReadOnlyList<DynamicEventObject> AllObjects => allObjects;
    /// <summary>All campaign SCENE rows keyed by 1-based SceneId.</summary>
    public IReadOnlyDictionary<int, DynamicSceneEntry> Scenes =>
        new System.Collections.ObjectModel.ReadOnlyDictionary<int, DynamicSceneEntry>(scenes);
    /// <summary>Currently loaded 1-based scene ID.</summary>
    public int SceneId { get; internal set; }
    /// <summary>Effective scene ID including an uncommitted PendingSceneChange (mirrors gpGlobals->wNumScene).</summary>
    public int EffectiveSceneId => PendingSceneChange?.TargetSceneId ?? SceneId;
    /// <summary>Currently loaded scene row, if present in Scenes.</summary>
    public DynamicSceneEntry? CurrentScene => scenes.TryGetValue(SceneId, out var entry) ? entry : null;
    public StaticLeader Leader { get; internal set; }
    /// <summary>gpGlobals->partyoffset (default 160, 112).</summary>
    public int PartyOffsetX { get; internal set; } = 160;
    public int PartyOffsetY { get; internal set; } = 112;
    /// <summary>gpGlobals->viewport derived from Leader - PartyOffset.</summary>
    public int ViewportX => Leader.X - PartyOffsetX;
    public int ViewportY => Leader.Y - PartyOffsetY;
    /// <summary>gpGlobals->rgTrail[5] party movement trail.</summary>
    public IReadOnlyList<PartyTrailSlot> PartyTrail => Array.AsReadOnly(partyTrail);
    /// <summary>Resolved trailing party member and follower poses (scene.c PAL_UpdatePartyGestures).</summary>
    public IReadOnlyList<PartyMemberPose> PartyMemberPoses => partyMemberPoses.AsReadOnly();
    /// <summary>True when the latest party gesture update was a walking step (PAL_UpdatePartyGestures fWalking).</summary>
    public bool IsPartyWalking { get; internal set; }
    /// <summary>Explicit party member frame overrides written by script.c 0x0015 (gpGlobals->rgParty[i].wFrame = dir*3 + gesture),
    /// cleared whenever PAL_UpdatePartyGestures overwrites party frames.</summary>
    public IReadOnlyDictionary<int, int> ExplicitPartyFrames => explicitPartyFrames;
    /// <summary>Monotonically incremented whenever 0x0075 setParty updates the active party composition.</summary>
    public int PartyCompositionVersion { get; internal set; }
    // Forced placement owns the formation even when the leader and all five trail slots coincide.
    internal int PartyPlacementVersion { get; private set; }
    /// <summary>script.c 0x0075 party roles (role+1 words); retained after the event.</summary>
    public IReadOnlyList<int> PartyRoles { get; internal set; } = [0];
    /// <summary>script.c 0x0098 followers (0..2 MGO sprite IDs).</summary>
    public IReadOnlyList<int> Followers { get; internal set; } = [];
    /// <summary>script.c 0x004A wNumBattleField word; 0 until a verb writes it.</summary>
    public int Battlefield { get; internal set; }
    /// <summary>Explicit-time audio control state machine (BGM tracks, fades, CD fallback, SFX queue).</summary>
    public AudioStateMachine Audio { get; }
    /// <summary>script.c 0x0045 wNumBattleMusic word (synchronized with Audio.BattleMusicId).</summary>
    public int BattleMusic
    {
        get => Audio.BattleMusicId;
        internal set => Audio.ApplySetBattleMusic(value);
    }
    private ushort collectValue;
    /// <summary>gpGlobals->wCollectValue: accumulated by 0x0033 and consumed by 0x0034 transformCollectedEnemies.</summary>
    public int CollectValue { get => collectValue; set => collectValue = ScriptWorldUpdateRules.CollectValueWord(value); }
    /// <summary>gpGlobals->fAutoBattle: enabled by 0x008A enableAutoBattle for the next/active battle.</summary>
    public bool AutoBattle { get; set; }
    /// <summary>global.h wScreenWave (default 0).</summary>
    public int ScreenWave { get; internal set; }
    /// <summary>global.h sWaveProgression (transient runtime phase; never persisted, zeroed on load).</summary>
    public int ScreenWaveProgression { get; internal set; }
    /// <summary>Transient 0..31 phase counter for PAL_ApplyWave (never persisted).</summary>
    public int ScreenWavePhase { get; internal set; }
    /// <summary>global.h wNumPalette (transient runtime palette ID set by 0x008B; never persisted in PlayerSaveV2).</summary>
    public int PaletteId { get; internal set; }
    /// <summary>global.h fNightPalette (default false).</summary>
    public bool NightPalette { get; internal set; }
    /// <summary>global.h fNeedToFadeIn (set by 0x0050/0x0093&lt;0, cleared by 0x0051/0x008C/0x0093&gt;=0).</summary>
    public bool NeedToFadeIn { get; internal set; }
    /// <summary>Whether 0x008B can apply immediately. 0x0053 and 0x0054 only select the palette flag.</summary>
    public bool CanApplyPaletteImmediately => !NeedToFadeIn;
    /// <summary>Immediate day-half palette apply request armed by 0x008B when !NeedToFadeIn.</summary>
    public ScreenPaletteApplyRequest? PendingPaletteApply { get; internal set; }
    /// <summary>video.c g_wShakeTime (transient; never persisted).</summary>
    public int ShakeTime { get; internal set; }
    /// <summary>video.c g_wShakeLevel (transient; never persisted).</summary>
    public int ShakeLevel { get; internal set; }
    public int ShakeRevision { get; private set; }
    /// <summary>Changes only when a script sets shake/wave words, not as playback advances.</summary>
    public int ScreenAnimationRevision { get; private set; }
    /// <summary>Incremented when 0x0035(times=0) or 0x008E requests an immediate VIDEO_UpdateScreen(NULL).</summary>
    public int ScreenRefreshRevision { get; internal set; }
    /// <summary>True after 0x00A6 backupScreen records a screen backup into gpScreenBak (transient).</summary>
    public bool HasScreenBackup { get; internal set; }
    /// <summary>Incremented on every 0x00A6 backupScreen.</summary>
    public int ScreenBackupRevision { get; internal set; }
    /// <summary>Incremented on every 0x008E restoreScreen.</summary>
    public int ScreenRestoreRevision { get; internal set; }
    /// <summary>Incremented on every WIN95 0x0076 showFbp clear-screen.</summary>
    public int ScreenClearRevision { get; internal set; }
    /// <summary>global.h iCurPlayingRNG: current RNG movie ID selected by 0x0036 setPlayingRng.</summary>
    public int CurrentPlayingRng { get; internal set; }
    /// <summary>Single authoritative 64 KB 8-bit indexed cutscene canvas (RNG/FBP/dialogue backup).</summary>
    public IndexedCanvas64K CutsceneCanvas { get; } = new();
    /// <summary>Last FadeToRed explicit-time spec recorded by 0x004F.</summary>
    public ScreenTransitionSpec? LastFadeToRedSpec { get; internal set; }
    /// <summary>global.h wChaseRange (default 1; 0 paused, 3 sped up).</summary>
    public int ChaseRange { get; internal set; } = 1;
    /// <summary>global.h wChasespeedChangeCycles countdown (resets ChaseRange to 1 on reaching 0).</summary>
    public int ChaseSpeedChangeCycles { get; internal set; }
    /// <summary>global.h dwFrameNum incremented per PAL_GameUpdate tick (used by 0x0011/0x007C parity gate).</summary>
    public uint FrameNumber { get; internal set; }
    // PAL_RunTriggerScript's static wLastEventObject is shared by invocations in this world.
    internal int LastEventObject { get; set; }
    /// <summary>script.c 0x0065 roleId -> MGO sprite number overrides.</summary>
    public IReadOnlyDictionary<int, int> PlayerSpriteNumbers =>
        new System.Collections.ObjectModel.ReadOnlyDictionary<int, int>(playerSpriteNumbers);
    /// <summary>Sprite selected at the last player resource load, not a deferred 0x0065 save target.</summary>
    public int GetDisplaySpriteNumber(int roleId) =>
        (spritesBeforeDeferredChange ?? playerSpriteNumbers).GetValueOrDefault(roleId);

    /// <summary>True after 0x0065 (reload!=0), 0x0075 (setParty), or 0x0098 (followers>0) requests a host player-sprite reload.</summary>
    public bool PendingPlayerSpriteReload { get; private set; }

    private void RequestPlayerSpriteReload()
    {
        spritesBeforeDeferredChange = null;
        PendingPlayerSpriteReload = true;
    }
    /// <summary>Two-phase scene change armed by 0x0059; committed via CommitSceneChange.</summary>
    public PendingSceneChangeRequest? PendingSceneChange { get; internal set; }
    /// <summary>Two-phase current-scene hot map reload armed by 0x0099(0xFFFF, mapNum); committed via CommitMapReload.</summary>
    public PendingMapReloadRequest? PendingMapReload { get; internal set; }
    /// <summary>Active scene rules for obstacle queries (0x0084 / 0x004C).</summary>
    public StaticSceneRules? ActiveRules
    {
        get => field?.WithPartyOffset(PartyOffsetX, PartyOffsetY);
        internal set;
    }

    internal StaticSceneRules ProjectRules(StaticSceneRules rules) =>
        rules.WithObjects(Objects.Select(DynamicEventSession.ObjectView)).WithPartyOffset(PartyOffsetX, PartyOffsetY);
    internal bool CollisionObjectsFollowWorld { get; set; }

    // Later autos probe the live window even when a mutation doesn't request a redraw.
    internal void RefreshCollisionObjects()
    {
        if (CollisionObjectsFollowWorld && ActiveRules is { } rules)
            ActiveRules = ProjectRules(rules);
    }

    /// <summary>Observable stub requests emitted by 0x0047 playSound.</summary>
    public IReadOnlyList<TriggerSoundRequest> SoundRequests => soundRequests.AsReadOnly();
    /// <summary>Last observable stub request emitted by 0x0077 stopMusic.</summary>
    public TriggerStopMusicRequest? LastStopMusicRequest { get; internal set; }
    /// <summary>Last observable stub request emitted by 0x00A3 playCdMusic.</summary>
    public TriggerCdMusicRequest? LastCdMusicRequest { get; internal set; }
    /// <summary>Observable stub requests emitted by 0x0092 showMagicCastAnimation.</summary>
    public IReadOnlyList<TriggerMagicCastAnimationRequest> MagicCastAnimationRequests => magicCastAnimationRequests.AsReadOnly();
    /// <summary>play.c gpGlobals->fEnteringScene: when set during Touch/Auto/onEnter, the
    /// current PAL_GameUpdate tick short-circuits immediately without running remaining objects.</summary>
    public bool EnteringScene { get; set; }
    /// <summary>Party role HP/MP words changed by script.c 0x001D/0x0022. Entries exist only
    /// for roles the host initialized from its own pre-battle profile.</summary>
    public IReadOnlyDictionary<int, DynamicRoleVitals> PartyVitals => new System.Collections.ObjectModel.ReadOnlyDictionary<int, DynamicRoleVitals>(partyVitals);
    private readonly Dictionary<int, DynamicRoleVitals> partyVitals = new();
    /// <summary>Explicit shared owner, or null for the legacy lightweight world-only path.</summary>
    public RoleLiveState? RoleLiveState { get; }
    public IReadOnlyDictionary<int, System.Tuple<int, int>> SceneScripts => sceneScripts;
    public IReadOnlyDictionary<(int ObjectId, int SlotIndex), int> ObjectScripts => objectScripts;

    /// <summary>Published when a world mutation is complete. An owned battle result publishes
    /// once after all live owners contain its final values.</summary>
    public event Action? WorldChanged;
    private bool applyingBattleResult;
    internal void PublishWorldChanged()
    {
        if (!applyingBattleResult) WorldChanged?.Invoke();
    }

    /// <summary>Copies the current world and all live roles into independently owned mutable
    /// storage. Call under the world's normal single-update ownership; no events execute and
    /// no WorldChanged subscribers are retained. Frozen static identity may remain shared.</summary>
    public DynamicEventWorld CreateIsolatedCopy(ILoggerFactory? loggerFactory = null) => new(this, loggerFactory);

    private DynamicEventWorld(DynamicEventWorld source, ILoggerFactory? loggerFactory = null)
    {
        _loggerFactory = loggerFactory ?? source._loggerFactory;
        _logger = _loggerFactory.CreateLogger<DynamicEventWorld>();
        isCampaignWorld = source.isCampaignWorld;
        allObjects = Array.AsReadOnly(source.allObjects.Select(obj => new DynamicEventObject(obj.Initial)
        {
            X = obj.X, Y = obj.Y, Layer = obj.Layer, Direction = obj.Direction, CurrentFrame = obj.CurrentFrame,
            State = obj.State, VanishTime = obj.VanishTime, TriggerMode = obj.TriggerMode,
            TriggerEntry = obj.TriggerEntry, AutoEntry = obj.AutoEntry, AutoIdleCount = obj.AutoIdleCount,
            TriggerIdleCount = obj.TriggerIdleCount, SpriteFramesAuto = obj.SpriteFramesAuto
        }).ToArray());
        objectById = allObjects.ToDictionary(o => o.Id);
        foreach (var (sceneId, entry) in source.scenes) scenes.Add(sceneId, entry.Clone());
        SceneId = source.SceneId;
        activeObjects = ResolveActiveObjects();
        Leader = source.Leader;
        PartyOffsetX = source.PartyOffsetX;
        PartyOffsetY = source.PartyOffsetY;
        Array.Copy(source.partyTrail, partyTrail, partyTrail.Length);
        partyMemberPoses.AddRange(source.partyMemberPoses);
        foreach (var (memberIndex, frame) in source.explicitPartyFrames) explicitPartyFrames.Add(memberIndex, frame);
        IsPartyWalking = source.IsPartyWalking;
        PartyCompositionVersion = source.PartyCompositionVersion;
        PartyPlacementVersion = source.PartyPlacementVersion;
        PartyRoles = Array.AsReadOnly(source.PartyRoles.ToArray());
        Followers = Array.AsReadOnly(source.Followers.ToArray());
        Battlefield = source.Battlefield;
        Audio = source.Audio.Clone();
        CollectValue = source.CollectValue;
        ScreenWave = source.ScreenWave;
        ScreenWaveProgression = source.ScreenWaveProgression;
        ScreenWavePhase = source.ScreenWavePhase;
        PaletteId = source.PaletteId;
        NightPalette = source.NightPalette;
        NeedToFadeIn = source.NeedToFadeIn;
        PendingPaletteApply = source.PendingPaletteApply;
        paletteApplyRevision = source.paletteApplyRevision;
        ShakeTime = source.ShakeTime;
        ShakeLevel = source.ShakeLevel;
        ShakeRevision = source.ShakeRevision;
        ScreenRefreshRevision = source.ScreenRefreshRevision;
        HasScreenBackup = source.HasScreenBackup;
        ScreenBackupRevision = source.ScreenBackupRevision;
        ScreenRestoreRevision = source.ScreenRestoreRevision;
        ScreenClearRevision = source.ScreenClearRevision;
        CurrentPlayingRng = source.CurrentPlayingRng;
        CutsceneCanvas = source.CutsceneCanvas.Clone();
        screenBufferRevision = source.screenBufferRevision;
        screenBufferOperations.AddRange(source.screenBufferOperations);
        LastFadeToRedSpec = source.LastFadeToRedSpec;
        ScreenAnimationRevision = source.ScreenAnimationRevision;
        ChaseRange = source.ChaseRange;
        ChaseSpeedChangeCycles = source.ChaseSpeedChangeCycles;
        FrameNumber = source.FrameNumber;
        LastEventObject = source.LastEventObject;
        EnteringScene = source.EnteringScene;
        PendingPlayerSpriteReload = source.PendingPlayerSpriteReload;
        if (source.spritesBeforeDeferredChange is { } previous) spritesBeforeDeferredChange = new(previous);
        PendingSceneChange = source.PendingSceneChange;
        PendingMapReload = source.PendingMapReload;
        ActiveRules = source.ActiveRules;
        foreach (var (roleId, spriteNum) in source.playerSpriteNumbers) playerSpriteNumbers.Add(roleId, spriteNum);
        soundRequests.AddRange(source.soundRequests);
        LastStopMusicRequest = source.LastStopMusicRequest;
        LastCdMusicRequest = source.LastCdMusicRequest;
        magicCastAnimationRequests.AddRange(source.magicCastAnimationRequests);
        foreach (var (sceneId, scripts) in source.sceneScripts) sceneScripts.Add(sceneId, scripts);
        foreach (var (slot, entry) in source.objectScripts) objectScripts.Add(slot, entry);
        if (source.RoleLiveState is { } owner)
        {
            RoleLiveState = new RoleLiveState(owner.Roles.Values.ToArray());
            foreach (int roleId in RoleLiveState.Roles.Keys)
                partyVitals.Add(roleId, new DynamicRoleVitals(RoleLiveState, roleId));
        }
        else
        {
            foreach (var (roleId, vitals) in source.partyVitals)
                partyVitals.Add(roleId, new DynamicRoleVitals(vitals.Hp, vitals.MaxHp, vitals.Mp, vitals.MaxMp));
        }
    }

    /// <summary>Normal New Game factory (global.c PAL_LoadDefaultGame + PAL_InitGameData):
    /// wNumScene=1, fEnteringScene=true, partyoffset=(160,112), viewport=(0,0), wPartyDirection=0,
    /// wLayer=0, wChaseRange=1, rgTrail[5]/followers zero, 8-track exp .Level synced.</summary>
    public static NewGameWorldBundle CreateNewGame(CampaignWorldDefinition definition, ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Scenes.Count == 0 || !definition.Scenes.Any(s => s.SceneId == 1))
            throw new InvalidDataException("Campaign world definition requires scene 1.");
        if (definition.InitialRoles.Count == 0)
            throw new InvalidDataException("Campaign world definition requires at least one role.");

        var syncedRoles = definition.InitialRoles.Select(role =>
        {
            var syncedExp = new BattleExperienceSnapshot(0, role.Level, 0);
            var hidden = new Dictionary<string, BattleExperienceSnapshot>(StringComparer.Ordinal);
            foreach (string key in HiddenExperienceKeys)
                hidden[key] = syncedExp;
            return role with
            {
                PrimaryExperience = syncedExp,
                HiddenExperience = new System.Collections.ObjectModel.ReadOnlyDictionary<string, BattleExperienceSnapshot>(hidden),
                Statuses = [0, 0, 0, 0, 0, 0, 0, 0, 0]
            };
        }).ToArray();

        var roleLiveState = new RoleLiveState(syncedRoles);
        var cash = new CashLiveState(0);
        var inventory = new InventoryLiveState([]);
        var leader = new StaticLeader(X: 160, Y: 112, Direction: 0, Layer: 0, StepPhase: 0, WalkFramesWord: 3, Sprite: definition.LeaderSprite);
        var world = new DynamicEventWorld(definition.Scenes, definition.AllObjects, leader, initialSceneId: 1,
            roleLiveState, definition.MinimalRules, definition.PlayerSpriteNumbers, loggerFactory)
        {
            EnteringScene = true,
            PartyOffsetX = 160,
            PartyOffsetY = 112,
            ChaseRange = 1,
            ChaseSpeedChangeCycles = 0,
            BattleMusic = 0,
            Battlefield = 0,
            CollectValue = 0,
            ScreenWave = 0,
            ScreenWaveProgression = 0,
            NightPalette = false,
            NeedToFadeIn = false
        };
        world.Audio.StartNewGame();
        return new NewGameWorldBundle(world, roleLiveState, cash, inventory);
    }

    private DynamicEventWorld(
        IReadOnlyList<CampaignSceneDefinition> campaignScenes,
        IReadOnlyList<SceneObject> campaignObjects,
        StaticLeader leader,
        int initialSceneId,
        RoleLiveState roleLiveState,
        StaticSceneRules? initialRules,
        IReadOnlyDictionary<int, int>? initialPlayerSprites,
        ILoggerFactory? loggerFactory = null)
    {
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = _loggerFactory.CreateLogger<DynamicEventWorld>();
        Audio = new AudioStateMachine(loggerFactory: _loggerFactory);
        isCampaignWorld = true;
        allObjects = Array.AsReadOnly(campaignObjects.Select(o => new DynamicEventObject(o)).ToArray());
        objectById = allObjects.ToDictionary(o => o.Id);
        foreach (var scene in campaignScenes)
        {
            if (scene.SceneId is < 1 or > MaxScenes || scenes.ContainsKey(scene.SceneId))
                throw new InvalidDataException($"Invalid or duplicate campaign SceneId {scene.SceneId}.");
            scenes.Add(scene.SceneId, new DynamicSceneEntry(
                scene.SceneId, scene.MapId, scene.OnEnter, scene.OnTeleport,
                scene.EventObjectStartIndex, scene.EventObjectEndIndex));
            sceneScripts[scene.SceneId] = System.Tuple.Create(scene.OnEnter, scene.OnTeleport);
        }
        SceneId = initialSceneId;
        Leader = leader;
        ActiveRules = initialRules;
        RoleLiveState = roleLiveState;
        foreach (int roleId in roleLiveState.Roles.Keys)
            partyVitals.Add(roleId, new DynamicRoleVitals(roleLiveState, roleId));
        if (initialPlayerSprites is not null)
            foreach (var (roleId, spriteNum) in initialPlayerSprites)
                playerSpriteNumbers[roleId] = spriteNum;
        activeObjects = ResolveActiveObjects();
        EventsLog.WorldInitialized(_logger, SceneId, allObjects.Count, isCampaign: true);
    }

    /// <summary>Internal campaign-world restore factory used by PlayerSaveWorldRestorePlan:
    /// seeds the full multi-scene static baseline before sparse-delta and script overlays.</summary>
    internal static DynamicEventWorld ForCampaignRestore(
        IReadOnlyList<CampaignSceneDefinition> campaignScenes,
        IReadOnlyList<SceneObject> campaignObjects,
        StaticLeader leader,
        int sceneId,
        RoleLiveState roleLiveState,
        IReadOnlyList<int> partyRoleIds,
        StaticSceneRules activeRules,
        IReadOnlyDictionary<int, int>? playerSpriteNumbers = null,
        ILoggerFactory? loggerFactory = null) =>
        new(campaignScenes, campaignObjects, leader, sceneId, roleLiveState, activeRules, playerSpriteNumbers, loggerFactory)
        {
            PartyRoles = Array.AsReadOnly(partyRoleIds.ToArray()),
            EnteringScene = false,
            ScreenWaveProgression = 0,
        };

    /// <summary>Exact restore write for a scene row's mapId/onEnter/onTeleport (no 0x006D zero-keep).</summary>
    internal void RestoreSceneRow(int sceneId, int mapId, int onEnter, int onTeleport)
    {
        if (sceneId == 0) return;
        sceneScripts[sceneId] = System.Tuple.Create(onEnter, onTeleport);
        if (scenes.TryGetValue(sceneId, out var entry))
        {
            entry.MapId = mapId;
            entry.OnEnter = onEnter;
            entry.OnTeleport = onTeleport;
        }
    }

    /// <summary>Exact restore write for gpGlobals->rgTrail[5].</summary>
    internal void RestorePartyTrail(IReadOnlyList<PartyTrailSlot> trail)
    {
        if (trail.Count != partyTrail.Length)
            throw new InvalidDataException($"Party trail requires exactly {partyTrail.Length} slots.");
        for (int i = 0; i < partyTrail.Length; i++)
            partyTrail[i] = trail[i];
        SyncPartyMemberPosesFromTrail(preserveExistingPositions: false);
    }

    private IReadOnlyList<DynamicEventObject> ResolveActiveObjects()
    {
        if (!isCampaignWorld) return allObjects;
        if (!scenes.TryGetValue(SceneId, out var scene)) return [];
        return Array.AsReadOnly(allObjects
            .Where(o => o.Id > scene.EventObjectStartIndex && o.Id <= scene.EventObjectEndIndex)
            .ToArray());
    }

    /// <summary>Script object checks follow 0x0059 immediately, before the host swaps scene resources.</summary>
    public bool IsObjectInCurrentScene(int eventObjectId)
    {
        if (eventObjectId <= 0) return false;
        if (!isCampaignWorld) return objectById.ContainsKey(eventObjectId);
        return scenes.TryGetValue(EffectiveSceneId, out var scene)
            && eventObjectId > scene.EventObjectStartIndex
            && eventObjectId <= scene.EventObjectEndIndex
            && objectById.ContainsKey(eventObjectId);
    }

    /// <summary>script.c 0x0059: arm a two-phase scene change (1..300 and != current SceneId).</summary>
    public bool RequestSceneChange(int targetSceneId)
    {
        if (targetSceneId is < 1 or > MaxScenes || targetSceneId == EffectiveSceneId)
            return false;
        int mapId = scenes.TryGetValue(targetSceneId, out var entry) ? entry.MapId : 0;
        int onEnter = entry?.OnEnter ?? (sceneScripts.TryGetValue(targetSceneId, out var s) ? s.Item1 : 0);
        int onTeleport = entry?.OnTeleport ?? (sceneScripts.TryGetValue(targetSceneId, out var s2) ? s2.Item2 : 0);
        PendingSceneChange = new PendingSceneChangeRequest(targetSceneId, mapId, onEnter, onTeleport);
        EnteringScene = true;
        Leader = Leader with { Layer = 0 };
        PublishWorldChanged();
        return true;
    }

    /// <summary>Host receipt for PendingSceneChange: switches SceneId, refreshes active object slice &amp;
    /// ActiveRules, attaches on-demand scene sprites (clearing unloaded scene sprites), and keeps
    /// EnteringScene=true so the next tick runs the new scene's onEnter.</summary>
    public bool CommitSceneChange(StaticSceneRules newSceneRules, IReadOnlyDictionary<int, SceneSprite>? activeSceneSprites = null)
    {
        ArgumentNullException.ThrowIfNull(newSceneRules);
        if (PendingSceneChange is not { } pending) return false;
        int fromSceneId = SceneId;
        if (activeSceneSprites is not null)
        {
            foreach (var obj in activeObjects)
                obj.Sprite = null;
        }
        SceneId = pending.TargetSceneId;
        PendingSceneChange = null;
        PendingMapReload = null;
        ActiveRules = newSceneRules;
        activeObjects = ResolveActiveObjects();
        if (activeSceneSprites is not null)
            AttachActiveSceneSprites(activeSceneSprites);
        ScreenWave = 0;
        ScreenWaveProgression = 0;
        ScreenWavePhase = 0;
        Audio.OnSceneTransition();
        EnteringScene = true;
        EventsLog.SceneChanged(_logger, fromSceneId, SceneId, activeObjects.Count);
        PublishWorldChanged();
        return true;
    }

    /// <summary>script.c 0x0035: VIDEO_ShakeScreen(times, level == 0 ? 4 : level); times == 0 refreshes screen.</summary>
    public void SetScreenShake(int times, int level)
    {
        ScreenAnimationRevision++;
        ShakeRevision++;
        RestoreScreenAnimation(ScreenAnimationRules.Shake(CaptureScreenAnimation(), times, level));
        if (ShakeTime == 0)
            ScreenRefreshRevision++;
        PublishWorldChanged();
    }

    /// <summary>Advances one screen-refresh shake step (video.c parity: odd -> -level, even -> +level, decrement).</summary>
    public ScreenShakeStep StepScreenShake()
    {
        var next = ScreenAnimationRules.StepShake(CaptureScreenAnimation());
        RestoreScreenAnimation(next.State);
        return next.Step;
    }

    /// <summary>script.c 0x0071: sets wScreenWave (WORD) and sWaveProgression (SHORT).</summary>
    public void SetScreenWave(int level, int progression)
    {
        ScreenAnimationRevision++;
        RestoreScreenAnimation(ScreenAnimationRules.Wave(CaptureScreenAnimation(), level, progression));
        PublishWorldChanged();
    }

    /// <summary>Advances one frame of scene.c PAL_ApplyWave: applies progression, resets at 0 or &gt;=256, advances phase.</summary>
    public ScreenWaveFrame StepScreenWave()
    {
        var next = ScreenAnimationRules.StepWave(CaptureScreenAnimation());
        RestoreScreenAnimation(next.State);
        return next.Step;
    }

    /// <summary>script.c 0x0053/0x0054/0x0080: updates fNightPalette without flushing screen.</summary>
    public void SetNightPalette(bool nightPalette)
    {
        NightPalette = nightPalette;
        PublishWorldChanged();
    }

    /// <summary>script.c 0x008B: sets transient wNumPalette; if !NeedToFadeIn, queues immediate day-half apply.</summary>
    public void SetPalette(int paletteId)
    {
        PaletteId = paletteId & 0xFFFF;
        if (!NeedToFadeIn)
            PendingPaletteApply = new ScreenPaletteApplyRequest(++paletteApplyRevision, PaletteId, NightPalette: false);
        PublishWorldChanged();
    }

    /// <summary>Host receipt for PendingPaletteApply armed by 0x008B.</summary>
    public bool AcknowledgePaletteApply(int revision)
    {
        if (PendingPaletteApply is not { } pending || pending.Revision != revision) return false;
        PendingPaletteApply = null;
        return true;
    }

    /// <summary>scene.c PAL_MakeScene: consumes fNeedToFadeIn when the host restores the scene palette upon returning to exploration.</summary>
    public bool ConsumeNeedToFadeIn()
    {
        if (!NeedToFadeIn) return false;
        NeedToFadeIn = false;
        return true;
    }

    /// <summary>script.c 0x00A6: records a screen backup intent into gpScreenBak.</summary>
    public void RequestScreenBackup()
    {
        HasScreenBackup = true;
        ScreenBackupRevision++;
        screenBufferOperations.Add(new ScreenBufferOperation(++screenBufferRevision, ScreenBufferOperationKind.Backup));
        PublishWorldChanged();
    }

    /// <summary>script.c 0x008E: records a screen restore + refresh intent from gpScreenBak.</summary>
    public void RequestScreenRestore()
    {
        ScreenRestoreRevision++;
        ScreenRefreshRevision++;
        screenBufferOperations.Add(new ScreenBufferOperation(++screenBufferRevision, ScreenBufferOperationKind.Restore));
        PublishWorldChanged();
    }

    /// <summary>script.c 0x0076 (WIN95): clears the 64 KB cutscene canvas to black and refreshes screen.</summary>
    public void RequestClearScreen()
    {
        CutsceneCanvas.Clear(0);
        ScreenClearRevision++;
        ScreenRefreshRevision++;
        PublishWorldChanged();
    }

    /// <summary>Drains queued 0x00A6/0x008E screen-buffer operations in exact execution order.</summary>
    public IReadOnlyList<ScreenBufferOperation> DrainScreenBufferOperations()
    {
        if (screenBufferOperations.Count == 0) return [];
        var copy = screenBufferOperations.ToArray();
        screenBufferOperations.Clear();
        return copy;
    }

    /// <summary>Records 0x004F FadeToRed explicit-time spec on the world.</summary>
    internal void RecordFadeToRed(bool remapCanvas = true)
    {
        if (remapCanvas) CutsceneCanvas.RemapWhiteForRedFade();
        LastFadeToRedSpec = ScreenTransitionSpec.FadeToRed(PaletteId, NightPalette);
    }

    /// <summary>Binds on-demand loaded SceneSprite metadata to active scene objects.</summary>
    public void AttachActiveSceneSprites(IReadOnlyDictionary<int, SceneSprite> activeSceneSprites)
    {
        ArgumentNullException.ThrowIfNull(activeSceneSprites);
        foreach (var obj in activeObjects)
        {
            int spriteNum = obj.Initial.SpriteNumber;
            obj.Sprite = spriteNum != 0 && activeSceneSprites.TryGetValue(spriteNum, out var sprite) ? sprite : null;
            if (obj.Sprite is { } loaded) obj.SpriteFramesAuto = loaded.FrameCount;
        }
    }

    /// <summary>script.c 0x0099: change wMapNum for 1-based sceneId, or 0xFFFF for current-scene hot reload.</summary>
    public void ChangeSceneMap(int sceneId, int mapNum)
    {
        if (sceneId == 0xFFFF)
        {
            int target = EffectiveSceneId;
            if (scenes.TryGetValue(target, out var current)) current.MapId = mapNum;
            PendingMapReload = new PendingMapReloadRequest(target, mapNum);
            PublishWorldChanged();
        }
        else if (sceneId > 0 && scenes.TryGetValue(sceneId, out var remote))
        {
            remote.MapId = mapNum;
            PublishWorldChanged();
        }
    }

    /// <summary>Host receipt for PendingMapReload (0x0099 current-scene hot map reload).</summary>
    public bool CommitMapReload(StaticSceneRules newMapRules)
    {
        ArgumentNullException.ThrowIfNull(newMapRules);
        if (PendingMapReload is null) return false;
        PendingMapReload = null;
        ActiveRules = newMapRules;
        EventsLog.MapReloaded(_logger, SceneId, newMapRules.MapId);
        PublishWorldChanged();
        return true;
    }

    /// <summary>Host receipt for PendingPlayerSpriteReload (0x0065 / 0x0098).</summary>
    public bool AcknowledgePlayerSpriteReload()
    {
        if (!PendingPlayerSpriteReload) return false;
        PendingPlayerSpriteReload = false;
        return true;
    }

    /// <summary>Drains observable 0x0047 sound requests accumulated since the last call.</summary>
    public IReadOnlyList<TriggerSoundRequest> ConsumeSoundRequests()
    {
        var copy = soundRequests.ToArray();
        soundRequests.Clear();
        return Array.AsReadOnly(copy);
    }

    /// <summary>Drains observable 0x0092 magic cast animation requests accumulated since the last call.</summary>
    public IReadOnlyList<TriggerMagicCastAnimationRequest> ConsumeMagicCastAnimationRequests()
    {
        var copy = magicCastAnimationRequests.ToArray();
        magicCastAnimationRequests.Clear();
        return Array.AsReadOnly(copy);
    }

    internal int GetSceneOnEnter(int sceneId) =>
        scenes.TryGetValue(sceneId, out var entry) ? entry.OnEnter
            : sceneScripts.TryGetValue(sceneId, out var pair) ? pair.Item1 : 0;

    internal int GetSceneOnTeleport(int sceneId) =>
        scenes.TryGetValue(sceneId, out var entry) ? entry.OnTeleport
            : sceneScripts.TryGetValue(sceneId, out var pair) ? pair.Item2 : 0;

    internal void SetSceneOnEnter(int sceneId, int onEnter)
    {
        if (scenes.TryGetValue(sceneId, out var entry)) entry.OnEnter = onEnter;
        int onTeleport = GetSceneOnTeleport(sceneId);
        sceneScripts[sceneId] = System.Tuple.Create(onEnter, onTeleport);
    }

    internal void TickChaseSpeedCycles()
    {
        // play.c: PAL_GameUpdate pre-decrements a WORD, including when it starts at zero.
        ChaseSpeedChangeCycles = unchecked((ushort)(ChaseSpeedChangeCycles - 1));
        if (ChaseSpeedChangeCycles == 0)
            ChaseRange = 1;
    }

    internal void AdvanceFrameNumber() => FrameNumber = unchecked(FrameNumber + 1);

    /// <summary>Advances one parked movement request (0x0010/0x0011/0x007C/0x0082/0x0070/0x007A/0x007B/0x003F/0x0044/0x0097).</summary>
    internal bool StepMovementRequest(TriggerMovementRequest movement)
    {
        switch (movement.Kind)
        {
            case TriggerMovementKind.PartyWalk:
                return StepPartyWalkTowards(movement.TargetX, movement.TargetY, movement.Speed);
            case TriggerMovementKind.RideEventObject:
                return StepPartyRideTowards(movement.ObjectId, movement.TargetX, movement.TargetY, movement.Speed);
            default:
            {
                bool arrived;
                if (!movement.UseFrameParity || NpcMovementRules.CanStep(movement.ObjectId, FrameNumber))
                    arrived = WalkTowards(movement.ObjectId, movement.TargetX, movement.TargetY, movement.Speed);
                else
                    arrived = false;
                if (movement.UseFrameParity) AdvanceFrameNumber();
                return arrived;
            }
        }
    }

    internal bool CanStepWithFrameParity(int objectId) => NpcMovementRules.CanStep(objectId, FrameNumber);

    private PartyMovementValues CapturePartyMovement() => new(Leader.X, Leader.Y, Leader.Direction,
        Leader.Layer, Leader.StepPhase, partyTrail, PartyRoles, Followers, partyMemberPoses, IsPartyWalking);

    private void RestorePartyMovement(PartyMovementValues value)
    {
        Leader = Leader with { X = unchecked((short)value.X), Y = unchecked((short)value.Y),
            Direction = value.Direction, Layer = unchecked((ushort)value.Layer), StepPhase = value.StepPhase };
        for (int i = 0; i < partyTrail.Length; i++) partyTrail[i] = value.Trail[i];
        // A layer-only move keeps the captured list itself.
        if (!ReferenceEquals(partyMemberPoses, value.Members))
        {
            partyMemberPoses.Clear();
            partyMemberPoses.AddRange(value.Members);
        }
        IsPartyWalking = value.Walking;
    }

    internal IReadOnlyList<PartyMemberPose> PreviewPartyStep(StaticLeader target, StaticSceneRules rules)
    {
        if (partyMemberPoses.Count == 0) return [];
        var next = PartyMovementRules.ShiftTrail(CapturePartyMovement(), Leader.X, Leader.Y, target.Direction)
            with { X = target.X, Y = target.Y, Direction = target.Direction, StepPhase = target.StepPhase };
        return PartyMovementRules.Gestures(next, true, rules).Members;
    }

    internal void ShiftPartyTrail(int x, int y, int direction) =>
        PartyMovementRules.ShiftTrailSlots(partyTrail, x, y, direction);

    /// <summary>scene.c PAL_UpdatePartyGestures (lines 653-776): updates trailing party member
    /// positions with formation offset + obstacle fallback and leader/follower step cadence.</summary>
    internal void UpdatePartyGestures(bool walking, StaticSceneRules? rules = null)
    {
        explicitPartyFrames.Clear();
        RestorePartyMovement(PartyMovementRules.Gestures(CapturePartyMovement(), walking, rules ?? ActiveRules));
    }

    /// <summary>script.c 0x0005/0x0009 operand2 != 0 -> PAL_UpdatePartyGestures(FALSE): resets all party
    /// frames to standing (clearing any 0x0015 explicit pose) and toggles s_iThisStepFrame (&amp; 2 ^ 2).</summary>
    internal void ResetPartyGesturesToStanding(StaticSceneRules? rules = null)
    {
        UpdatePartyGestures(false, rules);
        Leader = Leader with { StepPhase = (Leader.StepPhase & 2) ^ 2 };
        PublishWorldChanged();
    }

    // PAL_Search writes wFrame directly for party roles, never followers or the step clock.
    internal void FaceSearchTarget()
    {
        IsPartyWalking = false;
        for (int i = 0; i < PartyRoles.Count; i++)
            explicitPartyFrames[i] = Leader.Direction * 3;
    }

    /// <summary>Resolves the active sprite frame index for the party leader (gpGlobals->rgParty[0].wFrame).</summary>
    public int ResolveLeaderFrame(int walkFrames)
    {
        if (explicitPartyFrames.TryGetValue(0, out int explicitFrame))
            return explicitFrame;
        int effectiveWalkFrames = walkFrames > 0 ? walkFrames : (Leader.WalkFramesWord == 0 ? 3 : Leader.WalkFramesWord);
        return Leader.GestureFrame(effectiveWalkFrames, IsPartyWalking);
    }

    /// <summary>Resolves the active sprite frame index for a trailing party member or follower slot
    /// (gpGlobals->rgParty[partyIndex].wFrame), honoring any 0x0015 explicit gesture override.</summary>
    public int ResolvePartyMemberFrame(int partyIndex, int fallbackFrame) =>
        explicitPartyFrames.TryGetValue(partyIndex, out int explicitFrame) ? explicitFrame : fallbackFrame;

    private void SyncPartyMemberPosesFromTrail(bool preserveExistingPositions, bool gathered = false)
    {
        RestorePartyMovement(PartyMovementRules.SyncMembers(CapturePartyMovement(), preserveExistingPositions, gathered));
    }

    /// <summary>play.c:197-232: when a blocking event object overlaps the player, try pushing the
    /// player one step starting from (obj.Direction + 1) % 4 across all 4 directions.</summary>
    internal bool TryPushPlayerAwayFromBlocker(DynamicEventObject obj, StaticSceneRules? rules = null)
    {
        if (obj.State < 2 || obj.Initial.SpriteNumber == 0) return false;
        if (Math.Abs(obj.X - Leader.X) + Math.Abs(obj.Y - Leader.Y) * 2 > 12) return false;

        var effectiveRules = rules ?? ActiveRules;
        int dir = (obj.Direction + 1) % 4;
        for (int i = 0; i < 4; i++)
        {
            int x = Leader.X + (dir is 0 or 1 ? -16 : 16);
            int y = Leader.Y + (dir is 1 or 2 ? -8 : 8);
            if (effectiveRules is null || !effectiveRules.IsBlocked(x, y, checkRange: true, checkObjects: true, selfObjectId: 0))
            {
                Leader = Leader with { X = unchecked((short)x), Y = unchecked((short)y) };
                PublishWorldChanged();
                return true;
            }
            dir = (dir + 1) % 4;
        }
        return false;
    }

    /// <summary>script.c PAL_PartyWalkTo one tick (0x0070/0x007A/0x007B).</summary>
    internal bool StepPartyWalkTowards(int targetX, int targetY, int speed)
    {
        explicitPartyFrames.Clear();
        var step = PartyMovementRules.Towards(CapturePartyMovement(), targetX, targetY, speed, ActiveRules);
        RestorePartyMovement(step.Party);
        PublishWorldChanged();
        return step.Arrived;
    }

    /// <summary>script.c PAL_PartyRideEventObject one tick (0x003F/0x0044/0x0097).</summary>
    internal bool StepPartyRideTowards(int objectId, int targetX, int targetY, int speed)
    {
        var obj = Require(objectId, null);
        var step = PartyMovementRules.RideTowards(CapturePartyMovement(),
            new(obj.X, obj.Y, obj.Direction, obj.CurrentFrame), targetX, targetY, speed);
        if (!step.Changed) return step.Arrived;
        RestorePartyMovement(step.Party);
        obj.X = step.Mount.X; obj.Y = step.Mount.Y;
        if (step.Changed) PublishWorldChanged();
        return step.Arrived;
    }

    /// <summary>script.c 0x0012: pCurrent x/y = offset + party position (unsigned WORD wrap).</summary>
    internal void SetObjectPositionRelativeToParty(int objectId, int xOffset, int yOffset, TriggerPosition position)
    {
        var obj = Require(objectId, position);
        obj.X = unchecked((ushort)(xOffset + Leader.X));
        obj.Y = unchecked((ushort)(yOffset + Leader.Y));
        PublishWorldChanged();
    }

    /// <summary>script.c 0x0016: set pCurrent direction &amp; absolute frame.</summary>
    internal void SetObjectFacing(int objectId, int direction, int frame, TriggerPosition position)
    {
        var obj = Require(objectId, position);
        obj.Direction = direction;
        obj.CurrentFrame = frame;
        PublishWorldChanged();
    }

    /// <summary>script.c 0x006C: move pCurrent by signed pixel offsets, then animate one step at speed 0.</summary>
    internal void WalkNpcStep(int objectId, int xOffset, int yOffset, TriggerPosition position)
    {
        var obj = Require(objectId, position);
        var pose = NpcMovementRules.OffsetStep(new(obj.X, obj.Y, obj.Direction, obj.CurrentFrame),
            xOffset, yOffset, obj.StepFrameCount);
        obj.X = pose.X;
        obj.Y = pose.Y;
        obj.Direction = pose.Direction;
        obj.CurrentFrame = pose.Frame;
        PublishWorldChanged();
    }

    /// <summary>script.c 0x007D: move pCurrent by signed pixel offsets without animation.</summary>
    internal void MoveObject(int objectId, int xOffset, int yOffset, TriggerPosition position)
    {
        var obj = Require(objectId, position);
        obj.X = unchecked((ushort)(obj.X + xOffset));
        obj.Y = unchecked((ushort)(obj.Y + yOffset));
        PublishWorldChanged();
    }

    /// <summary>script.c 0x007E: set pCurrent signed layer.</summary>
    internal void SetObjectLayer(int objectId, int layer, TriggerPosition position)
    {
        Require(objectId, position).Layer = layer;
        PublishWorldChanged();
    }

    /// <summary>script.c 0x0087: animate pCurrent by one step at speed 0.</summary>
    internal void AnimateObject(int objectId)
    {
        if (objectId <= 0 || Find(objectId) is not { } obj) return;
        WalkOneStep(objectId, obj.Direction, 0);
    }

    /// <summary>script.c 0x006F: if pCurrent.State == state, set caller.State = state.</summary>
    internal void SyncState(int callerId, int targetObjectId, int state, TriggerPosition position)
    {
        var target = Require(targetObjectId, position);
        if (target.State == state)
        {
            Require(callerId, position).State = state;
            PublishWorldChanged();
        }
    }

    /// <summary>script.c 0x004B: pEvtObj->sVanishTime = -15.</summary>
    internal void NullifyObject(int callerId, TriggerPosition position)
    {
        Require(callerId, position).VanishTime = -15;
        PublishWorldChanged();
    }

    /// <summary>script.c 0x0084: place used item object 1 step in front of party unless out of scene or blocked.</summary>
    internal bool TryPlaceUsedItem(int eventObjectId, int state, TriggerPosition position)
    {
        if (NpcMovementRules.PlaceInFront(IsObjectInCurrentScene(eventObjectId), Leader.X, Leader.Y,
            Leader.Direction, ActiveRules) is not { } placed) return false;
        var obj = Require(eventObjectId, position);
        obj.X = placed.X;
        obj.Y = placed.Y;
        obj.State = state;
        PublishWorldChanged();
        return true;
    }

    /// <summary>script.c 0x006E: shift trail, move viewport/leader by signed offsets, set layer = layerUnits*8.</summary>
    internal void MoveParty(int xOffset, int yOffset, int layerUnits)
    {
        if (xOffset != 0 || yOffset != 0) explicitPartyFrames.Clear();
        RestorePartyMovement(PartyMovementRules.MoveBy(CapturePartyMovement(), xOffset, yOffset, layerUnits, ActiveRules));
        PublishWorldChanged();
    }

    /// <summary>script.c 0x00A1: gather party &amp; all 5 trail slots onto leader position.</summary>
    internal void GatherParty()
    {
        explicitPartyFrames.Clear();
        var slot = new PartyTrailSlot(Leader.X, Leader.Y, Leader.Direction);
        for (int i = 0; i < partyTrail.Length; i++) partyTrail[i] = slot;
        Leader = Leader with { StepPhase = 0 };
        SyncPartyMemberPosesFromTrail(preserveExistingPositions: false, gathered: true);
        PublishPartyPlacement();
    }

    private void PublishPartyPlacement()
    {
        PartyPlacementVersion++;
        PublishWorldChanged();
    }

    /// <summary>script.c 0x007F: move viewport (reset on 0/0, snap on frames==0xFFFF, else scroll).</summary>
    internal int? MoveViewport(int xOffset, int yOffset, int frames)
    {
        if (xOffset == 0 && yOffset == 0)
        {
            PartyOffsetX = 160;
            PartyOffsetY = 112;
            PublishWorldChanged();
            return frames == 0xFFFF ? null : 0;
        }
        if (frames == 0xFFFF)
        {
            int newVpX = unchecked((ushort)xOffset) * 32 - 160;
            int newVpY = unchecked((ushort)yOffset) * 16 - 112;
            PartyOffsetX = Leader.X - newVpX;
            PartyOffsetY = Leader.Y - newVpY;
            PublishWorldChanged();
            return null;
        }
        int steps = Math.Max(1, (int)(short)frames);
        PartyOffsetX -= xOffset * steps;
        PartyOffsetY -= yOffset * steps;
        PublishWorldChanged();
        return steps;
    }

    /// <summary>script.c 0x0098: set 0..2 party follower MGO sprite IDs.</summary>
    internal void SetFollowers(int spriteNum0, int spriteNum1)
    {
        var next = PartyMovementRules.SetFollowers(CapturePartyMovement(), spriteNum0, spriteNum1);
        Followers = next.Followers;
        RestorePartyMovement(next);
        if (Followers.Count > 0) RequestPlayerSpriteReload();
        PublishWorldChanged();
    }

    /// <summary>script.c 0x0062/0x0063: set wChasespeedChangeCycles and wChaseRange (0 or 3).</summary>
    internal void SetChaseSpeedChange(int cycles, int chaseRange)
    {
        ChaseSpeedChangeCycles = cycles;
        ChaseRange = chaseRange;
        PublishWorldChanged();
    }

    /// <summary>script.c 0x0065: set player role MGO sprite number and optional reload flag.</summary>
    internal void SetPlayerSprite(int playerRole, int spriteNum, bool reload)
    {
        // Capture at opcode time: a previous reload can still be awaiting its host receipt.
        if (!reload) spritesBeforeDeferredChange ??= new(playerSpriteNumbers);
        playerSpriteNumbers[playerRole] = spriteNum;
        if (RoleLiveState is not null && RoleLiveState.Roles.ContainsKey(playerRole))
            RoleLiveState.SetField(playerRole, 2, spriteNum);
        if (reload) RequestPlayerSpriteReload();
        PublishWorldChanged();
    }

    /// <summary>M10-A9 save-restore write for a role's persisted 0x0065 sprite override.</summary>
    internal void RestorePlayerSprite(int playerRole, int spriteNum)
    {
        bool changed = !playerSpriteNumbers.TryGetValue(playerRole, out int existing) || existing != spriteNum;
        playerSpriteNumbers[playerRole] = spriteNum;
        if (RoleLiveState is not null && RoleLiveState.Roles.ContainsKey(playerRole))
            RoleLiveState.SetField(playerRole, 2, spriteNum);
        if (changed && spriteNum > 0)
            RequestPlayerSpriteReload();
    }

    /// <summary>script.c 0x004C PAL_MonsterChasePlayer.</summary>
    internal void ChasePlayer(int callerId, int chaseRangeWord, int speedWord, bool floating, IBattleRandom? random)
    {
        var obj = Require(callerId, null);
        var next = NpcMovementRules.Chase(new(obj.X, obj.Y, obj.Direction, obj.CurrentFrame),
            callerId, obj.StepFrameCount, Leader.X, Leader.Y, ChaseRange, FrameNumber,
            chaseRangeWord, speedWord, floating, ActiveRules, random);
        obj.X = next.X; obj.Y = next.Y; obj.Direction = next.Direction; obj.CurrentFrame = next.Frame;
        PublishWorldChanged();
    }

    /// <summary>script.c 0x0081: true when party is facing active eventObjectId within zoneUnits;
    /// when zoneUnits > 0, sets TriggerMode = 5 + zoneUnits (kTriggerTouchNormal + zoneUnits).</summary>
    internal bool CheckFacingObject(int eventObjectId, int zoneUnits, TriggerPosition position)
    {
        if (!IsObjectInCurrentScene(eventObjectId)) return false;
        var obj = Require(eventObjectId, position);
        int x = obj.X + (Leader.Direction is 0 or 1 ? 16 : -16) - Leader.X;
        int y = obj.Y + (Leader.Direction is 1 or 2 ? 8 : -8) - Leader.Y;
        if (Math.Abs(x) + Math.Abs(y * 2) < zoneUnits * 32 + 16 && obj.State > 0)
        {
            if (zoneUnits > 0)
            {
                obj.TriggerMode = 5 + zoneUnits;
                PublishWorldChanged();
            }
            return true;
        }
        return false;
    }

    /// <summary>script.c 0x0083: true when eventObjectId is in current scene and within zoneUnits of caller.</summary>
    internal bool IsObjectInZone(int callerId, int eventObjectId, int zoneUnits, TriggerPosition position)
    {
        if (!IsObjectInCurrentScene(eventObjectId)) return false;
        var callerObj = Require(callerId, position);
        var targetObj = Require(eventObjectId, position);
        int x = callerObj.X - targetObj.X;
        int y = callerObj.Y - targetObj.Y;
        return Math.Abs(x) + Math.Abs(y * 2) < zoneUnits * 32 + 16;
    }

    /// <summary>script.c 0x0094: true when target object's sState equals signed state.</summary>
    internal bool DoesObjectStateMatch(int objectId, int state, TriggerPosition position) =>
        Require(objectId, position).State == state;

    /// <summary>Audio state-machine and observable stub recorders (0x0045, 0x0047, 0x0077, 0x00A3, 0x0092).</summary>
    internal void SetBattleMusic(int battleMusicId) => Audio.ApplySetBattleMusic(battleMusicId);
    internal void RecordSound(TriggerPosition position, int soundId, bool dispatch = true)
    {
        soundRequests.Add(new(position, soundId));
        if (dispatch) Audio.PlaySound(soundId, AudioSoundSource.Script, "0x0047");
    }
    internal void RecordStopMusic(TriggerPosition position, int fadeSeconds, int fadeUnits, bool dispatch = true)
    {
        LastStopMusicRequest = new(position, fadeSeconds);
        if (dispatch) Audio.ApplyStopMusic(fadeUnits);
        else Audio.RestoreScriptState(new(new TriggerMusicState(0, 0), Audio.BattleMusicId));
    }
    internal void RecordCdMusic(TriggerPosition position, int track, int fallbackMusicId, bool dispatch = true)
    {
        LastCdMusicRequest = new(position, track, fallbackMusicId);
        if (dispatch) Audio.ApplyPlayCdMusic(track, fallbackMusicId);
        else Audio.RestoreScriptState(new(new TriggerMusicState(Math.Max(0, fallbackMusicId), 0), Audio.BattleMusicId));
    }
    internal void RecordMagicCastAnimation(TriggerPosition position, int playerOperand) => magicCastAnimationRequests.Add(new(position, playerOperand));

    /// <summary>Host update ownership for a world-wired trigger call: advances one parked
    /// scene-wait (0x0009) or walk movement (0x0010) step exactly like the dynamic host's
    /// per-tick block; other phases return false and stay frozen.</summary>
    public bool AdvanceTriggerTick(TriggerScriptSession trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        switch (trigger.Phase)
        {
            case TriggerScriptPhase.WaitingForSceneWait:
            {
                var wait = trigger.PendingSceneWait!;
                if (wait.UpdateGestures) ResetPartyGesturesToStanding();
                if (wait.RunTriggers)
                {
                    CountVanishTimes();
                    RestoreNegativeStates();
                }
                return trigger.AcknowledgeSceneWait(wait.Id);
            }
            case TriggerScriptPhase.WaitingForMovement:
            {
                var movement = trigger.PendingMovement!;
                bool arrived = StepMovementRequest(movement);
                if (movement.Kind != TriggerMovementKind.NpcWalk)
                {
                    TickChaseSpeedCycles();
                    AdvanceFrameNumber();
                }
                if (arrived) trigger.AcknowledgeMovement(movement.Id, true);
                return true;
            }
            default:
                return false;
        }
    }

    /// <summary>Host factory for a first-battle world bound to the same static rules the
    /// exploration session uses; object words start from the static records.</summary>
    public static DynamicEventWorld ForHost(StaticSceneRules rules, StaticLeader leader, int sceneId, int onEnter, int onTeleport,
        ILoggerFactory? loggerFactory = null)
        => new(rules, leader, sceneId, onEnter, onTeleport, loggerFactory);

    /// <summary>Shared path: vitals are live views of the supplied owner, never seeded again.</summary>
    public static DynamicEventWorld ForHost(StaticSceneRules rules, StaticLeader leader, int sceneId, int onEnter, int onTeleport,
        RoleLiveState roleLiveState)
    {
        ArgumentNullException.ThrowIfNull(roleLiveState);
        return new(rules, leader, sceneId, onEnter, onTeleport, roleLiveState);
    }

    /// <summary>Shared path with the host's ordered initial party, independent of owner record
    /// count and battle capacity. The party is copied once, not rebound during the session.</summary>
    public static DynamicEventWorld ForHost(StaticSceneRules rules, StaticLeader leader, int sceneId, int onEnter, int onTeleport,
        RoleLiveState roleLiveState, IReadOnlyList<int> initialPartyRoleIds, int paletteId = 0, bool nightPalette = false,
        ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(roleLiveState);
        ArgumentNullException.ThrowIfNull(initialPartyRoleIds);
        if (paletteId is < 0 or > 65535) throw new InvalidDataException("Initial palette ID must be a WORD.");
        var partyRoles = initialPartyRoleIds.ToArray();
        // script.c 0x0075 has three party slots; six owner records do not enlarge the party.
        if (partyRoles.Length is < 1 or > 3 || partyRoles.Distinct().Count() != partyRoles.Length
            || partyRoles.Any(roleId => roleId is < 0 or > 5 || !roleLiveState.Roles.ContainsKey(roleId)))
            throw new InvalidDataException("Initial party requires one to three unique RoleId 0..5 records from the shared owner.");
        return new(rules, leader, sceneId, onEnter, onTeleport, roleLiveState, loggerFactory)
        {
            PartyRoles = Array.AsReadOnly(partyRoles), PaletteId = paletteId, NightPalette = nightPalette
        };
    }

    internal DynamicEventWorld(StaticSceneRules rules, StaticLeader leader, int sceneId, int onEnter, int onTeleport,
        RoleLiveState roleLiveState, ILoggerFactory? loggerFactory = null) : this(rules, leader, sceneId, onEnter, onTeleport, loggerFactory)
    {
        RoleLiveState = roleLiveState;
        foreach (int roleId in roleLiveState.Roles.Keys)
            partyVitals.Add(roleId, new DynamicRoleVitals(roleLiveState, roleId));
    }

    /// <summary>Host hook over the internal initializer: publish one role's HP/MP words.</summary>
    public void InitializePartyVitals(int roleId, int hp, int maxHp, int mp, int maxMp) => InitializeVitals(roleId, hp, maxHp, mp, maxMp);

    /// <summary>#224 host hook: publish the exploration session's current committed leader words
    /// into the world, exactly like the dynamic host tracks it after every walk ("the walk moved
    /// the party; the world tracks it"). Story-profile hosts whose exploration lives in another
    /// session call this once per committed production update so the world's leader — the v1
    /// save's leader domain — stays the current one instead of the static construction position.
    /// Pure word publication: no object, script or tick advances here.</summary>
    public void PublishLeader(StaticLeader leader) => Leader = leader ?? throw new ArgumentNullException(nameof(leader));

    internal DynamicEventWorld(StaticSceneRules rules, StaticLeader leader, int sceneId, int onEnter, int onTeleport,
        ILoggerFactory? loggerFactory = null)
    {
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = _loggerFactory.CreateLogger<DynamicEventWorld>();
        Audio = new AudioStateMachine(loggerFactory: _loggerFactory);
        isCampaignWorld = false;
        allObjects = rules.Objects.Select(o => new DynamicEventObject(o)).ToArray().AsReadOnly();
        objectById = allObjects.ToDictionary(o => o.Id);
        activeObjects = allObjects;
        SceneId = sceneId;
        ActiveRules = rules;
        scenes[sceneId] = new DynamicSceneEntry(sceneId, rules.MapId, onEnter, onTeleport, 0, allObjects.Count > 0 ? allObjects.Max(o => o.Id) : 0);
        sceneScripts[sceneId] = System.Tuple.Create(onEnter, onTeleport);
        Leader = leader;
        EventsLog.WorldInitialized(_logger, SceneId, allObjects.Count, isCampaign: false);
    }

    internal DynamicEventObject? Find(int objectId) => objectById.TryGetValue(objectId, out var obj) ? obj : null;

    internal DynamicEventObject Require(int objectId, TriggerPosition? position) =>
        Find(objectId) ?? throw new InvalidDataException($"{position}: event object {objectId} is not in the bound scene.");

    /// <summary>scene.c PAL_NPCWalkOneStep: direction then one step of ±2*iSpeed/±1*iSpeed with
    /// the 3-frame sprite cycling modulo 4.</summary>
    internal void WalkOneStep(int objectId, int direction, int speed)
    {
        var obj = Require(objectId, null);
        var next = NpcMovementRules.Step(new(obj.X, obj.Y, obj.Direction, obj.CurrentFrame), direction, speed, obj.StepFrameCount);
        obj.Direction = next.Direction; obj.X = next.X; obj.Y = next.Y; obj.CurrentFrame = next.Frame;
        PublishWorldChanged();
    }

    /// <summary>script.c PAL_NPCWalkTo: face from the offsets, snap near the target, else one
    /// step; returns true only when both words equal the target (arrival resets the frame).</summary>
    internal bool WalkTowards(int objectId, int targetX, int targetY, int speed)
    {
        var obj = Require(objectId, null);
        var next = NpcMovementRules.Towards(new(obj.X, obj.Y, obj.Direction, obj.CurrentFrame),
            targetX, targetY, speed, obj.StepFrameCount);
        bool snapped = !next.Stepped && (obj.X != next.Pose.X || obj.Y != next.Pose.Y);
        obj.X = next.Pose.X; obj.Y = next.Pose.Y; obj.Direction = next.Pose.Direction;
        obj.CurrentFrame = next.AnimatedFrame;
        if (next.Stepped) PublishWorldChanged();
        obj.CurrentFrame = next.Pose.Frame;
        if (snapped) RefreshCollisionObjects();
        return next.Arrived;
    }

    /// <summary>script.c 0x000F: caller object direction/gesture; 0xFFFF keeps the current word.</summary>
    internal void SetFacing(int objectId, int direction, int frame)
    {
        var obj = Require(objectId, null);
        var pose = NpcMovementRules.Face(new(obj.X, obj.Y, obj.Direction, obj.CurrentFrame), direction, frame);
        obj.Direction = pose.Direction;
        obj.CurrentFrame = pose.Frame;
        PublishWorldChanged();
    }

    /// <summary>script.c 0x0049: pCurrent state write (signed SHORT).</summary>
    internal void SetObjectState(int objectId, int state, TriggerPosition position)
    {
        Require(objectId, position).State = state;
        PublishWorldChanged();
    }

    /// <summary>script.c 0x0052: state *= -1 and vanish time = frames (positive counts down).</summary>
    internal void HideObject(int objectId, int frames)
    {
        var obj = Require(objectId, null);
        obj.State = -obj.State;
        obj.VanishTime = frames;
        PublishWorldChanged();
    }

    /// <summary>script.c 0x0040: pCurrent trigger-mode write.</summary>
    internal void SetTriggerMode(int objectId, int mode, TriggerPosition position)
    {
        Require(objectId, position).TriggerMode = mode;
        PublishWorldChanged();
    }

    /// <summary>script.c 0x006D: per-field scene enter/teleport writes; both zero clears both.</summary>
    internal void SetSceneScripts(int sceneId, int onEnter, int onTeleport)
    {
        if (sceneId == 0) return;
        var current = sceneScripts.TryGetValue(sceneId, out var value) ? value : System.Tuple.Create(0, 0);
        int nextEnter = onEnter != 0 || onTeleport != 0 ? (onEnter != 0 ? onEnter : current.Item1) : 0;
        int nextTeleport = onEnter != 0 || onTeleport != 0 ? (onTeleport != 0 ? onTeleport : current.Item2) : 0;
        sceneScripts[sceneId] = System.Tuple.Create(nextEnter, nextTeleport);
        if (scenes.TryGetValue(sceneId, out var entry))
        {
            entry.OnEnter = nextEnter;
            entry.OnTeleport = nextTeleport;
        }
    }

    /// <summary>script.c 0x0090: gpGlobals->g.rgObject[id].rgwData[2+slot] = value; cross-scene
    /// object script slots are retained data, never executed by this slice.</summary>
    public void SetObjectScript(int objectId, int value, int slotIndex)
    {
        if (slotIndex is < 0 or > 5)
            throw new ArgumentOutOfRangeException(nameof(slotIndex), slotIndex, "Object script slotIndex must be in 0..5 (setObjectScript domain).");
        objectScripts[(objectId, slotIndex)] = value;
    }

    /// <summary>script.c 0x0046: the party/viewport is placed at the map tile and rgTrail[0..4]
    /// are initialized along the reverse facing offsets.</summary>
    internal void SetPartyPosition(int x, int y, int h)
    {
        short worldX = unchecked((short)(x * 32 + h * 16));
        short worldY = unchecked((short)(y * 16 + h * 8));
        Leader = Leader with { X = worldX, Y = worldY };
        int xOff = Leader.Direction is 0 or 1 ? 16 : -16;
        int yOff = Leader.Direction is 1 or 2 ? 8 : -8;
        int tx = worldX, ty = worldY;
        for (int i = 0; i < partyTrail.Length; i++)
        {
            partyTrail[i] = new PartyTrailSlot(tx, ty, Leader.Direction);
            tx += xOff;
            ty += yOff;
        }
        // 0x0046 places consecutive party slots, unlike walking's fixed follower trail indices 3/4.
        RestorePartyMovement(PartyMovementRules.SyncMembers(CapturePartyMovement(),
            preserveExistingPositions: false, firstFollowerTrailSlot: PartyRoles.Count));
        PublishPartyPlacement();
    }

    /// <summary>script.c 0x0015: wPartyDirection = direction; rgParty[memberIndex].wFrame = direction * 3 + gesture.</summary>
    internal void SetPartyFacing(int direction, int gesture, int memberIndex)
    {
        Leader = Leader with { Direction = direction };
        if (memberIndex == 0) Leader = Leader with { StepPhase = 0 };
        explicitPartyFrames[memberIndex] = direction * 3 + gesture;
        PublishWorldChanged();
    }

    /// <summary>script.c 0x0075: replace the party with operand-1 roles (0 = empty); the empty
    /// party keeps role0 (the reference's Dream 2.11 behavior). Distinct order-preserving
    /// roles keep poison/equipment/battle role-id invariants valid on repeated slots (e.g. L4125 [5,6,5]).
    /// Arms PendingPlayerSpriteReload and bumps PartyCompositionVersion so hosts reload sprites and refresh party menus.</summary>
    internal void SetParty(int role0, int role1, int role2)
    {
        PartyRoles = Array.AsReadOnly(SharedScriptInterpreter.ResolveParty(role0, role1, role2));
        RequestPlayerSpriteReload();
        PartyCompositionVersion++;
        SyncPartyMemberPosesFromTrail(preserveExistingPositions: true);
        PublishWorldChanged();
    }

    /// <summary>script.c 0x0013: pCurrent x/y words.</summary>
    internal void SetObjectPosition(int objectId, int x, int y, TriggerPosition position)
    {
        var obj = Require(objectId, position);
        obj.X = x; obj.Y = y;
        PublishWorldChanged();
    }

    /// <summary>script.c 0x0014: the caller's current-frame word, direction = south.</summary>
    internal void SetGesture(int objectId, int frame)
    {
        var obj = Require(objectId, null);
        obj.CurrentFrame = frame;
        obj.Direction = 0;
        PublishWorldChanged();
    }

    /// <summary>script.c 0x0024/0x0025: pCurrent auto/trigger entry words.</summary>
    internal void SetObjectEntry(int objectId, int entry, bool trigger, TriggerPosition position)
    {
        var obj = Require(objectId, position);
        if (trigger) obj.TriggerEntry = entry; else obj.AutoEntry = entry;
        PublishWorldChanged();
    }

    /// <summary>script.c 0x009A: one signed state word for a contiguous object-ID range.
    /// Empty ranges (from &gt; to, e.g. shared @3065 with to=0) run zero loop iterations like script.c.</summary>
    internal void SetStateRange(int fromEventObjectId, int toEventObjectId, int state, TriggerPosition position)
    {
        if (fromEventObjectId < 0 || toEventObjectId < 0)
            throw new InvalidDataException($"{position}: setStateRange object IDs must be non-negative.");
        if (toEventObjectId < fromEventObjectId)
            return;
        if (fromEventObjectId == 0)
            throw new InvalidDataException($"{position}: setStateRange requires a 1-based object-ID range.");
        // A bound scene can be sparse. Reject the first missing ID before changing even the valid prefix.
        for (int id = fromEventObjectId; id <= toEventObjectId; id++) Require(id, position);
        for (int id = fromEventObjectId; id <= toEventObjectId; id++) objectById[id].State = state;
        PublishWorldChanged();
    }

    /// <summary>script.c 0x004A: the current battlefield word.</summary>
    internal void SetBattlefield(int battlefieldId) => Battlefield = battlefieldId;

    /// <summary>Host hook: publish one role's current words before 0x001D/0x0022 can run.</summary>
    internal void InitializeVitals(int roleId, int hp, int maxHp, int mp, int maxMp)
    {
        if (RoleLiveState is not null)
            throw new InvalidOperationException("Shared world vitals are already seeded by their RoleLiveState owner.");
        if (roleId is < 0 or > 5 || maxHp is < 0 or > 65535 || maxMp is < 0 or > 65535
            || hp is < 0 or > 65535 || mp is < 0 or > 65535)
            throw new InvalidDataException($"party vitals for role {roleId} are outside the WORD domain.");
        partyVitals[roleId] = new DynamicRoleVitals(hp, maxHp, mp, maxMp);
    }

    /// <summary>global.c PAL_IncreaseHPMP: only alive roles change; assignment narrows to
    /// WORD before the signed SHORT test and maximum check. Return actual word change.</summary>
    internal bool ChangeHpMp(int scope, int callerRole, int amount, TriggerPosition position)
    {
        bool changed = false;
        foreach (int role in VitalTargets(scope, callerRole, position))
        {
            var vitals = partyVitals[role];
            int hp = vitals.Hp, mp = vitals.Mp;
            if (hp == 0) continue;
            vitals.Hp = IncreaseWord(hp, amount, vitals.MaxHp);
            vitals.Mp = IncreaseWord(mp, amount, vitals.MaxMp);
            changed |= hp != vitals.Hp || mp != vitals.Mp;
        }
        return changed;
    }

    internal bool ChangeHp(int scope, int callerRole, int amount, TriggerPosition position)
    {
        bool changed = false;
        foreach (int role in VitalTargets(scope, callerRole, position))
        {
            var vitals = partyVitals[role];
            int hp = vitals.Hp;
            if (hp == 0) continue;
            vitals.Hp = IncreaseWord(hp, amount, vitals.MaxHp);
            changed |= hp != vitals.Hp;
        }
        return changed;
    }

    internal bool ChangeMp(int scope, int callerRole, int amount, TriggerPosition position)
    {
        bool changed = false;
        foreach (int role in VitalTargets(scope, callerRole, position))
        {
            var vitals = partyVitals[role];
            int mp = vitals.Mp;
            if (vitals.Hp == 0) continue;
            vitals.Mp = IncreaseWord(mp, amount, vitals.MaxMp);
            changed |= mp != vitals.Mp;
        }
        return changed;
    }

    private static int IncreaseWord(int value, int amount, int maximum)
    {
        int word = unchecked((ushort)(value + (short)amount));
        return (short)word < 0 ? 0 : Math.Min(word, maximum);
    }

    /// <summary>script.c 0x0022 single role revive on legacy DynamicRoleVitals.</summary>
    internal bool RevivePlayerSingle(int roleId, int healthTenths, TriggerPosition position)
    {
        if (!partyVitals.TryGetValue(roleId, out var vitals))
            throw new InvalidDataException($"{position}: party vitals for role {roleId} are not initialized; the host must supply the pre-battle profile.");
        if (vitals.Hp != 0) return false;
        vitals.Hp = vitals.MaxHp * healthTenths / 10;
        return true;
    }

    /// <summary>script.c 0x0022: dead roles return with maxHP * tenths / 10.</summary>
    internal void RevivePlayer(int scope, int callerRole, int healthTenths, TriggerPosition position)
    {
        foreach (int role in VitalTargets(scope, callerRole, position))
        {
            var vitals = partyVitals[role];
            if (vitals.Hp == 0) vitals.Hp = vitals.MaxHp * healthTenths / 10;
        }
    }

    private IEnumerable<int> VitalTargets(int scope, int callerRole, TriggerPosition position)
    {
        if (scope == 0)
        {
            if (!partyVitals.ContainsKey(callerRole))
                throw new InvalidDataException($"{position}: party vitals for role {callerRole} are not initialized; the host must supply the pre-battle profile.");
            yield return callerRole;
        }
        else
        {
            foreach (int role in PartyRoles)
            {
                if (!partyVitals.ContainsKey(role))
                    throw new InvalidDataException($"{position}: party vitals for role {role} are not initialized; the host must supply the pre-battle profile.");
                yield return role;
            }
        }
    }

    /// <summary>play.c PAL_GameUpdate: every object with a nonzero vanish word counts it one step
    /// toward zero (negative counts up); objects skipped entirely this tick.</summary>
    internal void CountVanishTimes()
    {
        foreach (var obj in activeObjects)
            obj.VanishTime = ScriptWorldUpdateRules.CountVanishTime(obj.VanishTime);
    }

    /// <summary>play.c PAL_GameUpdate: a negative state (hidden by 0x0052) restores when the
    /// object leaves the 320x320 viewport around the party.</summary>
    internal void RestoreNegativeStates()
    {
        int viewportX = ViewportX, viewportY = ViewportY;
        foreach (var obj in activeObjects)
            (obj.State, obj.CurrentFrame) = ScriptWorldUpdateRules.RestoreNegativeState(
                obj.State, obj.CurrentFrame, obj.X, obj.Y, viewportX, viewportY);
    }
}

/// <summary>The no-combat dynamic scene: one selected owner trigger plus update-driven auto
/// scripts (play.c PAL_GameUpdate/PAL_RunAutoScript subset). Update is the single advancing
/// owner: one due tick per call at the 100ms discrete cadence; a late tick never catches up.</summary>
public sealed class DynamicEventSession
{
    /// <summary>Authoritative runtime auto-script opcode capability table. Guarded bidirectionally by
    /// OpcodeCapabilityClosureTests against ValidateAutoClosure and consumed by Pal.Extract to derive
    /// docs/generated/capabilities-ledger.md without regex source scanning.</summary>
    public static IReadOnlyDictionary<int, OpcodeCapability> SupportedOpcodes { get; } = BuildSupportedOpcodes();

    private static IReadOnlyDictionary<int, OpcodeCapability> BuildSupportedOpcodes()
    {
        OpcodeCapability[] autoSwitchItems =
        [
            new(0x0000, "end", OpcodeSupportLevel.Full),
            new(0x0001, "end", OpcodeSupportLevel.Full),
            new(0x0002, "end", OpcodeSupportLevel.Full),
            new(0x0003, "goto", OpcodeSupportLevel.Full),
            new(0x0004, "call", OpcodeSupportLevel.Full),
            new(0x0006, "randomJump", OpcodeSupportLevel.Full, "Rng"),
            new(0x0009, "waitUpdate", OpcodeSupportLevel.Full),
            new(0x00A7, "advanceEntry", OpcodeSupportLevel.Full),
            new(0xFFFF, "showDialog", OpcodeSupportLevel.Full, "DOS跳过")
        ];
        return new System.Collections.ObjectModel.ReadOnlyDictionary<int, OpcodeCapability>(
            autoSwitchItems.Concat(SharedScriptInterpreter.SharedCapabilities).ToDictionary(item => item.Opcode));
    }

    private readonly TriggerEventCollection events;
    private readonly DialogueLanguagePackage language;
    private readonly TriggerEventEntry? entry;
    private readonly DynamicEventWorld world;
    private readonly ExplorationSession exploration;
    private readonly ExplorationInput input;
    private readonly IBattleRandom? random;
    private readonly CashLiveState? cashLiveState;
    private readonly InventoryLiveState? inventoryLiveState;
    private readonly RoleLiveState? roleLiveState;
    private readonly BattleEquipmentState? equipmentState;
    private readonly PartyPoisonState? partyPoisons;
    private readonly RuntimeObjectUnionTable? objectTable;
    private readonly IReadOnlyList<int>? storeZeroItems;
    private readonly TriggerBattleContent? battleContent;
    private readonly BattleMagicTable? magicTable;
    private readonly BattleEnemyTemplateTable? enemyTemplates;
    private readonly Func<int, IReadOnlyList<int>?>? battlefieldMagicEffectsResolver;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<DynamicEventSession> _logger;
    private bool searchPressed;
    private bool autoPartyMovementPending;
    private readonly ScriptUpdateClock updateClock = new();
    private uint returnDeadline;
    private int? resumeTouchIndex;
    private readonly Stack<ParkedWait> parkedWaits = new();
    private enum ScenePass { Touch, Auto }
    private sealed record ParkedWait(TriggerScriptSession? Trigger, bool WritesBackEntry,
        int? OnEnterSceneId, DynamicEventTriggerRequest? Request, ScenePass Pass, int ObjectIndex,
        (DynamicEventObject Owner, int NextEntry)? AutoReturn);
    private readonly Stack<(TriggerTransitionRequest Request, int ObjectId, TriggerScriptSession? Owner, int? ResumeIndex)> autoTransitions = new();
    private int? autoShopResumeIndex;
    private TriggerScriptSession? activeMenuScript;
    private bool triggerWritesBackEntry = true;
    private int? triggerOnEnterSceneId;

    public DynamicEventPhase Phase { get; private set; } = DynamicEventPhase.Exploring;
    public TriggerScriptSession? Trigger { get; private set; }
    public DynamicEventTriggerRequest? PendingTrigger { get; private set; }
    public DynamicEventWorld World => world;
    /// <summary>Last setMusic state applied by auto or trigger scripts in this session.</summary>
    public TriggerMusicState? Music { get; private set; }
    /// <summary>True after fadeToRed (0x004F) executes in auto or trigger context.</summary>
    public bool FadedToRed { get; private set; }
    /// <summary>Pending transition parked by a shared instruction in auto context (e.g. fadeOut/delay/waitForAnyKey).</summary>
    public TriggerTransitionRequest? PendingAutoTransition =>
        autoTransitions.TryPeek(out var top) && top.Owner == Trigger ? top.Request : null;
    /// <summary>Pending reload parked by requestReload (0x004E) in auto context.</summary>
    public TriggerLostReloadRequest? PendingAutoLostReload { get; private set; }
    /// <summary>Pending ending sequence parked by quitGame (0x00A0) in auto context.</summary>
    public TriggerEndingRequest? PendingAutoEnding { get; private set; }
    /// <summary>Pending shop menu parked by showBuyMenu (0x0026) or showSellMenu (0x0027) in auto context.</summary>
    public TriggerShopRequest? PendingAutoShopRequest { get; private set; }

    /// <summary>Host hook (script.c 0x001D/0x0022): publish one role's current HP/MP words from
    /// the pre-battle profile before the party-vital verbs can execute.</summary>
    public void InitializePartyVitals(int roleId, int hp, int maxHp, int mp, int maxMp)
        => world.InitializeVitals(roleId, hp, maxHp, mp, maxMp);
    public ExplorationMovementMode MovementMode
    {
        get;
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (field == value) return;
            InterruptSmoothMovement();
            smoothContacts.Clear();
            input.ClearHeldDirections();
            field = value;
            if (value == ExplorationMovementMode.Smooth && Current.IsWalking && !BlocksSceneUpdates)
                StandWithoutAdvancingPhase();
        }
    } = ExplorationMovementMode.Classic;
    public ExplorationState Current => exploration.Current;
    /// <summary>The success flag of the last completed call (script.c g_fScriptSuccess).</summary>
    public bool? LastScriptSuccess { get; private set; }
    private bool HasPendingAutoRequest => PendingAutoTransition is not null || PendingAutoLostReload is not null
        || PendingAutoEnding is not null || PendingAutoShopRequest is not null;
    public bool BlocksSceneUpdates => Phase != DynamicEventPhase.Exploring || HasPendingAutoRequest
        || (MovementMode == ExplorationMovementMode.Smooth && autoPartyMovementPending);

    /// <summary>Side-effect-free query returning the currently searchable <c>TriggerMode</c> 1..3
    /// event object in front of the leader (with a non-zero <c>TriggerEntry</c>), or <see langword="null"/>
    /// when not exploring or when only step-on (<c>TriggerMode &gt;= 4</c>) / non-triggerable objects are nearby.</summary>
    public SearchTargetCandidate? PeekSearchTarget()
    {
        if (Phase != DynamicEventPhase.Exploring)
            return null;

        if (exploration.FindSearchTarget() is not { } hit)
            return null;

        var obj = world.Find(hit.ObjectId);
        if (obj is null || obj.State <= 0 || obj.TriggerEntry == 0 || obj.TriggerMode is < 1 or >= 4)
            return null;

        int spriteHeight = ResolveObjectSpriteHeight(obj);
        bool isDirectionalNpc = obj.Initial.SpriteFrames >= 3;
        ExplorationInteractKind kind = events.ClassifyTriggerInteractKind(obj.TriggerEntry, isDirectionalNpc);
        return new SearchTargetCandidate(obj.Id, obj.X, obj.Y, obj.Layer, obj.TriggerMode, spriteHeight, kind);
    }

    private static int ResolveObjectSpriteHeight(DynamicEventObject obj)
    {
        if (obj.Sprite is not { } sprite)
            return 24;
        int current = obj.CurrentFrame;
        if (obj.Initial.SpriteFrames == 3)
        {
            if (current == 2) current = 0;
            if (current == 3) current = 2;
        }
        int frameIndex = obj.Direction * obj.Initial.SpriteFrames + current;
        if (sprite.Frames.TryGetValue(frameIndex, out var frame))
            return frame.Height;
        if (sprite.Frames.TryGetValue(0, out var fallback))
            return fallback.Height;
        return 24;
    }

    /// <summary>Multi-scene world constructor: binds an existing campaign DynamicEventWorld (e.g. from CreateNewGame).</summary>
    public DynamicEventSession(DynamicEventWorld world, StaticSceneRules rules, TriggerEventCollection events,
        DialogueLanguagePackage language, IBattleRandom? random = null,
        CashLiveState? cashLiveState = null, InventoryLiveState? inventoryLiveState = null,
        BattleEquipmentState? equipmentState = null, PartyPoisonState? partyPoisons = null,
        RuntimeObjectUnionTable? objectTable = null, IReadOnlyList<int>? storeZeroItems = null,
        TriggerBattleContent? battleContent = null, BattleMagicTable? magicTable = null,
        BattleEnemyTemplateTable? enemyTemplates = null,
        Func<int, IReadOnlyList<int>?>? battlefieldMagicEffectsResolver = null,
        ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(language);
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = _loggerFactory.CreateLogger<DynamicEventSession>();
        this.events = events;
        this.language = language;
        this.random = random;
        this.cashLiveState = cashLiveState;
        this.inventoryLiveState = inventoryLiveState;
        this.roleLiveState = world.RoleLiveState;
        this.equipmentState = equipmentState;
        this.partyPoisons = partyPoisons;
        this.objectTable = objectTable;
        this.storeZeroItems = storeZeroItems;
        this.battleContent = battleContent;
        this.magicTable = magicTable;
        this.enemyTemplates = enemyTemplates;
        this.battlefieldMagicEffectsResolver = battlefieldMagicEffectsResolver;
        this.world = world;
        var initialRules = world.ProjectRules(rules);
        world.ActiveRules = initialRules;
        exploration = new(initialRules, world.Leader);
        input = new(exploration);
        world.WorldChanged += ApplyWorld;
        world.CollisionObjectsFollowWorld = true;
        ValidateSceneAutos(world.SceneId, world.Objects);
        EventsLog.DynamicEventSessionStarted(_logger, world.SceneId, world.Objects.Count);
    }

    /// <summary>Full-scene dynamic constructor: schedules Search (mode &lt; 4), Touch (mode &gt;= 4),
    /// and Auto scripts across all scene objects without a single selectedEntry restriction.</summary>
    public DynamicEventSession(StaticSceneRules rules, StaticLeader leader, TriggerEventCollection events,
        DialogueLanguagePackage language, int sceneId, int onEnter, int onTeleport,
        IBattleRandom? random = null, CashLiveState? cashLiveState = null, InventoryLiveState? inventoryLiveState = null,
        RoleLiveState? roleLiveState = null, BattleEquipmentState? equipmentState = null,
        PartyPoisonState? partyPoisons = null, RuntimeObjectUnionTable? objectTable = null,
        IReadOnlyList<int>? storeZeroItems = null, ILoggerFactory? loggerFactory = null)
        : this(rules, leader, events, language, selectedEntry: null, sceneId, onEnter, onTeleport, random,
            cashLiveState, inventoryLiveState, roleLiveState, equipmentState, partyPoisons, objectTable, storeZeroItems, loggerFactory)
    {
    }

    public DynamicEventSession(StaticSceneRules rules, StaticLeader leader, TriggerEventCollection events,
        DialogueLanguagePackage language, TriggerEventEntry? selectedEntry, int sceneId, int onEnter, int onTeleport,
        IBattleRandom? random = null, CashLiveState? cashLiveState = null, InventoryLiveState? inventoryLiveState = null,
        RoleLiveState? roleLiveState = null, BattleEquipmentState? equipmentState = null,
        PartyPoisonState? partyPoisons = null, RuntimeObjectUnionTable? objectTable = null,
        IReadOnlyList<int>? storeZeroItems = null, ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(language);
        if (selectedEntry is not null && (selectedEntry is not { OwnerType: "eventObject", Slot: "wTriggerScript", Kind: "trigger", SourceAddress: > 0 and <= 65535 }
            || rules.Objects.SingleOrDefault(o => o.Id == selectedEntry.OwnerId)?.TriggerEntry != selectedEntry.SourceAddress))
            throw new InvalidDataException("Dynamic scene requires an eventObject wTriggerScript entry bound to its scene object.");
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = _loggerFactory.CreateLogger<DynamicEventSession>();
        this.events = events;
        this.language = language;
        entry = selectedEntry;
        this.random = random;
        this.cashLiveState = cashLiveState;
        this.inventoryLiveState = inventoryLiveState;
        this.roleLiveState = roleLiveState;
        this.equipmentState = equipmentState;
        this.partyPoisons = partyPoisons;
        this.objectTable = objectTable;
        this.storeZeroItems = storeZeroItems;
        world = roleLiveState is not null
            ? new DynamicEventWorld(rules, leader, sceneId, onEnter, onTeleport, roleLiveState, _loggerFactory)
            : new DynamicEventWorld(rules, leader, sceneId, onEnter, onTeleport, _loggerFactory);
        exploration = new(rules, leader);
        input = new(exploration);
        world.WorldChanged += ApplyWorld;
        world.CollisionObjectsFollowWorld = true;
        ValidateSceneAutos(world.SceneId, world.Objects);
        EventsLog.DynamicEventSessionStarted(_logger, world.SceneId, world.Objects.Count);
    }

    private void ValidateSceneAutos(int sceneId, IEnumerable<DynamicEventObject> objects)
    {
        foreach (var obj in objects)
            if (obj.AutoEntry != 0)
                ValidateAutoClosure(obj.AutoEntry, obj.Id, sceneId);
    }

    /// <summary>Validate the pending 0x0059 object window before publishing rules or releasing old sprites.</summary>
    public bool CommitSceneChange(StaticSceneRules newSceneRules, IReadOnlyDictionary<int, SceneSprite>? activeSceneSprites = null)
    {
        ArgumentNullException.ThrowIfNull(newSceneRules);
        if (world.PendingSceneChange is not { } pending) return false;
        ValidateSceneAutos(pending.TargetSceneId, world.AllObjects.Where(obj => world.IsObjectInCurrentScene(obj.Id)));
        if (!world.CommitSceneChange(newSceneRules, activeSceneSprites)) return false;
        // An outer 0x0009 can still own the next tick. Never resume an old scene's touch pass.
        Phase = Trigger is null ? DynamicEventPhase.Exploring : DynamicEventPhase.Trigger;
        resumeTouchIndex = null;
        smoothContacts.Clear();
        searchPressed = false;
        exploration.ReplaceRules(world.ProjectRules(newSceneRules), world.Leader);
        return true;
    }

    /// <summary>Two-phase host receipt for 0x0099 PendingMapReload: commits the reloaded map rules.</summary>
    public bool CommitMapReload(StaticSceneRules newMapRules)
    {
        ArgumentNullException.ThrowIfNull(newMapRules);
        if (!world.CommitMapReload(newMapRules)) return false;
        exploration.ReplaceRules(world.ProjectRules(newMapRules), world.Leader);
        return true;
    }

    /// <summary>Receipts a parked auto-script transition (fadeOut/fadeScene/delay/waitForAnyKey).</summary>
    public bool AcknowledgeAutoTransition(Guid requestId)
    {
        if (PendingAutoTransition is not { } req || req.Id != requestId) return false;
        if (autoTransitions.Pop().ResumeIndex is int index)
        {
            ResumeAutoFrame(index);
            ReleaseMenuScript();
        }
        return true;
    }

    public bool AcknowledgeAutoShop(Guid requestId)
    {
        if (PendingAutoShopRequest is not { } req || req.Id != requestId) return false;
        PendingAutoShopRequest = null;
        if (autoShopResumeIndex is int index)
        {
            autoShopResumeIndex = null;
            ResumeAutoFrame(index);
            ReleaseMenuScript();
        }
        return true;
    }

    private TriggerCommand AutoCommandAt(int address, int ownerObjectId, int sceneId)
    {
        // The collection covers every source address, but 0x0024 writes an unchecked WORD.
        if (address < 0 || address >= events.InstructionCount)
            throw new InvalidDataException($"Missing auto instruction @{address:X4} for scene {sceneId} object {ownerObjectId}.");
        return events.CommandAt(address);
    }

    /// <summary>Preflight the reachable auto closure with no production state and no randomness:
    /// unsupported dynamic actions reject before the first update tick.</summary>
    private void ValidateAutoClosure(int startAddress, int ownerObjectId, int sceneId)
    {
        var pending = new Stack<int>();
        var visited = new HashSet<int>();
        var sharedCaps = new SharedValidationCapabilities(
            HasWorld: true,
            HasCashOwner: cashLiveState is not null,
            HasInventoryOwner: inventoryLiveState is not null,
            HasRandom: random is not null,
            RejectObjectScriptWithoutWorld: false,
            HasRoleOwner: roleLiveState is not null,
            HasEquipmentOwner: equipmentState is not null,
            HasPoisonOwner: partyPoisons is not null,
            HasCollectTransformItems: storeZeroItems is { Count: > 0 });
        pending.Push(startAddress);
        while (pending.TryPop(out int address))
        {
            if (address == 0 || !visited.Add(address)) continue;
            var command = AutoCommandAt(address, ownerObjectId, sceneId);
            if (command.IsContentOnly)
                throw new InvalidDataException($"{command.Position}: content-only command '{command.Op}' is unsupported in auto context.");
            switch (command.Op)
            {
                case "end" when command.Mode == "keep":
                    break;
                case "end" when command.Mode == "advance":
                case "waitUpdate":
                case "showDialog": // DOS mode skips 0xFFFF in PAL_RunAutoScript
                    pending.Push(Next(address));
                    break;
                case "end" when command.Mode == "redirect":
                case "goto":
                    pending.Push(Next(address));
                    pending.Push(events.ResolveControlTarget(command));
                    break;
                case "advanceEntry":
                    if (command.Source.Opcode != 0x00A7)
                        throw new InvalidDataException($"{command.Position}: unsupported auto-script command 'advanceEntry' 0x{command.Source.Opcode:X4} (belongs to trigger switch).");
                    pending.Push(Next(address));
                    break;
                case "call":
                {
                    pending.Push(Next(address));
                    int target = events.ResolveControlTarget(command);
                    if (target != 0)
                    {
                        int? callee = command.EventObjectId == 0 ? ownerObjectId
                            : command.EventObjectId == 0xffff ? null : command.EventObjectId;
                        TriggerScriptSession.ValidateCapabilityClosure(
                            events, language, battleContent, battleContent is not null ? roleLiveState?.Roles : null,
                            DialogueTextTokenizer.DefaultColor, target,
                            hasCashOwner: cashLiveState is not null, hasInventoryOwner: inventoryLiveState is not null,
                            world: world, caller: callee, hasRandom: random is not null,
                            hasRoleOwner: roleLiveState is not null, hasEquipmentOwner: equipmentState is not null,
                            hasPoisonOwner: partyPoisons is not null, hasCollectTransformItems: storeZeroItems is { Count: > 0 });
                    }
                    break;
                }
                case "randomJump":
                    if (random is null)
                        throw new InvalidDataException($"{command.Position}: randomJump requires an explicit random source in auto context.");
                    pending.Push(Next(address));
                    if (command.TargetAddress is int jumpTarget && jumpTarget != 0)
                        pending.Push(jumpTarget);
                    break;
                default:
                    if (!SharedScriptInterpreter.TryValidate(command, events, sharedCaps, "auto context", next => pending.Push(next)))
                        throw new InvalidDataException($"{command.Position}: unsupported auto-script command '{command.Op}'.");
                    break;
            }
        }
    }

    public void Press(ExplorationKey key, bool repeat = false) => input.Press(key, repeat);
    public void Release(ExplorationKey key) => input.Release(key);
    public void ClearHeldDirections() => input.ClearHeldDirections();
    public void SetDirection(int? direction) => input.SetDirection(direction);
    public void SetDirection(int? direction, int? pressed) => input.SetDirection(direction, pressed);
    // Each delivered search key-down (including OS repeat) is a transient press.
    public void PressSearch() => searchPressed = true;

    /// <summary>Creates a fresh TriggerScriptSession wired to this world session's shared live
    /// owners (roles, equipment, inventory, cash, poisons, objectTable, battleContent, magics)
    /// for host-initiated exploration menu scripts (item on-use, magic on-use/on-success).</summary>
    public TriggerScriptSession CreateScriptSession() => CreateTriggerSession();

    /// <summary>Configures optional host observations after all current script inputs are bound, before execution.</summary>
    public event Action<TriggerScriptSession>? ScriptSessionCreated;

    private TriggerScriptSession CreateTriggerSession()
    {
        TriggerScriptSession trigger = battleContent is not null && random is not null && roleLiveState is not null
            ? TriggerScriptSession.ForSharedRoles(events, language, battleContent, random, roleLiveState, world,
                cashLiveState: cashLiveState, inventoryLiveState: inventoryLiveState,
                equipmentState: equipmentState, partyPoisons: partyPoisons,
                objectTable: objectTable, storeZeroItems: storeZeroItems, loggerFactory: _loggerFactory)
            : new TriggerScriptSession(events, language, world,
                cashLiveState: cashLiveState, inventoryLiveState: inventoryLiveState, random: random,
                roleLiveState: roleLiveState, equipmentState: equipmentState, partyPoisons: partyPoisons,
                objectTable: objectTable, storeZeroItems: storeZeroItems, loggerFactory: _loggerFactory);
        trigger.MagicTable = magicTable;
        trigger.EnemyTemplates = enemyTemplates;
        trigger.BattlefieldMagicEffects = battlefieldMagicEffectsResolver?.Invoke(world.Battlefield);
        ScriptSessionCreated?.Invoke(trigger);
        return trigger;
    }

    /// <summary>Starts the bound trigger call for the pending search/touch request. The host starts it
    /// only after the searched/touched scene has actually been drawn (PAL_Search/Touch redraw boundary).</summary>
    public TriggerScriptSession StartTrigger(Guid requestId)
    {
        if (PendingTrigger is not { } request || request.Id != requestId || Trigger is not null)
            throw new InvalidOperationException("The pending search request does not match this trigger start.");
        var trigger = CreateTriggerSession();
        if (entry is not null && entry.OwnerId == request.Caller && entry.SourceAddress == request.SourceAddress)
            trigger.Start(entry.FileId, entry.Id, request.Caller, requestId);
        else
            trigger.StartAtAddress(request.SourceAddress, request.Caller, requestId);
        Trigger = trigger;
        triggerWritesBackEntry = true;
        return trigger;
    }

    private enum LandingAction { None, Search, Menu }
    private const int SmoothStepMilliseconds = 100;
    private const int SmoothReturnMilliseconds = 50;
    private readonly record struct MemberPath(PartyMemberPose Start, PartyMemberPose Target)
    {
        public PartyMemberPose From { get; init; } = Start;
        public int FromMs { get; init; }

        public bool Matches(PartyMemberPose pose) =>
            Start.IsFollower == pose.IsFollower && Start.RoleOrSpriteId == pose.RoleOrSpriteId;

        public bool StartsAt(PartyMemberPose pose) => Matches(pose) && Start.X == pose.X && Start.Y == pose.Y;
    }

    private sealed record SmoothStep(StaticLeader Start, StaticLeader Target, uint StartedAt,
        MemberPath[] Members, int PartyPlacementVersion, bool Returning = false)
    {
        public LandingAction Action { get; set; }
        public bool FormationNeedsReview { get; set; }
        public int Duration => Returning ? SmoothReturnMilliseconds : SmoothStepMilliseconds;
        public int Elapsed(uint now) => Math.Clamp(unchecked((int)(now - StartedAt)), 0, Duration);
        public int Sample(int from, int to, int elapsed, int fromMs = 0)
        {
            int time = Math.Max(elapsed, fromMs);
            return from + (int)Math.Round((to - from) * (double)(Returning ? Duration - time : time - fromMs)
                / (Duration - fromMs));
        }

        public SmoothStep BeginReturn(uint now)
        {
            // Discard forward detours. During return, From is the active endpoint while Start
            // tracks the latest committed pose, which a roster edit can move independently.
            for (int i = 0; i < Members.Length; i++)
                Members[i] = new(Members[i].Start, Members[i].Target);
            return this with { Returning = true, StartedAt = now, Action = LandingAction.None, FormationNeedsReview = false };
        }

        // Publish the new roster immediately. New slots stand at their real pose until the remaining
        // route is previewed; a blocked landing or a return has no forward route to join.
        public SmoothStep WithRoster(IReadOnlyList<PartyMemberPose> poses)
        {
            if (poses.Count == Members.Length && Members.All(path => path.StartsAt(poses[path.Start.PartyIndex - 1])))
                return this;

            var paths = new MemberPath[poses.Count];
            // Follower slots are relative to the end of the party, not absolute party indices.
            int follower = Array.FindIndex(Members, path => path.Start.IsFollower);
            for (int i = 0; i < paths.Length; i++)
            {
                var pose = poses[i];
                int previous = pose.IsFollower ? follower++ : i;
                if (previous >= 0 && previous < Members.Length && Members[previous].Matches(pose))
                {
                    var path = Members[previous];
                    paths[i] = path with { Start = pose, Target = path.Target with { PartyIndex = pose.PartyIndex } };
                }
                else paths[i] = new(pose, pose);
            }
            return this with { Members = paths };
        }

        public void RedirectReturningMembers(int elapsed)
        {
            for (int i = 0; i < Members.Length; i++)
            {
                var path = Members[i];
                if (path.Start.X == path.From.X && path.Start.Y == path.From.Y) continue;
                // Reverse sampling runs from Target back to From over the remaining time.
                Members[i] = new(path.Start, SampleMember(path, elapsed)) { FromMs = elapsed };
            }
        }

        public void RedirectAdvancingMembers(int elapsed, IReadOnlyList<PartyMemberPose> targets)
        {
            for (int i = 0; i < targets.Count; i++)
            {
                var path = Members[i];
                var target = targets[i];
                if (target == path.Target) continue;
                // Keep the original start for a possible full-party return.
                Members[i] = path with { From = SampleMember(path, elapsed), FromMs = elapsed, Target = target };
            }
        }

        public PartyMemberPose SampleMember(MemberPath path, int elapsed) => path.Target with
        {
            X = Sample(path.From.X, path.Target.X, elapsed, path.FromMs),
            Y = Sample(path.From.Y, path.Target.Y, elapsed, path.FromMs)
        };
    }
    private SmoothStep? smoothStep;
    public bool IsStepping => smoothStep is not null;

    /// <summary>Display pose only. Scripts and saves use the committed leader.</summary>
    public StaticLeader SampleLeader(uint ticksMilliseconds)
    {
        if (smoothStep is not { } step) return Current.Leader;
        int elapsed = step.Elapsed(ticksMilliseconds);
        short x = (short)step.Sample(step.Start.X, step.Target.X, elapsed);
        short y = (short)step.Sample(step.Start.Y, step.Target.Y, elapsed);
        return step.Target with
        {
            X = x, Y = y,
            IsIntermediateSample = (x, y) != (step.Start.X, step.Start.Y) && (x, y) != (step.Target.X, step.Target.Y)
        };
    }

    /// <summary>Walking gestures follow the target step, not the display refresh rate.</summary>
    public IReadOnlyList<PartyMemberPose> SamplePartyMembers(uint ticksMilliseconds)
    {
        if (smoothStep is not { } step) return world.PartyMemberPoses;
        if (step.Members.Length == 0) return [];
        int elapsed = step.Elapsed(ticksMilliseconds);
        var members = new PartyMemberPose[step.Members.Length];
        for (int i = 0; i < members.Length; i++)
            members[i] = step.SampleMember(step.Members[i], elapsed);
        return members;
    }

    /// <summary>Redraw signal. Smooth player steps do not consume the world clock.</summary>
    public bool Update(uint ticksMilliseconds) => Update(ticksMilliseconds, false, out _);

    /// <summary>Defer the host's menu edge with the step so an interruption discards both.</summary>
    public bool Update(uint ticksMilliseconds, bool menuPressed, out bool openMenu)
    {
        bool wasStepping = IsStepping;
        openMenu = menuPressed && !wasStepping;
        if (smoothStep is { } step)
        {
            if (menuPressed) step.Action = LandingAction.Menu;
            else if (searchPressed && step.Action == LandingAction.None) step.Action = LandingAction.Search;
            searchPressed = false;
        }
        bool changed = UpdateWorld(ticksMilliseconds);
        if (MovementMode != ExplorationMovementMode.Smooth) return changed;
        // PublishLeader can correct the committed position without a WorldChanged notification.
        if (SmoothStepDisplaced) ApplyWorld();
        if (BlocksSceneUpdates || world.EnteringScene || world.PendingSceneChange is not null || world.PendingMapReload is not null
            || (wasStepping && !IsStepping))
        {
            InterruptSmoothMovement();
            return changed || wasStepping;
        }
        // An idle menu edge already won input arbitration. A newly passable held direction must wait.
        if (openMenu) return changed;
        return UpdateSmoothStep(ticksMilliseconds, ref openMenu) || changed;
    }

    private bool SmoothStepDisplaced => smoothStep is { } step && (world.Leader.X != step.Start.X
        || world.Leader.Y != step.Start.Y || world.Leader.Layer != step.Start.Layer
        || world.PartyPlacementVersion != step.PartyPlacementVersion);

    private void InterruptSmoothMovement()
    {
        smoothStep = null;
        searchPressed = false;
        input.TakeSmoothDirection(); // Discard the transient press, not a physically held direction.
    }

    private bool UpdateSmoothStep(uint now, ref bool openMenu)
    {
        uint elapsed = smoothStep is null ? 0 : unchecked(now - smoothStep.StartedAt);
        if (smoothStep is not null && elapsed < smoothStep.Duration)
        {
            if (smoothStep.FormationNeedsReview)
            {
                smoothStep.FormationNeedsReview = false;
                if (smoothStep.Returning) smoothStep.RedirectReturningMembers((int)elapsed);
                else smoothStep.RedirectAdvancingMembers((int)elapsed, world.PreviewPartyStep(smoothStep.Target, exploration.Rules));
            }
            return false;
        }
        if (smoothStep is { Returning: true })
        {
            smoothStep = null;
            return true;
        }
        int? direction = input.TakeSmoothDirection();
        if (smoothStep is { } step)
        {
            if (!exploration.TryStep(step.Target.Direction))
            {
                smoothStep = step.BeginReturn(now);
                return true;
            }
            smoothStep = null;
            CommitPartyStep(step.Start);
            if (TryLandingTouch()) return true;
            if (step.Action != LandingAction.None || direction is null)
            {
                StandWithoutAdvancingPhase();
                openMenu = step.Action == LandingAction.Menu;
                if (step.Action == LandingAction.Search) TrySearch();
                return true;
            }
            // Preserve sub-step lateness, but discard whole missed steps after a stall.
            if (elapsed < 2 * SmoothStepMilliseconds) now = unchecked(step.StartedAt + SmoothStepMilliseconds);
        }
        if (direction is not int facing) return false;
        var target = exploration.StepTarget(facing);
        if (target is null && world.Leader.Direction == facing && !world.IsPartyWalking
            && world.ExplicitPartyFrames.Count == 0) return false;
        world.Leader = world.Leader with { Direction = facing };
        StandWithoutAdvancingPhase();
        if (target is not null)
        {
            var targets = world.PreviewPartyStep(target, exploration.Rules);
            var members = new MemberPath[targets.Count];
            for (int i = 0; i < members.Length; i++) members[i] = new(world.PartyMemberPoses[i], targets[i]);
            smoothStep = new(world.Leader, target, now, members, world.PartyPlacementVersion);
        }
        return true;
    }

    private void StandWithoutAdvancingPhase()
    {
        var rules = world.ActiveRules ?? exploration.Rules;
        world.UpdatePartyGestures(false, rules);
        exploration.ReplaceRules(rules, world.Leader);
    }

    private bool UpdateWorld(uint ticksMilliseconds)
    {
        // SDL_TICKS_PASSED contract shared with exploration; a late tick advances once, never twice.
        if (!updateClock.TakeDue(ticksMilliseconds)) return false;
        if (PendingAutoLostReload is not null || PendingAutoEnding is not null || PendingAutoShopRequest is not null)
            return false;
        if (PendingAutoTransition is { } auto)
            return auto.SceneFrameCount > 0 && AdvanceSceneTransition(auto, AcknowledgeAutoTransition);
        switch (Phase)
        {
            case DynamicEventPhase.Trigger:
                // Search/touch parks a request before the host presents the scene and starts it.
                // Rendering may take longer than one tick; keep the world frozen until then.
                if (PendingTrigger is not null && Trigger is null) return false;
                return UpdateTriggerTick(ticksMilliseconds);
            case DynamicEventPhase.Returning:
                if (unchecked((int)(returnDeadline - ticksMilliseconds)) > 0) return false;
                searchPressed = false; // PAL_ClearKeyState clears transient presses.
                Phase = DynamicEventPhase.Exploring;
                return UpdateExploringTick(ticksMilliseconds);
            default:
                return UpdateExploringTick(ticksMilliseconds);
        }
    }

    /// <summary>Advances one due menu-script frame without polling exploration input. A blocking
    /// auto call retains its outer menu script on the same stack as a world trigger.</summary>
    public bool AdvanceMenuScriptTick(TriggerScriptSession script, uint ticksMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (script.BoundWorld != world || PendingTrigger is not null || PendingAutoLostReload is not null
            || PendingAutoEnding is not null || PendingAutoShopRequest is not null) return false;
        if (Trigger is null)
        {
            if (Phase != DynamicEventPhase.Exploring || (script.Phase is not (TriggerScriptPhase.WaitingForSceneWait
                or TriggerScriptPhase.WaitingForMovement) && script.PendingTransition is not { SceneFrameCount: > 0 }))
                return false;
            activeMenuScript = Trigger = script;
            Phase = DynamicEventPhase.Trigger;
        }
        bool changed = PendingAutoTransition is { } auto
            ? auto.SceneFrameCount > 0 && AdvanceSceneTransition(auto, AcknowledgeAutoTransition)
            : UpdateTriggerTick(ticksMilliseconds);
        ReleaseMenuScript();
        return changed;
    }

    private void ReleaseMenuScript()
    {
        if (activeMenuScript is not null && Trigger == activeMenuScript
            && PendingAutoTransition is null && PendingAutoShopRequest is null)
        {
            activeMenuScript = Trigger = null;
            Phase = DynamicEventPhase.Exploring;
        }
    }

    private bool UpdateTriggerTick(uint ticksMilliseconds)
    {
        var trigger = Trigger!;
        switch (trigger.Phase)
        {
            case TriggerScriptPhase.WaitingForSceneWait:
            {
                // Only the start of a 0x0009 frame resets gestures. A suspended scene pass
                // continues at its saved object, never through this entry point.
                var wait = trigger.PendingSceneWait!;
                if (wait.UpdateGestures) world.ResetPartyGesturesToStanding(exploration.Rules);
                if (wait.RunTriggers && world.PendingSceneChange is null && !RunSceneEntry(out _)) return true;
                ContinueWaitFrame(trigger, 0);
                return true;
            }
            case TriggerScriptPhase.WaitingForMovement:
            {
                var movement = trigger.PendingMovement!;
                bool arrived = world.StepMovementRequest(movement);
                // Only party motion calls PAL_GameUpdate(FALSE); NPC walk opcodes keep their parity clock.
                if (movement.Kind != TriggerMovementKind.NpcWalk)
                {
                    if (RunAutoScripts(false)) FinishPartyFrame(trigger, movement);
                    return true;
                }
                ApplyWorld();
                if (arrived) trigger.AcknowledgeMovement(movement.Id, true);
                return true;
            }
            case TriggerScriptPhase.WaitingForTransition when trigger.PendingTransition is { SceneFrameCount: > 0 } transition:
                return AdvanceSceneTransition(transition, trigger.AcknowledgeTransition);
            case TriggerScriptPhase.Completed:
                CompleteTrigger(ticksMilliseconds);
                return true;
            default:
                return false; // display/confirm/transition/battle/lost-reload: the world stays frozen.
        }
    }

    private bool RunSceneEntry(out bool onEnterRan)
    {
        onEnterRan = false;
        if (!world.EnteringScene) return true;
        world.EnteringScene = false;
        searchPressed = false;
        int entryAddress = world.GetSceneOnEnter(world.SceneId);
        onEnterRan = entryAddress != 0;
        return !onEnterRan || RunSceneScript(entryAddress, 0xFFFF, ScenePass.Touch, 0, world.SceneId);
    }

    private void ContinueWaitFrame(TriggerScriptSession trigger, int nextObject)
    {
        var wait = trigger.PendingSceneWait!;
        if (wait.RunTriggers && !world.EnteringScene && !RunWorldTouchPass(nextObject)) return;
        if (!world.EnteringScene && !RunAutoScripts(wait.RunTriggers)) return;
        FinishWaitTick(trigger, wait);
    }

    // During a smooth departure the world still sees the starting tile until landing.
    private readonly HashSet<DynamicEventObject> smoothContacts = [];

    private void RearmEndedContacts()
    {
        if (smoothContacts.Count != 0) smoothContacts.RemoveWhere(obj => !IsTouching(obj));
    }

    private bool TryLandingTouch()
    {
        RearmEndedContacts();
        bool poseChanged = false;
        foreach (var obj in world.Objects)
        {
            var pose = (obj.Direction, obj.CurrentFrame);
            if (TryPrepareTouch(obj, landing: true))
            {
                PendingTrigger = CreateTriggerRequest(obj);
                Phase = DynamicEventPhase.Trigger;
                return true;
            }
            poseChanged |= pose != (obj.Direction, obj.CurrentFrame);
        }
        // Empty entries can turn several objects without starting a trigger or another world tick.
        if (poseChanged) world.ActiveRules = BuildRules();
        return false;
    }

    // Keep upkeep interleaved with Touch: a suspended script has not visited later objects yet.
    private bool RunWorldTouchPass(int startIndex)
    {
        RearmEndedContacts();
        for (int i = startIndex; i < world.Objects.Count; i++)
        {
            var obj = world.Objects[i];
            if (obj.VanishTime != 0)
            {
                obj.VanishTime = ScriptWorldUpdateRules.CountVanishTime(obj.VanishTime);
                continue;
            }
            if (obj.State < 0)
            {
                (obj.State, obj.CurrentFrame) = ScriptWorldUpdateRules.RestoreNegativeState(
                    obj.State, obj.CurrentFrame, obj.X, obj.Y, world.ViewportX, world.ViewportY);
                if (obj.State > 0) world.RefreshCollisionObjects();
                continue;
            }
            if (!TryPrepareTouch(obj)) continue;
            if (Trigger is not null)
            {
                if (!RunSceneScript(obj.TriggerEntry, obj.Id, ScenePass.Touch, i + 1)) return false;
                if (world.EnteringScene) break;
                continue;
            }
            // Ordinary exploration first presents the interaction pose to the host.
            PendingTrigger = CreateTriggerRequest(obj);
            resumeTouchIndex = i + 1;
            Phase = DynamicEventPhase.Trigger;
            return false;
        }
        return true;
    }

    private bool IsTouching(DynamicEventObject obj) =>
        obj.VanishTime == 0 && obj.State > 0 && obj.TriggerMode >= 4
        && Math.Abs(world.Leader.X - obj.X) + Math.Abs(world.Leader.Y - obj.Y) * 2 < (obj.TriggerMode - 4) * 32 + 16;

    // Touch alone never advances the object or world clocks, nor schedules a world-pass resume.
    private bool TryPrepareTouch(DynamicEventObject obj, bool landing = false)
    {
        if (!IsTouching(obj) || smoothContacts.Contains(obj)) return false;
        if (obj.Initial.SpriteFrames > 0)
        {
            int xOffset = world.Leader.X - obj.X, yOffset = world.Leader.Y - obj.Y;
            obj.CurrentFrame = 0;
            obj.Direction = xOffset > 0 ? (yOffset > 0 ? 3 : 2) : (yOffset > 0 ? 0 : 1);
            // An empty touch still turns the NPC, but cannot take over an in-flight step.
            if (!landing && (!IsStepping || obj.TriggerEntry != 0))
                world.ResetPartyGesturesToStanding(exploration.Rules);
        }
        searchPressed = false; // PAL_ClearKeyState, even for a zero entry.
        if (obj.TriggerEntry == 0) return false;
        if (MovementMode == ExplorationMovementMode.Smooth && Trigger is null) smoothContacts.Add(obj);
        if (landing) world.UpdatePartyGestures(false, exploration.Rules);
        ApplyWorld();
        return true;
    }

    private bool UpdateExploringTick(uint ticksMilliseconds)
    {
        if (world.PendingSceneChange is not null || world.PendingMapReload is not null) return false;
        if (!RunSceneEntry(out bool onEnterRan) || world.EnteringScene || world.PendingMapReload is not null)
        {
            ApplyWorld();
            return true;
        }
        return ContinueExploringTick(ticksMilliseconds, 0, onEnterRan);
    }

    private bool ContinueExploringTick(uint ticksMilliseconds, int nextObject, bool onEnterRan)
    {
        if (!TryFinishExploringWorldFrame(nextObject)) return true;

        if (MovementMode == ExplorationMovementMode.Smooth)
        {
            if (smoothStep is null && !autoPartyMovementPending)
            {
                if (world.IsPartyWalking || world.ExplicitPartyFrames.Count != 0) StandWithoutAdvancingPhase();
                if (searchPressed)
                {
                    searchPressed = false;
                    TrySearch();
                }
            }
            return true;
        }

        var prevLeader = Current.Leader;
        bool changed = input.Update(ticksMilliseconds);
        if (changed) CommitPartyStep(prevLeader);

        bool search = searchPressed;
        searchPressed = false;
        if (search && TrySearch()) return true;
        return changed || onEnterRan;
    }

    // A suspended world frame must not sample input or advance the clocks until it resumes.
    private bool TryFinishExploringWorldFrame(int nextObject)
    {
        if (!RunWorldTouchPass(nextObject) || world.EnteringScene || world.PendingMapReload is not null) return false;
        // An unfinished auto walk or ride owns player input between world ticks, not the world clock.
        autoPartyMovementPending = false;
        RunAutoScripts(runTriggers: true);
        ApplyWorld();
        if (world.EnteringScene || world.PendingSceneChange is not null || world.PendingMapReload is not null
            || Phase == DynamicEventPhase.Trigger || HasPendingAutoRequest)
            return false;

        world.TickChaseSpeedCycles();
        world.AdvanceFrameNumber();
        return true;
    }

    private void CommitPartyStep(StaticLeader previous)
    {
        if (Current.IsWalking)
            world.ShiftPartyTrail(previous.X, previous.Y, Current.Leader.Direction);
        world.Leader = Current.Leader;
        world.UpdatePartyGestures(Current.IsWalking, exploration.Rules);
    }

    private bool TrySearch()
    {
        if (exploration.FindSearchTarget() is not { } hit) return false;
        var searched = world.Find(hit.ObjectId)!;
        if (searched.Initial.SpriteFrames * 4 > searched.CurrentFrame)
        {
            searched.CurrentFrame = 0; // PAL_Search: standing gesture, facing the party.
            searched.Direction = (Current.Leader.Direction + 2) % 4;
            world.FaceSearchTarget();
            ApplyWorld();
        }
        if (searched.TriggerEntry != 0)
        {
            PendingTrigger = CreateTriggerRequest(searched);
            Phase = DynamicEventPhase.Trigger;
        }
        return true;
    }

    private DynamicEventTriggerRequest CreateTriggerRequest(DynamicEventObject obj)
    {
        if (entry is not null && entry.OwnerId == obj.Id && entry.SourceAddress == obj.TriggerEntry)
            return new(Guid.NewGuid(), entry.FileId, entry.Id, obj.Id, entry.SourceAddress);
        var named = events.Entries.FirstOrDefault(e =>
            e.OwnerType == "eventObject" && e.OwnerId == obj.Id && e.Slot == "wTriggerScript" && e.SourceAddress == obj.TriggerEntry);
        if (named is not null)
            return new(Guid.NewGuid(), named.FileId, named.Id, obj.Id, named.SourceAddress);
        var pos = events.CommandAt(obj.TriggerEntry).Position;
        return new(Guid.NewGuid(), pos.FileId, pos.Label, obj.Id, obj.TriggerEntry);
    }

    private bool AdvanceSceneTransition(TriggerTransitionRequest transition, Func<Guid, bool> acknowledge)
    {
        // Keep the last rendered frame up until the next FRAME_TIME boundary.
        if (transition.SceneFramesCompleted == transition.SceneFrameCount)
            return acknowledge(transition.Id);

        if (transition.Kind == "moveViewport")
        {
            var command = events.CommandAt(transition.Position.SourceAddress);
            world.MoveViewport(command.OffsetX, command.OffsetY, 1);
        }
        if (RunAutoScripts(runTriggers: false, activeTransition: transition)) FinishTransitionFrame(transition);
        return true;
    }

    private void FinishSceneFrame()
    {
        world.TickChaseSpeedCycles();
        world.AdvanceFrameNumber();
        ApplyWorld();
    }

    private void FinishPartyFrame(TriggerScriptSession trigger, TriggerMovementRequest movement)
    {
        FinishSceneFrame();
        // The auto or nested script may have repositioned the party during this frame.
        if (world.Leader.X == movement.TargetX && world.Leader.Y == movement.TargetY)
            trigger.AcknowledgeMovement(movement.Id, true);
    }

    private void FinishTransitionFrame(TriggerTransitionRequest transition)
    {
        FinishSceneFrame();
        transition.SceneFramesCompleted++;
    }

    private void FinishWaitTick(TriggerScriptSession trigger, TriggerSceneWaitRequest wait)
    {
        if (world.EnteringScene) ApplyWorld(); // PAL_GameUpdate returns early on a scene switch.
        else FinishSceneFrame();
        trigger.AcknowledgeSceneWait(wait.Id);
    }

    private void CompleteTrigger(uint ticksMilliseconds)
    {
        // The parked outer call's return entry (script.c wNextScriptEntry) and its success flag
        // are both saved; the searched/touched object keeps the entry for the next interaction.
        // Auto-initiated 0x0004 calls do NOT overwrite the object's wTriggerScript.
        var trigger = Trigger!;
        RecordSceneReturn(trigger, triggerWritesBackEntry, triggerOnEnterSceneId);
        if (parkedWaits.TryPop(out var outer))
        {
            // play.c writes PAL_RunAutoScript's return to the original object after the call,
            // even if the child changed that entry or ran with a different caller.
            if (outer.AutoReturn is { } auto) auto.Owner.AutoEntry = auto.NextEntry;
            Trigger = outer.Trigger;
            triggerWritesBackEntry = outer.WritesBackEntry;
            triggerOnEnterSceneId = outer.OnEnterSceneId;
            PendingTrigger = outer.Request;
            if (Trigger is null) Phase = DynamicEventPhase.Exploring;
            if (outer.Pass == ScenePass.Touch) ContinueWaitFrame(outer.Trigger!, outer.ObjectIndex);
            else ResumeAutoFrame(outer.ObjectIndex);
            return;
        }
        Trigger = null;
        triggerWritesBackEntry = true;
        triggerOnEnterSceneId = null;
        PendingTrigger = null;
        // Touch interrupts PAL_GameUpdate, unlike search at the end of PAL_StartFrame.
        // Finish the same pass before a retained entry can trigger again next frame.
        if (resumeTouchIndex is int next)
        {
            resumeTouchIndex = null;
            if (!world.EnteringScene && world.PendingSceneChange is null)
            {
                searchPressed = false;
                Phase = DynamicEventPhase.Exploring;
                ContinueExploringTick(ticksMilliseconds, next, onEnterRan: false);
                return;
            }
        }
        Phase = DynamicEventPhase.Returning;
        returnDeadline = unchecked(ticksMilliseconds + 50);
    }

    private void ResumeAutoFrame(int objectIndex)
    {
        if ((PendingAutoTransition ?? Trigger?.PendingTransition) is { SceneFrameCount: > 0 } transition)
        {
            if (RunAutoScripts(false, objectIndex, transition)) FinishTransitionFrame(transition);
        }
        else if (Trigger?.PendingMovement is { } movement)
        {
            if (RunAutoScripts(false, objectIndex)) FinishPartyFrame(Trigger, movement);
        }
        else if (Trigger?.PendingSceneWait is { } wait && RunAutoScripts(wait.RunTriggers, objectIndex))
            FinishWaitTick(Trigger, wait);
    }

    // A blocking PAL_RunTriggerScript suspends PAL_GameUpdate inside the object loop.
    // Resume after this object's auto instruction, before its collision check.
    private bool RunAutoScripts(bool runTriggers, int resumeAfterInstruction = -1,
        TriggerTransitionRequest? activeTransition = null)
    {
        for (int i = Math.Max(0, resumeAfterInstruction); i < world.Objects.Count; i++)
        {
            if (world.EnteringScene || (PendingAutoTransition is { } pending && pending != activeTransition) || PendingAutoLostReload is not null
                || PendingAutoEnding is not null || PendingAutoShopRequest is not null)
                break;
            var obj = world.Objects[i];
            // An auto instruction that owns an in-flight transition cannot run its successor yet.
            if (autoTransitions.Count > 0 && autoTransitions.Any(t => t.ObjectId == obj.Id)) continue;
            if (i != resumeAfterInstruction && obj.State > 0 && obj.VanishTime == 0 && obj.AutoEntry != 0
                && !(parkedWaits.Count > 0 && parkedWaits.Any(wait => wait.AutoReturn?.Owner == obj)))
            {
                var previous = Trigger;
                obj.AutoEntry = RunAutoOneTick(obj, i);
                if (Trigger != previous || (PendingAutoTransition is { } started && started != activeTransition)
                    || PendingAutoShopRequest is not null)
                    return false;
                if (world.EnteringScene) break;
            }
            if (runTriggers && !world.EnteringScene && !HasPendingAutoRequest
                && obj.State >= 2 && obj.Initial.SpriteNumber != 0)
            {
                world.TryPushPlayerAwayFromBlocker(obj, BuildRules());
            }
        }
        return true;
    }

    private bool RunSceneScript(int target, int caller, ScenePass pass, int objectIndex, int? enterSceneId = null,
        (DynamicEventObject Owner, int NextEntry)? autoReturn = null)
    {
        var child = CreateTriggerSession();
        child.StartAtAddress(target, caller);
        bool writesBack = pass == ScenePass.Touch && enterSceneId is null;
        if (child.Phase == TriggerScriptPhase.Completed)
        {
            RecordSceneReturn(child, writesBack, enterSceneId);
            return true;
        }
        if (Trigger is not null || PendingAutoTransition is { SceneFrameCount: > 0 })
            parkedWaits.Push(new(Trigger, triggerWritesBackEntry, triggerOnEnterSceneId, PendingTrigger, pass, objectIndex, autoReturn));
        Trigger = child;
        PendingTrigger = null;
        triggerWritesBackEntry = writesBack;
        triggerOnEnterSceneId = enterSceneId;
        Phase = DynamicEventPhase.Trigger;
        return false;
    }

    private void RecordSceneReturn(TriggerScriptSession trigger, bool writesBack, int? enterSceneId)
    {
        if (enterSceneId is int scene) world.SetSceneOnEnter(scene, trigger.ReturnEntry);
        else if (writesBack && world.Find(trigger.Caller) is { } obj) obj.TriggerEntry = trigger.ReturnEntry;
        LastScriptSuccess = trigger.ScriptSuccess;
        if (trigger.Music is { } music) Music = music;
        if (trigger.FadedToRed) FadedToRed = true;
    }

    /// <summary>play.c PAL_RunAutoScript: one instruction per tick; jumps continue in the same
    /// tick; the returned address is written back to the object's auto entry.</summary>
    private int RunAutoOneTick(DynamicEventObject obj, int objectIndex)
    {
        int address = obj.AutoEntry;
        while (address != 0)
        {
            var command = AutoCommandAt(address, obj.Id, world.SceneId);
            switch (command.Op)
            {
                case "end" when command.Mode == "keep":
                    return address;
                case "end" when command.Mode == "advance":
                    return Next(address);
                case "end" when command.Mode == "redirect":
                    if (AutoIdleGate(obj, command.Limit)) return events.ResolveControlTarget(command);
                    return Next(address);
                case "goto":
                    if (AutoIdleGate(obj, command.Limit)) { address = events.ResolveControlTarget(command); continue; }
                    return Next(address);
                case "call":
                {
                    // script.c 0x0004 in PAL_RunAutoScript: PAL_RunTriggerScript(operand[0], operand[1] ? operand[1] : wEventObjectID); wScriptEntry++;
                    int target = events.ResolveControlTarget(command);
                    int nextAddress = Next(address);
                    if (target != 0)
                    {
                        int calleeCaller = command.EventObjectId != 0 ? command.EventObjectId : obj.Id;
                        bool inWait = Trigger?.PendingSceneWait is not null && PendingAutoTransition is null;
                        if (!RunSceneScript(target, calleeCaller, ScenePass.Auto, objectIndex,
                            autoReturn: inWait ? (obj, nextAddress) : null) && inWait)
                            return obj.AutoEntry;
                    }
                    return nextAddress;
                }
                case "randomJump" when random is not null:
                {
                    // script.c 3577-3593: draw >= rate jumps in same tick if target != 0, or stays at current address if target == 0.
                    if (random.NextInclusive(1, 100) >= command.Rate)
                    {
                        int target = command.TargetAddress!.Value;
                        if (target != 0) { address = target; continue; }
                        return address;
                    }
                    return Next(address);
                }
                case "waitUpdate":
                    if (++obj.AutoIdleCount >= (command.Frames == 0 ? 1 : command.Frames)) { obj.AutoIdleCount = 0; return Next(address); }
                    return address;
                case "advanceEntry":
                    if (command.Source.Opcode != 0x00A7)
                        throw new InvalidDataException($"{command.Position}: unsupported auto-script command 'advanceEntry' 0x{command.Source.Opcode:X4}.");
                    return Next(address);
                case "showDialog":
                    // script.c 3635-3638: DOS mode skips 0xFFFF in PAL_RunAutoScript.
                    return Next(address);
                case "teleportParty":
                {
                    int onTeleport = world.GetSceneOnTeleport(world.EffectiveSceneId);
                    if (onTeleport != 0)
                    {
                        RunSceneScript(onTeleport, 0xFFFF, ScenePass.Auto, objectIndex);
                        return Next(address);
                    }
                    LastScriptSuccess = false;
                    return command.TargetAddress!.Value;
                }
                default:
                {
                    var ctx = new SharedExecutionContext
                    {
                        IsTrigger = false,
                        Caller = obj.Id,
                        World = world,
                        CashLiveState = cashLiveState,
                        InventoryLiveState = inventoryLiveState,
                        Random = random,
                        SetMusic = music => Music = music,
                        SetFadedToRed = () => FadedToRed = true,
                        MarkFailed = () => LastScriptSuccess = false,
                        SetScriptSuccess = ok => LastScriptSuccess = ok,
                        RoleLiveState = roleLiveState,
                        EquipmentState = equipmentState,
                        PartyPoisons = partyPoisons,
                        ObjectTable = objectTable,
                        StoreZeroItems = storeZeroItems,
                        ReplayEquipments = ReplayAutoEquipmentsIfBound
                    };
                    if (!SharedScriptInterpreter.TryExecute(command, in ctx, out var outcome))
                        throw new InvalidDataException($"{command.Position}: unsupported auto-script command '{command.Op}'.");
                    autoPartyMovementPending |= outcome.AutoPartyMovementPending;
                    if (outcome.LostReload is { } reload)
                    {
                        PendingAutoLostReload = reload;
                        return 0;
                    }
                    if (outcome.Ending is { } ending)
                    {
                        PendingAutoEnding = ending;
                        return 0;
                    }
                    int? resumeIndex = Trigger is not null || PendingAutoTransition is not null ? objectIndex : null;
                    if (outcome.Transition is { } transition)
                        autoTransitions.Push((transition, obj.Id, Trigger, resumeIndex));
                    if (outcome.Shop is { } shopRequest)
                    {
                        autoShopResumeIndex = resumeIndex;
                        PendingAutoShopRequest = shopRequest;
                    }
                    return outcome.NextAddress;
                }
            }
        }
        return 0;
    }

    // The shared per-object idle counter: gate passes (and keeps counting) until the limit; the
    // first gate failure resets the counter and falls through (script.c 0x0002/0x0003).
    private static bool AutoIdleGate(DynamicEventObject obj, int limit)
    {
        if (limit == 0 || ++obj.AutoIdleCount < limit) return true;
        obj.AutoIdleCount = 0;
        return false;
    }

    private int Next(int address) => events.CommandAt(address).NextAddress ?? 0;

    private StaticSceneRules BuildRules() => world.ProjectRules(world.ActiveRules ?? exploration.Rules);

    // #226 / #291: public so restore plan and multi-scene host reuse the exact projection
    // the live dynamic session applies — the restored/rendered view and live view never drift.
    public static SceneObject ObjectView(DynamicEventObject obj) => obj.Initial with
    {
        X = (ushort)obj.X, Y = (ushort)obj.Y, Layer = (short)obj.Layer, Direction = (ushort)obj.Direction, CurrentFrame = (ushort)obj.CurrentFrame,
        State = (short)obj.State, VanishTime = (short)obj.VanishTime,
        TriggerMode = (ushort)obj.TriggerMode, TriggerEntry = (ushort)obj.TriggerEntry, AutoEntry = (ushort)obj.AutoEntry,
        Sprite = obj.Sprite ?? obj.Initial.Sprite, SpriteFramesAuto = (ushort)obj.SpriteFramesAuto,
    };

    private void ReplayAutoEquipmentsIfBound()
    {
        if (roleLiveState is not null && equipmentState is not null && objectTable is not null)
        {
            TriggerScriptSession.ReplayEquipments(
                events, language, objectTable, roleLiveState, equipmentState,
                inventoryLiveState, partyPoisons, world, random, cashLiveState, magicTable, _loggerFactory);
        }
    }

    private void ApplyWorld()
    {
        // An object can leave after the touch pass and be caught again at the very next landing.
        RearmEndedContacts();
        // A host may commit a replacement map before the next Update, even at the same coordinates.
        if (SmoothStepDisplaced || (IsStepping && (world.PendingSceneChange is not null || world.PendingMapReload is not null)))
            InterruptSmoothMovement();
        var rules = BuildRules();
        world.ActiveRules = rules;
        exploration.ReplaceRules(rules, world.Leader);
        if (smoothStep is { } step)
        {
            smoothStep = step.WithRoster(world.PartyMemberPoses);
            smoothStep.FormationNeedsReview = smoothStep.Members.Length > 0;
        }
    }
}

/// <summary>Mutable party HP/MP words for one role (script.c 0x001D/0x0022 writes).</summary>
public sealed class DynamicRoleVitals(int hp, int maxHp, int mp, int maxMp)
{
    private readonly RoleLiveState? owner;
    private readonly int roleId;
    private int hp = hp;
    private int mp = mp;

    internal DynamicRoleVitals(RoleLiveState owner, int roleId) : this(0, 0, 0, 0)
    {
        this.owner = owner;
        this.roleId = roleId;
    }

    public int Hp
    {
        get => owner is null ? hp : owner.Roles[roleId].Hp;
        internal set { if (owner is null) hp = value; else owner.SetVitals(roleId, value, Mp); }
    }
    public int MaxHp => owner is null ? maxHp : owner.Roles[roleId].MaxHp;
    public int Mp
    {
        get => owner is null ? mp : owner.Roles[roleId].Mp;
        internal set { if (owner is null) mp = value; else owner.SetVitals(roleId, Hp, value); }
    }
    public int MaxMp => owner is null ? maxMp : owner.Roles[roleId].MaxMp;
}
