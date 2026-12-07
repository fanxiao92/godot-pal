using Pal.Core.State;
using Pal.Core.Events;
using Pal.Core.Dialogue;
using Pal.Core.Cutscene;
using Pal.Core.Audio;

namespace Pal.Core.Battle;

public enum BattleSource { Story, Encounter }
public enum BattleGoal { Win, Lose, WinOrEscape, ContinueGame }
public enum BattleScriptUpdatePolicy { Unspecified, Basic }
[method: System.Text.Json.Serialization.JsonConstructor]
public sealed record BattleConfiguration(int EnemyTeamId, bool IsBoss, int Battlefield,
    int NextAddress, int? LossAddress, int? FleeAddress, BattleSource Source, BattleGoal Goal)
{
    /// <summary>Resolve defaults once when authoring a setup. The stored goal remains authoritative on replay.</summary>
    public BattleConfiguration(int enemyTeamId, bool isBoss, int battlefield, int nextAddress,
        int? lossAddress, int? fleeAddress, BattleSource source)
        : this(enemyTeamId, isBoss, battlefield, nextAddress, lossAddress, fleeAddress, source,
            source == BattleSource.Encounter ? BattleGoal.WinOrEscape :
                lossAddress.HasValue ? BattleGoal.ContinueGame : BattleGoal.Win) { }
}
public sealed record BattleObjectScript(int ObjectId, int SlotIndex, int Entry);
public sealed record BattleMagicDamage(int MagicNumber, int BaseDamage);
public sealed record BattlePoisonRow(int RoleId, IReadOnlyList<PoisonSlot> Slots);
public sealed record BattlePoisonLevel(int PoisonId, int Level);
public sealed record BattleEquipmentRegister(int RoleId, int RegisterIndex,
    IReadOnlyDictionary<int, int> Fields, int? AttackAll, int? CooperativeMagic);
public sealed record BattleEquipmentSnapshot(bool Declared, int LastUnequippedItem,
    IReadOnlyList<IReadOnlyList<int>> Items, IReadOnlyList<BattleEquipmentRegister> Registers,
    IReadOnlyList<IReadOnlyList<int>> Statuses);
public sealed record BattleEventObject(int Id, int X, int Y, int Layer, int Direction, int CurrentFrame,
    int State, int VanishTime, int TriggerMode, int TriggerEntry, int AutoEntry,
    int AutoIdleCount, int TriggerIdleCount)
{
    public int SpriteFrames { get; init; }
    public int SpriteNumber { get; init; }
}
public sealed record BattleCollisionObject(int Id, int X, int Y, int State);
public sealed record BattleCollisionSnapshot(IReadOnlyList<uint> MapCells, IReadOnlyList<BattleCollisionObject> Objects);
public sealed record BattleSceneScript(int SceneId, int OnEnter, int OnTeleport);
public sealed record BattleSceneMap(int SceneId, int MapId);
public sealed record BattlePlayerSprite(int RoleId, int SpriteNum);
public sealed record BattlePaletteState(int PaletteId, bool NightPalette, bool NeedToFadeIn,
    int ApplyRevision, ScreenPaletteApplyRequest? PendingApply);
