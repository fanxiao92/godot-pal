using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Pal.Core.Battle;

/// <summary>Setup-only entry. Acknowledgements and choices resume the same private rule execution.
/// Use <see cref="StartHeadless"/> for solvers/offline replay (skips non-branching audio/visual/dialogue pauses)
/// or <see cref="StartPresented"/> for live UI hosts.</summary>
public sealed class BattleSession
{
    private readonly BattleSetup setup;
    private readonly BattleDataRepository repository;
    private readonly ILoggerFactory loggerFactory;
    private readonly ILogger<BattleSession> _logger;
    private readonly bool enablePresentationPauses;
    private readonly bool captureEventStates;
    private readonly int? autoContinueUntilRound;
    private readonly List<BattleInput> inputs = new();
    private readonly Dictionary<int, bool> choices = new();
    private readonly HashSet<int> autoAttackCancellations = [];
    private BattleExecution execution;
    private int acknowledged;
    private bool completionLogged;

    private BattleSession(BattleSetup setup, BattleDataRepository repository, bool enablePresentationPauses,
        bool alreadyDetached = false, bool captureEventStates = true, int? autoContinueUntilRound = null,
        ILoggerFactory? loggerFactory = null)
    {
        this.setup = alreadyDetached ? setup : BattleSetupJson.Deserialize(BattleSetupJson.Serialize(setup));
        this.repository = repository;
        this.loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = this.loggerFactory.CreateLogger<BattleSession>();
        this.enablePresentationPauses = enablePresentationPauses;
        this.captureEventStates = captureEventStates;
        this.autoContinueUntilRound = autoContinueUntilRound;
        BattleLog.BattleSessionStarted(_logger, this.setup.Configuration.EnemyTeamId,
            this.setup.Configuration.IsBoss, enablePresentationPauses, this.setup.Configuration.Goal);
        execution = StartExecution(this.loggerFactory);
        LogCompletionIfFinished();
    }

    public static BattleSession StartHeadless(BattleSetup setup, BattleDataRepository data, ILoggerFactory? loggerFactory = null) =>
        new(setup, data, enablePresentationPauses: false, loggerFactory: loggerFactory);

    public static BattleSession StartPresented(BattleSetup setup, BattleDataRepository data, ILoggerFactory? loggerFactory = null) =>
        new(setup, data, enablePresentationPauses: true, loggerFactory: loggerFactory);

    public static BattleSession Start(BattleSetup setup, BattleDataRepository data, bool enablePresentationPauses,
        ILoggerFactory? loggerFactory = null) =>
        new(setup, data, enablePresentationPauses, loggerFactory: loggerFactory);

    public static BattleSession FromJsonHeadless(string setupJson, string fixedDataJson, ILoggerFactory? loggerFactory = null) =>
        StartHeadless(BattleSetupJson.Deserialize(setupJson), BattleDataRepository.ImportJson(fixedDataJson, loggerFactory), loggerFactory);

    public static BattleSession FromJsonPresented(string setupJson, string fixedDataJson, ILoggerFactory? loggerFactory = null) =>
        StartPresented(BattleSetupJson.Deserialize(setupJson), BattleDataRepository.ImportJson(fixedDataJson, loggerFactory), loggerFactory);

    public static BattleSession FromJson(string setupJson, string fixedDataJson, bool enablePresentationPauses,
        ILoggerFactory? loggerFactory = null) =>
        Start(BattleSetupJson.Deserialize(setupJson), BattleDataRepository.ImportJson(fixedDataJson, loggerFactory),
            enablePresentationPauses, loggerFactory);

    /// <summary>Starts a fresh independent execution from this session's already-validated,
    /// detached setup snapshot without repeating JSON round-trip validation.</summary>
    public BattleSession Restart(bool captureEventStates = true, int? autoContinueUntilRound = null,
        ILoggerFactory? loggerFactory = null) =>
        new(setup, repository, enablePresentationPauses, alreadyDetached: true,
            captureEventStates: captureEventStates, autoContinueUntilRound: autoContinueUntilRound,
            loggerFactory: loggerFactory ?? this.loggerFactory);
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
    public bool CanCooperate(int partyIndex) => execution.CanCooperate(partyIndex);
    public BattleDirectIntentCatalog QueryDirectIntent(int? partyIndex = null)
    {
        int? resolved = partyIndex ?? Current.SelectingPlayerIndex;
        return resolved is int idx
            ? execution.QueryDirectIntent(idx)
            : BattleDirectIntentCatalog.Empty with { IsAutoBattle = Current.AutoBattle };
    }

