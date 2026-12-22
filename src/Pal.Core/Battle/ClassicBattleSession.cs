using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pal.Core.Events;
using Pal.Core.State;

namespace Pal.Core.Battle;

/// <summary>Classic physical combat. The host owns advancement; no presentation clock is consulted.</summary>
public sealed partial class ClassicBattleSession
{
    private const int MaxEnemies = 5;
    private const int MaxEnemyPoisons = 16;
    private const int MaxPlayerPoisons = PartyPoisonState.Capacity;
    private const int StatusConfused = 0, StatusDisabled = 1, StatusSleep = 2, StatusSilence = 3, StatusPuppet = 4,
        StatusBravery = 5, StatusProtect = 6, StatusHaste = 7, StatusDualAttack = 8;
    private readonly ILogger<ClassicBattleSession> _logger;
    private readonly ClassicBattlePlayer[] players;
    private readonly ClassicBattleEnemy[] enemies = new ClassicBattleEnemy[MaxEnemies];
    private int enemyCount;
    private readonly int[][] playerStatuses;
    private readonly PoisonSlot[][] playerPoisons;
    private readonly int[] playerHp;
    private readonly int[] playerMp;
    private readonly int[] enemyHp = new int[MaxEnemies];
    private readonly int[] enemyMaxHp = new int[MaxEnemies];
    private readonly int[] enemyObjectIds = new int[MaxEnemies];
    private readonly int[][] enemyStatuses = Enumerable.Range(0, MaxEnemies).Select(_ => new int[BattleEquipmentState.StatusCount]).ToArray();
    private readonly PoisonSlot[][] enemyPoisons = Enumerable.Range(0, MaxEnemies).Select(_ => Enumerable.Repeat(new PoisonSlot(0, 0), MaxEnemyPoisons).ToArray()).ToArray();
    private readonly int[] enemyMagicIds = new int[MaxEnemies];
    private readonly int[] enemyMagicRates = new int[MaxEnemies];
    private readonly int[] enemyStealItems = new int[MaxEnemies];
    private readonly int[] enemyStealCounts = new int[MaxEnemies];
    private readonly int[] enemyTurnStartScripts = new int[MaxEnemies];
    private readonly int[] enemyReadyScripts = new int[MaxEnemies];
    private readonly int[] enemyBattleEndScripts = new int[MaxEnemies];
    private readonly ClassicBattleCounts[] counts;
    private readonly int?[] targets;
    private readonly int?[] coopTargets;
    private readonly bool[] skippedByCooperation;
    private readonly (int TargetSlot, Action<ClassicBattleSession, int, int> Execute, bool IsMagic, bool IsOffensiveMagic)?[] scriptActions;
    private readonly (int MagicObjectId, int TargetSlot, bool IsDefensive)?[] magicSelections;
    private readonly (int ItemObjectId, int TargetSlot, bool IsThrow)?[] itemSelections;
    private readonly int[] cooperativeMagic;
    private RuntimeObjectUnionTable? boundObjectTable;
    private BattleMagicTable? boundMagicTable;
    private IReadOnlyList<int>? boundBattlefieldMagicEffects;
    private PartyPoisonState? boundPartyPoisons;
    private InventoryLiveState? boundInventory;
    private RoleLiveState? boundRoleLiveState;
    private Func<int, int, (int NextEntry, bool Success)>? runCombatTriggerScript;
    private Action<int, int, int>? writeObjectScriptSlot;
    private IReadOnlyDictionary<(int ObjectId, int SlotIndex), int>? boundObjectScriptOverrides;
    private Func<int, int, int>? runPlayerPoisonScript;
    private Func<int, int, int>? runEnemyPoisonScript;
    private BattleCooperativeMagicResult? lastCooperativeMagic;
    private bool thisTurnCoop;
    private ClassicBattleQueueEntry[] queue = [];
    private readonly bool[] queuedOrdinaryAction;
    private readonly IBattleRandom random;
    private readonly Func<ClassicBattlePlayer, ClassicBattleHookKind, int>? readRoleHookScript;
    private readonly bool combatScriptsEnabled;
    private readonly Func<int, int, int>? runEnemyScript;
    private bool openingPending;
    private int actionIndex;
    private bool pendingSecondStrike;
    // fight.c 595: per-action HP backup read by the post-action role-hook checks.
    private readonly int[] previousPlayerHp;
    private ClassicBattleRoleHook? pendingRoleHook;
    // script.c 0x0030 writes the kBodyPartExtra register; these are that register's combat fields.
    private readonly int[] boostAttack, boostMagicPower, boostDefense, boostDexterity, boostFlee;
    // script.c 0x0031 temporary battle sprite override (kBodyPartExtra.rgwSpriteNumInBattle).
    private readonly int[] battleSpriteOverride;
    private readonly BattleEquipmentState? battleEquipment;
    private readonly ClassicBattlePlayer[] basePlayers;
    // M8-9 combat script globals (battle.h / script.c).
    private int hidingTime;
    private int blowOffset;
    private bool autoBattle; // gpGlobals->fAutoBattle, enabled by script
    private bool autoAttack; // g_Battle.UI.fAutoAttack, toggled by the player
    internal bool PlayerAutoAttack => autoAttack;
    private bool isEnemyMoving;
    private int movingPlayerIndex;
    private int? scriptBattleResult;
    private BattleSimulatedMagicEvent? lastSimulatedMagic;
    private BattleStealResult? lastStealResult;
    public int CollectValueDelta { get; private set; }
    // fight.c 1965-1978 (CLASSIC): a committed flee feeds kKeyFlee to every later member's menu.
    private readonly bool[] fleeing;
    // fight.c 4114 fDefending: the runtime defending flag of a performed defend action. The
    // selection commit (defendingSelection) is only the member's edit until the action performs
    // (fight.c 4110-4116); the flag lasts exactly its own round (fight.c 1599-1604, 1068).
    private readonly bool[] defendingSelection;
    private readonly bool[] defending;
    // PAL_PlayerCanAttackAll (global.c 2048-2080): the authored player word or any non-zero
    // equipment rgwAttackAll register; the all-target selection (reference sTarget -1) exists only here.
    private readonly bool[] canAttackAll;
    // fight.c 3686-3690: the frozen hit set of the current all-target action. PostActionCheck
    // (fight.c 735-765) clears KO'd enemies only after the whole action, so both strikes of a
    // dual attack keep striking enemies killed by the first strike.
    private int[]? pendingAttackAllTargets;
    private const int AllTargets = -1;
    // PAL_StartBattle's fIsBoss (battle.c 1754): boss battles never allow a successful escape.
    private readonly bool isBossBattle;
    // battle.c 753-754: each KO accumulates its enemy's WORD reward once, granted by the
    // lifecycle only when the battle actually ends Won (PAL_BattleWon battle.c 1054/1098).
    private int experienceGained, cashGained;
    public int ExperienceGained => experienceGained;
    public int CashGained => cashGained;
    internal int LastEnemyStrikeRawDamage { get; private set; }
    public ClassicBattleView Current { get; private set; }
    public CompletionReceipt? Completion { get; private set; }

    public ClassicBattleSession(ClassicBattleDefinition definition, IBattleRandom random, BattleEquipmentState? equipment = null,
        bool isBossBattle = false, ILoggerFactory? loggerFactory = null)
        : this(definition, random, equipment, isBossBattle, null, false, loggerFactory: loggerFactory) { }

    /// <summary>Creates a battle session with M8-9 combat-script support enabled (allows enemy
    /// TurnStartScript, ReadyScript, MagicId, statuses, poisons, and dynamic summon/divide/transform).</summary>
    public static ClassicBattleSession CreateWithCombatScripts(ClassicBattleDefinition definition, IBattleRandom random,
        BattleEquipmentState? equipment = null, bool isBossBattle = false, Func<int, int, int>? runEnemyScript = null,
        ILoggerFactory? loggerFactory = null)
    {
        var session = new ClassicBattleSession(definition, random, equipment, isBossBattle, null, enableCombatScripts: true,
            runEnemyScript: runEnemyScript, loggerFactory: loggerFactory);
        session.RunOpeningScripts();
        return session;
    }

