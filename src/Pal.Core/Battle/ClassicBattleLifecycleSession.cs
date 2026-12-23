using System.Collections.ObjectModel;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pal.Core.Audio;
using Pal.Core.State;

namespace Pal.Core.Battle;

/// <summary>PAL_StartBattle's battle lifecycle around the single classic combat owner, including
/// the formal PAL_BattleWon victory settlement (growth, magic learning and recovery).</summary>
public sealed class ClassicBattleLifecycleSession
{
    private const int MaxLevels = 99;
    private static readonly string[] HiddenNames = ["health", "magic", "attack", "magicPower", "defense", "dexterity", "flee"];
    private readonly ILogger<ClassicBattleLifecycleSession> _logger;
    private readonly Dictionary<int, BattleRoleState> roles;
    private readonly IReadOnlyDictionary<int, ClassicBattleGrowthData> growth;
    private readonly IBattleRandom random;
    private readonly CashLiveState? cashLiveState;
    private readonly BattleEquipmentState? equipment;
    private readonly bool combatScriptsEnabled;
    private ClassicBattleEndScript[] battleEndScripts;
    private bool useCurrentEnemyEndScripts;
    private readonly bool isBossBattle;
    private readonly List<BattleSfxEvent> lifecycleSfxEvents = new();
    private AudioStateMachine? attachedAudio;
    private int battleEndScriptIndex = -1;
    private ClassicBattleSession? activeCombat;
    private int lastEnemyStrikeRawDamage;
    internal ClassicBattleSession? ActiveCombat => activeCombat;
    private int experienceGranted, cashGranted;
    public ClassicBattleLifecycleView Current { get; private set; }
    public CompletionReceipt? Completion { get; private set; }
    /// <summary>The enemy post-victory script awaiting host execution (battle.c 1334-1337); non-null
    /// only between the growth settlement and the automatic recovery of a Won outcome.</summary>
    public ClassicBattleEndScript? PendingBattleEndScript =>
        battleEndScriptIndex >= 0 && battleEndScriptIndex < battleEndScripts.Length ? battleEndScripts[battleEndScriptIndex] : null;
    /// <summary>The victory settlement facts once growth has settled; null before a Won settlement.</summary>
    public ClassicBattleVictorySettlement? VictorySettlement { get; private set; }
    internal void UseSetupObjectScriptEntries()
    {
        useCurrentEnemyEndScripts = true;
        activeCombat?.UseSetupObjectScriptEntries();
    }

    public ClassicBattleLifecycleSession(BattleRoleSnapshot role, ClassicBattlePlayer player, ClassicBattleEnemy enemy,
        ClassicBattleGrowthData growth, IBattleRandom random, BattleEquipmentState? equipment = null,
        ILoggerFactory? loggerFactory = null)
        : this([role], [player], [enemy], new Dictionary<int, ClassicBattleGrowthData> { [role.RoleId] = growth }, random, equipment, loggerFactory: loggerFactory) { }

    public ClassicBattleLifecycleSession(IReadOnlyList<BattleRoleSnapshot> roles, IReadOnlyList<ClassicBattlePlayer> players,
        IReadOnlyList<ClassicBattleEnemy> enemies, IReadOnlyDictionary<int, ClassicBattleGrowthData> growth, IBattleRandom random,
        BattleEquipmentState? equipment = null, bool runEnemyBattleEndScripts = false, bool isBossBattle = false,
        ILoggerFactory? loggerFactory = null)
        : this(roles, players, enemies, growth, random, equipment, runEnemyBattleEndScripts, isBossBattle, null, loggerFactory: loggerFactory) { }

    /// <summary>Creates a battle lifecycle session with M8-9 combat-script support enabled
    /// (enemy TurnStartScript/ReadyScript via <paramref name="runEnemyScript"/> and player
    /// magic/item/throw script actions via <see cref="SelectScriptAction"/>).</summary>
    public static ClassicBattleLifecycleSession CreateWithCombatScripts(
        IReadOnlyList<BattleRoleSnapshot> roles,
        IReadOnlyList<ClassicBattlePlayer> players,
        IReadOnlyList<ClassicBattleEnemy> enemies,
        IReadOnlyDictionary<int, ClassicBattleGrowthData> growth,
        IBattleRandom random,
        BattleEquipmentState? equipment = null,
        bool runEnemyBattleEndScripts = false,
        bool isBossBattle = false,
        Func<ClassicBattleSession, int, int, int>? runEnemyScript = null,
        CashLiveState? cashLiveState = null,
        ILoggerFactory? loggerFactory = null)
    {
        var session = new ClassicBattleLifecycleSession(roles, players, enemies, growth, random, equipment,
            runEnemyBattleEndScripts, isBossBattle, readRoleHookScript: null, cashLiveState: cashLiveState,
            enableCombatScripts: true, runEnemyScript: runEnemyScript, loggerFactory: loggerFactory);
        session.RunOpeningScripts();
        return session;
    }

    internal bool RunOpeningScripts()
    {
        if (activeCombat?.RunOpeningScripts() != true) return false;
        SyncPartyFromCombat();
        SettleCombatCompletion();
        return true;
    }

