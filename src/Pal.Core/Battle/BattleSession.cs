namespace Pal.Core.Battle;

/// <summary>Setup-only entry. Acknowledgements resume the same private rule execution.
/// The synchronous classic executor's continuation is represented by the accepted command
/// prefix and receipt count; replay has no world side effects and consumes only private entropy.</summary>
public sealed class BattleSession
{
    private readonly BattleSetup setup;
    private readonly BattleDataRepository repository;
    private readonly bool captureEventStates;
    private readonly int? autoContinueUntilRound;
    private readonly List<BattleInput> inputs = new();
    private BattleExecution execution;
    private int acknowledged;

    private BattleSession(BattleSetup setup, BattleDataRepository repository, bool alreadyDetached = false,
        bool captureEventStates = true, int? autoContinueUntilRound = null)
    {
        this.setup = alreadyDetached ? setup : BattleSetupJson.Deserialize(BattleSetupJson.Serialize(setup));
        this.repository = repository;
        this.captureEventStates = captureEventStates;
        this.autoContinueUntilRound = autoContinueUntilRound;
        execution = new(this.setup, repository, captureEventStates: captureEventStates, autoContinueUntilRound: autoContinueUntilRound);
    }

    public static BattleSession Start(BattleSetup setup, BattleDataRepository data) => new(setup, data);
    public static BattleSession FromJson(string setupJson, string fixedDataJson) =>
        Start(BattleSetupJson.Deserialize(setupJson), BattleDataRepository.ImportJson(fixedDataJson));
    /// <summary>Starts a fresh independent execution from this session's already-validated,
    /// detached setup snapshot without repeating JSON round-trip validation.</summary>
    public BattleSession Restart(bool captureEventStates = true, int? autoContinueUntilRound = null) =>
        new(setup, repository, alreadyDetached: true, captureEventStates: captureEventStates, autoContinueUntilRound: autoContinueUntilRound);
    public BattleResult? Result => execution.Result;
    /// <summary>The exact independent input accepted by this session.</summary>
    public BattleSetup Setup => BattleSetupJson.Deserialize(BattleSetupJson.Serialize(setup));
    public bool OwnsResult(BattleResult? result) => result is not null && ReferenceEquals(Result, result);
    /// <summary>Growth facts become visible before enemy post-victory scripts and recovery.</summary>
    public ClassicBattleVictorySettlement? Settlement => execution.Settlement;
    public BattleMagicVisualSpec? ProjectMagicVisual(int objectId) => execution.ProjectMagicVisual(objectId);
    public ClassicBattleView Current => execution.Current;
    public BattleStateSnapshot State => execution.State;
    public IReadOnlyList<BattleEvent> Events => execution.Events;
    /// <summary>Entropy and canonical event digest at the exact current receipt boundary.</summary>
    public uint RandomState => execution.RandomState;
    public string EventHash => execution.EventHash;
    public BattlePause? PendingPause => execution.PendingPause;
    public BattleCommandCatalog QueryCommands(int partyIndex) => execution.QueryCommands(partyIndex);
    public void Select(BattleCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        string kind = command.Kind switch
        {
            BattleCommandKind.Attack => "attack", BattleCommandKind.AttackAll => "attackAll",
            BattleCommandKind.Magic => "magic", BattleCommandKind.CooperativeMagic => "cooperative",
            BattleCommandKind.UseItem => "item", BattleCommandKind.ThrowItem => "throw",
            BattleCommandKind.Defend => "defend", BattleCommandKind.Flee => "flee",
            _ => throw new ArgumentOutOfRangeException(nameof(command))
        };
        Submit(new(kind, command.PartyIndex, command.TargetSlot, command.ObjectId));
    }
    public void SelectAttack(int partyIndex, int enemySlot) => Submit(new("attack", partyIndex, enemySlot));
    public void SelectMagic(int partyIndex, int magicObjectId, int targetSlot = -1) =>
        Submit(new("magic", partyIndex, targetSlot, magicObjectId));
    public void SelectDefend(int partyIndex) => Submit(new("defend", partyIndex));
    public void SelectAttackAll(int partyIndex) => Select(new(BattleCommandKind.AttackAll, partyIndex));
    public void SelectFlee(int partyIndex) => Select(new(BattleCommandKind.Flee, partyIndex));
    public void SelectCooperativeMagic(int partyIndex, int targetSlot = -1) =>
        Select(new(BattleCommandKind.CooperativeMagic, partyIndex, targetSlot));
    public void SelectItem(int partyIndex, int itemObjectId, int targetSlot = -1, bool isThrow = false) =>
        Select(new(isThrow ? BattleCommandKind.ThrowItem : BattleCommandKind.UseItem, partyIndex, targetSlot, itemObjectId));
    public void SelectAutoBattle() => Submit(new("auto"));
    public void DisableAutoBattle() => Submit(new("manual"));
    public bool CancelSelection() => Submit(new("cancel"));
    public bool Advance() => PendingPause is null && Result is null && Submit(new("advance"));

    public bool Acknowledge(int sequence)
    {
        if (PendingPause is not { } pause || pause.Sequence != sequence) return false;
        acknowledged++;
        var replay = new BattleExecution(setup, repository, acknowledged, captureEventStates, autoContinueUntilRound);
        foreach (var input in inputs)
        {
            try { replay.Accept(input); }
            catch (BattleSuspendedException) { break; }
        }
        execution = replay;
        return true;
    }

    private bool Submit(BattleInput input)
    {
        if (PendingPause is not null) throw new InvalidOperationException("A presentation receipt is pending.");
        try
        {
            bool changed = execution.Accept(input);
            inputs.Add(input);
            return changed;
        }
        catch (BattleSuspendedException)
        {
            inputs.Add(input);
            return true;
        }
    }
}

internal sealed record BattleInput(string Kind, int PartyIndex = 0, int Target = -1, int ObjectId = 0);
internal sealed class BattleSuspendedException : Exception;