/// <summary>Only script-observable values cross the world boundary, never a world owner or canvas.</summary>
public sealed record BattleScriptSnapshot(int EffectiveSceneId, int CollectValue, bool AutoBattle,
    int Caller, int LastCaller, IReadOnlyList<BattleEventObject> Objects,
    IReadOnlyList<BattleSceneScript> SceneScripts)
{
    public int LeaderX { get; init; }
    public int LeaderY { get; init; }
    public int LeaderDirection { get; init; }
    public int LeaderLayer { get; init; }
    public int LeaderStepPhase { get; init; }
    public IReadOnlyList<PartyTrailSlot> PartyTrail { get; init; } = [];
    public IReadOnlyList<int> ActiveObjectIds { get; init; } = [];
    public int PartyOffsetX { get; init; } = 160;
    public int PartyOffsetY { get; init; } = 112;
    public int ChaseRange { get; init; } = 1;
    public int ChaseSpeedChangeCycles { get; init; }
    public int CurrentPlayingRng { get; init; }
    public int Battlefield { get; init; }
    public uint FrameNumber { get; init; }
    public IReadOnlyList<int> Followers { get; init; } = [];
    public IReadOnlyList<PartyMemberPose> PartyMemberPoses { get; init; } = [];
    public bool IsPartyWalking { get; init; }
    public BattleScriptUpdatePolicy UpdatePolicy { get; init; }
    public BattleCollisionSnapshot? Collision { get; init; }
    public bool RefreshCollisionObjects { get; init; }
    public bool EnteringScene { get; init; }
    public int LoadedSceneId { get; init; }
    public IReadOnlyList<BattleSceneMap> SceneMaps { get; init; } = [];
    public PendingSceneChangeRequest? SceneChange { get; init; }
    public PendingMapReloadRequest? MapReload { get; init; }
    public IReadOnlyList<BattlePlayerSprite> PlayerSprites { get; init; } = [];
    public bool PendingPlayerSpriteReload { get; init; }
    public int PartyCompositionVersion { get; init; }
    public TriggerDialogueContext DialogueContext { get; init; } = new("upper", 0, DialogueTextTokenizer.DefaultColor, false, 24);
    public bool ScriptSuccess { get; init; } = true;
    public TriggerMusicState? Music { get; init; }
    public bool FadedToRed { get; init; }
    public AudioScriptState Audio { get; init; } = new(null, 0);
    public TriggerStopMusicRequest? LastStopMusic { get; init; }
    public TriggerCdMusicRequest? LastCdMusic { get; init; }
    public IReadOnlyList<TriggerSoundRequest> SoundRequests { get; init; } = [];
    public BattlePaletteState Palette { get; init; } = new(0, false, false, 0, null);
    public ScreenScriptFacts Screen { get; init; } = new();
    public int ScreenRestoreCount { get; init; }
}
public sealed record BattleScriptEffect(int Sequence, int ScriptAddress, string Op, string CommandJson)
{
    public ScriptAudioIntent? Audio { get; init; }
    public BattleVisualIntent? Visual { get; init; }
}
public sealed record BattleStateSnapshot(IReadOnlyList<int> PartyRoleIds, int LeaderRoleId,
    IReadOnlyList<BattleRoleSnapshot> Roles, BattleEquipmentSnapshot Equipment,
    IReadOnlyList<BattlePoisonRow> Poisons, IReadOnlyList<InventorySlot>? Inventory, uint? Cash,
    IReadOnlyList<BattleObjectScript> ObjectScripts, IReadOnlyList<BattleMagicDamage> MagicDamage,
    BattleScriptSnapshot Script)
{
    public IReadOnlyList<BattlePoisonLevel> PoisonLevels { get; init; } = [];
    public IReadOnlyList<BattleScriptEffect> ScriptEffects { get; init; } = [];
}
/// <summary>Complete value input. Fixed tables are identified by DataVersion, never embedded.</summary>
public sealed record BattleSetup(int FormatVersion, string DataVersion, BattleConfiguration Configuration,
    uint RandomState, BattleStateSnapshot State)
{
    /// <summary>Empty uses the world party. Authored battles may bind a separate fixed combat roster.</summary>
    public IReadOnlyList<int> CombatRoleIds { get; init; } = [];
    public bool UseCurrentEquipment { get; init; } = true;
}
public sealed record BattleEvent(int Sequence, string Kind, ClassicBattleView Combat,
    BattleStateSnapshot State, IReadOnlyList<BattleSfxEvent> Sounds, BattlePause? Pause = null,
    BattleScriptEffect? Script = null)
{
    /// <summary>Pre-clamp raw strike damage on enemy attacks when capped by remaining HP (0 when unspecified).</summary>
    public int RawActionDamage { get; init; }
}
public sealed record BattleScriptOutcome(int Sequence, int ScriptAddress, int Caller,
    int? ReturnEntry, bool Success, string Context);
public sealed record BattlePause(int Sequence, string Kind, int ScriptAddress,
    BattleMagicCastSegmentSpec? MagicCastSegment = null, BattleDialoguePresentation? Dialogue = null,
    BattleTransitionPresentation? Transition = null, int? Caller = null);
public sealed record BattleDialoguePresentation(TriggerDialogueContext Context, DialogueMessageBlock Content);
public sealed record BattleTransitionPresentation(string Kind, int Parameter,
    ScreenTransitionSpec? ScreenTransition = null, RngPlaybackSpec? RngPlayback = null, bool RestoreRngBackup = false);
public sealed record BattleResult(ClassicBattlePhase Outcome, int? ScriptResultWord, int BranchAddress,
    BattleStateSnapshot State, uint RandomState, int ExperienceGranted, int CashGranted,
    ClassicBattleVictorySettlement? Growth, IReadOnlyList<BattleEvent> Events, string EventHash)
{
    public IReadOnlyList<BattleScriptOutcome> ScriptOutcomes { get; init; } = [];
}