    internal ClassicBattleSession(ClassicBattleDefinition definition, IBattleRandom random, BattleEquipmentState? equipment,
        bool isBossBattle, Func<ClassicBattlePlayer, ClassicBattleHookKind, int>? readRoleHookScript,
        bool enableCombatScripts = false, Func<int, int, int>? runEnemyScript = null,
        IReadOnlySet<int>? boundEquipmentBattleSpriteIds = null, ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(random);
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<ClassicBattleSession>();
        Validate(definition, equipment, enableCombatScripts, boundEquipmentBattleSpriteIds);
        this.random = random;
        battleEquipment = equipment;
        this.isBossBattle = isBossBattle;
        this.readRoleHookScript = readRoleHookScript;
        combatScriptsEnabled = enableCombatScripts;
        this.runEnemyScript = runEnemyScript;
        players = definition.Players.ToArray();
        basePlayers = definition.Players.ToArray();
        enemyCount = definition.Enemies.Count;
        for (int i = 0; i < MaxEnemies; i++)
        {
            if (i < enemyCount)
            {
                InitEnemySlot(i, definition.Enemies[i]);
            }
            else
            {
                enemies[i] = EmptyEnemySlot();
                enemyHp[i] = 0;
                enemyMaxHp[i] = 0;
                enemyObjectIds[i] = 0;
            }
        }
        // The declared equip-script closure is the formal execution semantics of the worn objects
        // (global.c PAL_UpdateEquipments re-runs the scripts): the session consumes the projected
        // effective panel and statuses, never the raw source opcodes.
        playerStatuses = new int[players.Length][];
        playerPoisons = new PoisonSlot[players.Length][];
        for (int i = 0; i < players.Length; i++)
        {
            if (equipment is { Declared: true })
            {
                players[i] = equipment.EffectivePlayer(players[i]);
                // An empty status list is the all-zero nine-word row (ValidatePlayer accepts both spellings).
                playerStatuses[i] = equipment.ApplyStatuses(players[i].RoleId,
                    players[i].Statuses.Count == 0 ? new int[BattleEquipmentState.StatusCount] : players[i].Statuses).ToArray();
            }
            else playerStatuses[i] = players[i].Statuses.Count == 0
                ? new int[BattleEquipmentState.StatusCount] : players[i].Statuses.ToArray();

            playerPoisons[i] = Enumerable.Repeat(new PoisonSlot(0, 0), MaxPlayerPoisons).ToArray();
            for (int p = 0; p < Math.Min(MaxPlayerPoisons, players[i].Poisons.Count); p++)
                if (players[i].Poisons[p] != 0)
                    playerPoisons[i][p] = new PoisonSlot(players[i].Poisons[p], 0);
        }
        playerHp = players.Select(p => p.Hp).ToArray();
        playerMp = players.Select(p => p.Mp).ToArray();
        previousPlayerHp = new int[playerHp.Length];
        boostAttack = new int[players.Length];
        boostMagicPower = new int[players.Length];
        boostDefense = new int[players.Length];
        boostDexterity = new int[players.Length];
        boostFlee = new int[players.Length];
        battleSpriteOverride = new int[players.Length];
        fleeing = new bool[players.Length];
        defendingSelection = new bool[players.Length];
        defending = new bool[players.Length];
        counts = players.Select(_ => new ClassicBattleCounts(0, 0)).ToArray();
        canAttackAll = players.Select((p, i) => p.AttackAll
            || EquipmentGrantsAttackAll(p.RoleId, equipment)).ToArray();
        cooperativeMagic = players.Select(p => ResolveCooperativeMagic(p, equipment)).ToArray();
        targets = new int?[players.Length];
        queuedOrdinaryAction = new bool[players.Length];
        coopTargets = new int?[players.Length];
        skippedByCooperation = new bool[players.Length];
        scriptActions = new (int, Action<ClassicBattleSession, int, int>, bool, bool)?[players.Length];
        magicSelections = new (int, int, bool)?[players.Length];
        itemSelections = new (int, int, bool)?[players.Length];
        openingPending = runEnemyScript is not null && enemyTurnStartScripts.Any(entry => entry != 0);
        Current = new(openingPending ? ClassicBattlePhase.Resolving : ClassicBattlePhase.Selecting,
            0, playerHp[0], enemyHp[0], counts[0], null);
        BattleLog.ClassicBattleStarted(_logger, players.Length, enemyCount, isBossBattle);
        if (!openingPending) CommitRoundWhenComplete();
        Publish();
    }

    /// <summary>Legacy ID selection is unambiguous only for one player and one enemy.</summary>
    public void SelectAttack(int targetId)
    {
        if (players.Length != 1 || enemyCount != 1)
            throw new InvalidOperationException("Party combat requires explicit party index and enemy slot.");
        if (Current.Phase != ClassicBattlePhase.Selecting) throw new InvalidOperationException("This battle is not selecting an action.");
        if (targetId != enemies[0].Id) throw new ArgumentOutOfRangeException(nameof(targetId));
        SelectAttack(0, 0);
    }

    public void SelectAttack(int partyIndex, int enemySlot)
    {
        if (Current.Phase != ClassicBattlePhase.Selecting) throw new InvalidOperationException("This battle is not selecting an action.");
        if (partyIndex != Current.SelectingPlayerIndex) throw new ArgumentOutOfRangeException(nameof(partyIndex));
        if (enemySlot < 0 || enemySlot >= enemyCount || enemyHp[enemySlot] == 0)
            throw new ArgumentOutOfRangeException(nameof(enemySlot));
        // PAL_BattlePlayerValidateAction (fight.c 3489-3494): an attack-all member's specific
        // target normalizes to the all-target selection; the classic UI never enters a single
        // target menu for such a member (uibattle.c 1094-1099).
        if (canAttackAll[partyIndex]) CommitAttackAll(partyIndex);
        else
        {
            targets[partyIndex] = enemySlot;
            CommitRoundWhenComplete();
        }
        EmitBattleSfx(BattleSfxKind.MenuConfirm, 0, actorIndex: partyIndex, targetIndex: enemySlot);
        Publish();
    }

    /// <summary>The all-target attack selection (reference sTarget -1). The classic Attack confirm
    /// commits it directly without a target menu (uibattle.c 1094-1099 and 1611-1617); a member
    /// without the capability never reaches it and the request is rejected before any state change.</summary>
    public void SelectAttackAll(int partyIndex)
    {
        if (Current.Phase != ClassicBattlePhase.Selecting) throw new InvalidOperationException("This battle is not selecting an action.");
        if (partyIndex != Current.SelectingPlayerIndex) throw new ArgumentOutOfRangeException(nameof(partyIndex));
        if (!canAttackAll[partyIndex])
            throw new InvalidOperationException("This member cannot select the all-target attack.");
        CommitAttackAll(partyIndex);
        EmitBattleSfx(BattleSfxKind.MenuConfirm, 0, actorIndex: partyIndex);
        Publish();
    }

    private void CommitAttackAll(int partyIndex)
    {
        targets[partyIndex] = AllTargets;
        CommitRoundWhenComplete();
    }

    /// <summary>uibattle.c 1166-1171 (PAL_CLASSIC kKeyDefend in the main move menu): commits the
    /// defend action directly without a target menu. The commit itself consumes no random and
    /// no resource; the queue priority (fight.c 1535-1537), the runtime flag and the hidden
    /// defense count land only when the action performs (fight.c 4110-4116).</summary>
    public void SelectDefend(int partyIndex)
    {
        if (Current.Phase != ClassicBattlePhase.Selecting) throw new InvalidOperationException("This battle is not selecting an action.");
        if (partyIndex != Current.SelectingPlayerIndex) throw new ArgumentOutOfRangeException(nameof(partyIndex));
        defendingSelection[partyIndex] = true;
        CommitRoundWhenComplete();
        EmitBattleSfx(BattleSfxKind.MenuConfirm, 0, actorIndex: partyIndex);
        Publish();
    }

    /// <summary>Commits a combat-script player action (magic, item use, or throw) that executes its
    /// callback with (battle, partyIndex, targetSlot) when this party member's queue slot resolves.
    /// When <paramref name="isMagic"/> is true, <see cref="BattleStatus.Silence"/> blocks the callback
    /// and falls back to physical attack (offensive) or defend (non-offensive) per fight.c:3305-3349.</summary>
    public void SelectScriptAction(int partyIndex, int targetSlot, Action<ClassicBattleSession, int, int> executeAction,
        bool isMagic = false, bool isOffensiveMagic = true)
    {
        if (!combatScriptsEnabled)
            throw new InvalidOperationException("Combat-script actions require a combat-script-enabled battle session.");
        if (Current.Phase != ClassicBattlePhase.Selecting) throw new InvalidOperationException("This battle is not selecting an action.");
        if (partyIndex != Current.SelectingPlayerIndex) throw new ArgumentOutOfRangeException(nameof(partyIndex));
        ArgumentNullException.ThrowIfNull(executeAction);
        scriptActions[partyIndex] = (targetSlot, executeAction, isMagic, isOffensiveMagic);
        CommitRoundWhenComplete();
        EmitBattleSfx(BattleSfxKind.MenuConfirm, 0, actorIndex: partyIndex, targetIndex: targetSlot);
        Publish();
    }

    /// <summary>True when the party member is alive, responsive, and not silenced (uibattle.c:301-305).</summary>
    public bool CanCastMagic(int partyIndex) =>
        partyIndex >= 0 && partyIndex < players.Length
        && CanSelectAction(partyIndex)
        && playerStatuses[partyIndex][StatusSilence] == 0;

    /// <summary>Binds optional magic lookup tables used by cooperative magic, enemy magic, and visual projection.</summary>
    public void BindMagicContext(
        RuntimeObjectUnionTable? objectTable,
        BattleMagicTable? magicTable,
        IReadOnlyList<int>? battlefieldMagicEffects = null)
    {
        boundObjectTable = objectTable;
        boundMagicTable = magicTable;
        boundBattlefieldMagicEffects = battlefieldMagicEffects;
    }

    // uibattle.c: selection requires a healthy caster. At execution only the count matters.
    private bool CanContribute(int index) => CanCastMagic(index) && !IsPlayerDying(index)
        && playerStatuses[index][StatusPuppet] == 0;

    public bool CanCooperate(int partyIndex) =>
        partyIndex >= 0 && partyIndex < players.Length
        && !thisTurnCoop && cooperativeMagic[partyIndex] != 0 && CanContribute(partyIndex)
        && Enumerable.Range(0, players.Length).Any(i => i != partyIndex && CanContribute(i));