    public BattleDirectIntentResult TrySubmitCommand(BattleCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (Result is not null)
            return new(BattleDirectIntentStatus.Finished, "Battle has already finished.");
        if (PendingPause is not null)
            return new(BattleDirectIntentStatus.Paused, "A presentation receipt or choice is pending.");
        if (Current.Phase != ClassicBattlePhase.Selecting || Current.SelectingPlayerIndex is not int selecting)
            return new(BattleDirectIntentStatus.NotSelecting, "Battle is not currently selecting a command.");
        if (command.PartyIndex != selecting)
            return new(BattleDirectIntentStatus.WrongPartyMember, $"Expected selecting party index {selecting}, got {command.PartyIndex}.");

        BattleDirectIntentCatalog catalog = execution.QueryDirectIntent(selecting);
        if (!catalog.IsSelecting)
            return new(BattleDirectIntentStatus.NotSelecting, "Battle is not currently selecting a command.");

        BattleCommand normalized = command;
        switch (command.Kind)
        {
            case BattleCommandKind.AttackAll:
                if (!catalog.CanAttackAll)
                    return new(BattleDirectIntentStatus.CommandUnavailable, "Party member cannot attack all enemies.");
                normalized = new(BattleCommandKind.AttackAll, selecting);
                break;

            case BattleCommandKind.Attack:
                if (catalog.CanAttackAll)
                    return new(BattleDirectIntentStatus.CommandUnavailable, "Party member uses AttackAll.");
                if (!catalog.ValidAttackTargetSlots.Contains(command.TargetSlot))
                    return new(BattleDirectIntentStatus.InvalidTarget, $"Enemy slot {command.TargetSlot} is not a valid living target.");
                normalized = new(BattleCommandKind.Attack, selecting, command.TargetSlot);
                break;

            case BattleCommandKind.Magic:
            {
                if (!catalog.CanCastMagic)
                    return new(BattleDirectIntentStatus.Silenced, "Party member cannot cast magic.");
                var magic = catalog.Magics.FirstOrDefault(m => m.MagicObjectId == command.ObjectId);
                if (magic is null)
                    return new(BattleDirectIntentStatus.CommandUnavailable, $"Magic {command.ObjectId} is not available in battle.");
                if (!magic.HasEnoughMp)
                    return new(BattleDirectIntentStatus.InsufficientMp, $"Insufficient MP for magic {command.ObjectId} (requires {magic.CostMp}).");
                if (!TryNormalizeTarget(magic.Target, magic.ValidTargetSlots, command.TargetSlot, out int targetSlot))
                    return new(BattleDirectIntentStatus.InvalidTarget, $"Target slot {command.TargetSlot} is not valid for magic {command.ObjectId}.");
                normalized = new(BattleCommandKind.Magic, selecting, targetSlot, command.ObjectId);
                break;
            }

            case BattleCommandKind.CooperativeMagic:
            {
                if (!catalog.CanCooperate || catalog.CooperativeMagic is not { } coop)
                    return new(BattleDirectIntentStatus.CooperativeUnavailable, "Cooperative magic is not available.");
                if (!TryNormalizeTarget(coop.Target, coop.ValidTargetSlots, command.TargetSlot, out int targetSlot))
                    return new(BattleDirectIntentStatus.InvalidTarget, $"Target slot {command.TargetSlot} is not valid for cooperative magic.");
                normalized = new(BattleCommandKind.CooperativeMagic, selecting, targetSlot, 0);
                break;
            }

            case BattleCommandKind.UseItem:
            case BattleCommandKind.ThrowItem:
            {
                var list = command.Kind == BattleCommandKind.ThrowItem ? catalog.ThrowableItems : catalog.UsableItems;
                var item = list.FirstOrDefault(i => i.ItemObjectId == command.ObjectId);
                if (item is null || item.AvailableAmount <= 0)
                    return new(BattleDirectIntentStatus.ItemUnavailable, $"Item {command.ObjectId} is not available.");
                if (!TryNormalizeTarget(item.Target, item.ValidTargetSlots, command.TargetSlot, out int targetSlot))
                    return new(BattleDirectIntentStatus.InvalidTarget, $"Target slot {command.TargetSlot} is not valid for item {command.ObjectId}.");
                normalized = new(command.Kind, selecting, targetSlot, command.ObjectId);
                break;
            }

            case BattleCommandKind.Defend:
                normalized = new(BattleCommandKind.Defend, selecting);
                break;

            case BattleCommandKind.Flee:
                normalized = new(BattleCommandKind.Flee, selecting);
                break;

            default:
                return new(BattleDirectIntentStatus.CommandUnavailable, $"Unsupported battle command kind '{command.Kind}'.");
        }

        Select(normalized);
        return new(BattleDirectIntentStatus.Accepted);
    }