    internal ClassicBattleLifecycleSession(IReadOnlyList<BattleRoleSnapshot> roles, IReadOnlyList<ClassicBattlePlayer> players,
        IReadOnlyList<ClassicBattleEnemy> enemies, IReadOnlyDictionary<int, ClassicBattleGrowthData> growth, IBattleRandom random,
        BattleEquipmentState? equipment, bool runEnemyBattleEndScripts, bool isBossBattle,
        Func<ClassicBattlePlayer, ClassicBattleHookKind, int>? readRoleHookScript, CashLiveState? cashLiveState = null,
        bool enableCombatScripts = false, Func<ClassicBattleSession, int, int, int>? runEnemyScript = null,
        IReadOnlySet<int>? boundEquipmentBattleSpriteIds = null, ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(random);
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<ClassicBattleLifecycleSession>();
        Validate(roles, players, enemies, growth, equipment, enableCombatScripts, boundEquipmentBattleSpriteIds);
        // A declared battle-end script is only executable through its capable host (the trigger
        // battle executor that preflighted the closure); direct construction still rejects it.
        battleEndScripts = enemies.Select((enemy, slot) => (enemy, slot)).Where(x => x.enemy.BattleEndScript != 0)
            .Select(x => new ClassicBattleEndScript(x.slot, x.enemy.Id, x.enemy.BattleEndScript)).ToArray();
        if (battleEndScripts.Length > 0 && !runEnemyBattleEndScripts)
            throw new InvalidDataException("Classic combat requires the capable script executor to run a declared enemy battle-end script.");
        var byId = roles.ToDictionary(x => x.RoleId);
        ClassicBattleSession? combat = null;
        Func<int, int, int>? boundEnemyScript = runEnemyScript is null ? null : (addr, slot) => runEnemyScript(combat!, addr, slot);
        combat = new ClassicBattleSession(new(players.Select(x => x with { Hp = Math.Max(1, byId[x.RoleId].Hp) }).ToArray(), enemies),
            random, equipment, isBossBattle, readRoleHookScript, enableCombatScripts, boundEnemyScript,
            boundEquipmentBattleSpriteIds, loggerFactory);
        this.roles = byId.ToDictionary(x => x.Key, x => new BattleRoleState(x.Value));
        this.growth = growth.ToDictionary(x => x.Key, x => new ClassicBattleGrowthData(
            Array.AsReadOnly(x.Value.LevelUpExperience.ToArray()), Array.AsReadOnly(x.Value.LevelUpMagics.ToArray())));
        this.random = random;
        this.cashLiveState = cashLiveState;
        this.equipment = equipment;
        combatScriptsEnabled = enableCombatScripts;
        this.isBossBattle = isBossBattle;
        foreach (var role in this.roles.Values)
        {
            // PAL_StartBattle's entry loop (battle.c 1568-1583): every zero-HP party member
            // revives at exactly 1 HP and loses its puppet status at the actual battle start,
            // where the whole party's hidden action counts also reset; validation and preflight
            // never produce these side effects.
            if (role.Hp == 0)
            {
                role.Hp = 1;
                role.Statuses[BattleEquipmentState.PuppetStatusIndex] = 0;
            }
            if (equipment is { Declared: true })
            {
                // PAL_UpdateEquipments re-runs the equip scripts (global.c:1352): the persistent good
                // statuses re-enter the role state by the max rule, so neither a repeated battle nor
                // a fresh session ever stacks an old effect on top of the declared closure.
                IReadOnlyList<int> overlay = equipment.ApplyStatuses(role.RoleId, role.Statuses);
                for (int status = 0; status < role.Statuses.Length; status++) role.Statuses[status] = overlay[status];
            }
            foreach (BattleExperienceState xp in role.HiddenExperience.Values) xp.Count = 0;
        }
        activeCombat = combat;
        Current = View(combat.Current);
        BattleLog.BattleLifecycleStarted(_logger, players.Count, enemies.Count, isBossBattle, enableCombatScripts);
    }

    /// <summary>Attaches an <see cref="AudioStateMachine"/> to receive battle BGM transitions and SFX events.</summary>
    public void AttachAudio(AudioStateMachine audio, bool startBattleMusic = true)
    {
        ArgumentNullException.ThrowIfNull(audio);
        attachedAudio = audio;
        activeCombat?.AttachAudio(audio);
        if (startBattleMusic)
            audio.EnterBattle();
    }

    /// <summary>Notifies the attached audio state machine that the battle scene has exited (battle.c:1849).</summary>
    public void NotifyBattleExited() => attachedAudio?.ExitBattle();

    internal int LastEnemyStrikeRawDamage => activeCombat?.LastEnemyStrikeRawDamage ?? lastEnemyStrikeRawDamage;

    /// <summary>Drains all queued combat and lifecycle SFX events in FIFO order.</summary>
    public IReadOnlyList<BattleSfxEvent> DrainSfxEvents()
    {
        var combined = new List<BattleSfxEvent>();
        if (activeCombat is not null)
            combined.AddRange(activeCombat.DrainSfxEvents());
        if (lifecycleSfxEvents.Count > 0)
        {
            combined.AddRange(lifecycleSfxEvents);
            lifecycleSfxEvents.Clear();
        }
        return combined;
    }

    public void SelectAttack(int partyIndex, int enemySlot)
    {
        if (activeCombat is null) throw new InvalidOperationException("This battle lifecycle has finished.");
        activeCombat.SelectAttack(partyIndex, enemySlot);
        Current = View(activeCombat.Current);
    }

    public BattleCommandCatalog QueryCommands(int partyIndex) =>
        activeCombat?.QueryCommands(partyIndex) ?? BattleCommandCatalog.Empty;

    public void SelectPlayerCommand(BattleCommand command)
    {
        if (activeCombat is null) throw new InvalidOperationException("This battle lifecycle has finished.");
        activeCombat.SelectPlayerCommand(command);
        Current = View(activeCombat.Current);
    }