    /// <summary>Commits a cooperative magic action (合体技, fight.c:3856-4050) for the selecting party member.</summary>
    public void SelectCooperativeMagic(int partyIndex, int targetSlot = -1)
    {
        if (Current.Phase != ClassicBattlePhase.Selecting) throw new InvalidOperationException("This battle is not selecting an action.");
        if (partyIndex != Current.SelectingPlayerIndex) throw new ArgumentOutOfRangeException(nameof(partyIndex));
        if (!CanCooperate(partyIndex))
            throw new InvalidOperationException("Cooperative magic requires a healthy caster and partner.");
        bool ally = boundObjectTable?.GetMagic(cooperativeMagic[partyIndex]) is { IsUsableToEnemy: false };
        if (targetSlot != AllTargets && (targetSlot < 0 || (ally ? targetSlot >= players.Length : targetSlot >= enemyCount || enemyHp[targetSlot] == 0)))
            throw new ArgumentOutOfRangeException(nameof(targetSlot));
        coopTargets[partyIndex] = targetSlot;
        // fight.c:1417-1424: keep queue draws, but a skipped command never becomes an attack,
        // even if that member moves first or the cast later falls back. Forced actors still act.
        for (int i = partyIndex + 1; i < players.Length; i++)
            skippedByCooperation[i] = NeedsSelection(i);
        CommitRoundWhenComplete();
        EmitBattleSfx(BattleSfxKind.MenuConfirm, 0, actorIndex: partyIndex, targetIndex: targetSlot);
        Publish();
    }

    /// <summary>fight.c:1398-1404: a party member can select a command only when alive and not asleep, paralyzed, or confused.</summary>
    private bool CanSelectAction(int partyIndex) =>
        playerHp[partyIndex] > 0 && !Unresponsive(partyIndex);

    private bool NeedsSelection(int partyIndex) =>
        !skippedByCooperation[partyIndex] && CanSelectAction(partyIndex) && targets[partyIndex] is null && coopTargets[partyIndex] is null
        && !fleeing[partyIndex] && !defendingSelection[partyIndex] && scriptActions[partyIndex] is null
        && magicSelections[partyIndex] is null && itemSelections[partyIndex] is null;

    private void CommitRoundWhenComplete()
    {
        if (!Enumerable.Range(0, players.Length).Any(NeedsSelection))
        {
            BuildQueue();
            Current = Current with { Phase = ClassicBattlePhase.Resolving, Round = Current.Round + 1 };
        }
    }

    /// <summary>fight.c 4119-4173: the committer and every later living member flee together
    /// (CLASSIC fFlee re-feed); a boss attempt always fails but still consumes its draw, and a
    /// normal battle's successful attempt ends the whole battle (battle.c 1458-1528).</summary>
    public void SelectFlee(int partyIndex)
    {
        if (Current.Phase != ClassicBattlePhase.Selecting) throw new InvalidOperationException("This battle is not selecting an action.");
        if (partyIndex != Current.SelectingPlayerIndex) throw new ArgumentOutOfRangeException(nameof(partyIndex));
        for (int i = partyIndex; i < players.Length; i++)
            if (CanSelectAction(i) && targets[i] is null && coopTargets[i] is null && scriptActions[i] is null
                && magicSelections[i] is null && itemSelections[i] is null) fleeing[i] = true;
        CommitRoundWhenComplete();
        EmitBattleSfx(BattleSfxKind.MenuConfirm, 0, actorIndex: partyIndex);
        Publish();
    }

    /// <summary>uibattle.c 1225-1252 (PAL_CLASSIC kKeyMenu in the main move menu): the classic
    /// cancel reverts the newest committed member selection so that member selects again; the
    /// first selectable member has nothing editable above it and the request is a side-effect
    /// free no-op that publishes nothing. A committed flee never coexists with selection (it
    /// commits every later member and starts the round). Clearing the item selection releases
    /// the corresponding reservation without changing the inventory.</summary>
    public bool CancelSelection()
    {
        if (Current.Phase != ClassicBattlePhase.Selecting) throw new InvalidOperationException("This battle is not selecting an action.");
        int selecting = Current.SelectingPlayerIndex ?? throw new InvalidOperationException("No member is selecting an action.");
        for (int i = selecting - 1; i >= 0; i--)
        {
            // The reference revert loop skips members that cannot re-select; in this domain only
            // the dead ones qualify, and a dead member never committed a selection.
            if (targets[i] is null && coopTargets[i] is null && !defendingSelection[i] && scriptActions[i] is null
                && magicSelections[i] is null && itemSelections[i] is null) continue;
            targets[i] = null;
            coopTargets[i] = null;
            defendingSelection[i] = false;
            scriptActions[i] = null;
            magicSelections[i] = null;
            itemSelections[i] = null;
            EmitBattleSfx(BattleSfxKind.MenuCancel, 0, actorIndex: i);
            Publish();
            return true;
        }
        return false;
    }

    private void BuildQueue()
    {
        var entries = new List<ClassicBattleQueueEntry>();
        // fight.c 1462-1578: enemy slots first, then party indices; WORD before SHORT comparison.
        for (int i = 0; i < enemyCount; i++)
        {
            if (enemyHp[i] == 0) continue;
            var enemy = enemies[i];
            int speed = unchecked((ushort)((enemy.Level + 6) * 3 + enemy.Dexterity));
            entries.Add(new(ClassicBattleSide.Enemy, i, unchecked((ushort)(speed * random.NextInclusive(.9f, 1.1f)))));
            // fight.c 1478-1492: wDualMove enqueues a second action for this enemy in the same round.
            if (enemy.DualMove != 0)
            {
                entries.Add(new(ClassicBattleSide.Enemy, i, unchecked((ushort)(speed * random.NextInclusive(.9f, 1.1f)))));
            }
        }
        for (int i = 0; i < players.Length; i++)
        {
            // fight.c 1505-1528: a later puppet retains only what was actually queued, even at speed zero.
            queuedOrdinaryAction[i] = CanSelectAction(i) && (targets[i] is not null || defendingSelection[i]
                || fleeing[i] || magicSelections[i] is not null || itemSelections[i] is not null || scriptActions[i] is not null);
            // fight.c:1505-1517: dead, asleep, or paralyzed players get queue dexterity 0 without
            // drawing random (puppeted dead players also enter at dexterity 0 and auto-attack).
            if (playerHp[i] == 0 || playerStatuses[i][StatusSleep] > 0 || playerStatuses[i][StatusDisabled] > 0)
            {
                entries.Add(new(ClassicBattleSide.Player, i, 0));
                continue;
            }
            var player = players[i];
            int speed = EffectivePanel(player.Dexterity, boostDexterity[i]);
            // fight.c:336-349: haste triples the actual dexterity (CLASSIC) before the 999 cap.
            if (playerStatuses[i][StatusHaste] > 0) speed = unchecked((ushort)(speed * 3));
            speed = Math.Min(speed, 999);
            // fight.c 1529-1556: action-type speed multipliers.
            if (fleeing[i]) speed /= 2;
            else if (defendingSelection[i]) speed *= 5;
            else if (coopTargets[i] is not null) speed *= 10;
            else if (magicSelections[i] is { IsDefensive: true }) speed *= 3;
            else if (itemSelections[i] is { IsThrow: false }) speed *= 3;
            if (playerHp[i] < Math.Min(100, player.MaxHp / 5)) speed /= 2;
            entries.Add(new(ClassicBattleSide.Player, i,
                unchecked((ushort)(speed * random.NextInclusive(.9f, 1.1f)))));
        }
        // battle.h: MAX_PLAYERS_IN_PARTY(3) + MAX_ENEMIES_IN_TEAM(5) * 2.
        // Empty slots participate as SHORT -1, ahead of negative-speed actors.
        const int referenceQueueCapacity = 3 + 5 * 2;
        queue = Enumerable.Repeat(new ClassicBattleQueueEntry(ClassicBattleSide.Enemy, -1, ushort.MaxValue), referenceQueueCapacity).ToArray();
        entries.CopyTo(queue);
        // Not a stable sort: a later faster entry can displace an earlier tie.
        for (int i = 0; i < queue.Length; i++)
            for (int j = i; j < queue.Length; j++)
                if ((short)queue[i].Dexterity < (short)queue[j].Dexterity)
                    (queue[i], queue[j]) = (queue[j], queue[i]);
        // fight.c 1599-1601 ends the round at the first FFFF, including an actor's WORD collision.
        // The public queue contains only the executable prefix, never synthetic empty actors.
        queue = queue.TakeWhile(entry => entry.Dexterity != ushort.MaxValue).ToArray();
        actionIndex = 0;
    }