    public BattleDirectIntentResult TrySubmitAttack(int partyIndex, int enemySlot = -1)
    {
        if (Result is not null)
            return new(BattleDirectIntentStatus.Finished, "Battle has already finished.");
        if (PendingPause is not null)
            return new(BattleDirectIntentStatus.Paused, "A presentation receipt or choice is pending.");
        if (Current.Phase != ClassicBattlePhase.Selecting || Current.SelectingPlayerIndex is not int selecting)
            return new(BattleDirectIntentStatus.NotSelecting, "Battle is not currently selecting a command.");
        if (partyIndex != selecting)
            return new(BattleDirectIntentStatus.WrongPartyMember, $"Expected selecting party index {selecting}, got {partyIndex}.");

        BattleDirectIntentCatalog catalog = execution.QueryDirectIntent(selecting);
        BattleCommand command = catalog.CanAttackAll
            ? new(BattleCommandKind.AttackAll, selecting)
            : new(BattleCommandKind.Attack, selecting, enemySlot);
        return TrySubmitCommand(command);
    }

    public BattleDirectIntentResult TrySubmitMagic(int partyIndex, int magicObjectId, int targetSlot = -1) =>
        TrySubmitCommand(new(BattleCommandKind.Magic, partyIndex, targetSlot, magicObjectId));

    public BattleDirectIntentResult TrySubmitCooperativeMagic(int partyIndex, int targetSlot = -1) =>
        TrySubmitCommand(new(BattleCommandKind.CooperativeMagic, partyIndex, targetSlot, 0));

    public BattleDirectIntentResult TrySubmitItem(int partyIndex, int itemObjectId, int targetSlot = -1, bool isThrow = false) =>
        TrySubmitCommand(new(isThrow ? BattleCommandKind.ThrowItem : BattleCommandKind.UseItem, partyIndex, targetSlot, itemObjectId));

    public BattleDirectIntentResult TrySubmitDefend(int partyIndex) =>
        TrySubmitCommand(new(BattleCommandKind.Defend, partyIndex));

    public BattleDirectIntentResult TrySubmitFlee(int partyIndex) =>
        TrySubmitCommand(new(BattleCommandKind.Flee, partyIndex));

    public BattleDirectIntentResult TrySetAutoBattle(bool enabled)
    {
        if (Result is not null)
            return new(BattleDirectIntentStatus.Finished, "Battle has already finished.");
        if (!enabled)
        {
            if (PendingPause is { Category: not BattlePauseCategory.RoundBoundary })
                return new(BattleDirectIntentStatus.Paused, "A non-round-boundary presentation pause is pending.");
            DisableAutoBattle();
            return new(BattleDirectIntentStatus.Accepted);
        }

        if (PendingPause is not null)
            return new(BattleDirectIntentStatus.Paused, "A presentation receipt or choice is pending.");
        if (Current.Phase != ClassicBattlePhase.Selecting)
            return new(BattleDirectIntentStatus.NotSelecting, "Auto-battle can only be enabled while selecting.");
        SelectAutoBattle();
        return new(BattleDirectIntentStatus.Accepted);
    }