    public void SelectAttack(int targetId)
    {
        if (activeCombat is null) throw new InvalidOperationException("This battle lifecycle has finished.");
        activeCombat.SelectAttack(targetId);
        Current = View(activeCombat.Current);
    }

    /// <summary>The all-target attack selection forwarded to the active combat owner (reference
    /// sTarget -1; the classic Attack confirm commits it without a target menu, uibattle.c 1611-1617).</summary>
    public void SelectAttackAll(int partyIndex)
    {
        if (activeCombat is null) throw new InvalidOperationException("This battle lifecycle has finished.");
        activeCombat.SelectAttackAll(partyIndex);
        Current = View(activeCombat.Current);
    }

    /// <summary>The whole-party flee attempt (fight.c 4119-4173): a boss battle always fails but
    /// still consumes its draw; a normal battle ends Escaped on success, settling with the common
    /// cleanup only — no victory rewards, growth or enemy post-victory scripts (battle.c 1804-1830).</summary>
    public void SelectFlee(int partyIndex)
    {
        if (activeCombat is null) throw new InvalidOperationException("This battle lifecycle has finished.");
        activeCombat.SelectFlee(partyIndex);
        Current = View(activeCombat.Current);
    }

    /// <summary>uibattle.c 1166-1171 (PAL_CLASSIC kKeyDefend in the main move menu): the defend
    /// commit forwarded to the active combat owner; no target menu exists for it.</summary>
    public void SelectDefend(int partyIndex)
    {
        if (activeCombat is null) throw new InvalidOperationException("This battle lifecycle has finished.");
        activeCombat.SelectDefend(partyIndex);
        Current = View(activeCombat.Current);
    }

    /// <summary>Commits a combat-script player action (magic, item use, or throw) through the active combat owner.</summary>
    public void SelectScriptAction(int partyIndex, int targetSlot, Action<ClassicBattleSession, int, int> executeAction,
        bool isMagic = false, bool isOffensiveMagic = true)
    {
        if (activeCombat is null) throw new InvalidOperationException("This battle lifecycle has finished.");
        activeCombat.SelectScriptAction(partyIndex, targetSlot, executeAction, isMagic, isOffensiveMagic);
        Current = View(activeCombat.Current);
    }

    /// <summary>Commits a cooperative magic action (合体技, fight.c:3856-4050) through the active combat owner.</summary>
    public void SelectCooperativeMagic(int partyIndex, int targetSlot = -1)
    {
        if (activeCombat is null) throw new InvalidOperationException("This battle lifecycle has finished.");
        activeCombat.SelectCooperativeMagic(partyIndex, targetSlot);
        Current = View(activeCombat.Current);
    }

    /// <summary>First-class player Magic command forwarded to the active combat owner.</summary>
    public void SelectMagic(int partyIndex, int magicObjectId, int targetSlot = -1)
    {
        if (activeCombat is null) throw new InvalidOperationException("This battle lifecycle has finished.");
        activeCombat.SelectMagic(partyIndex, magicObjectId, targetSlot);
        Current = View(activeCombat.Current);
    }

    /// <summary>First-class player Item (use/throw) command forwarded to the active combat owner.</summary>
    public void SelectItem(int partyIndex, int itemObjectId, int targetSlot = -1, bool isThrow = false)
    {
        if (activeCombat is null) throw new InvalidOperationException("This battle lifecycle has finished.");
        activeCombat.SelectItem(partyIndex, itemObjectId, targetSlot, isThrow);
        Current = View(activeCombat.Current);
    }

    internal void EnableStoryAutoBattle()
    {
        if (activeCombat is null) return;
        activeCombat.EnableAutoBattle();
        Current = View(activeCombat.Current);
    }

    /// <summary>Enables player auto-attack for all remaining selectable members.</summary>
    public void SelectAutoBattle()
    {
        if (activeCombat is null) throw new InvalidOperationException("This battle lifecycle has finished.");
        activeCombat.SelectAutoBattle();
        Current = View(activeCombat.Current);
    }

    /// <summary>Disables player auto-attack without overriding story auto-battle.</summary>
    public void DisableAutoBattle()
    {
        if (activeCombat is null) return;
        activeCombat.DisableAutoBattle();
        Current = View(activeCombat.Current);
    }

    /// <summary>True when the party member is alive, responsive, and not silenced.</summary>
    public bool CanCastMagic(int partyIndex) => activeCombat?.CanCastMagic(partyIndex) ?? false;

    /// <summary>True when the party member can initiate cooperative magic with at least one healthy partner.</summary>
    public bool CanCooperate(int partyIndex) => activeCombat?.CanCooperate(partyIndex) ?? false;

    /// <summary>Enumerates side-effect-free direct-intent options for <paramref name="partyIndex"/>.</summary>
    public BattleDirectIntentCatalog QueryDirectIntent(int partyIndex) =>
        activeCombat?.QueryDirectIntent(partyIndex) ?? BattleDirectIntentCatalog.Empty;

    /// <summary>Binds optional runtime inventory, trigger script runner, object-script writeback, and live role state.</summary>
    public void BindCommandContext(
        InventoryLiveState? inventory = null,
        Func<int, int, (int NextEntry, bool Success)>? runTriggerScript = null,
        Action<int, int, int>? writeObjectScriptSlot = null,
        IReadOnlyDictionary<(int ObjectId, int SlotIndex), int>? objectScriptOverrides = null,
        RoleLiveState? roleLiveState = null)
    {
        activeCombat?.BindCommandContext(inventory, runTriggerScript, writeObjectScriptSlot, objectScriptOverrides, roleLiveState);
    }