    public bool ResolveNextAction()
    {
        if (Current.Phase == ClassicBattlePhase.RoleHook)
            throw new InvalidOperationException("A role hook is pending; acknowledge it before advancing the battle.");
        if (Current.Phase != ClassicBattlePhase.Resolving) return false;
        using var results = new ScriptResultScope(this);
        var entry = queue[actionIndex];
        if (entry.Side == ClassicBattleSide.Player)
        {
            int actor = entry.ActorIndex;
            movingPlayerIndex = actor;
            // fight.c:3608 resets iBlow on entry, not between strikes of a dual attack.
            bool skipped = thisTurnCoop || skippedByCooperation[actor];
            if (!skipped && !pendingSecondStrike) blowOffset = 0;
            if (skipped)
            {
                // A successful cast owns the rest of the party's turn, including forced actions.
                actionIndex++;
            }
            else if (pendingSecondStrike)
            {
                // fight.c:3628: second strike of kStatusDualAttack.
                pendingSecondStrike = false;
                Strike(actor, secondStrike: true);
                CompletePlayerAction(actor);
                actionIndex++;
            }
            else if (playerHp[actor] == 0 && playerStatuses[actor][StatusPuppet] > 0 && coopTargets[actor] is int puppetTarget)
            {
                // A puppet raised after selection keeps its committed cast, but cannot contribute.
                ResolveCooperativeMagic(actor, puppetTarget);
            }
            else if (playerHp[actor] == 0 && (playerStatuses[actor][StatusPuppet] == 0 || !queuedOrdinaryAction[actor]))
            {
                // fight.c 1731-1747: without a puppet pass; without a queued action default to attack.
                if (playerStatuses[actor][StatusPuppet] > 0)
                {
                    int autoTarget = canAttackAll[actor] ? AllTargets : FirstLivingEnemySlot();
                    if (autoTarget == AllTargets || autoTarget >= 0)
                    {
                        targets[actor] = autoTarget;
                        PerformPhysicalStrikeOrStartDual(actor);
                    }
                    else actionIndex++;
                }
                else
                {
                    actionIndex++;
                }
            }
            else if (playerHp[actor] > 0 && (playerStatuses[actor][StatusSleep] > 0 || playerStatuses[actor][StatusDisabled] > 0))
            {
                // fight.c 1738-1742: asleep or paralyzed player skips its turn (kBattleActionPass).
                actionIndex++;
            }
            else if (playerHp[actor] > 0 && playerStatuses[actor][StatusConfused] > 0)
            {
                // fight.c 1743-1747: confused player attacks a random living ally unless dying (pass).
                if (!IsPlayerDying(actor))
                    AttackMate(actor);
                actionIndex++;
            }
            else if (fleeing[actor])
            {
                AttemptFlee(actor);
                actionIndex++;
                // battle.c 774: the successful escape ended the battle mid-round (kBattleResultFleed);
                // the remaining queue entries never run and the round never reopens selection.
                if (Current.Phase == ClassicBattlePhase.Escaped) { Publish(); return true; }
            }
            else if (defendingSelection[actor])
            {
                PerformDefend(actor);
                actionIndex++;
            }
            else if (coopTargets[actor] is int coopTarget)
            {
                ResolveCooperativeMagic(actor, coopTarget);
            }
            else if (magicSelections[actor] is { } magicSel)
            {
                if (TryExecutePlayerMagic(actor, magicSel.MagicObjectId, magicSel.TargetSlot))
                    actionIndex++;
                else
                    PerformFallback(actor, magicSel.TargetSlot, !magicSel.IsDefensive);
            }
            else if (itemSelections[actor] is { } itemSel)
            {
                if (boundInventory?.GetAmount(itemSel.ItemObjectId) == 0)
                    PerformFallback(actor, itemSel.TargetSlot, itemSel.IsThrow);
                else
                {
                    ExecutePlayerItem(actor, itemSel.ItemObjectId, itemSel.TargetSlot, itemSel.IsThrow);
                    actionIndex++;
                }
            }
            else if (scriptActions[actor] is { } scriptAct)
            {
                // fight.c:3305-3349: silenced player cannot cast magic -> offensive falls back to physical
                // attack, defensive/healing falls back to defend.
                if (scriptAct.IsMagic && playerStatuses[actor][StatusSilence] > 0)
                {
                    if (scriptAct.IsOffensiveMagic)
                    {
                        int fallbackTarget = canAttackAll[actor] ? AllTargets : ResolveLivingEnemySlot(scriptAct.TargetSlot);
                        if (fallbackTarget == AllTargets || fallbackTarget >= 0)
                        {
                            targets[actor] = fallbackTarget;
                            PerformPhysicalStrikeOrStartDual(actor);
                        }
                        else actionIndex++;
                    }
                    else
                    {
                        PerformDefend(actor);
                        actionIndex++;
                    }
                }
                else
                {
                    scriptAct.Execute(this, actor, scriptAct.TargetSlot);
                    actionIndex++;
                }
            }
            else
            {
                // fight.c:1510-1515: a player recovered mid-round from sleep/paralyze defaults to physical attack.
                if (targets[actor] is null)
                {
                    int autoTarget = canAttackAll[actor] ? AllTargets : FirstLivingEnemySlot();
                    if (autoTarget != AllTargets && autoTarget < 0)
                    {
                        actionIndex++;
                    }
                    else
                    {
                        targets[actor] = autoTarget;
                        PerformPhysicalStrikeOrStartDual(actor);
                    }
                }
                else
                {
                    PerformPhysicalStrikeOrStartDual(actor);
                }
            }
        }
        else
        {
            bool hasHpSnapshot = false;
            // fight.c 1716: while party is hidden (iHidingTime > 0), enemy ready scripts and actions are skipped.
            if (hidingTime <= 0 && enemyHp[entry.ActorIndex] > 0)
            {
                if (runEnemyScript is not null && enemyReadyScripts[entry.ActorIndex] != 0)
                    enemyReadyScripts[entry.ActorIndex] = runEnemyScript(enemyReadyScripts[entry.ActorIndex], entry.ActorIndex);
                SettleScriptOutcome();
                if (Completion is not null) { Publish(); return true; }
                if (enemyHp[entry.ActorIndex] > 0 && hidingTime <= 0)
                {
                    // fight.c:1719-1724,4576: each actual enemy move begins after its ready script.
                    blowOffset = 0;
                    // PAL_BattleBackupStat (fight.c:595) snapshots party HP before the enemy action; only
                    // the post-action role-hook checks read it (PAL_BattlePostActionCheck fight.c:768-880,
                    // fCheckPlayers=TRUE after enemy attack actions, never after player actions).
                    Array.Copy(playerHp, previousPlayerHp, playerHp.Length);
                    hasHpSnapshot = true;
                    isEnemyMoving = true;
                    try
                    {
                        // fight.c:4582-4590: asleep or paralyzed enemy skips its turn.
                        if (enemyStatuses[entry.ActorIndex][StatusSleep] > 0 || enemyStatuses[entry.ActorIndex][StatusDisabled] > 0)
                        {
                            // Do nothing
                        }
                        // fight.c:4591-4655: confused enemy attacks a random living enemy (no-op if it picks itself).
                        else if (enemyStatuses[entry.ActorIndex][StatusConfused] > 0)
                        {
                            EnemyAttackConfused(entry.ActorIndex);
                        }
                        else if (playerHp.Any(hp => hp > 0))
                        {
                            // fight.c:4578 selects a living target before rolling magic, even for a party spell.
                            int target;
                            do { target = random.NextInclusive(0, players.Length - 1); } while (playerHp[target] == 0);
                            if (!TryPerformEnemyMagic(entry.ActorIndex, target))
                                AttackPlayer(entry.ActorIndex, target);
                        }
                    }
                    finally { isEnemyMoving = false; }
                }
            }
            actionIndex++;
            // fight.c 768-880: friend-death and dying role hooks pause the battle before outcome checks.
            if (hasHpSnapshot && !autoBattle && DetectRoleHook(entry.ActorIndex)) { Publish(); return true; }
            SettleRoundOrFinish();
            Publish();
            return true;
        }
        // A dual attack is one action: outcome and the next round only settle after both strikes,
        // so a first-strike kill does not skip the second strike or end the battle early.
        if (pendingSecondStrike) { Publish(); return true; }
        SettleRoundOrFinish();
        Publish();
        return true;
    }

    private void PerformFallback(int actor, int preferredSlot, bool offensive)
    {
        if (!offensive)
        {
            PerformDefend(actor);
            actionIndex++;
            return;
        }
        int target = canAttackAll[actor] ? AllTargets : ResolveLivingEnemySlot(preferredSlot);
        if (!canAttackAll[actor] && target < 0) { actionIndex++; return; }
        targets[actor] = target;
        PerformPhysicalStrikeOrStartDual(actor);
    }

    private void PerformDefend(int partyIndex)
    {
        // fight.c 4110-4116 (kBattleActionDefend, PAL_CLASSIC): the runtime flag and the
        // hidden defense count land at perform time; no attack/health counter grows.
        defending[partyIndex] = true;
        counts[partyIndex] = counts[partyIndex] with
            { Defense = unchecked((ushort)(counts[partyIndex].Defense + 2)) };
        EmitBattleSfx(BattleSfxKind.PlayerDefend, players[partyIndex].CoverSound, actorIndex: partyIndex);
    }

    private void PerformPhysicalStrikeOrStartDual(int partyIndex)
    {
        // fight.c:3628: kStatusDualAttack doubles the strike loop of one attack action.
        if (playerStatuses[partyIndex][StatusDualAttack] > 0)
        {
            pendingSecondStrike = true;
            Strike(partyIndex, secondStrike: false);
        }
        else
        {
            Strike(partyIndex, secondStrike: false);
            CompletePlayerAction(partyIndex);
            actionIndex++;
        }
    }

    private int FirstLivingEnemySlot()
    {
        for (int i = 0; i < enemyCount; i++)
            if (IsValidEnemySlot(i) && enemyHp[i] > 0) return i;
        return -1;
    }

    private int ResolveLivingEnemySlot(int preferredSlot)
    {
        if (preferredSlot >= 0 && preferredSlot < enemyCount && IsValidEnemySlot(preferredSlot) && enemyHp[preferredSlot] > 0)
            return preferredSlot;
        return FirstLivingEnemySlot();
    }

    private bool IsPlayerDying(int partyIndex) =>
        playerHp[partyIndex] < Math.Min(100, players[partyIndex].MaxHp / 5);

    private bool deferNextRound;
    internal bool HasPendingNextRound { get; private set; }
    internal void EnableRoundBoundaryCheckpoints() => deferNextRound = true;

    internal void ContinueNextRound()
    {
        if (!HasPendingNextRound) throw new InvalidOperationException("This battle has no completed round awaiting continuation.");
        HasPendingNextRound = false;
        BeginNextRound();
        Publish();
    }

