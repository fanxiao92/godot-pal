using Pal.Core.State;
using Pal.Core.Events;
using Pal.Core.Dialogue;
using Pal.Core.Cutscene;
using Pal.Core.Audio;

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

public sealed record BattleExternalObjectState(int ObjectId, int State);
public sealed record BattleSceneTeleport(int SceneId, int OnTeleport);
public sealed record BattleIdleCounter(int ObjectId, int Count);

/// <summary>Minimal external world conditions statically required by this battle's reachable scripts.</summary>
public sealed record BattleExternalConditions
{
    public IReadOnlyList<BattleExternalObjectState> ObjectStates { get; init; } = [];
    public IReadOnlyList<BattleSceneTeleport> SceneTeleports { get; init; } = [];
    public IReadOnlyList<BattleIdleCounter> TriggerIdleCounts { get; init; } = [];
}

/// <summary>Minimal combat-script scalar state. World snapshots and presentation state stay outside battle rules.</summary>
public sealed record BattleScriptSnapshot(int EffectiveSceneId, int CollectValue, bool AutoBattle,
    int Caller, int LastCaller)
{
    public int Battlefield { get; init; }
    public bool ScriptSuccess { get; init; } = true;
}

public sealed record BattleScriptEffect(int Sequence, int ScriptAddress, string Op, string CommandJson)
{
    public ScriptAudioIntent? Audio { get; init; }
    public BattleVisualIntent? Visual { get; init; }
}

/// <summary>Declarative world or presentation side effect emitted by a battle script for the outer host to replay.</summary>
public sealed record BattleWorldEffect(int Sequence, int ScriptAddress, int Caller, string Op, string CommandJson);

public sealed record BattleStateSnapshot(IReadOnlyList<int> PartyRoleIds, int LeaderRoleId,
    IReadOnlyList<BattleRoleSnapshot> Roles, BattleEquipmentSnapshot Equipment,
    IReadOnlyList<BattlePoisonRow> Poisons, IReadOnlyList<InventorySlot>? Inventory, uint? Cash,
    IReadOnlyList<BattleObjectScript> ObjectScripts, IReadOnlyList<BattleMagicDamage> MagicDamage,
    BattleScriptSnapshot Script)
{
    public IReadOnlyList<BattlePoisonLevel> PoisonLevels { get; init; } = [];
    public IReadOnlyList<BattleScriptEffect> ScriptEffects { get; init; } = [];
    public IReadOnlyList<BattleWorldEffect> WorldEffects { get; init; } = [];
    public BattleExternalConditions? ExternalConditions { get; init; }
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

public enum BattlePauseCategory
{
    RoundBoundary,
    Choice,
    RoleHook,
    BattleEnd,
    MagicCastAnimation,
    Display,
    Transition,
    Other
}

public static class BattlePauseKinds
{
    public const string RoundBoundary = "roundBoundary";
    public const string Choice = "choice";
    public const string RoleHook = "roleHook";
    public const string BattleEnd = "battleEnd";
    public const string ShowMagicCastAnimation = "showMagicCastAnimation";
    public const string Display = "display";
}

public sealed record BattleChoicePrompt(int ScriptAddress, int YesAddress, int NoAddress);

public sealed record BattlePause(int Sequence, string Kind, int ScriptAddress,
    BattleMagicCastSegmentSpec? MagicCastSegment = null, BattleDialoguePresentation? Dialogue = null,
    BattleTransitionPresentation? Transition = null, int? Caller = null, BattleChoicePrompt? Choice = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public BattlePauseCategory Category => Kind switch
    {
        BattlePauseKinds.RoundBoundary => BattlePauseCategory.RoundBoundary,
        BattlePauseKinds.Choice => BattlePauseCategory.Choice,
        BattlePauseKinds.RoleHook => BattlePauseCategory.RoleHook,
        BattlePauseKinds.BattleEnd => BattlePauseCategory.BattleEnd,
        BattlePauseKinds.ShowMagicCastAnimation => BattlePauseCategory.MagicCastAnimation,
        _ when Dialogue is not null => BattlePauseCategory.Display,
        _ when Transition is not null => BattlePauseCategory.Transition,
        _ => BattlePauseCategory.Other
    };
}

public sealed record BattleDialoguePresentation(TriggerDialogueContext Context, DialogueMessageBlock Content);

public sealed record BattleTransitionPresentation(string Kind, int Parameter,
    ScreenTransitionSpec? ScreenTransition = null, RngPlaybackSpec? RngPlayback = null, bool RestoreRngBackup = false);

public sealed record BattleResult(ClassicBattlePhase Outcome, int? ScriptResultWord, int BranchAddress,
    BattleStateSnapshot State, uint RandomState, int ExperienceGranted, int CashGranted,
    ClassicBattleVictorySettlement? Growth, IReadOnlyList<BattleEvent> Events, string EventHash)
{
    public IReadOnlyList<BattleScriptOutcome> ScriptOutcomes { get; init; } = [];
}