    /// <summary>Binds optional magic lookup tables used by cooperative magic, enemy magic, and visual projection.</summary>
    public void BindMagicContext(
        RuntimeObjectUnionTable? objectTable,
        BattleMagicTable? magicTable,
        IReadOnlyList<int>? battlefieldMagicEffects = null)
    {
        activeCombat?.BindMagicContext(objectTable, magicTable, battlefieldMagicEffects);
    }

    /// <summary>Binds optional party poison state and round-end poison script runners to the active combat session.</summary>
    public void BindPoisonContext(
        PartyPoisonState? partyPoisons = null,
        Func<int, int, int>? runPlayerPoisonScript = null,
        Func<int, int, int>? runEnemyPoisonScript = null)
    {
        activeCombat?.BindPoisonContext(partyPoisons, runPlayerPoisonScript, runEnemyPoisonScript);
    }

    /// <summary>Projects full MAGIC visual metadata using the combat session's bound tables (or null when unbound).</summary>
    public BattleMagicVisualSpec? ProjectBoundMagicVisual(int magicObjectId) =>
        activeCombat?.ProjectBoundMagicVisual(magicObjectId);

    /// <summary>uibattle.c 1225-1252 (PAL_CLASSIC kKeyMenu): the classic cancel revert through
    /// the lifecycle's active combat owner; the published view follows the reopened member.</summary>
    public bool CancelSelection()
    {
        if (activeCombat is null) throw new InvalidOperationException("This battle lifecycle has finished.");
        bool reopened = activeCombat.CancelSelection();
        Current = View(activeCombat.Current);
        return reopened;
    }

    public bool ResolveNextAction()
    {
        if (activeCombat is null || !activeCombat.ResolveNextAction()) return false;
        SyncPartyFromCombat();
        SettleCombatCompletion();
        return true;
    }

    internal bool HasPendingNextRound => activeCombat?.HasPendingNextRound == true;
    internal void EnableRoundBoundaryCheckpoints() => activeCombat!.EnableRoundBoundaryCheckpoints();
    internal void ContinueNextRound()
    {
        if (activeCombat is null) throw new InvalidOperationException("This battle lifecycle has finished.");
        activeCombat.ContinueNextRound();
        SyncPartyFromCombat();
        SettleCombatCompletion();
    }

    /// <summary>Resumes the battle after its role hook completed (the script executor acknowledges the
    /// paused battle). Outcome settlement follows the same rules as a regular action resolution.</summary>
    public void AcknowledgeRoleHook()
    {
        if (activeCombat is null) throw new InvalidOperationException("This battle lifecycle has finished.");
        activeCombat.AcknowledgeRoleHook();
        SyncPartyFromCombat();
        SettleCombatCompletion();
    }

    internal void AcknowledgeSetupRoleHook()
    {
        if (activeCombat is null) throw new InvalidOperationException("This battle lifecycle has finished.");
        activeCombat.AcknowledgeSetupRoleHook();
        SyncPartyFromCombat();
        SettleCombatCompletion();
    }

    private void SyncPartyFromCombat()
    {
        foreach (var player in activeCombat!.Current.Players)
        {
            var role = roles[player.RoleId];
            role.Hp = player.Hp;
            if (player.MaxMp > 0) role.Mp = player.Mp;
            role.HiddenExperience["attack"].Count = player.Counts.Attack;
            role.HiddenExperience["health"].Count = player.Counts.Health;
            role.HiddenExperience["defense"].Count = player.Counts.Defense;
            role.HiddenExperience["flee"].Count = player.Counts.Flee;
            role.HiddenExperience["magic"].Count = player.Counts.Magic;
            role.HiddenExperience["magicPower"].Count = player.Counts.MagicPower;
            for (int s = 0; s < role.Statuses.Length; s++)
                role.Statuses[s] = s < player.Statuses.Count ? player.Statuses[s] : 0;
        }
    }

    // Script writes and combat/growth have distinct timing. Import only the words changed by
    // the private script owner, retaining this lifecycle's newer action counts and settled growth.
    internal void ApplySetupScriptRoleChange(BattleRoleSnapshot previous, BattleRoleSnapshot next)
    {
        if (!roles.TryGetValue(next.RoleId, out var current)) return;
        var merged = Snapshot(current);
        for (int field = 0; field < 75; field++)
        {
            int value = RoleLiveState.ReadField(next, field);
            if (value != RoleLiveState.ReadField(previous, field))
                merged = RoleLiveState.ApplyField(merged, field, value);
        }
        int[] statuses = merged.Statuses.ToArray();
        for (int slot = 0; slot < statuses.Length; slot++)
            if (next.Statuses[slot] != previous.Statuses[slot]) statuses[slot] = next.Statuses[slot];
        var hidden = merged.HiddenExperience.ToDictionary(pair => pair.Key, pair =>
            ApplyExperienceChange(previous.HiddenExperience[pair.Key], next.HiddenExperience[pair.Key], pair.Value),
            StringComparer.Ordinal);
        roles[next.RoleId] = new(merged with
        {
            Statuses = statuses,
            PrimaryExperience = ApplyExperienceChange(previous.PrimaryExperience, next.PrimaryExperience, merged.PrimaryExperience),
            HiddenExperience = hidden
        });
        activeCombat!.ApplySetupScriptCastingState(previous, next);
        Current = View(activeCombat!.Current);
    }

