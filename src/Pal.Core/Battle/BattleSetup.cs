using Pal.Core.State;
using Pal.Core.Events;
using Pal.Core.Dialogue;
using Pal.Core.Cutscene;

namespace Pal.Core.Battle;

public enum BattleSource { Story, Encounter }
public enum BattleGoal { Win, Lose, WinOrEscape, ContinueGame }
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
    int AutoIdleCount, int TriggerIdleCount);
public sealed record BattleSceneScript(int SceneId, int OnEnter, int OnTeleport);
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
}
public sealed record BattleScriptEffect(int Sequence, int ScriptAddress, string Op, string CommandJson);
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
    uint RandomState, BattleStateSnapshot State);
public sealed record BattleEvent(int Sequence, string Kind, ClassicBattleView Combat,
    BattleStateSnapshot State, IReadOnlyList<BattleSfxEvent> Sounds, BattlePause? Pause = null,
    BattleScriptEffect? Script = null);
public sealed record BattleScriptOutcome(int Sequence, int ScriptAddress, int Caller,
    int? ReturnEntry, bool Success, string Context);
public sealed record BattlePause(int Sequence, string Kind, int ScriptAddress,
    BattleMagicCastSegmentSpec? MagicCastSegment = null, BattleDialoguePresentation? Dialogue = null,
    BattleTransitionPresentation? Transition = null);
public sealed record BattleDialoguePresentation(TriggerDialogueContext Context, DialogueMessageBlock Content);
public sealed record BattleTransitionPresentation(string Kind, int Parameter,
    ScreenTransitionSpec? ScreenTransition = null, RngPlaybackSpec? RngPlayback = null, bool RestoreRngBackup = false);
public sealed record BattleResult(ClassicBattlePhase Outcome, int? ScriptResultWord, int BranchAddress,
    BattleStateSnapshot State, uint RandomState, int ExperienceGranted, int CashGranted,
    ClassicBattleVictorySettlement? Growth, IReadOnlyList<BattleEvent> Events, string EventHash)
{
    public IReadOnlyList<BattleScriptOutcome> ScriptOutcomes { get; init; } = [];
}