    private void SettleRoundOrFinish()
    {
        SettleScriptOutcome();
        if (Completion is not null || HasPendingNextRound) return;
        if (Enumerable.Range(0, enemyCount).All(i => enemyHp[i] == 0)) Finish(ClassicBattlePhase.Won);
        else if (playerHp.All(hp => hp == 0)) Finish(ClassicBattlePhase.Lost);
        else if (actionIndex == queue.Length)
        {
            // fight.c 1602-1604: clear round-scoped defending flags before poison/status ticks.
            Array.Clear(defending);

            // fight.c 1611-1664: run end-of-round player poisons + status decrements, then enemy
            // poisons + status decrements. A wipe here can still be reversed by the
            // turn-start scripts (fight.c:1664-1692) before the next frame checks loss.
            using (new ScriptResultScope(this)) SettleEndOfRoundPoisonsAndStatuses();
            if (Completion is not null) return;
            if (Enumerable.Range(0, enemyCount).All(i => enemyHp[i] == 0)) { Finish(ClassicBattlePhase.Won); return; }

            if (deferNextRound) { HasPendingNextRound = true; return; }
            BeginNextRound();
        }
    }

    // battle.c:742-755. Defer selection (including automatic queue construction) until the
    // host has bound the script context. No action or end-of-round tick precedes this pass.
    internal bool RunOpeningScripts()
    {
        if (!openingPending) return false;
        BeginNextRound(opening: true);
        openingPending = false;
        Publish();
        return true;
    }

    private void BeginNextRound(bool opening = false)
    {
        // fight.c 1670-1692: decrement hiding countdown; if not hidden, run enemy wScriptOnTurnStart.
        if (hidingTime > 0) hidingTime--;
        if (hidingTime == 0 && runEnemyScript is not null)
        {
            using var results = new ScriptResultScope(this);
            // Only a zero-to-live transition during this scan can undo a death. A stale
            // positive role snapshot must not revive a member whose combat HP is zero.
            Span<bool> deadAtTurnStart = stackalloc bool[players.Length];
            for (int i = 0; i < players.Length; i++)
                deadAtTurnStart[i] = !opening && playerHp[i] == 0 && boundRoleLiveState is not null
                    && boundRoleLiveState.Roles.TryGetValue(players[i].RoleId, out var role) && role.Hp == 0;

            // fight.c:1664-1691 checks deaths before the scan. ApplyEnemyDamage clears IDs
            // immediately, so preserve eligibility only for this pass, not the script or object.
            Span<bool> presentAtTurnStart = stackalloc bool[MaxEnemies];
            for (int i = 0; i < MaxEnemies; i++)
                presentAtTurnStart[i] = !opening && i < enemyCount && enemyObjectIds[i] != 0;
            for (int i = 0; i < enemyCount; i++)
            {
                if (!presentAtTurnStart[i] && (enemyObjectIds[i] == 0 || enemyHp[i] == 0)) continue;
                if (enemyTurnStartScripts[i] != 0)
                    enemyTurnStartScripts[i] = runEnemyScript(enemyTurnStartScripts[i], i);
                // Only battle.c's pre-battle pass stops early. In fight.c a later slot can overwrite the result.
                if (opening && (pendingScriptOutcome is not null || scriptBattleResult == 1000)) break;
            }
            for (int i = 0; i < players.Length; i++)
                if (deadAtTurnStart[i] && boundRoleLiveState is not null
                    && boundRoleLiveState.Roles.TryGetValue(players[i].RoleId, out var revived) && revived.Hp > 0)
                    playerHp[i] = revived.Hp;
            SettleScriptOutcome();
            if (Completion is not null) return;
        }
        if (Enumerable.Range(0, enemyCount).All(i => enemyHp[i] == 0)) { Finish(ClassicBattlePhase.Won); return; }
        if (playerHp.All(hp => hp == 0)) { Finish(ClassicBattlePhase.Lost); return; }
        Array.Clear(targets);
        Array.Clear(coopTargets);
        Array.Clear(skippedByCooperation);
        thisTurnCoop = false;
        Array.Clear(scriptActions);
        Array.Clear(magicSelections);
        Array.Clear(itemSelections);
        Array.Clear(fleeing);
        Array.Clear(defendingSelection);
        Array.Clear(defending);
        queue = [];
        Current = Current with { Phase = ClassicBattlePhase.Selecting };
        if (autoBattle || autoAttack) ApplyAutoBattleSelections();
        CommitRoundWhenComplete();
    }

    /// <summary>fight.c 768-817 (friend death) then 820-880 (dying): at most one script per post-action
    /// check, scanning the party in order. The dying branch stops the whole check once a member
    /// crossed the threshold with a responsive coverer, even when it carries no script.</summary>
    private bool DetectRoleHook(int enemySlot)
    {
        if (pendingRoleHook is not null) return true;
        for (int i = 0; i < players.Length; i++)
        {
            if (playerHp[i] >= previousPlayerHp[i] || playerHp[i] != 0) continue;
            int coverer = PartyIndexOfRole(players[i].CoveredByRoleId);
            if (coverer < 0 || playerHp[coverer] == 0 || Unresponsive(coverer)) continue;
            int friendDeathScript = readRoleHookScript is null ? players[coverer].FriendDeathScript
                : readRoleHookScript(players[coverer], ClassicBattleHookKind.FriendDeath);
            if (friendDeathScript != 0)
                return Hook(new(ClassicBattleHookKind.FriendDeath, coverer, players[coverer].RoleId, friendDeathScript));
        }
        for (int i = 0; i < players.Length; i++)
        {
            if (playerStatuses[i][StatusSleep] != 0 || playerStatuses[i][StatusConfused] != 0) continue;
            if (playerHp[i] == 0 || !IsPlayerDying(i) || previousPlayerHp[i] < players[i].MaxHp / 5) continue;
            int coverer = PartyIndexOfRole(players[i].CoveredByRoleId);
            if (coverer >= 0 && Unresponsive(coverer)) continue;
            // fight.c:850 plays the voice before checking whether the coverer can run the script.
            EmitBattleSfx(BattleSfxKind.PlayerDying, players[i].DyingSound, actorIndex: enemySlot, targetIndex: i);
            if (coverer < 0 || playerHp[coverer] == 0) continue;
            int dyingScript = readRoleHookScript is null ? players[i].DyingScript
                : readRoleHookScript(players[i], ClassicBattleHookKind.Dying);
            if (dyingScript != 0)
                return Hook(new(ClassicBattleHookKind.Dying, i, players[i].RoleId, dyingScript));
            return false; // fight.c 880: the crossing itself ends the check even without a script, without arming a hook.
        }
        return false;
    }

    private bool Hook(ClassicBattleRoleHook hook)
    {
        pendingScriptOutcome = null;
        pendingRoleHook = hook;
        Current = Current with { Phase = ClassicBattlePhase.RoleHook, PendingRoleHook = hook };
        return true;
    }

    /// <summary>Resumes the paused battle exactly at its saved queue position; the outcome checks the
    /// reference defers behind the role script run (g_Battle.BattleResult pause) settle here.</summary>
    public void AcknowledgeRoleHook()
    {
        if (Current.Phase != ClassicBattlePhase.RoleHook || pendingRoleHook is null)
            throw new InvalidOperationException("This battle has no pending role hook.");
        pendingRoleHook = null;
        Current = Current with { Phase = ClassicBattlePhase.Resolving, PendingRoleHook = null };
        SettleRoundOrFinish();
        Publish();
    }

    /// <summary>fight.c 4948-4967 responsiveness: asleep, paralyzed or confused members cannot cover.</summary>
    private bool Unresponsive(int partyIndex) => playerStatuses[partyIndex][StatusConfused] > 0
        || playerStatuses[partyIndex][StatusDisabled] > 0 || playerStatuses[partyIndex][StatusSleep] > 0;

    private int PartyIndexOfRole(int? roleId) => roleId is { } role
        ? Array.FindIndex(players, p => p.RoleId == role) : -1;

    private int? FighterSprite(int index, int roleId)
    {
        if (battleSpriteOverride[index] != 0) return battleSpriteOverride[index];
        if (boundRoleLiveState is not null && boundRoleLiveState.Roles.TryGetValue(roleId, out var role))
            return BattleEffectIndexResolver.ResolveEffectiveBattleSprite(roleId, role.BattleSprite, battleEquipment);
        return battleEquipment?.OverridesBattleSprite(roleId) == true ? battleEquipment.BattleSprite(roleId, 0) : null;
    }

    private byte? PortraitPoisonColor(IReadOnlyList<int> ids)
    {
        int highest = 0;
        byte color = 0xFF;
        foreach (int id in ids)
        {
            // uibattle.c: later equal-level slots win; equipment and persistent poisons do not tint.
            if (boundObjectTable?.GetPoison(id) is not { PoisonLevel: <= 3 } poison || poison.PoisonLevel < highest)
                continue;
            highest = poison.PoisonLevel;
            color = unchecked((byte)poison.Color);
        }
        return color == 0xFF ? null : color;
    }

    private void Publish() => Current = CaptureCombatView();