    private static BattleExperienceSnapshot ApplyExperienceChange(BattleExperienceSnapshot previous,
        BattleExperienceSnapshot next, BattleExperienceSnapshot current) => new(
        next.Value != previous.Value ? next.Value : current.Value,
        next.Level != previous.Level ? next.Level : current.Level,
        next.Count != previous.Count ? next.Count : current.Count);

    private void SettleCombatCompletion()
    {
        ClassicBattleView combat = activeCombat!.Current;
        if (activeCombat.Completion is not null)
        {
            if (combat.Phase == ClassicBattlePhase.Won)
            {
                if (useCurrentEnemyEndScripts) battleEndScripts = activeCombat.CaptureEnemyEndScripts();
                attachedAudio?.EnterBattleVictory(isBossBattle, activeCombat.ExperienceGained > 0);
                SettleGrowth(combat);
                // battle.c 1334-1337: every enemy's post-victory script runs between the growth
                // and the automatic recovery; the host executes one declared slot at a time.
                if (battleEndScripts.Length > 0)
                {
                    battleEndScriptIndex = 0;
                    Current = View(combat);
                    return;
                }
                FinishVictory(combat);
                return;
            }
            if (combat.Phase == ClassicBattlePhase.Lost)
                attachedAudio?.EnterBattleDefeat();
            FinishSettlement(combat.Phase);
        }
        else Current = View(combat);
    }

    /// <summary>Host acknowledgement of the running enemy post-victory script: advances to the next
    /// declared slot, or finishes the settlement (recovery, cleanup, completion) after the last one.</summary>
    public void AcknowledgeBattleEndScript()
    {
        if (PendingBattleEndScript is null) throw new InvalidOperationException("No enemy battle-end script is pending.");
        battleEndScriptIndex++;
        if (battleEndScriptIndex >= battleEndScripts.Length)
        {
            battleEndScriptIndex = -1;
            FinishVictory(activeCombat!.Current);
        }
        else Current = View(activeCombat!.Current);
    }

    /// <summary>PAL_BattleWon (battle.c 1003-1330) growth half: grant the KO-accumulated rewards and
    /// grow every surviving member (primary levels, hidden tracks, magic scan). The recovery half
    /// (battle.c 1332-1349) only runs after the enemy post-victory scripts.</summary>
    private BattleGrowthPanel GrowthPanel(BattleRoleState role) => new(
        role.Level, role.Hp, role.MaxHp, role.Mp, role.MaxMp,
        equipment?.EffectiveAttack(role.RoleId, role.Attack) ?? role.Attack,
        equipment?.EffectiveMagicPower(role.RoleId, role.MagicPower) ?? role.MagicPower,
        equipment?.EffectiveDefense(role.RoleId, role.Defense) ?? role.Defense,
        equipment?.EffectiveDexterity(role.RoleId, role.Dexterity) ?? role.Dexterity,
        equipment?.EffectiveFleeRate(role.RoleId, role.FleeRate) ?? role.FleeRate);

    private void SettleGrowth(ClassicBattleView combat)
    {
        experienceGranted = activeCombat!.ExperienceGained;
        cashGranted = activeCombat.CashGained;
        // battle.c:1054: the Won settlement credits cash before growth/enemy-end scripts.
        // Completion is only a handoff of these facts; acknowledging it must not grant again.
        cashLiveState?.Credit((uint)cashGranted);
        var growthReports = new List<ClassicBattleRoleGrowth>();
        foreach (var player in combat.Players)
        {
            BattleRoleState role = roles[player.RoleId];
            IReadOnlyList<int> table = growth[player.RoleId].LevelUpExperience;
            int levelBefore = role.Level;
            var learnedMagics = new List<int>();
            if (role.Hp == 0)
            {
                // battle.c 1094: dead members skip every growth step but still report for display.
                growthReports.Add(new(role.RoleId, levelBefore, role.Level, Array.Empty<int>()));
                continue;
            }

            // Primary track: the full battle experience (never a share) crosses level thresholds
            // in a loop; each formal level restores HP/MP to the grown maxima (battle.c 1098-1120).
            if (role.Level > MaxLevels) role.Level = MaxLevels;
            int exp = role.PrimaryExperience.Value + experienceGranted;
            BattleGrowthPanel? before = null, after = null;
            while (exp >= table[role.Level])
            {
                exp -= table[role.Level];
                if (role.Level < MaxLevels)
                {
                    before ??= GrowthPanel(role);
                    LevelUp(role);
                    role.Hp = role.MaxHp;
                    role.Mp = role.MaxMp;
                }
            }
            role.PrimaryExperience.Value = exp; // (WORD)dwExp: the remainder is always below the threshold
            if (before is not null)
            {
                after = GrowthPanel(role);
                role.PrimaryExperience.Level = role.Level;
                lifecycleSfxEvents.Add(new BattleSfxEvent(BattleSfxKind.LevelUp, 0, ActorIndex: player.PartyIndex));
            }

            // Hidden tracks (battle.c 1240-1262): (exp*count/total)*2 with the reference's integer
            // division order, one 1..2 stat draw per crossed threshold, fixed stat order.
            var hiddenGains = new List<BattleHiddenGain>();
            int total = role.HiddenExperience.Values.Sum(track => track.Count);
            if (total > 0)
            {
                foreach (string name in HiddenNames)
                {
                    BattleExperienceState track = role.HiddenExperience[name];
                    int hidden = (int)((long)experienceGranted * track.Count / total) * 2 + track.Value;
                    if (track.Level > MaxLevels) track.Level = MaxLevels;
                    int gain = 0;
                    while (hidden >= table[track.Level])
                    {
                        hidden -= table[track.Level];
                        int increment = random.NextInclusive(1, 2);
                        GrowHiddenStat(role, name, increment);
                        gain = WordAdd(gain, increment);
                        if (track.Level < MaxLevels) track.Level++;
                    }
                    if (gain != 0) hiddenGains.Add(new(name, gain));
                    track.Value = hidden;
                }
                if (before is not null)
                {
                    // battle.c 1319-1323: the grown maxima re-sync the level-up recovery.
                    role.Hp = role.MaxHp;
                    role.Mp = role.MaxMp;
                }
            }

            // Learn every magic of the (possibly new) current level (battle.c 1327-1373 via
            // PAL_AddMagic: first free slot, dedup, full capacity is a silent skip).
            foreach (var row in growth[player.RoleId].LevelUpMagics)
            {
                if (row.MagicId == 0 || row.Level > role.Level || role.Magics.Contains(row.MagicId)) continue;
                int slot = Array.IndexOf(role.Magics, 0);
                if (slot < 0) continue;
                role.Magics[slot] = row.MagicId;
                learnedMagics.Add(row.MagicId);
            }
            growthReports.Add(new(role.RoleId, levelBefore, role.Level, learnedMagics.AsReadOnly())
            {
                NameWord = role.NameWord, BeforeLevelUp = before, AfterLevelUp = after,
                HiddenGains = hiddenGains.AsReadOnly(),
            });
        }
        VictorySettlement = new(experienceGranted, cashGranted, growthReports);
    }