    public BattleDirectIntentResult TryCancelSelection()
    {
        if (Result is not null)
            return new(BattleDirectIntentStatus.Finished, "Battle has already finished.");
        if (PendingPause is not null)
            return new(BattleDirectIntentStatus.Paused, "A presentation receipt or choice is pending.");
        if (Current.Phase != ClassicBattlePhase.Selecting || Current.SelectingPlayerIndex is null)
            return new(BattleDirectIntentStatus.NotSelecting, "Battle is not currently selecting a command.");
        return CancelSelection()
            ? new(BattleDirectIntentStatus.Accepted)
            : new(BattleDirectIntentStatus.NothingToCancel, "No earlier party member selection to cancel.");
    }

    private static bool TryNormalizeTarget(
        BattleCommandTarget target,
        IReadOnlyList<int> validTargetSlots,
        int requestedSlot,
        out int normalizedSlot)
    {
        if (target is BattleCommandTarget.AllEnemies or BattleCommandTarget.AllAllies or BattleCommandTarget.None)
        {
            if (requestedSlot != -1)
            {
                normalizedSlot = -1;
                return false;
            }
            normalizedSlot = -1;
            return true;
        }

        if (!validTargetSlots.Contains(requestedSlot))
        {
            normalizedSlot = -1;
            return false;
        }

        normalizedSlot = requestedSlot;
        return true;
    }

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
    public void DisableAutoBattle()
    {
        if (PendingPause is { Category: BattlePauseCategory.RoundBoundary } boundary)
        {
            // Replay must cancel before selecting the next round, not as a later command.
            if (execution.PlayerAutoAttack) autoAttackCancellations.Add(boundary.Sequence);
            return;
        }
        Submit(new("manual"));
    }
    public bool CancelSelection() => Submit(new("cancel"));
    public bool Advance() => PendingPause is null && Result is null && Submit(new("advance"));

    public bool Acknowledge(int sequence)
    {
        if (PendingPause is not { } pause || pause.Sequence != sequence || pause.Category == BattlePauseCategory.Choice) return false;
        acknowledged++;
        Replay();
        return true;
    }

    /// <summary>Supplies the player/solver decision for a branching battle script choice (e.g. 0x000A confirmNoJump).</summary>
    public bool SelectChoice(int sequence, bool confirmed)
    {
        if (PendingPause is not { Category: BattlePauseCategory.Choice } pause || pause.Sequence != sequence) return false;
        choices[sequence] = confirmed;
        acknowledged++;
        Replay();
        return true;
    }

    private BattleExecution StartExecution(ILoggerFactory executionLoggerFactory)
    {
        var replay = new BattleExecution(setup, repository, acknowledged, enablePresentationPauses, choices,
            captureEventStates, autoContinueUntilRound, executionLoggerFactory, autoAttackCancellations);
        try
        {
            replay.RunOpeningScripts();
            foreach (var input in inputs) replay.Accept(input);
        }
        catch (BattleSuspendedException)
        {
            // Opening dialogue and choices can suspend before the first player input exists.
            return replay;
        }
        return replay;
    }

    private void Replay()
    {
        execution = StartExecution(NullLoggerFactory.Instance);
        LogCompletionIfFinished();
    }

    private bool Submit(BattleInput input)
    {
        if (PendingPause is not null) throw new InvalidOperationException("A presentation receipt or choice is pending.");
        try
        {
            bool changed = execution.Accept(input);
            inputs.Add(input);
            LogCompletionIfFinished();
            return changed;
        }
        catch (BattleSuspendedException)
        {
            inputs.Add(input);
            LogCompletionIfFinished();
            return true;
        }
    }

    private void LogCompletionIfFinished()
    {
        if (completionLogged || execution.Result is not { } result)
            return;
        completionLogged = true;
        BattleLog.BattleSessionCompleted(_logger, setup.Configuration.EnemyTeamId,
            result.Outcome, execution.Current.Round, result.Events.Count);
    }
}

internal sealed record BattleInput(string Kind, int PartyIndex = 0, int Target = -1, int ObjectId = 0);
internal sealed class BattleSuspendedException : Exception;