    internal ClassicBattleView CaptureCombatView() => Current with
        {
            PlayerHp = playerHp[0], EnemyHp = enemyHp[0], Counts = counts[0],
            Players = Array.AsReadOnly(players.Select((p, i) =>
            {
                int? selected = targets[i];
                var activePoisons = GetPlayerPoisonIds(i);
                return new ClassicBattlePlayerView(i, p.RoleId, playerHp[i], counts[i], selected == AllTargets ? null : selected)
                { MaxHp = p.MaxHp, Mp = playerMp[i], MaxMp = p.MaxMp,
                    Attack = EffectivePanel(p.Attack, boostAttack[i]), Defense = EffectivePanel(p.Defense, boostDefense[i]),
                    Dexterity = EffectivePanel(p.Dexterity, boostDexterity[i]), BoostAttack = boostAttack[i], BoostMagicPower = boostMagicPower[i],
                    BoostDefense = boostDefense[i], BoostDexterity = boostDexterity[i], BoostFlee = boostFlee[i],
                    CanAttackAll = canAttackAll[i], SelectedAttackAll = selected == AllTargets, IsDefending = defending[i],
                    BattleSpriteOverride = battleSpriteOverride[i], EffectiveBattleSprite = FighterSprite(i, p.RoleId),
                    CooperativeMagic = cooperativeMagic[i],
                    Statuses = playerStatuses[i].Any(s => s != 0)
                        ? (IReadOnlyList<int>)Array.AsReadOnly(playerStatuses[i].ToArray()) : Array.Empty<int>(),
                    PoisonIds = activePoisons, PoisonColor = PortraitPoisonColor(activePoisons) };
            }).ToArray()),
            Enemies = Array.AsReadOnly(Enumerable.Range(0, enemyCount).Select(i => new ClassicBattleEnemyView(i, enemies[i].Id, enemyHp[i])
            {
                IsEmpty = enemies[i].IsEmpty,
                ObjectId = enemyObjectIds[i],
                Statuses = enemyStatuses[i].Any(s => s != 0)
                    ? (IReadOnlyList<int>)Array.AsReadOnly(enemyStatuses[i].ToArray()) : Array.Empty<int>(),
                PoisonIds = enemyPoisons[i].Any(s => s.PoisonId != 0)
                    ? (IReadOnlyList<int>)Array.AsReadOnly(enemyPoisons[i].Where(s => s.PoisonId != 0).Select(s => s.PoisonId).ToArray()) : Array.Empty<int>(),
                MagicId = enemyMagicIds[i],
                MagicRate = enemyMagicRates[i],
                StealItem = enemyStealItems[i],
                StealItemCount = enemyStealCounts[i],
            }).ToArray()),
            ActionQueue = Array.AsReadOnly(queue.ToArray()),
            SelectingPlayerIndex = Current.Phase == ClassicBattlePhase.Selecting
                ? Enumerable.Range(0, players.Length).Where(NeedsSelection).Select(i => (int?)i).FirstOrDefault() : null,
            HidingTime = hidingTime,
            BlowOffset = blowOffset,
            AutoBattle = autoBattle || autoAttack,
            IsEnemyMoving = isEnemyMoving,
            MovingPlayerIndex = movingPlayerIndex,
            ScriptBattleResult = scriptBattleResult,
            LastSimulatedMagic = lastSimulatedMagic,
            LastCooperativeMagic = lastCooperativeMagic,
            LastStealResult = lastStealResult
        };

    /// <summary>One strike of the member's attack action: the single-target branch
    /// (fight.c 3624-3673) or the all-target branch (fight.c 3686-3735) by the committed selection.</summary>
    private void Strike(int partyIndex, bool secondStrike)
    {
        if (targets[partyIndex] == AllTargets) AttackAllEnemies(partyIndex, secondStrike);
        else AttackEnemy(partyIndex, secondStrike);
    }

    private void AttackEnemy(int partyIndex, bool secondStrike)
    {
        var player = players[partyIndex];
        int slot = targets[partyIndex]!.Value;
        // SelectAutoTargetFrom: fixed reference leaves iPrevEnemyTarget at its initial -1. The
        // dual loop keeps the validated slot even when the first strike leaves exactly zero HP.
        if (!secondStrike)
        {
            while (enemyHp[slot] == 0) slot = (slot + 1) % enemyCount;
            targets[partyIndex] = slot;
        }
        var enemy = enemies[slot];
        int defense = unchecked((ushort)(enemy.Defense + (enemy.Level + 6) * 4));
        short damage = BaseDamage(EffectivePanel(player.Attack, boostAttack[partyIndex]), defense);
        if (enemy.PhysicalResistance != 0) damage = (short)(damage / enemy.PhysicalResistance);
        damage = unchecked((short)(damage + random.NextInclusive(1, 2)));
        // Bravery keeps the roll in the stream but always takes the critical branch (fight.c:3633-3641).
        bool critical = random.NextInclusive(0, 5) == 0 || playerStatuses[partyIndex][StatusBravery] > 0;
        if (critical) damage = unchecked((short)(damage * 3));
        if (player.RoleId == 0 && random.NextInclusive(0, 11) == 0)
        {
            damage = unchecked((short)(damage * 2));
            critical = true;
        }
        damage = unchecked((short)(damage * random.NextInclusive(1f, 1.125f)));
        if (damage <= 0) damage = 1;
        EmitBattleSfx(
            critical ? BattleSfxKind.PlayerCritical : BattleSfxKind.PlayerAttack,
            critical ? player.CriticalSound : player.AttackSound,
            actorIndex: partyIndex,
            targetIndex: slot);
        EmitBattleSfx(BattleSfxKind.PlayerWeapon, player.WeaponSound, actorIndex: partyIndex, targetIndex: slot);
        // fight.c:3665 writes a WORD per strike; only :4419/:748 reads it as a SHORT.
        enemyHp[slot] = unchecked((ushort)(enemyHp[slot] - damage));
        if (!pendingSecondStrike && unchecked((short)enemyHp[slot]) <= 0)
            RetireDefeatedEnemy(slot, partyIndex);
        var record = new ClassicBattleAction(Current.Round, ClassicBattleSide.Player, enemy.Id, damage, critical, false)
        { ActorIndex = partyIndex, TargetIndex = slot, SecondStrike = secondStrike,
            DualAttack = playerStatuses[partyIndex][StatusDualAttack] > 0 };
        Current = Current with { LastAction = record, LastActionTargets = Array.AsReadOnly([record]) };
    }

    /// <summary>fight.c 3686-3735 (PAL_CLASSIC attack-all): one critical roll covers the whole
    /// strike (bravery keeps the draw in the stream); the hit order is {2,1,0,4,3}; each hit
    /// target takes the base damage (resistance-divided SHORT) scaled by the critical multiplier
    /// and divided by the running FLOAT division (1,2,4,8,16), then the WORD health subtracts
    /// the float with truncation. No additive, role-0 bonus or final-scale draw exists here.
    /// The hit set freezes at the action start: PostActionCheck (fight.c 735-765) clears KO'd
    /// enemies only after the whole action, so a dual attack's second strike still strikes
    /// first-strike kills, and empty or previously-killed slots neither draw nor advance division.</summary>
    private void AttackAllEnemies(int partyIndex, bool secondStrike)
    {
        var player = players[partyIndex];
        pendingAttackAllTargets ??= new int[] { 2, 1, 0, 4, 3 }
            .Where(slot => slot < enemyCount && !enemies[slot].IsEmpty && enemyHp[slot] > 0).ToArray();
        bool critical = random.NextInclusive(0, 5) == 0 || playerStatuses[partyIndex][StatusBravery] > 0;
        bool dualAttack = playerStatuses[partyIndex][StatusDualAttack] > 0;
        EmitBattleSfx(
            critical ? BattleSfxKind.PlayerCritical : BattleSfxKind.PlayerAttack,
            critical ? player.CriticalSound : player.AttackSound,
            actorIndex: partyIndex);
        EmitBattleSfx(BattleSfxKind.PlayerWeapon, player.WeaponSound, actorIndex: partyIndex);
        var records = new List<ClassicBattleAction>();
        int division = 1;
        foreach (int slot in pendingAttackAllTargets)
        {
            var enemy = enemies[slot];
            int defense = unchecked((ushort)(enemy.Defense + (enemy.Level + 6) * 4));
            short baseDamage = BaseDamage(EffectivePanel(player.Attack, boostAttack[partyIndex]), defense);
            if (enemy.PhysicalResistance != 0) baseDamage = (short)(baseDamage / enemy.PhysicalResistance);
            float strike = baseDamage;
            if (critical) strike *= 3;
            strike /= division;
            if (strike <= 0) strike = 1;
            int previousHp = enemyHp[slot];
            enemyHp[slot] = Math.Max(0, (int)(previousHp - strike));
            records.Add(new(Current.Round, ClassicBattleSide.Player, enemy.Id, previousHp - enemyHp[slot], critical, false)
            { ActorIndex = partyIndex, TargetIndex = slot, SecondStrike = secondStrike,
                AttackAll = true, DualAttack = dualAttack });
            division *= 2;
        }
        // fight.c:4419,741-757: retire once in formation order, not in strike order.
        if (!pendingSecondStrike)
            for (int slot = 0; slot < enemyCount; slot++)
                if (enemyHp[slot] == 0 && enemyObjectIds[slot] != 0 && pendingAttackAllTargets.Contains(slot))
                    RetireDefeatedEnemy(slot, partyIndex);
        Current = Current with { LastAction = records[^1], LastActionTargets = Array.AsReadOnly(records.ToArray()) };
    }