    /// <summary>battle.c 1332-1349: every party member, dead included, recovers half the missing
    /// HP/MP after all growth and post-battle scripts; a dead member revives at half its maximum.</summary>
    private void FinishVictory(ClassicBattleView combat)
    {
        foreach (var player in combat.Players)
        {
            BattleRoleState role = roles[player.RoleId];
            role.Hp += (role.MaxHp - role.Hp) / 2;
            role.Mp += (role.MaxMp - role.Mp) / 2;
        }
        // PAL_StartBattle returns the main loop's result, not a word written inside PAL_BattleWon.
        FinishSettlement(ClassicBattlePhase.Won);
    }

    /// <summary>PAL_BattleEnd (battle.c 1821-1830): clear timed statuses and low-level poisons
    /// after any victory scripts, before publishing the lifecycle completion.</summary>
    private void FinishSettlement(ClassicBattlePhase outcome)
    {
        foreach (var role in roles.Values)
            for (int i = 0; i < role.Statuses.Length; i++)
                if (role.Statuses[i] <= 999) role.Statuses[i] = 0;
        activeCombat!.CurePartyPoisonsAfterBattle();
        // battle.c:1826-1829 clears kBodyPartExtra for all roles, including nonparticipants.
        if (combatScriptsEnabled && equipment is not null)
            for (int id = 0; id < BattleEquipmentState.RoleCount; id++)
                equipment.SetEffectRegisterField(id, BattleEquipmentState.SlotCount, 22, 0);
        var combat = activeCombat.Current with { Phase = outcome };
        lastEnemyStrikeRawDamage = activeCombat.LastEnemyStrikeRawDamage;
        // The terminal action may be recorded after release. Preserve DrainSfxEvents order
        // (combat before level-ups) without replaying sounds already sent to attached audio.
        lifecycleSfxEvents.InsertRange(0, activeCombat.DrainSfxEvents());
        activeCombat = null;
        Current = View(combat);
        Completion = new(this);
        BattleLog.BattleLifecycleCompleted(_logger, combat.Phase, experienceGranted, cashGranted);
    }

    /// <summary>PAL_PlayerLevelUp (global.c 2347) for one level: the fixed draw order is
    /// maxHP 10+0..7, maxMP 8+0..5, attack/magicPower 4+0..1, defense/dexterity 2+0..1,
    /// flee +2, then every grown word caps at 999. WORD sums wrap before the cap.</summary>
    private void LevelUp(BattleRoleState role)
    {
        role.Level = Math.Min(MaxLevels, role.Level + 1);
        role.MaxHp = StatLimit(WordAdd(role.MaxHp, 10 + random.NextInclusive(0, 7)));
        role.MaxMp = StatLimit(WordAdd(role.MaxMp, 8 + random.NextInclusive(0, 5)));
        role.Attack = StatLimit(WordAdd(role.Attack, 4 + random.NextInclusive(0, 1)));
        role.MagicPower = StatLimit(WordAdd(role.MagicPower, 4 + random.NextInclusive(0, 1)));
        role.Defense = StatLimit(WordAdd(role.Defense, 2 + random.NextInclusive(0, 1)));
        role.Dexterity = StatLimit(WordAdd(role.Dexterity, 2 + random.NextInclusive(0, 1)));
        role.FleeRate = StatLimit(WordAdd(role.FleeRate, 2));
    }

    /// <summary>CHECK_HIDDEN_EXP's stat increment (battle.c 1258): a plain WORD sum with no cap.</summary>
    private static void GrowHiddenStat(BattleRoleState role, string name, int delta) =>
        _ = name switch
        {
            "health" => role.MaxHp = WordAdd(role.MaxHp, delta),
            "magic" => role.MaxMp = WordAdd(role.MaxMp, delta),
            "attack" => role.Attack = WordAdd(role.Attack, delta),
            "magicPower" => role.MagicPower = WordAdd(role.MagicPower, delta),
            "defense" => role.Defense = WordAdd(role.Defense, delta),
            "dexterity" => role.Dexterity = WordAdd(role.Dexterity, delta),
            "flee" => role.FleeRate = WordAdd(role.FleeRate, delta),
            _ => throw new InvalidOperationException($"Unknown hidden experience track '{name}'.")
        };

    private static int WordAdd(int value, int delta) => unchecked((ushort)(value + delta));
    private static int StatLimit(int value) => Math.Min(value, 999);

    /// <summary>Role-hook side effects (script.c 0x001B/0x001C/0x0030) land on the live battle state;
    /// only a running hook's caller context may route them, never a host input.</summary>
    internal bool ApplyRoleHookHp(int partyIndex, int delta) => ApplyRoleHookHpMp(partyIndex, delta, 0);

    internal bool ApplyRoleHookMp(int partyIndex, int delta) => ApplyRoleHookHpMp(partyIndex, 0, delta);

    private bool ApplyRoleHookHpMp(int partyIndex, int hpDelta, int mpDelta)
    {
        if (activeCombat is null) throw new InvalidOperationException("This battle lifecycle has finished.");
        var player = activeCombat.Current.Players[partyIndex];
        var role = roles[player.RoleId];
        int beforeHp = role.Hp, beforeMp = role.Mp;
        bool wasAlive = beforeHp > 0;
        activeCombat.HealRoleHookHp(partyIndex, hpDelta);
        SyncPartyFromCombat();
        // PAL_IncreaseHPMP checks life once, before either word changes. MP still normalizes
        // with delta zero when this HP operation has just reduced the alive caller to zero.
        if (wasAlive)
        {
            int mp = unchecked((ushort)(role.Mp + mpDelta));
            if ((short)mp < 0) mp = 0;
            role.Mp = Math.Min(mp, role.MaxMp);
            activeCombat.SetRoleHookMp(partyIndex, role.Mp);
        }
        Current = View(activeCombat.Current);
        return role.Hp != beforeHp || role.Mp != beforeMp;
    }

    internal void ApplyRoleHookStatBoost(int partyIndex, int statField, int percent)
    {
        if (activeCombat is null) throw new InvalidOperationException("This battle lifecycle has finished.");
        activeCombat.BoostRoleHookStat(partyIndex, statField, percent);
        Current = View(activeCombat.Current);
    }

    public bool OwnsCompletion(CompletionReceipt? receipt) => Completion is not null && ReferenceEquals(Completion, receipt);

    private ClassicBattleLifecycleView View(ClassicBattleView combat) => new(activeCombat is not null, new ReadOnlyDictionary<int, BattleRoleSnapshot>(roles.ToDictionary(x => x.Key, x => Snapshot(x.Value))), combat);

    private static BattleRoleSnapshot Snapshot(BattleRoleState role) => new(role.RoleId, role.Level, role.Hp, role.MaxHp, role.Mp, role.MaxMp,
        new(role.PrimaryExperience.Value, role.PrimaryExperience.Level, role.PrimaryExperience.Count),
        new ReadOnlyDictionary<string, BattleExperienceSnapshot>(role.HiddenExperience.ToDictionary(x => x.Key,
            x => new BattleExperienceSnapshot(x.Value.Value, x.Value.Level, x.Value.Count), StringComparer.Ordinal)),
        Array.AsReadOnly(role.Equipment.ToArray()), Array.AsReadOnly(role.Magics.ToArray()), Array.AsReadOnly(role.Statuses.ToArray()), role.CoveredByRoleId,
        role.Attack, role.MagicPower, role.Defense, role.Dexterity, role.FleeRate)
    {
        Avatar = role.Avatar,
        BattleSprite = role.BattleSprite,
        SpriteNum = role.SpriteNum,
        NameWord = role.NameWord,
        AttackAll = role.AttackAll,
        PoisonResistance = role.PoisonResistance,
        ElementalResistance = Array.AsReadOnly(role.ElementalResistance.ToArray()),
        WalkFrames = role.WalkFrames,
        CooperativeMagic = role.CooperativeMagic,
        DeathSound = role.DeathSound,
        AttackSound = role.AttackSound,
        WeaponSound = role.WeaponSound,
        CriticalSound = role.CriticalSound,
        MagicSound = role.MagicSound,
        CoverSound = role.CoverSound,
        DyingSound = role.DyingSound
    };