    /// <summary>fight.c 4119-4173: str = effective flee rate versus every living enemy's
    /// dex + (level+6)*4; the RandomLong(0, defense) draw is consumed even in a boss battle,
    /// which never escapes. A failed attempt spends the action and adds 2 to the flee track; a
    /// successful escape (never in a boss battle) ends the battle immediately.</summary>
    private void AttemptFlee(int partyIndex)
    {
        // fight.c 3597 + 4128-4137: def is a WORD accumulator — every dex and (level+6)*4 store
        // wraps at 65536 (the same WORD arithmetic as the attack defense sum below); only the
        // final (SHORT)def < 0 clamps to zero before the RandomLong(0, def) draw.
        int defense = 0;
        for (int i = 0; i < enemyCount; i++)
            if (enemyHp[i] > 0)
            {
                defense = unchecked((ushort)(defense + enemies[i].Dexterity));
                defense = unchecked((ushort)(defense + (enemies[i].Level + 6) * 4));
            }
        if ((short)defense < 0) defense = 0;
        int fleeRate = EffectivePanel(players[partyIndex].FleeRate, boostFlee[partyIndex]);
        int draw = random.NextInclusive(0, defense);
        bool escaped = fleeRate >= draw && !isBossBattle;
        if (!escaped)
            counts[partyIndex] = counts[partyIndex] with { Flee = unchecked((ushort)(counts[partyIndex].Flee + 2)) };
        Current = Current with { LastFleeAttempt = new(Current.Round, partyIndex, players[partyIndex].RoleId,
            fleeRate, defense, draw, escaped) };
        if (escaped)
        {
            EmitBattleSfx(BattleSfxKind.PlayerEscape, BattleSfxIds.Escape, actorIndex: partyIndex);
            // battle.c 1519-1527: PAL_BattlePlayerEscape sets kBattleResultFleed after the walk-off;
            // the battle main loop then breaks (battle.c 774) without running the remaining queue.
            Finish(ClassicBattlePhase.Escaped);
        }
    }

    /// <summary>fight.c:3753-3755: the attack and health counts grow once per attack action, not
    /// per strike. The defense/flee tracks are never touched here — only PAL_StartBattle
    /// (battle.c 1583) resets them — so the record is updated in place, not rebuilt.</summary>
    private void CompletePlayerAction(int partyIndex)
    {
        pendingAttackAllTargets = null;
        counts[partyIndex] = counts[partyIndex] with
        {
            Attack = unchecked((ushort)(counts[partyIndex].Attack + 1)),
            Health = unchecked((ushort)(counts[partyIndex].Health + random.NextInclusive(2, 3)))
        };
    }

    private void AttackPlayer(int enemySlot, int target)
    {
        var enemy = enemies[enemySlot];
        var player = players[target];
        // fight.c 4540, 4938, 5056-5074, 5139: even a zero item rate draws 1..10 on a hit.
        bool evaded = random.NextInclusive(0, 16) >= 10;
        // fight.c 4943-4973: a dying or disabled target under a successful defend roll is covered by
        // its rgwCoveredBy role when that party member fights beside it and is itself responsive.
        int? coverer = evaded && NeedsCover(target) ? ResponsiveCoverer(player.CoveredByRoleId) : null;
        // fight.c 4975-4985: an unresponsive target (confused/asleep/paralyzed) with no coverer cannot evade.
        if (coverer is null && Unresponsive(target)) evaded = false;
        int damage = 0;
        int rawDamage = 0;
        int itemRateRoll = 0;
        if (!evaded)
        {
            int strength = Math.Max(0, enemy.Attack + (enemy.Level + 6) * 6);
            int defense = EffectivePanel(player.Defense, boostDefense[target]);
            // fight.c 4924-4927: a defending target's defense doubles before the damage formula.
            if (defending[target]) defense = unchecked((ushort)(defense * 2));
            short hit = BaseDamage(unchecked((ushort)(strength + random.NextInclusive(0, 2))), defense);
            hit = (short)(hit / 2);
            hit = unchecked((short)(hit + random.NextInclusive(0, 1)));
            // fight.c 5086-5090: protect halves the enemy strike before the HP clamp.
            if (playerStatuses[target][StatusProtect] > 0) hit = (short)(hit / 2);
            rawDamage = Math.Max(1, (int)hit);
            damage = Math.Max(1, Math.Min(playerHp[target], hit));
            itemRateRoll = random.NextInclusive(1, 10);
        }
        LastEnemyStrikeRawDamage = rawDamage;
        EmitBattleSfx(BattleSfxKind.EnemyAttack, enemy.AttackSound, actorIndex: enemySlot, targetIndex: target);
        EmitBattleSfx(BattleSfxKind.EnemyAction, enemy.ActionSound, actorIndex: enemySlot, targetIndex: target);
        if (coverer is int coverIdx)
            EmitBattleSfx(BattleSfxKind.PlayerCover, players[coverIdx].CoverSound, actorIndex: coverIdx, targetIndex: target);
        else if (evaded)
            EmitBattleSfx(BattleSfxKind.PlayerAutoDefend, player.CoverSound, actorIndex: target, targetIndex: enemySlot);
        else
            EmitBattleSfx(BattleSfxKind.EnemyCall, enemy.CallSound, actorIndex: enemySlot, targetIndex: target);

        playerHp[target] -= damage;
        if (damage > 0 && playerHp[target] == 0)
            EmitBattleSfx(BattleSfxKind.PlayerDeath, player.DeathSound, actorIndex: enemySlot, targetIndex: target);
        // fight.c 5139-5146: on a landed (non-covered, non-autoDefend) strike, roll wAttackEquivItemRate
        // against 1..10 and check player poison resistance against 1..100 before running item.wScriptOnUse.
        if (!evaded && enemy.AttackEquivItem != 0 && enemy.AttackEquivItemRate >= itemRateRoll)
        {
            int poisonRoll = random.NextInclusive(1, 100);
            if (EffectivePoisonResistance(target) < poisonRoll)
                ExecuteEnemyAttackEquivItem(enemy.AttackEquivItem, target);
        }
        // A covered strike is not an evade: the coverer intercepted it (fight.c:4959-4973 keeps
        // the target's frame; only a plain defend roll shows the evade frame).
        var record = new ClassicBattleAction(Current.Round, ClassicBattleSide.Enemy, player.RoleId, damage, false, evaded && coverer is null)
        { ActorIndex = enemySlot, TargetIndex = target, CovererPartyIndex = coverer };
        Current = Current with { LastAction = record, LastActionTargets = Array.AsReadOnly([record]) };
    }

    /// <summary>fight.c 4943-4947: a dying target or one held by confused/paralyzed/sleep needs cover.</summary>
    private bool NeedsCover(int partyIndex) =>
        playerHp[partyIndex] < Math.Min(100, players[partyIndex].MaxHp / 5)
        || playerStatuses[partyIndex][StatusConfused] > 0 || playerStatuses[partyIndex][StatusDisabled] > 0
        || playerStatuses[partyIndex][StatusSleep] > 0;

    /// <summary>fight.c 4948-4967: the coverer must be in this party and itself able to respond.</summary>
    private int? ResponsiveCoverer(int? coveredByRoleId)
    {
        if (coveredByRoleId is not { } role) return null;
        for (int i = 0; i < players.Length; i++)
        {
            if (players[i].RoleId != role) continue;
            return playerHp[i] < Math.Min(100, players[i].MaxHp / 5)
                || playerStatuses[i][StatusConfused] > 0 || playerStatuses[i][StatusDisabled] > 0
                || playerStatuses[i][StatusSleep] > 0 ? null : i;
        }
        return null;
    }

    private static short BaseDamage(int attack, int defense) => attack > defense
        ? unchecked((short)(attack * 2 - defense * 1.6 + .5))
        : attack > defense * .6 ? unchecked((short)(attack - defense * .6 + .5)) : (short)0;

    /// <summary>global.c 1736-1886: the effective panel is the base plus every effect register (WORD sum).</summary>
    private static int EffectivePanel(int panel, int boost) => unchecked((ushort)(panel + boost));

    private int EffectivePoisonResistance(int partyIndex) => battleEquipment?.EffectivePoisonResistance(
        basePlayers[partyIndex].RoleId, basePlayers[partyIndex].PoisonResistance) ?? players[partyIndex].PoisonResistance;

    /// <summary>PAL_PlayerCanAttackAll (global.c 2048-2080): any non-zero equipment rgwAttackAll
    /// register over the seven effect registers grants the all-target attack.</summary>
    private static bool EquipmentGrantsAttackAll(int roleId, BattleEquipmentState? equipment)
    {
        if (equipment is null) return false;
        for (int register = 0; register < BattleEquipmentState.RegisterCount; register++)
            if (equipment.AttackAllWord(roleId, register) is int word && word != 0) return true;
        return false;
    }

    /// <summary>PAL_GetPlayerCooperativeMagic (global.c): returns equipment rgwCooperativeMagic override if non-zero, else base CooperativeMagic.</summary>
    private static int ResolveCooperativeMagic(ClassicBattlePlayer player, BattleEquipmentState? equipment)
    {
        int magic = player.CooperativeMagic;
        if (equipment is not null)
        {
            for (int register = 0; register < BattleEquipmentState.RegisterCount; register++)
            {
                if (equipment.CooperativeMagicWord(player.RoleId, register) is int word && word != 0)
                    magic = word;
            }
        }
        return magic;
    }

    /// <summary>Applies an in-battle HP heal/delta to a living party member (clamped to 0..MaxHp).</summary>
    public void HealPlayer(int partyIndex, int delta)
    {
        if (partyIndex < 0 || partyIndex >= players.Length) throw new ArgumentOutOfRangeException(nameof(partyIndex));
        HealRoleHookHp(partyIndex, delta);
    }

    /// <summary>Updates a party member's in-battle MP (used by role-hook MP changes in ClassicBattleLifecycleSession).</summary>
    internal void SetRoleHookMp(int partyIndex, int mp)
    {
        playerMp[partyIndex] = mp;
        Publish();
    }