    internal static void Validate(IReadOnlyList<BattleRoleSnapshot> roles, IReadOnlyList<ClassicBattlePlayer> players,
        IReadOnlyList<ClassicBattleEnemy> enemies, IReadOnlyDictionary<int, ClassicBattleGrowthData> growth,
        BattleEquipmentState? equipment = null, bool enableCombatScripts = false,
        IReadOnlySet<int>? boundEquipmentBattleSpriteIds = null)
    {
        var content = new TriggerBattleContent(roles, players, growth,
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [0] = enemies });
        foreach (var player in content.Players)
            ValidateGrowthDomain(content.InitialRoles[player.RoleId], player, content.GrowthByRole[player.RoleId], equipment, enableCombatScripts);
        ClassicBattleSession.Validate(new(content.Players.Select(x => x with { Hp = Math.Max(1, x.Hp) }).ToArray(), enemies),
            equipment, enableCombatScripts, boundEquipmentBattleSpriteIds);
    }

    private static void ValidateGrowthDomain(BattleRoleSnapshot role, ClassicBattlePlayer player, ClassicBattleGrowthData growth,
        BattleEquipmentState? equipment, bool enableCombatScripts)
    {
        // With a declared closure the worn objects are the formal equipment semantics; without one,
        // zero equipment stays the supported domain. Settled statuses may only carry the closure's
        // persistent good statuses at or below their declared value, so stale stacking is rejected.
        bool equipmentAgrees = equipment is not { Declared: true }
            ? role.Equipment is { Count: 6 } && role.Equipment.All(x => x == 0)
            : role.Equipment is { Count: 6 } && role.Equipment.SequenceEqual(equipment.Equipment(role.RoleId));
        bool statusesAgree = role.Statuses is { Count: 9 } && DeadEntryPuppetAgrees(role)
            && SettledStatusesAgree(equipment is { Declared: true } ? equipment.StatusOverlay(role.RoleId) : null,
                role.Statuses, role.Hp == 0, enableCombatScripts);
        if (role.RoleId != player.RoleId || role.Hp != player.Hp || role.MaxHp != player.MaxHp
            || !Word(role.Hp) || role.MaxHp is < 1 or > 65535 || !Word(role.Mp) || !Word(role.MaxMp)
            || (!enableCombatScripts && (role.Hp > 32767 || role.Hp > role.MaxHp || role.Mp > role.MaxMp))
            || !Word(role.Level) || (!enableCombatScripts && role.Level > MaxLevels)
            || !Word(role.Attack) || !Word(role.MagicPower) || !Word(role.Defense) || !Word(role.Dexterity) || !Word(role.FleeRate)
            || role.CoveredByRoleId is < 0 or > 5 || !equipmentAgrees || !statusesAgree
            || role.Magics is not { Count: 32 } || role.Magics.Any(x => !Word(x)))
            throw new InvalidDataException("Invalid or unsupported baseline role state or mismatched combat player.");
        // The settlement consumes any primary/hidden value against the shared threshold table
        // (battle.c 1098/1252); a zero threshold would loop forever and stays unsupported, as do
        // hidden levels above MAX_LEVELS. Primary uses the role's current level, not the record's.
        // Retail's shared threshold table keeps an unreachable zero at index 0 (levels are
        // 1-based; the settlement reads rgwLevelUpExp[level]); reachable indices stay positive.
        if (growth.LevelUpExperience is not { Count: 100 } || growth.LevelUpExperience.Where((_, i) => i > 0).Any(x => x is < 1 or > 65535) || growth.LevelUpExperience[0] is < 0 or > 65535
            || !ValidExperience(role.PrimaryExperience) || role.HiddenExperience is not { Count: 7 }
            || role.HiddenExperience.Keys.Any(name => !HiddenNames.Contains(name, StringComparer.Ordinal))
            || HiddenNames.Any(name => !role.HiddenExperience.TryGetValue(name, out var xp) || !ValidExperience(xp)
                || xp.Level > 99))
            throw new InvalidDataException("Baseline requires complete valid EXP data and growth tables.");
        if (growth.LevelUpMagics is null || growth.LevelUpMagics.Any(row => row is null || !Word(row.Level) || !Word(row.MagicId)))
            throw new InvalidDataException("Baseline requires valid learnable-magic rows.");
    }

    private static bool Word(int value) => value is >= 0 and <= 65535;
    private static bool ValidExperience(BattleExperienceSnapshot? xp) => xp is not null && Word(xp.Value) && Word(xp.Level) && Word(xp.Count);

    /// <summary>battle.c 1574-1576: the battle start clears a zero-HP member's puppet word, so any
    /// WORD spelling may enter; a living member's puppet stays outside the supported domain.</summary>
    private static bool DeadEntryPuppetAgrees(BattleRoleSnapshot role) =>
        role.Hp == 0 ? Word(role.Statuses[BattleEquipmentState.PuppetStatusIndex])
            : role.Statuses[BattleEquipmentState.PuppetStatusIndex] == 0;

    /// <summary>Scripted sleep ticks in combat. Persistent good statuses must still match the
    /// equipment overlay; PAL_StartBattle clears dead entrants' puppet words (battle.c:1576).</summary>
    private static bool SettledStatusesAgree(IReadOnlyList<int>? overlay, IReadOnlyList<int> statuses, bool dead, bool enableCombatScripts)
    {
        for (int status = 0; status < BattleEquipmentState.StatusCount; status++)
        {
            if (dead && status == BattleEquipmentState.PuppetStatusIndex) continue;
            int value = statuses[status];
            if (enableCombatScripts && !dead && status == (int)BattleStatus.Sleep
                && value is > 0 and < BattleEquipmentState.PersistentStatusFloor) continue;
            if (status < BattleEquipmentState.GoodStatusFirstIndex)
            {
                if (value != 0) return false;
            }
            else if (value != 0 && (overlay is null || value < BattleEquipmentState.PersistentStatusFloor || value > overlay[status]))
                return false;
        }
        return true;
    }

    /// <summary>Only published after this session's real KO, settlement and release of its combat owner.
    /// The granted totals mirror gpGlobals->dwCash/iExpGained at PAL_BattleWon: they are the
    /// KO-accumulated rewards on a Won outcome and zero for every other result.</summary>
    public sealed class CompletionReceipt
    {
        public ClassicBattlePhase Outcome { get; }
        public int ExperienceGranted { get; }
        public int CashGranted { get; }
        internal CompletionReceipt(ClassicBattleLifecycleSession session) =>
            (Outcome, ExperienceGranted, CashGranted) =
            (session.Current.Combat.Phase, session.experienceGranted, session.cashGranted);
    }
}