    /// <summary>script.c 0x001B/0x001C via PAL_IncreaseHPMP (global.c:1254): only alive players change,
    /// the WORD sum wraps first and then clamps below zero to zero and above the maximum.</summary>
    internal void HealRoleHookHp(int partyIndex, int delta)
    {
        // PAL_IncreaseHPMP only changes alive players (global.c:1272).
        if (playerHp[partyIndex] > 0)
        {
            int hp = unchecked((ushort)(playerHp[partyIndex] + delta));
            if ((short)hp < 0) hp = 0;
            playerHp[partyIndex] = Math.Min(hp, players[partyIndex].MaxHp);
        }
        Publish();
    }

    /// <summary>script.c 0x0030: extra[field][role] = base panel field * percent / 100, overwriting the
    /// register. The percent scales the BASE PLAYERROLES words, never the equipment-effective panel.</summary>
    internal void BoostRoleHookStat(int partyIndex, int statField, int percent)
    {
        var player = basePlayers[partyIndex];
        int value = unchecked((ushort)(statField switch
        {
            17 => player.Attack * percent / 100,
            18 => player.MagicPower * percent / 100,
            19 => player.Defense * percent / 100,
            20 => player.Dexterity * percent / 100,
            21 => player.FleeRate * percent / 100,
            22 => player.PoisonResistance * percent / 100,
            _ => throw new InvalidDataException($"Temporary stat boost field {statField} is not a supported panel word.")
        }));
        switch (statField)
        {
            case 17: boostAttack[partyIndex] = value; break;
            case 18: boostMagicPower[partyIndex] = value; break;
            case 19: boostDefense[partyIndex] = value; break;
            case 20: boostDexterity[partyIndex] = value; break;
            case 21: boostFlee[partyIndex] = value; break;
            case 22:
                if (battleEquipment is not null)
                    battleEquipment.SetEffectRegisterField(player.RoleId, BattleEquipmentState.SlotCount, 22, value);
                else
                    players[partyIndex] = players[partyIndex] with { PoisonResistance = Math.Min(100, EffectivePanel(player.PoisonResistance, value)) };
                break;
        }
        Publish();
    }

    internal static void Validate(ClassicBattleDefinition definition) => Validate(definition, null, false);

    internal static void Validate(ClassicBattleDefinition definition, BattleEquipmentState? equipment, bool enableCombatScripts = false,
        IReadOnlySet<int>? boundEquipmentBattleSpriteIds = null)
    {
        if (definition.Players is not { Count: >= 1 and <= 3 } || definition.Enemies is not { Count: >= 1 and <= 5 }
            || definition.Players.Any(p => p is null) || definition.Enemies.Any(e => e is null)
            || definition.Players.Select(p => p.RoleId).Distinct().Count() != definition.Players.Count
            || !definition.Enemies.Any(e => !e.IsEmpty))
            throw new InvalidDataException("Classic combat requires one to three living players with distinct roles and one to five enemy slots with at least one non-empty enemy.");
        foreach (var p in definition.Players) ValidatePlayer(p, equipment, enableCombatScripts, boundEquipmentBattleSpriteIds);
        foreach (var e in definition.Enemies) ValidateEnemy(e, enableCombatScripts);
    }

    private static void ValidatePlayer(ClassicBattlePlayer p, BattleEquipmentState? equipment, bool enableCombatScripts = false,
        IReadOnlySet<int>? boundEquipmentBattleSpriteIds = null)
    {
        // Scripted players may enter with independent current and maximum WORDs.
        if (p.RoleId is < 0 or > 5 || p.Hp is < 1 or > 65535 || p.MaxHp is < 1 or > 65535
            || (!enableCombatScripts && (p.Hp > 32767 || p.Hp > p.MaxHp))
            || !Word(p.Attack) || !Word(p.Defense) || !Word(p.Dexterity) || !Word(p.MagicPower) || !Word(p.FleeRate))
            throw new InvalidDataException("Classic combat has invalid or unsupported player numeric data.");
        // A declared closure carries the formal equipment semantics; without one, zero equipment is
        // still the only supported domain. A replacement sprite also requires its exact effective
        // ID to be bound by the presentation host; unbound replacements fail before side effects.
        bool equipmentAgrees = equipment is not { Declared: true }
            ? Zero(p.Equipment, 6)
            : p.Equipment is { Count: 6 } && p.Equipment.SequenceEqual(equipment.Equipment(p.RoleId))
                && (!equipment.OverridesBattleSprite(p.RoleId)
                    || boundEquipmentBattleSpriteIds?.Contains(equipment.BattleSprite(p.RoleId, 0)) == true);
        bool statusesValid = enableCombatScripts
            ? (p.Statuses is not null && (p.Statuses.Count == 0 || p.Statuses.Count == BattleEquipmentState.StatusCount) && p.Statuses.All(Word))
            : Zero(p.Statuses, 9);
        bool poisonsValid = enableCombatScripts
            ? (p.Poisons is not null && p.Poisons.Count <= MaxPlayerPoisons && p.Poisons.All(Word))
            : Zero(p.Poisons);
        // Role hook scripts (fight.c 768-880) are the formal execution of non-zero DyingScript and
        // FriendDeathScript addresses; they pause the battle as a pending role hook.
        // The authored attack-all word and non-zero equipment rgwAttackAll registers are the
        // supported capability sources (PAL_PlayerCanAttackAll global.c 2048-2080 + the authored
        // battle word); cooperativeMagic equipment words stay unopened.
        if (!equipmentAgrees || !statusesValid || !poisonsValid
            || p.DyingScript is < 0 or > 65535 || p.FriendDeathScript is < 0 or > 65535
            || p.CoveredByRoleId is < 0 or > 5 || !Word(p.CooperativeMagic))
            throw new InvalidDataException("Classic combat does not yet support statuses, poisons or an equipment battle-sprite override (unbound); equipment requires its declared closure and cover must name a role 0..5.");
    }

    private static void ValidateEnemy(ClassicBattleEnemy e, bool enableCombatScripts = false)
    {
        // battle.c:1617-1717: a zero source row keeps wObjectID 0 as a real runtime slot; it never
        // reads the enemy table, so an empty slot admits exactly the canonical all-zero spelling.
        if (e.IsEmpty)
        {
            if (e.Id != 0 || e.ObjectId != 0 || e.Level != 0 || e.Hp != 0 || e.MaxHealth != 0 || e.Attack != 0 || e.Defense != 0 || e.Dexterity != 0
                || e.PhysicalResistance != 0 || !Zero(e.Statuses, 9) || !Zero(e.Poisons)
                || e.TurnStartScript != 0 || e.ReadyScript != 0 || e.BattleEndScript != 0 || e.MagicId != 0
                || e.DualMove != 0 || e.AttackEquivItem != 0 || e.AttackEquivItemRate != 0
                || e.Experience != 0 || e.Cash != 0)
                throw new InvalidDataException("An empty enemy slot must be canonical: id 0, objectId 0, hp 0, maxHealth 0 and all-zero abilities, hooks and rewards.");
            return;
        }
        if (e.Id is < 1 or > 65535 || e.ObjectId is < 1 or > 65535 || !Word(e.Level) || e.Hp is < 1 or > 32767
            || e.MaxHealth is < 1 or > 65535 || e.Hp > e.MaxHealth
            || !SignedWord(e.Attack) || !SignedWord(e.Defense) || !SignedWord(e.Dexterity)
            || !SignedWord(e.MagicStrength) || !Word(e.PhysicalResistance) || !Word(e.MagicId) || !Word(e.MagicRate))
            throw new InvalidDataException("Classic combat has invalid or unsupported numeric data (current HP must be 1..32767 and <= MaxHealth, ObjectId must be 1..65535).");
        if (!enableCombatScripts && (!Zero(e.Statuses, 9) || !Zero(e.Poisons) || e.TurnStartScript != 0 || e.ReadyScript != 0
            || e.DualMove != 0 || e.AttackEquivItem != 0 || e.AttackEquivItemRate != 0))
            throw new InvalidDataException("Classic combat does not yet support equipment, statuses, poisons, hooks, cover, attack-all, dual moves or equivalent items.");
        // BattleEndScript is not consumed by combat: the lifecycle settles it as a post-victory
        // script step, so its gate lives in ClassicBattleLifecycleSession, not here.
    }

    private static bool Word(int value) => value is >= 0 and <= 65535;
    private static bool SignedWord(int value) => value is >= -32768 and <= 32767;
    private static bool Zero(IReadOnlyList<int>? values, int? width = null) => values is not null
        && (width is null || values.Count == 0 || values.Count == width) && values.All(value => value == 0);

    private void Finish(ClassicBattlePhase outcome)
    {
        // fight.c:810-815,873-878 restores OnGoing on return from either role hook.
        // Keep the raw script word, but let the receipt check survivors before settling.
        if (pendingRoleHook is not null) return;
        if (outcome == ClassicBattlePhase.Won && Enumerable.Range(0, enemyCount).All(i => enemyHp[i] == 0))
            EmitBattleSfx(BattleSfxKind.EnemiesCleared, BattleSfxIds.EnemiesCleared);
        Current = Current with { Phase = outcome };
        Completion = new(this);
        BattleLog.ClassicBattleCompleted(_logger, outcome, Current.Round, experienceGained, cashGained);
    }

    /// <summary>Created only by a finished session. Consumers must also match the active session's exact receipt.</summary>
    public sealed class CompletionReceipt
    {
        public ClassicBattlePhase Outcome { get; }
        internal CompletionReceipt(ClassicBattleSession session) => Outcome = session.Current.Phase;
    }
}
