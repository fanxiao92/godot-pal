using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pal.Core.Cutscene;
using Pal.Core.State;
using Pal.Core.Dialogue;
using Pal.Core.Battle;

namespace Pal.Core.Events;

public enum TriggerScriptPhase { Ready, WaitingForDisplay, Completed, WaitingForBattle, WaitingForLostReload,
    WaitingForSceneWait, WaitingForMovement, WaitingForTransition, WaitingForShop, WaitingForConfirm, WaitingForEnding }

/// <summary>Which call frame a walked address belongs to: the outer event, a paused battle's role
/// hook (fight.c 768-880) or an enemy post-victory script (battle.c 1334-1337).</summary>
public enum TriggerScriptContext { Event, RoleHook, BattleEnd }

/// <summary>Runs the supported trigger slice to a real display, battle or stop boundary, never one opcode per tick.</summary>
public sealed partial class TriggerScriptSession
{
    /// <summary>Authoritative runtime trigger opcode capability table. Guarded bidirectionally by
    /// OpcodeCapabilityClosureTests against ValidateCapabilityClosure and consumed by Pal.Extract
    /// to derive docs/generated/capabilities-ledger.md without regex source scanning.</summary>
    public static IReadOnlyDictionary<int, OpcodeCapability> SupportedOpcodes { get; } = BuildSupportedOpcodes();

    private static IReadOnlyDictionary<int, OpcodeCapability> BuildSupportedOpcodes()
    {
        OpcodeCapability[] triggerSwitchItems =
        [
            new(0x0000, "end", OpcodeSupportLevel.Full),
            new(0x0001, "end", OpcodeSupportLevel.Full),
            new(0x0002, "end", OpcodeSupportLevel.Full),
            new(0x0003, "goto", OpcodeSupportLevel.Full),
            new(0x0004, "call", OpcodeSupportLevel.Full),
            new(0x0005, "redraw", OpcodeSupportLevel.Full, "World"),
            new(0x0006, "randomJump", OpcodeSupportLevel.Full, "BattleRng"),
            new(0x0007, "startBattle", OpcodeSupportLevel.Full, "Battle"),
            new(0x0008, "advanceEntry", OpcodeSupportLevel.Full),
            new(0x0009, "waitUpdate", OpcodeSupportLevel.Full, "World"),
            new(0x000A, "confirmNoJump", OpcodeSupportLevel.Full),
            new(0x003B, "setDialog", OpcodeSupportLevel.Full),
            new(0x003C, "setDialog", OpcodeSupportLevel.Full),
            new(0x003D, "setDialog", OpcodeSupportLevel.Full),
            new(0x003E, "setDialog", OpcodeSupportLevel.Full),
            new(0x008E, "restoreScreen", OpcodeSupportLevel.Full),
            new(0xFFFF, "showDialog", OpcodeSupportLevel.Full)
        ];
        return new System.Collections.ObjectModel.ReadOnlyDictionary<int, OpcodeCapability>(
            triggerSwitchItems.Concat(SharedScriptInterpreter.SharedCapabilities).ToDictionary(item => item.Opcode));
    }

    private readonly TriggerEventCollection _events;
    private readonly DialogueLanguagePackage _language;
    private int _address;
    private int _standaloneLastCaller;
    internal int LastCaller
    {
        get => _world?.LastEventObject ?? _standaloneLastCaller;
        private set
        {
            if (_world is not null) _world.LastEventObject = value;
            else _standaloneLastCaller = value;
        }
    }
    private BattleScriptState? _battleScriptState;
    internal Func<int, int, ClassicBattleSession, (int NextEntry, bool Success)>? SetupNestedRunner { get; set; }
    internal Func<int, int, int>? SetupPrivateNestedRunner { get; set; }
    internal Action? SetupEquipmentReplayer { get; set; }
    private bool _isEquipmentReplay;
    internal Action? SetupRoleHookReceipt { get; set; }
    internal Action<TriggerCommandSource, string>? SetupInstructionObserved { get; set; }
    internal int? LastBattleOwnedReturnEntry { get; private set; }

    // A setup-owned invocation binds only private owners; this does not construct or retain a world.
    internal void BindSetupInvocation(int caller, int lastCaller, ClassicBattleLifecycleSession? lifecycle,
        BattleScriptState? battleScriptState = null)
    {
        Caller = caller;
        LastCaller = lastCaller;
        ScriptSuccess = true;
        _battleScriptState = battleScriptState;
        if (lifecycle is null) return;
        _setupLifecycle = lifecycle;
        Phase = TriggerScriptPhase.WaitingForBattle;
    }
    private ClassicBattleLifecycleSession? _setupLifecycle;
    private readonly TriggerBattleContent? _battleContent;
    private readonly IBattleRandom? _battleRandom;
    private readonly DynamicEventWorld? _world;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<TriggerScriptSession> _logger;
    private int _startedScriptEntry;
    internal DynamicEventWorld? BoundWorld => _world;
    private RoleLiveState? _roleLiveState;
    private IReadOnlyDictionary<int, BattleRoleSnapshot>? _battleRoles;
    private ClassicBattleRoleHook? _battleHook;
    private readonly record struct CapturedBattleHookOwner(int NameObjectId, int SlotIndex, int ScriptAddress);
    private CapturedBattleHookOwner? _battleHookOwner;
    private ClassicBattleEndScript? _battleEndScript;
    private int _parkedCaller;
    // script.c 0x0004 keeps the author continuation in the interpreter's own frame: the callee's
    // returned entry never replaces it, and only the current frame owns the public return entry.
    private readonly Stack<CallFrame> _callFrames = new();
    private readonly record struct CallFrame(int Continuation, int Caller);
    // fight.c 768-880 / battle.c 1334-1337 call PAL_RunTriggerScript recursively: the battle-owned
    // script starts with its own wScriptEntry/wNextScriptEntry depth, so a root end there never
    // pops the event frame that parked on startBattle. The parked event frames are restored when
    // the battle-owned invocation completes.
    private CallFrame[]? _parkedCallFrames;
    // fight.c 768-880 / battle.c 1334-1337 start a fresh PAL_RunTriggerScript invocation whose own
    // wNextScriptEntry is written back to the Name-owned hook entry (or discarded for battle end).
    // Keeping it apart from the public root ReturnEntry mirrors that per-invocation local word.
    private int _hookReturnEntry;
    private (int EnemyTeamId, bool IsBoss)? _lostBattleContext;
    // script.c:28 g_iCurEquipPart: set by 0x0018 equipItem so subsequent 0x001A setPlayerStat
    // writes into rgEquipmentEffect[g_iCurEquipPart]; reset to -1 on every PAL_RunTriggerScript exit.
    private int _currentEquipPart = -1;
    // Fallback counter for counted 0x0002/0x0003 branches executed with caller == 0 (e.g. Scene 232
    // EnterScript L7D61 after menu-triggered scene transition where play.c:64 passes 0xFFFF).
    private int _unboundIdleCount;

    // Metadata discovery for the host's selected interaction; does not start or preview a call.
    public IReadOnlyList<TriggerEventEntry> Entries => _events.Entries;
    public TriggerScriptPhase Phase { get; private set; }
    public TriggerEventCollection Events => _events;
    public bool BlocksSceneUpdates => Phase is TriggerScriptPhase.WaitingForDisplay or TriggerScriptPhase.WaitingForBattle
        or TriggerScriptPhase.WaitingForLostReload or TriggerScriptPhase.WaitingForSceneWait
        or TriggerScriptPhase.WaitingForMovement or TriggerScriptPhase.WaitingForTransition
        or TriggerScriptPhase.WaitingForShop or TriggerScriptPhase.WaitingForConfirm
        or TriggerScriptPhase.WaitingForEnding;
    public Guid CallId { get; private set; }
    /// <summary>The interaction request which actually started this call; null for legacy callers.</summary>
    public Guid? SourceRequestId { get; private set; }
    public TriggerEventEntry? StartedEntry { get; private set; }
    public int Caller { get; private set; }
    public int ReturnEntry { get; private set; }
    public TriggerPosition? CurrentPosition { get; private set; }
    public TriggerDialogueRequest? PendingDisplay { get; private set; }
    public TriggerBattleRequest? PendingBattle { get; private set; }
    /// <summary>The 0x004E save-reload request that parked this call (script.c returns 0 there);
    /// non-null only in the WaitingForLostReload phase, and never acknowledged.</summary>
    public TriggerLostReloadRequest? PendingLostReload { get; private set; }
    /// <summary>The parked 0x0009 scene-updating wait (script.c advances the whole scene once per
    /// frame); the world's update owner is the only advancing authority.</summary>
    public TriggerSceneWaitRequest? PendingSceneWait { get; private set; }
    /// <summary>The parked 0x0010 counted movement (update-driven, never a teleport); the world's
    /// update owner advances one walk step per due update tick until arrival.</summary>
    public TriggerMovementRequest? PendingMovement { get; private set; }
    /// <summary>The parked presentation transition (0x0005 redraw delay or 0x0073 scene fade);
    /// the world stays frozen until the host acknowledges its own presentation.</summary>
    public TriggerTransitionRequest? PendingTransition { get; private set; }
    /// <summary>The parked 0x0026/0x0027 shop menu (script.c 1162-1174): the buy menu's authored
    /// store row, or the sell menu over the player's bag; the host runs the shop over the shared
    /// cash/inventory owners and receipts exactly this request when the menu closes.</summary>
    public TriggerShopRequest? PendingShopRequest { get; private set; }
    /// <summary>The parked 0x000A yes/no confirmation menu (script.c PAL_ConfirmMenu); the host
    /// receipts exactly this request with confirmed=true (advance) or false (jump to NoAddress).</summary>
    public TriggerConfirmRequest? PendingConfirm { get; private set; }
    /// <summary>The parked 0x00A0 quitGame ending sequence (WIN95 PAL_EndingScreen, excluding PAL_AdditionalCredits).</summary>
    public TriggerEndingRequest? PendingEnding { get; private set; }
    /// <summary>True once a 0x00A0 ending sequence has completed and been acknowledged by the host.</summary>
    public bool EndingCompleted { get; private set; }
    /// <summary>script.c g_fScriptSuccess: true at each start; markFailed (0x0041) clears it and
    /// the completion receipt carries the flag so callers observe the saved result.</summary>
    public bool ScriptSuccess { get; private set; }
    /// <summary>The last setMusic transition (script.c 0x0043 wNumMusic); null before the first one.</summary>
    public TriggerMusicState? Music { get; private set; }
    /// <summary>True after the fadeToRed transition (script.c 0x004F game-over fade).</summary>
    public bool FadedToRed { get; private set; }
    /// <summary>Count of 0x008E restoreScreen commands executed in this session (includes frame-buffer restore intent).</summary>
    public int ScreenRestoreCount { get; private set; }
    /// <summary>The battle's paused role hook (fight.c 768-880) awaiting StartBattleHook; the paused combat
    /// is the only source of this state, never a host-written input.</summary>
    public ClassicBattleRoleHook? PendingBattleHook => _setupLifecycle?.Current.Combat.PendingRoleHook;
    /// <summary>The role hook whose script this executor is currently running; null outside a hook run.</summary>
    public ClassicBattleRoleHook? RunningBattleHook => _battleHook;
    /// <summary>The enemy post-victory script this executor is currently running; null outside a battle-end run.</summary>
    public ClassicBattleEndScript? RunningBattleEndScript => _battleEndScript;
    public IReadOnlyDictionary<int, BattleRoleSnapshot>? BattleRoles => _battleRoles;
    public BattleRoleSnapshot? BattleRole => BattleRoles is null ? null : BattleRoles.Count == 1 ? BattleRoles.Values.Single()
        : throw new InvalidOperationException("Use BattleRoles for a multiplayer trigger session.");
    public TriggerDialogueContext Context { get; private set; }

    /// <summary>The host may explicitly share a cash owner; null preserves the legacy cash capability rejection.</summary>
    public CashLiveState? CashLiveState { get; }
    /// <summary>The explicit shared inventory owner; null keeps inventory commands unsupported.</summary>
    public InventoryLiveState? InventoryLiveState { get; }
    /// <summary>The explicit current equipment owner, bound only together with shared live roles.</summary>
    public BattleEquipmentState? EquipmentState { get; private set; }
    /// <summary>The explicit fixed-party poison owner used by complete equipment removal and poison opcodes.</summary>
    public PartyPoisonState? PartyPoisons { get; private set; }
    /// <summary>Optional read-only runtime rgObject union table (SSS.MKF chunk 2).</summary>
    public RuntimeObjectUnionTable? ObjectTable { get; private set; }
    /// <summary>Optional lprgStore[0].rgwItems table consumed by 0x0034 transformCollectedEnemies.</summary>
    public IReadOnlyList<int>? StoreZeroItems { get; private set; }
    /// <summary>Last item object ID granted by 0x0034 transformCollectedEnemies (null if none).</summary>
    public int? LastTransformedItemId { get; private set; }
    /// <summary>Optional explicitly bound in-battle session (takes precedence alongside PendingBattle).</summary>
    private ClassicBattleSession? _boundBattle;
    private ClassicBattleSession.ScriptResultScope _standaloneResult;
    public ClassicBattleSession? ActiveBattle => _standaloneResult.Owner ?? _boundBattle ?? _setupLifecycle?.ActiveCombat;
    /// <summary>Optional mutable lprgMagic table consumed by 0x0042/0x0057/0x0066/0x0088.</summary>
    public BattleMagicTable? MagicTable { get; set; }
    /// <summary>Optional lprgEnemy template table consumed by 0x0064/0x009E/0x009F.</summary>
    public BattleEnemyTemplateTable? EnemyTemplates { get; set; }
    /// <summary>Optional 5-element battlefield magic modifiers consumed by PAL_CalcMagicDamage.</summary>
    public IReadOnlyList<int>? BattlefieldMagicEffects { get; set; }

    /// <summary>Binds or clears an explicit ClassicBattleSession for in-battle script execution.</summary>
    public void BindBattle(ClassicBattleSession? battle) => _boundBattle = battle;

    /// <summary>Executes an in-battle trigger script (magic/item/throw/enemy turn-start or ready)
    /// against the supplied ClassicBattleSession, returning wNextScriptEntry and activating any
    /// pending 0x005C hiding effect (PAL_BattleCheckHidingEffect).</summary>
    public int RunBattleScript(int scriptAddress, int caller, ClassicBattleSession battle)
    {
        ArgumentNullException.ThrowIfNull(battle);
        if (BlocksSceneUpdates) throw new InvalidOperationException("A trigger call is already active.");
        var previous = _boundBattle;
        _boundBattle = battle;
        _standaloneResult = new(battle);
        try
        {
            StartAtAddress(scriptAddress, caller);
            battle.ActivatePendingHiding();
            return ReturnEntry;
        }
        catch
        {
            ReleaseStandaloneResult();
            throw;
        }
        finally
        {
            _boundBattle = previous;
        }
    }

    private (int NextEntry, bool Success) RunNestedBattleScript(int scriptAddress, int caller, ClassicBattleSession battle)
    {
        if (scriptAddress == 0) return (0, true);
        if (SetupNestedRunner is not null) return SetupNestedRunner(scriptAddress, caller, battle);
        TriggerScriptSession nested = _battleContent is not null && _roleLiveState is not null
            ? ForSharedRoles(_events, _language, _battleContent, _battleRandom!, _roleLiveState, _world,
                Context.Color, CashLiveState, InventoryLiveState, EquipmentState, PartyPoisons, ObjectTable, StoreZeroItems, _loggerFactory)
            : new TriggerScriptSession(_events, _language, Context.Color, CashLiveState, InventoryLiveState,
                _battleRandom, _roleLiveState, EquipmentState, PartyPoisons, ObjectTable, StoreZeroItems, _loggerFactory);
        nested.MagicTable = MagicTable;
        nested.EnemyTemplates = EnemyTemplates;
        nested.BattlefieldMagicEffects = BattlefieldMagicEffects;
        int nextEntry = nested.RunBattleScript(scriptAddress, caller, battle);
        return (nextEntry, nested.ScriptSuccess);
    }

    public TriggerScriptSession(TriggerEventCollection events, DialogueLanguagePackage language,
        int inheritedColor = DialogueTextTokenizer.DefaultColor, CashLiveState? cashLiveState = null,
        InventoryLiveState? inventoryLiveState = null, IBattleRandom? random = null,
        RoleLiveState? roleLiveState = null, BattleEquipmentState? equipmentState = null,
        PartyPoisonState? partyPoisons = null, RuntimeObjectUnionTable? objectTable = null,
        IReadOnlyList<int>? storeZeroItems = null, ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(language);
        if (inheritedColor is < 0 or > 255) throw new ArgumentOutOfRangeException(nameof(inheritedColor));
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = _loggerFactory.CreateLogger<TriggerScriptSession>();
        _events = events;
        _language = language;
        _battleRandom = random;
        CashLiveState = cashLiveState;
        InventoryLiveState = inventoryLiveState;
        _roleLiveState = roleLiveState;
        EquipmentState = equipmentState;
        PartyPoisons = partyPoisons;
        ObjectTable = objectTable;
        StoreZeroItems = storeZeroItems;
        Context = new TriggerDialogueContext("upper", 0, inheritedColor, false, 24);
    }

    public TriggerScriptSession(TriggerEventCollection events, DialogueLanguagePackage language,
        TriggerBattleContent battleContent, IBattleRandom battleRandom, int inheritedColor = DialogueTextTokenizer.DefaultColor,
        CashLiveState? cashLiveState = null, InventoryLiveState? inventoryLiveState = null,
        ILoggerFactory? loggerFactory = null)
        : this(events, language, inheritedColor, cashLiveState, inventoryLiveState, loggerFactory: loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(battleContent);
        ArgumentNullException.ThrowIfNull(battleRandom);
        _battleContent = battleContent;
        _battleRandom = battleRandom;
        _battleRoles = battleContent.InitialRoles;
    }

    /// <summary>#53 first-battle construction: the real @09C3 call both executes battles
    /// (startBattle over the verified content) and mutates the supplied world with the dynamic
    /// verbs; both halves use the same executor and the same random source.</summary>
    public TriggerScriptSession(TriggerEventCollection events, DialogueLanguagePackage language,
        TriggerBattleContent battleContent, IBattleRandom battleRandom, DynamicEventWorld world,
        int inheritedColor = DialogueTextTokenizer.DefaultColor, CashLiveState? cashLiveState = null,
        InventoryLiveState? inventoryLiveState = null, ILoggerFactory? loggerFactory = null)
        : this(events, language, battleContent, battleRandom, inheritedColor, cashLiveState, inventoryLiveState, loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(world);
        _world = world;
        if (world.RoleLiveState is { } owner) BindRoleLiveState(owner);
    }

    /// <summary>Explicit shared-owner battle binding, with or without a world. A supplied world
    /// must already use this owner; construction never seeds or rebinds either side. Optional
    /// current equipment is read at preflight/each battle construction, never reseeded from author.
    /// Shared owners must not be mutated while the battle's local projection is active.</summary>
    public static TriggerScriptSession ForSharedRoles(TriggerEventCollection events, DialogueLanguagePackage language,
        TriggerBattleContent battleContent, IBattleRandom battleRandom, RoleLiveState roleLiveState,
        DynamicEventWorld? world = null, int inheritedColor = DialogueTextTokenizer.DefaultColor,
        CashLiveState? cashLiveState = null, InventoryLiveState? inventoryLiveState = null,
        BattleEquipmentState? equipmentState = null, PartyPoisonState? partyPoisons = null,
        RuntimeObjectUnionTable? objectTable = null, IReadOnlyList<int>? storeZeroItems = null,
        ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(roleLiveState);
        if (world is not null && !ReferenceEquals(world.RoleLiveState, roleLiveState))
            throw new ArgumentException("The trigger and world must share the same live role owner.", nameof(world));
        var session = world is null
            ? new TriggerScriptSession(events, language, battleContent, battleRandom, inheritedColor, cashLiveState, inventoryLiveState, loggerFactory)
            : new TriggerScriptSession(events, language, battleContent, battleRandom, world, inheritedColor, cashLiveState, inventoryLiveState, loggerFactory);
        session.BindRoleLiveState(roleLiveState);
        session.EquipmentState = equipmentState;
        session.PartyPoisons = partyPoisons;
        session.ObjectTable = objectTable;
        session.StoreZeroItems = storeZeroItems;
        return session;
    }

    private void BindRoleLiveState(RoleLiveState owner)
    {
        _roleLiveState = owner;
        _battleRoles = new LiveBattleRoles(owner, _battleContent!.Players.Select(player => player.RoleId).ToArray());
    }

    // A held projection reads replacement records from the owner; it never caches HP/MP snapshots.
    private sealed class LiveBattleRoles(RoleLiveState owner, int[] roleIds) : IReadOnlyDictionary<int, BattleRoleSnapshot>
    {
        public BattleRoleSnapshot this[int roleId] => ContainsKey(roleId) && owner.Roles.TryGetValue(roleId, out var role)
            ? role : throw new InvalidDataException($"Live roles are missing battle participant {roleId}.");
        public IEnumerable<int> Keys => Array.AsReadOnly(roleIds);
        public IEnumerable<BattleRoleSnapshot> Values => roleIds.Select(roleId => this[roleId]);
        public int Count => roleIds.Length;
        public bool ContainsKey(int roleId) => roleIds.Contains(roleId);
        public bool TryGetValue(int roleId, out BattleRoleSnapshot value)
        {
            value = null!;
            return ContainsKey(roleId) && owner.Roles.TryGetValue(roleId, out value!);
        }
        public IEnumerator<KeyValuePair<int, BattleRoleSnapshot>> GetEnumerator() =>
            roleIds.Select(roleId => new KeyValuePair<int, BattleRoleSnapshot>(roleId, this[roleId])).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Dynamic-scene construction (no battle support): world mutations apply directly to
    /// the supplied world; startBattle stays an unsupported command in this session.</summary>
    public TriggerScriptSession(TriggerEventCollection events, DialogueLanguagePackage language,
        DynamicEventWorld world, int inheritedColor = DialogueTextTokenizer.DefaultColor, CashLiveState? cashLiveState = null,
        InventoryLiveState? inventoryLiveState = null, IBattleRandom? random = null,
        RoleLiveState? roleLiveState = null, BattleEquipmentState? equipmentState = null,
        PartyPoisonState? partyPoisons = null, RuntimeObjectUnionTable? objectTable = null,
        IReadOnlyList<int>? storeZeroItems = null, ILoggerFactory? loggerFactory = null)
        : this(events, language, inheritedColor, cashLiveState, inventoryLiveState, random,
            roleLiveState ?? world?.RoleLiveState, equipmentState, partyPoisons, objectTable, storeZeroItems, loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(world);
        _world = world;
    }

    /// <summary>global.c PAL_UpdateEquipments (lines 1333-1369): clears all equipment effect registers,
    /// syncs equipped items from RoleLiveState, and replays item.wScriptOnEquip for every equipped slot
    /// across all 6 roles. Suitable for startup, save restore, and post-0x0075 recalculation.</summary>
    public static void UpdateAllEquipments(
        TriggerEventCollection events,
        DialogueLanguagePackage language,
        RuntimeObjectUnionTable objectTable,
        RoleLiveState roleLiveState,
        BattleEquipmentState equipmentState,
        InventoryLiveState? inventoryLiveState = null,
        PartyPoisonState? partyPoisons = null,
        DynamicEventWorld? world = null,
        IBattleRandom? random = null,
        ILoggerFactory? loggerFactory = null) =>
        ReplayEquipments(events, language, objectTable, roleLiveState, equipmentState, inventoryLiveState,
            partyPoisons, world, random, null, null, loggerFactory);

    internal static void ReplayEquipments(TriggerEventCollection events, DialogueLanguagePackage language,
        RuntimeObjectUnionTable objectTable, RoleLiveState roleLiveState, BattleEquipmentState equipmentState,
        InventoryLiveState? inventoryLiveState, PartyPoisonState? partyPoisons, DynamicEventWorld? world,
        IBattleRandom? random, CashLiveState? cashLiveState, BattleMagicTable? magicTable, ILoggerFactory? loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(language);
        ArgumentNullException.ThrowIfNull(objectTable);
        ArgumentNullException.ThrowIfNull(roleLiveState);
        ArgumentNullException.ThrowIfNull(equipmentState);

        equipmentState.ClearAllEffectRegisters();
        equipmentState.SyncFromRoles(roleLiveState);
        var runner = world is not null
            ? new TriggerScriptSession(events, language, world, cashLiveState: cashLiveState,
                inventoryLiveState: inventoryLiveState, random: random, roleLiveState: roleLiveState,
                equipmentState: equipmentState, partyPoisons: partyPoisons, objectTable: objectTable, loggerFactory: loggerFactory)
            : new TriggerScriptSession(events, language, cashLiveState: cashLiveState,
                inventoryLiveState: inventoryLiveState, random: random, roleLiveState: roleLiveState,
                equipmentState: equipmentState, partyPoisons: partyPoisons, objectTable: objectTable);
        runner.MagicTable = magicTable;
        runner._isEquipmentReplay = true;

        ReplayEquipmentRows(roleLiveState, item => objectTable.GetScriptSlot(item, 1, world?.ObjectScripts),
            (entry, role) => { runner.StartAtAddress(entry, role); return runner.ReturnEntry; },
            world is null ? null : (item, entry) => world.SetObjectScript(item, entry, 1));
    }

    internal static void UpdateSetupEquipments(RoleLiveState roles, BattleEquipmentState equipment,
        Func<int, int> readScript, Func<int, int, int> runScript, Action<int, int> writeReturn)
    {
        equipment.ClearAllEffectRegisters();
        equipment.SyncFromRoles(roles);
        ReplayEquipmentRows(roles, readScript, runScript, writeReturn);
    }

    private static void ReplayEquipmentRows(RoleLiveState roleLiveState, Func<int, int> readScript,
        Func<int, int, int> runScript, Action<int, int>? writeReturn)
    {
        for (int roleId = 0; roleId < BattleEquipmentState.RoleCount; roleId++)
        {
            if (!roleLiveState.Roles.TryGetValue(roleId, out var role)) continue;
            for (int slot = 0; slot < Math.Min(BattleEquipmentState.SlotCount, role.Equipment.Count); slot++)
            {
                int itemId = role.Equipment[slot];
                if (itemId == 0) continue;
                int equipScript = readScript(itemId);
                if (equipScript == 0) continue;
                int returned = runScript(equipScript, roleId);
                writeReturn?.Invoke(itemId, returned);
            }
        }
    }

    /// <summary>Runs an exploration item's wScriptOnUse (resolved via RuntimeObjectUnionTable +
    /// runtime ObjectScripts overrides) with the target role (or 0xFFFF for apply-to-all) and returns
    /// whether the call completed synchronously. Inspect ScriptSuccess to decide item consumption.</summary>
    public bool StartItemUse(int itemObjectId, int targetRoleId, Guid? sourceRequestId = null)
    {
        if (ObjectTable is null)
            throw new InvalidOperationException("StartItemUse requires a bound RuntimeObjectUnionTable.");
        int scriptEntry = ObjectTable.GetScriptSlot(itemObjectId, 0, _world?.ObjectScripts);
        StartAtAddress(scriptEntry, targetRoleId, sourceRequestId);
        return Phase == TriggerScriptPhase.Completed;
    }

    /// <summary>Pure selected-entry capability check against the content's initial role. Does not start a call,
    /// create a battle or require randomness; later Start calls still validate their current settled role.
    /// An optional bound world/caller (the formal story preflight) resolves counted gate owners with the
    /// same event-object rule the runtime uses; without them the counter-free contract is unchanged.</summary>
    public static TriggerEntryRequirements ValidateEntry(TriggerEventCollection events, DialogueLanguagePackage language,
        TriggerBattleContent battleContent, string fileId, string entryId, int inheritedColor = DialogueTextTokenizer.DefaultColor,
        CashLiveState? cashLiveState = null, InventoryLiveState? inventoryLiveState = null,
        DynamicEventWorld? world = null, int? caller = null)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(language);
        ArgumentNullException.ThrowIfNull(battleContent);
        if (inheritedColor is < 0 or > 255) throw new ArgumentOutOfRangeException(nameof(inheritedColor));
        var entry = events.GetEntry(fileId, entryId);
        if (entry.Kind != "trigger") throw new InvalidDataException($"{fileId}.json entry {entryId} @{entry.SourceAddress:X4}: auto context is unsupported.");
        var requirements = new EntryRequirementsCollector();
        ValidateCapabilityClosure(events, language, battleContent, battleContent.InitialRoles, inheritedColor, entry.SourceAddress, requirements,
            hasCashOwner: cashLiveState is not null, hasInventoryOwner: inventoryLiveState is not null,
            world: world, caller: caller);
        return new(requirements.Displays, requirements.Portraits, requirements.Teams);
    }

    /// <summary>Pure requirements for the current binding and world, without starting or seeding a call.
    /// A later Start still rechecks its current state; caller FFFF never changes the saved caller.</summary>
    public TriggerEntryRequirements GetCurrentEntryRequirements(string fileId, string entryId, int caller)
    {
        var requirements = new EntryRequirementsCollector();
        ValidateSelectedStart(fileId, entryId, caller, requirements);
        return new(requirements.Displays, requirements.Portraits, requirements.Teams);
    }

    public void Start(string fileId, string entryId, int caller) => StartCall(fileId, entryId, caller, null);

    /// <summary>#227 host hook (matrix D13): seed a freshly constructed session's music owner
    /// from one restored world candidate — the last setMusic words the loaded save carried —
    /// so a subsequent save captures them instead of losing them through the round-trip. Only
    /// a resting session accepts the seed; a running call's music stays its own executed
    /// transition (script.c 0x0043), never a host-written word.</summary>
    public void RestoreMusic(TriggerMusicState music)
    {
        ArgumentNullException.ThrowIfNull(music);
        if (Phase != TriggerScriptPhase.Ready)
            throw new InvalidOperationException("Only a resting trigger session accepts a restored music owner.");
        Music = music;
    }

    public void Start(string fileId, string entryId, int caller, Guid sourceRequestId)
    {
        if (sourceRequestId == Guid.Empty) throw new ArgumentException("A source request ID must be nonempty.", nameof(sourceRequestId));
        StartCall(fileId, entryId, caller, sourceRequestId);
    }

    /// <summary>Starts a trigger invocation directly at a WORD script address (e.g. dynamic
    /// scene Touch/Search after TriggerEntry mutations, auto 0x0004 call, or scene onEnter).</summary>
    public void StartAtAddress(int sourceAddress, int caller, Guid? sourceRequestId = null)
    {
        if (BlocksSceneUpdates) throw new InvalidOperationException("A trigger call is already active.");
        if (caller is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(caller));
        if (sourceAddress < 0 || sourceAddress >= _events.InstructionCount) throw new ArgumentOutOfRangeException(nameof(sourceAddress));
        if (sourceRequestId == Guid.Empty) throw new ArgumentException("A source request ID must be nonempty.", nameof(sourceRequestId));
        int resolvedCaller = caller == 65535 ? LastCaller : caller;
        if (sourceAddress == 0)
        {
            CallId = Guid.NewGuid();
            StartedEntry = null;
            SourceRequestId = sourceRequestId;
            ScriptSuccess = true;
            Caller = resolvedCaller;
            LastCaller = Caller;
            ReturnEntry = _address = 0;
            Context = Context with { DelayMilliseconds = 24 };
            Complete();
            return;
        }
        var requirements = new EntryRequirementsCollector();
        ValidateCapabilityClosure(sourceAddress, TriggerScriptContext.Event, requirements, resolvedCaller);
        SeedBattleHookSlots(requirements);
        CallId = Guid.NewGuid();
        StartedEntry = null;
        SourceRequestId = sourceRequestId;
        ScriptSuccess = true;
        _currentEquipPart = -1;
        _unboundIdleCount = 0;
        Caller = resolvedCaller;
        LastCaller = Caller;
        _startedScriptEntry = sourceAddress;
        ReturnEntry = _address = sourceAddress;
        Context = Context with { DelayMilliseconds = 24 };
        EventsLog.ScriptStarted(_logger, sourceAddress, Caller);
        Continue();
    }

    private void SeedBattleHookSlots(EntryRequirementsCollector requirements)
    {
        // Only a fully validated, structurally reached battle may initialize its Name-owned slots.
        // Query/construction/no-battle calls never enter this write path; a stored zero stays zero.
        if (_world is not null && _battleContent is not null && requirements.Teams.Count != 0)
        {
            foreach (var player in _battleContent.Players)
            {
                if (player.NameObjectId is not int nameObjectId) continue;
                if (!_world.ObjectScripts.TryGetValue((nameObjectId, 0), out _))
                    _world.SetObjectScript(nameObjectId, player.FriendDeathScript, 0);
                if (!_world.ObjectScripts.TryGetValue((nameObjectId, 1), out _))
                    _world.SetObjectScript(nameObjectId, player.DyingScript, 1);
            }
        }
    }

    private TriggerEventEntry ValidateSelectedStart(string fileId, string entryId, int caller,
        EntryRequirementsCollector? requirements = null)
    {
        if (BlocksSceneUpdates) throw new InvalidOperationException("A trigger call is already active.");
        if (caller is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(caller));
        var entry = _events.GetEntry(fileId, entryId);
        if (entry.Kind != "trigger") throw new InvalidDataException($"{fileId}.json entry {entryId} @{entry.SourceAddress:X4}: auto context is unsupported.");
        ValidateCapabilityClosure(entry.SourceAddress, TriggerScriptContext.Event, requirements, caller == 65535 ? LastCaller : caller);
        return entry;
    }

    private void StartCall(string fileId, string entryId, int caller, Guid? sourceRequestId)
    {
        var requirements = new EntryRequirementsCollector();
        var entry = ValidateSelectedStart(fileId, entryId, caller, requirements);
        SeedBattleHookSlots(requirements);
        CallId = Guid.NewGuid();
        StartedEntry = entry;
        SourceRequestId = sourceRequestId;
        ScriptSuccess = true;
        _currentEquipPart = -1;
        _unboundIdleCount = 0;
        Caller = caller == 65535 ? LastCaller : caller;
        LastCaller = Caller;
        _startedScriptEntry = entry.SourceAddress;
        ReturnEntry = _address = entry.SourceAddress;
        Context = Context with { DelayMilliseconds = 24 };
        EventsLog.ScriptStarted(_logger, entry.SourceAddress, Caller);
        Continue();
    }

    /// <summary>Accepts only the current, actually completed display; stale or premature receipts are inert.</summary>
    public bool AcknowledgeDisplay(Guid requestId)
    {
        if (Phase != TriggerScriptPhase.WaitingForDisplay || PendingDisplay is not { } request || request.Id != requestId || request.Display.Current.Phase != DialogueDisplayPhase.Completed)
            return false;
        Context = Context with { Color = request.Display.TextColor, DelayMilliseconds = request.Display.DelayMilliseconds };
        PendingDisplay = null;
        Continue();
        return true;
    }

    /// <summary>Only this request's settled lifecycle completion can release the event; presentation timing belongs to the host.</summary>
    public bool AcknowledgeBattle(Guid requestId, BattleResult? completion) =>
        AcknowledgeBattle(requestId, completion, null, null);

    /// <summary>Commit an already presented private canvas with its owned result, before the outer script resumes.</summary>
    public bool AcknowledgeBattle(Guid requestId, BattleResult? completion, IndexedCanvas64K? presentedCanvas) =>
        AcknowledgeBattle(requestId, completion, presentedCanvas, null);

    /// <summary>Commit an already presented private canvas and audio receipt with its owned result, before the outer script resumes.</summary>
    public bool AcknowledgeBattle(Guid requestId, BattleResult? completion, IndexedCanvas64K? presentedCanvas,
        BattlePresentedAudio? presentedAudio)
    {
        if (Phase != TriggerScriptPhase.WaitingForBattle || PendingBattle is not { } request || request.Id != requestId
            || _mergedBattleRequestId == requestId || !request.Session.OwnsResult(completion)) return false;
        if (presentedAudio is not null && presentedAudio.RequestId != requestId) return false;
        MergeBattleResult(request, completion!, presentedCanvas, presentedAudio);
        // script.c 0x0007: the next instruction may itself start another battle.
        if (_world is not null) _world.AutoBattle = false;
        // The reload diagnostic carries the enemy team/context of the battle that actually lost.
        if (completion!.Outcome == ClassicBattlePhase.Lost) _lostBattleContext = (request.EnemyTeamId, request.IsBoss);
        // script.c 0x0007: kBattleResultLost jumps operand[1] when present, kBattleResultFleed
        // jumps operand[2] (the authored flee target), and every other result continues at next.
        _address = completion!.BranchAddress;
        PendingBattle = null;
        Continue();
        return true;
    }

    /// <summary>Only the world's update owner may receipt a scene wait tick; premature, stale or
    /// duplicate ticks are inert. The world tick itself runs before this receipt.</summary>
    public bool AcknowledgeSceneWait(Guid requestId)
    {
        if (Phase != TriggerScriptPhase.WaitingForSceneWait || PendingSceneWait is not { } request || request.Id != requestId)
            return false;
        if (--request.FramesRemaining > 0) return false;
        PendingSceneWait = null;
        Continue();
        return true;
    }

    /// <summary>Receipts one actually-advanced movement step; only arrival completes the request,
    /// premature or duplicate receipts are inert.</summary>
    public bool AcknowledgeMovement(Guid requestId, bool arrived)
    {
        if (Phase != TriggerScriptPhase.WaitingForMovement || PendingMovement is not { } request || request.Id != requestId)
            return false;
        // Premature receipts are rejected against the world itself: only an object/party actually at
        // the target words completes the movement, never a claimed arrival.
        if (!arrived) return false;
        bool atTarget = _world is not null && (request.Kind == TriggerMovementKind.NpcWalk
                ? _world.Find(request.ObjectId) is { } obj && obj.X == request.TargetX && obj.Y == request.TargetY
                : _world.Leader.X == request.TargetX && _world.Leader.Y == request.TargetY);
        if (!atTarget) return false;
        _address = request.NextAddress;
        PendingMovement = null;
        Continue();
        return true;
    }

    /// <summary>Receipts the host's completed redraw/fade/magic-cast presentation exactly once.</summary>
    public bool AcknowledgeTransition(Guid requestId)
    {
        if (Phase != TriggerScriptPhase.WaitingForTransition || PendingTransition is not { } request || request.Id != requestId)
            return false;
        if (request.MagicCastSegment is not null)
            ActiveBattle?.MarkFightersUpdated();
        PendingTransition = null;
        Continue();
        return true;
    }

    /// <summary>Receipts the host's closed shop menu exactly once; only the current parked
    /// request releases the call (uigame.c PAL_BuyMenu/PAL_SellMenu return when the player
    /// cancels), and stale or premature receipts stay inert.</summary>
    public bool AcknowledgeShop(Guid requestId)
    {
        if (Phase != TriggerScriptPhase.WaitingForShop || PendingShopRequest is not { } request || request.Id != requestId)
            return false;
        PendingShopRequest = null;
        Continue();
        return true;
    }

    /// <summary>Receipts the host's PAL_ConfirmMenu (0x000A) result: confirmed=true advances to
    /// YesAddress (next), confirmed=false jumps to NoAddress (operand[0]).</summary>
    public bool AcknowledgeConfirm(Guid requestId, bool confirmed)
    {
        if (Phase != TriggerScriptPhase.WaitingForConfirm || PendingConfirm is not { } request || request.Id != requestId)
            return false;
        _address = confirmed ? request.YesAddress : request.NoAddress;
        PendingConfirm = null;
        Continue();
        return true;
    }

    /// <summary>Receipts completion of the parked 0x00A0 ending sequence once EndingSequenceSession.IsCompleted.</summary>
    public bool AcknowledgeEnding(Guid requestId)
    {
        if (Phase != TriggerScriptPhase.WaitingForEnding || PendingEnding is not { } request || request.Id != requestId)
            return false;
        if (!request.Session.IsCompleted)
            throw new InvalidOperationException("Cannot acknowledge ending before EndingSequenceSession has completed.");
        PendingEnding = null;
        EndingCompleted = true;
        Complete();
        return true;
    }

    /// <summary>Runs the paused battle's role-hook script with the formal caller semantics (the dying
    /// member's role, or the coverer's role for a friend death). The outer call stays parked on its
    /// startBattle command; preflight covers every random branch before any side effect.</summary>
    public void StartBattleHook()
    {
        if (Phase != TriggerScriptPhase.WaitingForBattle || _setupLifecycle is null)
            throw new InvalidOperationException("No battle is waiting for this trigger call.");
        if (_battleHook is not null) throw new InvalidOperationException("A battle role hook is already running.");
        var hook = PendingBattleHook ?? throw new InvalidOperationException("The waiting battle has no pending role hook.");
        ValidateCapabilityClosure(hook.ScriptAddress, TriggerScriptContext.RoleHook, null, hook.RoleId);
        var hookPlayer = _battleScriptState is null ? _battleContent!.Players[hook.PartyIndex]
            : _battleContent!.Players.Single(player => player.RoleId == hook.RoleId);
        int? hookName = hookPlayer.NameObjectId is null ? null
            : _battleScriptState is null ? hookPlayer.NameObjectId
            : (_roleLiveState!.Roles[hook.RoleId].NameWord is int nw and > 0 ? nw : hookPlayer.NameObjectId);
        _battleHookOwner = (_world is not null || _battleScriptState is not null) && hookName is int nameObjectId
            ? new CapturedBattleHookOwner(nameObjectId, hook.Kind == ClassicBattleHookKind.FriendDeath ? 0 : 1, hook.ScriptAddress)
            : null;
        _battleHook = hook;
        _parkedCaller = Caller;
        EnterBattleOwnedInvocation();
        // script.c PAL_RunTriggerScript entry: wNextScriptEntry starts at this entry, the dialog
        // delay returns to its default and g_fScriptSuccess is reset for this invocation.
        _hookReturnEntry = hook.ScriptAddress;
        ScriptSuccess = true;
        Context = Context with { DelayMilliseconds = 24 };
        LastCaller = Caller = hook.RoleId;
        _address = hook.ScriptAddress;
        Continue();
    }

    /// <summary>Runs the paused battle's enemy post-victory script (battle.c 1334-1337) with the enemy
    /// slot as its caller. The outer call stays parked on its startBattle command; preflight covers
    /// every random branch before any side effect.</summary>
    public void StartBattleEndScript()
    {
        if (Phase != TriggerScriptPhase.WaitingForBattle || _setupLifecycle is null)
            throw new InvalidOperationException("No battle is waiting for this trigger call.");
        if (_battleHook is not null || _battleEndScript is not null)
            throw new InvalidOperationException("A battle script is already running.");
        var script = _setupLifecycle.PendingBattleEndScript
            ?? throw new InvalidOperationException("The waiting battle has no pending enemy battle-end script.");
        ValidateCapabilityClosure(script.ScriptAddress, TriggerScriptContext.BattleEnd, null, script.EnemySlot);
        _battleEndScript = script;
        _parkedCaller = Caller;
        EnterBattleOwnedInvocation();
        // The enemy post-victory script is its own PAL_RunTriggerScript invocation: same entry
        // globals as any trigger entry, and its returned entry is not consumed by battle.c.
        ScriptSuccess = true;
        Context = Context with { DelayMilliseconds = 24 };
        LastCaller = Caller = script.EnemySlot;
        _address = script.ScriptAddress;
        Continue();
    }

    private void ValidateCapabilityClosure(int address, TriggerScriptContext context, EntryRequirementsCollector? requirements = null,
        int? caller = null) =>
        ValidateCapabilityClosure(_events, _language, _battleContent, BattleRoles, Context.Color, address, requirements, context,
            rejectMappedBattlesWithoutWorld: _world is null && _battleScriptState is null, validateNameMappings: true,
            currentObjectScripts: _world?.ObjectScripts ?? _battleScriptState?.ObjectScripts,
            rejectObjectScriptWithoutWorld: _world is null && _battleScriptState is null,
            hasCashOwner: CashLiveState is not null, hasInventoryOwner: InventoryLiveState is not null,
            equipmentState: EquipmentState,
            hasRemovalOwners: InventoryLiveState is not null && EquipmentState is not null && (_roleLiveState ?? _world?.RoleLiveState) is not null && PartyPoisons is not null,
            removalPartyMatchesWorld: _world is null || PartyPoisons is not null && PartyPoisons.PartyRoleIds.SequenceEqual(_world.PartyRoles),
            world: _world, caller: caller, hasRandom: _battleRandom is not null || _battleContent is not null,
            hasRoleOwner: (_roleLiveState ?? _world?.RoleLiveState) is not null,
            hasEquipmentOwner: EquipmentState is not null,
            hasPoisonOwner: PartyPoisons is not null,
            hasCollectTransformItems: StoreZeroItems is { Count: > 0 },
            hasBattle: ActiveBattle is not null, battleScriptState: _battleScriptState,
            missingReplayMagicTable: _isEquipmentReplay && MagicTable is null);

    internal sealed class EntryRequirementsCollector
    {
        internal readonly List<TriggerDisplayRequirement> Displays = new();
        internal readonly HashSet<int> Portraits = new();
        internal readonly HashSet<int> Teams = new();
    }

    // Static-closure walk node. The frame trail mirrors the interpreter's 0x0004 stack so a nested
    // entry resumes its caller's own continuation, while EndSlot marks which enemy end script's
    // invocation (battle.c 1334-1337) a work item belongs to.
    private sealed class WalkFrame(int continuation, int? caller, WalkFrame? next)
    {
        public int Continuation { get; } = continuation;
        public int? Caller { get; } = caller;
        public WalkFrame? Next { get; } = next;
    }
    private readonly record struct WalkState(int Address, TriggerScriptContext Context, int? Caller, int? Last,
        WalkFrame? Frames, int? EndSlot);

    internal static void ValidateCapabilityClosure(TriggerEventCollection events, DialogueLanguagePackage language,
        TriggerBattleContent? battleContent, IReadOnlyDictionary<int, BattleRoleSnapshot>? battleRoles, int color, int address,
        EntryRequirementsCollector? requirements = null, TriggerScriptContext context = TriggerScriptContext.Event,
        bool rejectMappedBattlesWithoutWorld = false, bool validateNameMappings = false,
        IReadOnlyDictionary<(int ObjectId, int SlotIndex), int>? currentObjectScripts = null,
        bool rejectObjectScriptWithoutWorld = false, bool hasCashOwner = false, bool hasInventoryOwner = false,
        BattleEquipmentState? equipmentState = null, bool hasRemovalOwners = false, bool removalPartyMatchesWorld = true,
        DynamicEventWorld? world = null, int? caller = null, bool hasRandom = false,
        bool hasRoleOwner = false, bool hasEquipmentOwner = false, bool hasPoisonOwner = false,
        bool hasCollectTransformItems = false, bool hasBattle = false, BattleScriptState? battleScriptState = null,
        bool missingReplayMagicTable = false)
    {
        bool rngAvailable = hasRandom || battleContent is not null;
        var sharedCaps = new SharedValidationCapabilities(
            HasWorld: world is not null || battleScriptState is not null,
            HasCashOwner: hasCashOwner,
            HasInventoryOwner: hasInventoryOwner,
            HasRandom: rngAvailable,
            RejectObjectScriptWithoutWorld: rejectObjectScriptWithoutWorld,
            HasRoleOwner: hasRoleOwner,
            HasEquipmentOwner: hasEquipmentOwner || equipmentState is not null,
            HasPoisonOwner: hasPoisonOwner,
            HasCollectTransformItems: hasCollectTransformItems,
            HasBattle: hasBattle);
        // The walk models both words a recursive invocation carries: wEventObjectID (the current
        // caller, which owns idle counters) and wLastEventObject (script.c 3163-3182). A 0x0004
        // operand 0xFFFF resolves the callee from the last event object, and a return restores only
        // the caller, so a caller continuation keeps the callee word as its last event object.
        var pending = new Stack<WalkState>();
        // Each (address, context, caller, last) is validated once; the frame trail only steers how a
        // nested frame's end resumes, so a recursive call graph still terminates while the callee is
        // expanded before its own caller continuation is revisited.
        var visited = new HashSet<(int Address, TriggerScriptContext Context, int? Caller, int? Last)>();
        // script.c 3163-3182/3263-3267: the event continuation resumes after the battle settles and
        // wLastEventObject keeps whatever battle-owned invocation ran last -- fight.c 768-880 enters
        // its role hook and battle.c 1334-1337 its enemy end script with the hook role / enemy slot
        // as both words, and a return never restores the last word. Those entries and their nested
        // callee words are collected while the worklist drains and then re-walked as post-battle last
        // words, so a 0xFFFF call in the continuation is preflighted against every owner the battle
        // can leave behind instead of only the pre-battle word (which would let a battle start and
        // then fail, or reject a script whose real owner is legal).
        var postBattleContinuations = new Queue<(int Address, int? Caller, WalkFrame? Frames, int? EndSlot)>();
        var postBattleSeen = new HashSet<(int Address, int? Caller, int Last)>();
        // Role hooks run with their member's word (fight.c 768-880) and any of their nested 0x0004
        // callee words can be the last one written before the hook returns. battle.c 1334-1337 runs
        // the enemy end scripts in slot order, so only the last authored one can survive; a loss or
        // flee continuation cannot see it at all.
        var hookOwnedLasts = new HashSet<int>();
        // battle.c 1334-1337 runs its enemy end scripts in slot order: only the final authored slot's
        // invocation survives in wLastEventObject, including any nested 0x0004 callee word it ran.
        var battleEndOwnedLasts = new Dictionary<int, HashSet<int>>();
        // Per-walk candidates, not a live bank: a write can precede discovery of its battle/Name.
        var hookWrites = new Dictionary<(int ObjectId, int SlotIndex), List<TriggerCommand>>();
        var relevantHookKeys = new HashSet<(int ObjectId, int SlotIndex)>();
        var hookRoots = new HashSet<(int ObjectId, int SlotIndex, int Entry)>();
        // fight.c 768-880 runs each hook with its member's RoleId; a counted gate inside a hook
        // resolves the counter owner from that caller word, not from the event caller.
        var hookCallers = new Dictionary<(int ObjectId, int SlotIndex), int>();
        pending.Push(new WalkState(address, context, caller, caller, null, null));
        while (pending.TryPop(out var item) || ExpandPostBattle(out item))
        {
            address = item.Address;
            if (address == 0)
            {
                // script.c's loop exits on word zero, which returns a nested frame to its caller.
                if (item.Frames is { } zeroFrame)
                    pending.Push(item with { Address = zeroFrame.Continuation, Caller = zeroFrame.Caller, Frames = zeroFrame.Next });
                continue;
            }
            if (!visited.Add((address, item.Context, item.Caller, item.Last))) continue;
            // Collect every word a role hook can leave in wLastEventObject: its own entry caller and
            // each nested 0x0004 callee caller, both of which appear as a RoleHook work item's caller.
            if (item.Context == TriggerScriptContext.RoleHook && item.Caller is int hookWord)
                hookOwnedLasts.Add(hookWord);
            // The same trailing-word rule applies inside the enemy end script that actually runs last.
            if (item.EndSlot is int endSlot && item.Caller is int endWord)
            {
                if (!battleEndOwnedLasts.TryGetValue(endSlot, out var endWords))
                    battleEndOwnedLasts.Add(endSlot, endWords = new HashSet<int>());
                endWords.Add(endWord);
            }
            var command = events.CommandAt(address);
            if (command.IsContentOnly || (command.Op is "changeCash" or "halveCash" && !hasCashOwner)
                || (command.Op is "addItem" or "itemShortageJump" && !hasInventoryOwner))
                throw new InvalidDataException($"{command.Position}: content-only command '{command.Op}' is unsupported in trigger context {item.Context}."
                    + (command.Op is "changeCash" or "halveCash" ? " An explicit cash owner is required." : "")
                    + (command.Op is "addItem" or "itemShortageJump" ? " An explicit inventory owner is required." : ""));
            if (item.Context == TriggerScriptContext.RoleHook && item.Caller is int hookCaller
                && (battleRoles is null || !battleRoles.ContainsKey(hookCaller)))
                // fight.c 768-880 always invokes a role hook with a real party role word; a call
                // operand that names someone else must fail before any prefix display or effect.
                throw new InvalidDataException($"{command.Position}: role hook caller {hookCaller} is not a battle participant.");
            if (battleScriptState is not null && command.Op is "requestReload" or "quitGame")
                RejectPrivateExternalInput(command);
            // 0x0088 must not spend shared cash without publishing the matching damage row.
            if (command.Op == "setMagicBaseDamageByCash" && hasCashOwner && missingReplayMagicTable)
                throw new InvalidDataException($"{command.Position}: setMagicBaseDamageByCash requires a magic table during equipment replay.");
            if (command.Op == "removeItem")
            {
                if (!hasRemovalOwners)
                    throw new InvalidDataException($"{command.Position}: content-only command 'removeItem' is unsupported in trigger context {item.Context}. Explicit inventory, equipment, live-role and poison owners are required.");
                if (!removalPartyMatchesWorld)
                    throw new InvalidDataException($"{command.Position}: removeItem poison party must match the bound world's current party order.");
            }
            if (command.Op is "showBuyMenu" or "showSellMenu")
            {
                // #217 script.c 0x0026/0x0027: the shop menus park the script while the host runs
                // PAL_BuyMenu/PAL_SellMenu; the authored shop context and both shared owners must
                // exist up front, and a buy menu's store row must be declared, so a broken shop
                // reference rejects before any cash or inventory write.
                if (battleContent is null || battleContent.ShopObjects.Count == 0)
                    throw new InvalidDataException($"{command.Position}: {command.Op} requires the authored shop objects.");
                if (command.Op == "showBuyMenu" && battleContent.Stores.Count == 0)
                    throw new InvalidDataException($"{command.Position}: showBuyMenu requires the authored store rows and shop objects.");
                if (!hasCashOwner || !hasInventoryOwner)
                    throw new InvalidDataException($"{command.Position}: {command.Op} requires explicit cash and inventory owners.");
                if (command.Op == "showBuyMenu" && !battleContent.Stores.ContainsKey(command.StoreId))
                    throw new InvalidDataException($"{command.Position}: showBuyMenu store {command.StoreId} is not authored.");
                if (battleScriptState is not null) RejectPrivateExternalInput(command);
                pending.Push(item with { Address = Next(command) });
                continue;
            }
            if (command.Op is "goto" or "call" or "advanceEntry" || command.Op == "end")
            {
                // script.c 0x0000-0x0004/0x0008: end keeps/advances/redirects the frame, goto jumps
                // and call runs a nested frame. A counted gate needs the caller's event-object counter,
                // checked here before any side effect; limit zero never touches a counter.
                if (command.Op is "goto" or "end") ValidateCountedGate(command, item.Caller);
                int target = command.Op is "goto" or "call" || command.Op == "end" && command.Mode == "redirect"
                    ? events.ResolveControlTarget(command) : 0;
                switch (command.Op)
                {
                    case "end" when command.Mode is "keep" or "advance":
                        // The frame ends; advance only publishes its own return entry, and a return
                        // restores the caller word but never wLastEventObject.
                        if (item.Frames is { } popped)
                            pending.Push(item with { Address = popped.Continuation, Caller = popped.Caller, Frames = popped.Next });
                        break;
                    case "end":
                        // script.c 0x0002: a successful gate ends the frame, a failed one falls through.
                        if (command.Limit != 0) pending.Push(item with { Address = Next(command) });
                        if (item.Frames is { } redirected)
                            pending.Push(item with { Address = redirected.Continuation, Caller = redirected.Caller, Frames = redirected.Next });
                        break;
                    case "goto":
                        // script.c 3196/3241-3255: word zero ends the invocation, so a callee's
                        // goto word zero returns to its caller continuation instead of jumping;
                        // an idle-gate failure still resumes the authored successor.
                        if (target != 0) pending.Push(item with { Address = target });
                        else if (item.Frames is { } ended)
                            pending.Push(item with { Address = ended.Continuation, Caller = ended.Caller, Frames = ended.Next });
                        if (command.Limit != 0) pending.Push(item with { Address = Next(command) });
                        break;
                    case "call":
                        // Operand1 is a literal caller; word zero inherits the current one and word
                        // 0xFFFF resolves to the last event object inside the nested entry (never a
                        // literal participant word). The callee keeps the frame context and the
                        // caller continues at its successor, which keeps the callee word as the last
                        // event object because a return never restores wLastEventObject.
                        int? callee = command.EventObjectId switch
                        {
                            0 => item.Caller,
                            0xffff => item.Last,
                            _ => command.EventObjectId,
                        };
                        // The successor is walked with the callee word (the value it holds when the
                        // callee returns without another call), while the frame below also resumes
                        // there with whatever word the callee actually leaves, so a battle-owned last
                        // word or a deeper callee word reaches the caller's own 0xFFFF call.
                        pending.Push(item with { Address = Next(command), Last = callee });
                        if (target != 0)
                            pending.Push(item with
                            {
                                Address = target, Caller = callee, Last = callee,
                                Frames = new WalkFrame(Next(command), item.Caller, item.Frames),
                            });
                        break;
                    default: // advanceEntry 0x0008
                        if (command.Source.Opcode != 0x0008)
                            throw new InvalidDataException($"{command.Position}: advanceEntry 0x{command.Source.Opcode:X4} belongs to the auto switch, not the trigger switch.");
                        pending.Push(item with { Address = Next(command) });
                        break;
                }
                continue;
            }
            if (command.Op == "startBattle" && battleContent is not null && item.Context == TriggerScriptContext.Event)
            {
                var activeParty = battleContent.IsFullRoster && world is not null ? world.PartyRoles : null;
                var candidatePlayers = battleContent.SettledPlayers(battleRoles!, useCurrentEquipment: equipmentState is not null, partyRoleIds: activeParty);
                if (rejectMappedBattlesWithoutWorld && candidatePlayers.Any(player => player.NameObjectId.HasValue))
                    throw new InvalidDataException($"{command.Position}: a Name-mapped battle requires a bound world.");
                if (validateNameMappings && candidatePlayers.Any(player => player.NameObjectId.HasValue))
                {
                    if (candidatePlayers.Any(player => !player.NameObjectId.HasValue))
                        throw new InvalidDataException($"{command.Position}: nameObjectId must be declared together for all players.");
                    foreach (var player in candidatePlayers)
                        if (player.NameObjectId is < 0 or > 65535)
                            throw new InvalidDataException($"{command.Position}: nameObjectId must be a WORD (0..65535).");
                    // TriggerBattleContent admits one to three active players; equal Names own every
                    // shared slot, so all same-name members must declare identical hook seeds.
                    foreach (var group in candidatePlayers.Where(p => p.NameObjectId.HasValue)
                        .GroupBy(p => p.NameObjectId!.Value))
                    {
                        if (group.Any(p => p.DyingScript != group.First().DyingScript))
                            throw new InvalidDataException($"{command.Position}: players with the same nameObjectId must declare identical dyingScript seeds.");
                        if (group.Any(p => p.FriendDeathScript != group.First().FriendDeathScript))
                            throw new InvalidDataException($"{command.Position}: players with the same nameObjectId must declare identical friendDeathScript seeds.");
                    }
                }
                try { battleContent.Validate(command.EnemyTeamId, battleRoles!, equipmentState, activeParty, enableCombatScripts: battleContent.IsFullRoster); }
                catch (InvalidDataException exception) { throw new InvalidDataException($"{command.Position}: {exception.Message}", exception); }
                requirements?.Teams.Add(command.EnemyTeamId);
                pending.Push(item with { Address = Next(command) });
                if (command.LossAddress is { } loss) pending.Push(item with { Address = loss });
                if (command.FleeAddress is { } flee) pending.Push(item with { Address = flee });
                // fight.c 768-880: preflight the party's current Name-owned hook entries. A stored
                // entry (including disabled WORD 0) wins; only a missing key uses the declared seed.
                foreach (var player in candidatePlayers)
                {
                    int friendDeath = player.FriendDeathScript, dying = player.DyingScript;
                    if (currentObjectScripts is not null && player.NameObjectId is int nameObjectId)
                    {
                        if (currentObjectScripts.TryGetValue((nameObjectId, 0), out var friendEntry)) friendDeath = friendEntry;
                        if (currentObjectScripts.TryGetValue((nameObjectId, 1), out var dyingEntry)) dying = dyingEntry;
                    }
                    if (player.NameObjectId is int hookName)
                    {
                        hookCallers[(hookName, 0)] = player.RoleId;
                        hookCallers[(hookName, 1)] = player.RoleId;
                        PushHookCandidate((hookName, 0), command.Position, friendDeath, player.RoleId);
                        PushHookCandidate((hookName, 1), command.Position, dying, player.RoleId);
                        ActivateHookKey((hookName, 0));
                        ActivateHookKey((hookName, 1));
                    }
                    else
                    {
                        if (friendDeath != 0) PushHook(events, pending, command.Position, friendDeath, player.RoleId);
                        if (dying != 0) PushHook(events, pending, command.Position, dying, player.RoleId);
                    }
                }
                // battle.c 1334-1337: every enemy slot's post-victory script runs after the growth
                // settlement; the whole closure (both random branches included) is preflighted here.
                int? finalEndSlot = null;
                foreach (var (enemy, slot) in battleContent.Enemies(command.EnemyTeamId).Select((enemy, slot) => (enemy, slot)))
                    if (enemy.BattleEndScript != 0)
                    {
                        finalEndSlot = slot;
                        PushScript(events, pending, command.Position, enemy.BattleEndScript, TriggerScriptContext.BattleEnd, slot);
                    }
                // The whole remaining caller chain is re-walked for each owner a battle-owned
                // invocation can leave in wLastEventObject, so a 0xFFFF call reached after the
                // enclosing 0x0004 frame returns is preflighted against the runtime owner too. The
                // deferred walk runs once the hooks and end scripts above have been observed; only
                // the normal settlement can have run an end script, while a loss or a flee can still
                // have run a role hook.
                postBattleContinuations.Enqueue((Next(command), item.Caller, item.Frames, finalEndSlot));
                if (command.LossAddress is { } lossTarget) postBattleContinuations.Enqueue((lossTarget, item.Caller, item.Frames, null));
                if (command.FleeAddress is { } fleeTarget) postBattleContinuations.Enqueue((fleeTarget, item.Caller, item.Frames, null));
            }
            else if (command.Op == "confirmNoJump")
            {
                // script.c 0x000A: both Yes (next) and No (operand[0]) branches are reachable.
                pending.Push(item with { Address = Next(command) });
                pending.Push(item with { Address = command.TargetAddress!.Value });
            }
            else if (command.Op == "randomJump" && rngAvailable)
            {
                // script.c 3301: both the rate-miss successor and the jump target are real branches.
                pending.Push(item with { Address = Next(command) });
                pending.Push(item with { Address = command.TargetAddress!.Value });
            }
            else if (command.Op == "randomBranch" && rngAvailable)
            {
                // script.c 0x00A2: jumps to addr + 1 + RandomLong(0, count - 1), covering all count successors.
                int branchCount = Math.Max(1, command.Frames);
                if (command.Position.SourceAddress + branchCount >= events.InstructionCount)
                    throw new InvalidDataException($"{command.Position}: randomBranch count {command.Frames} exceeds instructionCount {events.InstructionCount}.");
                for (int offset = 1; offset <= branchCount; offset++)
                    pending.Push(item with { Address = command.Position.SourceAddress + offset });
            }
            else if (command.Op is "changeCash" or "itemShortageJump")
            {
                // Check both branches without reading/mutating cash or inventory, even when
                // the current balance/count would make one branch unreachable.
                pending.Push(item with { Address = Next(command) });
                pending.Push(item with { Address = command.TargetAddress!.Value });
            }
            else if (command.Op == "removeItem")
            {
                // A null shortage target permits partial removal; a reference adds a second arm.
                // Never prune either arm from current stock or simulate equipment writes here.
                pending.Push(item with { Address = Next(command) });
                if (command.TargetAddress is int shortage) pending.Push(item with { Address = shortage });
            }
            else if (command.Op is "setMusic" or "fadeToRed" or "halveCash" or "addItem" or "waitForAnyKey" or "delay")
            {
                pending.Push(item with { Address = Next(command) });
            }
            else if (command.Op == "setObjectScript")
            {
                if (rejectObjectScriptWithoutWorld)
                    throw new InvalidDataException($"{command.Position}: setObjectScript requires a bound world.");
                if (command.SlotIndex is 0 or 1)
                {
                    var key = (command.ObjectId, command.SlotIndex);
                    if (!hookWrites.TryGetValue(key, out var writes)) hookWrites.Add(key, writes = new());
                    writes.Add(command);
                    if (relevantHookKeys.Contains(key))
                        PushHookCandidate(key, command.Position, command.Value, hookCallers[key]);
                }
                pending.Push(item with { Address = Next(command) });
            }
            else if (command.Op is "walkStep" or "face" or "setState" or "hide" or "setTriggerMode"
                or "setSceneScripts" or "setPartyPos" or "setPartyFacing"
                or "waitUpdate" or "redraw" or "fadeScene" or "markFailed" or "walkTo"
                or "walkToSlow" or "walkToFast" or "walkToFastest"
                or "partyWalkToSlow" or "partyWalkTo" or "partyWalkToFast"
                or "rideEventObjectSlow" or "rideEventObject" or "rideEventObjectFast"
                or "setObjectPosition" or "setObjectPositionRelativeToParty" or "setObjectFacing"
                or "walkNpcStep" or "moveObject" or "setObjectLayer" or "animateObject" or "syncState" or "nullifyObject"
                or "moveParty" or "gatherParty" or "moveViewport" or "setFollower" or "chasePlayer"
                or "pauseEnemyChasing" or "speedUpEnemyChasing" or "setPlayerSprite"
                or "setObjectGesture" or "changeHpMp" or "revivePlayer"
                or "setAutoEntry" or "setTriggerEntry" or "setBattlefield" or "fadeOut" or "fadeIn" or "setParty"
                or "noop" or "setStateRange" or "changeScene" or "changeSceneMap" or "sceneFade" or "fadeToScene"
                or "shakeScreen" or "useDayPalette" or "useNightPalette" or "waveScreen"
                or "toggleDayNightPalette" or "setPalette" or "colorFade" or "backupScreen"
                or "setPlayingRng" or "playRng" or "showFbp" or "showEndingAnimation"
                or "scrollFbp" or "showFbpWithEffectSprite"
                or "setBattleMusic" or "playSound" or "stopMusic" or "playCdMusic" or "showMagicCastAnimation")
            {
                // #52 / M8-3 dynamic-story verbs: non-branching word writes/transitions/movements.
                pending.Push(item with { Address = Next(command) });
            }
            else if (command.Op is "placeUsedItem" or "notFacingObjectJump" or "objectOutOfZoneJump" or "stateMatchJump" or "sceneMatchJump")
            {
                pending.Push(item with { Address = Next(command) });
                pending.Push(item with { Address = command.TargetAddress!.Value });
            }
            else if (command.Op == "teleportParty")
            {
                pending.Push(item with { Address = Next(command) });
                pending.Push(item with { Address = command.TargetAddress!.Value });
                if (world is not null)
                {
                    int onTeleport = world.GetSceneOnTeleport(world.EffectiveSceneId);
                    if (onTeleport != 0)
                        pending.Push(new WalkState(onTeleport, TriggerScriptContext.Event, item.Last, item.Last,
                            new WalkFrame(Next(command), item.Caller, item.Frames), item.EndSlot));
                }
                // Private callers validate the actually selected entry immediately before the
                // call below. Earlier scene/entry writes can change it; unrelated scenes are not roots.
            }
            else if (command.Op is "requestReload" or "quitGame")
            {
                // script.c 0x004E / 0x00A0 stop the whole script; nothing after them runs,
                // so the walk does not continue past the stop boundary.
            }
            else if (command.Op == "boostStat" && item.Context == TriggerScriptContext.RoleHook)
            {
                if (!BattleEquipmentState.SupportsStatBoost(command.StatField))
                    throw new InvalidDataException($"{command.Position}: temporary stat boost field {command.StatField} is not a supported panel word.");
                pending.Push(item with { Address = Next(command) });
            }
            else if (command.Op is "changeHp" or "changeMp" && item.Context == TriggerScriptContext.RoleHook)
            {
                pending.Push(item with { Address = Next(command) });
            }
            else if (command.Op == "showDialog")
            {
                var content = ReadDisplay(events, language, ref address);
                try
                {
                    // Keep the existing language/control rules, on a separate display without production state or RNG.
                    var preview = new DialogueDisplaySession(content.Block, color, 0);
                    while (preview.Current.Phase != DialogueDisplayPhase.Completed) preview.Update(preview.Current.Phase == DialogueDisplayPhase.WaitingForAdvance ? 100u : int.MaxValue, true, true);
                }
                catch (InvalidDataException exception) { throw new InvalidDataException($"{command.Position}: {exception.Message}", exception); }
                requirements?.Displays.Add(new(content.Block, content.References));
                pending.Push(item with { Address = address });
            }
            else if (command.Op == "setDialog" && command.Box is "centerWindow" or "upper" or "lower" or "center")
            {
                if (command.PortraitId != 0) requirements?.Portraits.Add(command.PortraitId);
                pending.Push(item with { Address = Next(command) });
            }
            else if (command.Op == "restoreScreen")
            {
                pending.Push(item with { Address = Next(command) });
            }
            else if (SharedScriptInterpreter.TryValidate(command, events, sharedCaps, $"trigger context {item.Context}",
                nextAddr => pending.Push(item with { Address = nextAddr })))
            {
            }
            else throw new InvalidDataException($"{command.Position}: unsupported trigger command/context '{command.Op}'.");
        }

        void ValidateCountedGate(TriggerCommand command, int? caller)
        {
            if (command.Limit == 0) return;
            // Without a bound caller there is no way to prove the counter owner; counted control
            // flow then stays outside the counter-free contract and Start rechecks the bound
            // owner before any effect. A supplied static world/caller (the story preflight)
            // resolves the same event object the runtime gate will use (script.c 3196/3229).
            if (caller is null)
                throw new InvalidDataException($"{command.Position}: counted {command.Op} requires a bound caller and scene event object.");
            if (world is null && battleScriptState is null)
                throw new InvalidDataException($"{command.Position}: counted {command.Op} requires a bound scene with event object {caller}.");
            if (caller == 0 && world is not null) return;
            if (caller == 0 || world is not null && world.Find(caller.Value) is null
                || battleScriptState is not null && !battleScriptState.HasIdleCounter(caller.Value))
                throw new InvalidDataException($"{command.Position}: counted {command.Op} requires event object {caller} in the bound scene.");
        }

        void PushHookCandidate((int ObjectId, int SlotIndex) key, TriggerPosition position, int entry, int caller)
        {
            if (entry != 0 && hookRoots.Add((key.ObjectId, key.SlotIndex, entry)))
                PushHook(events, pending, position, entry, caller);
        }

        void ActivateHookKey((int ObjectId, int SlotIndex) key)
        {
            // Each of at most four related keys consumes its prior writes once; later writes
            // join the same worklist directly, including those discovered inside new hooks.
            if (!relevantHookKeys.Add(key) || !hookWrites.TryGetValue(key, out var writes)) return;
            foreach (var write in writes) PushHookCandidate(key, write.Position, write.Value, hookCallers[key]);
        }

        bool ExpandPostBattle(out WalkState expanded)
        {
            // Only called once the worklist is empty, so every battle-owned entry and its nested
            // callee caller words have been observed; each queued event continuation is then walked
            // once per possible post-battle last word, resuming through the 0x0004 frames that parked
            // on the battle so their own continuations see that same word. A battle with no hook or
            // end script leaves the pre-battle word, which the eager walk already covers.
            while (postBattleContinuations.TryDequeue(out var continuation))
            {
                foreach (int owner in hookOwnedLasts)
                    PushContinuation(continuation.Address, continuation.Caller, continuation.Frames, owner);
                if (continuation.EndSlot is int endSlot && battleEndOwnedLasts.TryGetValue(endSlot, out var endWords))
                    foreach (int owner in endWords)
                        PushContinuation(continuation.Address, continuation.Caller, continuation.Frames, owner);
                if (pending.TryPop(out expanded)) return true;
            }
            expanded = default;
            return false;

            void PushContinuation(int next, int? caller, WalkFrame? frames, int owner)
            {
                if (postBattleSeen.Add((next, caller, owner)))
                    pending.Push(new WalkState(next, TriggerScriptContext.Event, caller, owner, frames, null));
            }
        }
    }

    private static void PushHook(TriggerEventCollection events, Stack<WalkState> pending,
        TriggerPosition position, int scriptAddress, int caller)
    {
        if (scriptAddress >= events.InstructionCount)
            throw new InvalidDataException($"{position}: role hook address {scriptAddress:X4} is outside the event collection.");
        // fight.c 768-880 enters its own invocation with the hook role as both words.
        pending.Push(new WalkState(scriptAddress, TriggerScriptContext.RoleHook, caller, caller, null, null));
    }

    private static void RejectPrivateExternalInput(TriggerCommand command)
    {
        string category = command.Op is "requestReload" or "quitGame" ? "terminal" : "interactive";
        throw new InvalidDataException($"{command.Position}: unsupported {category} input '{command.Op}' "
            + $"(0x{command.Source.Opcode:X4}) in a private battle script.", new PrivateScriptExternalInputException());
    }

    private static void PushScript(TriggerEventCollection events, Stack<WalkState> pending,
        TriggerPosition position, int scriptAddress, TriggerScriptContext context, int? caller)
    {
        if (scriptAddress >= events.InstructionCount)
            throw new InvalidDataException($"{position}: battle-end script address {scriptAddress:X4} is outside the event collection.");
        // battle.c 1334-1337 enters its own invocation with the enemy slot as both words.
        pending.Push(new WalkState(scriptAddress, context, caller, caller, null,
            context == TriggerScriptContext.BattleEnd ? caller : null));
    }

    private (DialogueMessageBlock Block, IReadOnlyList<TriggerMessageReference> References) ReadDisplay(ref int address) =>
        ReadDisplay(_events, _language, ref address);

    private static (DialogueMessageBlock Block, IReadOnlyList<TriggerMessageReference> References) ReadDisplay(
        TriggerEventCollection events, DialogueLanguagePackage language, ref int address)
    {
        var references = new List<TriggerMessageReference>();
        var parts = new List<DialogueMessagePart>();
        do
        {
            var command = events.CommandAt(address);
            int start = command.MessageId, last = start;
            var position = command.Position;
            address = Next(command);
            while (address != 0)
            {
                var next = events.CommandAt(address);
                if (next.Op == "showDialog" && next.MessageId == last + 1)
                {
                    last = next.MessageId;
                    address = Next(next);
                }
                else if (next.Op == "restoreScreen")
                {
                    // script.c:3127: SLF message blocks span across inline 0x008E (restoreScreen) boundaries.
                    address = Next(next);
                }
                else
                {
                    break;
                }
            }
            try { parts.AddRange(language.Resolve(start, last - start).Parts); }
            catch (InvalidDataException exception) { throw new InvalidDataException($"{position}: {exception.Message}", exception); }
            references.Add(new TriggerMessageReference(position, start, last - start));
        } while (address != 0 && events.CommandAt(address).Op == "showDialog");
        // Range lookup and display line count are independent. Separate ranges do not
        // themselves clear/wait; PAL_ClearDialog/EndDialog provide the final boundary.
        var first = references[0];
        return (new DialogueMessageBlock(first.StartMessageId, first.StartMessageId + first.Span, parts), references.AsReadOnly());
    }

    private int ReadRoleHookScript(ClassicBattlePlayer player, ClassicBattleHookKind kind)
    {
        int slotIndex = kind == ClassicBattleHookKind.FriendDeath ? 0 : 1;
        return player.NameObjectId is int nameObjectId && _world is not null
            && _world.ObjectScripts.TryGetValue((nameObjectId, slotIndex), out int entry)
                ? entry : kind == ClassicBattleHookKind.FriendDeath ? player.FriendDeathScript : player.DyingScript;
    }

    private void ReleaseStandaloneResult()
    {
        _standaloneResult.Dispose();
        _standaloneResult = default;
    }

    private void Continue()
    {
        if (_standaloneResult.Owner is null)
        {
            RunCommands();
            return;
        }
        // An acknowledgement resumes this same invocation. Suspension is not a return.
        try
        {
            RunCommands();
            if (Phase != TriggerScriptPhase.Completed) return;
            _standaloneResult.Complete();
        }
        catch
        {
            ReleaseStandaloneResult();
            throw;
        }
        ReleaseStandaloneResult();
    }

    private void RunCommands()
    {
        while (true)
        {
            if (_address == 0)
            {
                // script.c's loop exits on word zero: a nested call frame returns to its caller and
                // only the outermost frame completes the public call.
                if (EndFrame()) continue;
                CurrentPosition = _events.CommandAt(0).Position;
                Complete();
                return;
            }
            var command = _events.CommandAt(_address);
            CurrentPosition = command.Position;
            SetupInstructionObserved?.Invoke(command.Source, command.Op);
            switch (command.Op)
            {
                case "end" when command.Mode == "keep":
                    if (EndFrame()) continue;
                    Complete();
                    return;
                case "end" when command.Mode == "advance":
                    // script.c 0x0001: the frame returns the instruction after this one.
                    PublishReturn(Next(command));
                    if (EndFrame()) continue;
                    Complete();
                    return;
                case "end" when command.Mode == "redirect":
                    // script.c 0x0002: the counted failure resets the counter and falls through.
                    if (TakeIdleGate(command))
                    {
                        PublishReturn(_events.ResolveControlTarget(command));
                        if (EndFrame()) continue;
                        Complete();
                        return;
                    }
                    _address = Next(command);
                    break;
                case "goto":
                    // script.c 0x0003: an unconditional jump with the same shared idle gate.
                    _address = TakeIdleGate(command) ? _events.ResolveControlTarget(command) : Next(command);
                    break;
                case "call":
                    // script.c 0x0004: each entry resets g_fScriptSuccess, restores the default
                    // dialog delay and advances wLastEventObject; the caller continuation and
                    // caller word stay in this interpreter frame. Operand word zero inherits the
                    // current caller, while 0xFFFF resolves to the global last event object in the
                    // nested entry (wLastEventObject is not restored when the callee returns).
                    int calleeCaller = command.EventObjectId switch
                    {
                        0 => Caller,
                        0xffff => LastCaller,
                        _ => command.EventObjectId,
                    };
                    _callFrames.Push(new CallFrame(Next(command), Caller));
                    Caller = calleeCaller;
                    LastCaller = Caller;
                    ScriptSuccess = true;
                    Context = Context with { DelayMilliseconds = 24 };
                    _address = _events.ResolveControlTarget(command);
                    break;
                case "advanceEntry":
                    // script.c 0x0008: replace the returned entry with the next instruction and continue.
                    if (command.Source.Opcode != 0x0008)
                        throw new InvalidDataException($"{command.Position}: advanceEntry 0x{command.Source.Opcode:X4} belongs to the auto switch, not the trigger switch.");
                    _address = Next(command);
                    PublishReturn(_address);
                    break;
                case "confirmNoJump":
                    // script.c 0x000A: suspend for host PAL_ConfirmMenu; Yes advances, No jumps.
                    PendingConfirm = new TriggerConfirmRequest(Guid.NewGuid(), command.Position, Next(command), command.TargetAddress!.Value);
                    Phase = TriggerScriptPhase.WaitingForConfirm;
                    return;
                case "setDialog":
                    if (command.StartsRngDialog)
                    {
                        _world?.CutsceneCanvas.Backup();
                        _world?.RequestScreenBackup();
                    }
                    SetDialogContext(command);
                    _address = Next(command);
                    break;
                case "randomJump" when _battleRandom is not null:
                    // script.c 3301-3312: the production draw is taken when at or above the rate; the
                    // other successor stays untouched, consuming exactly one draw per jump command.
                    _address = _battleRandom.NextInclusive(1, 100) >= command.Rate ? command.TargetAddress!.Value : Next(command);
                    break;
                case "changeHp" when _battleHook is not null:
                case "changeMp" when _battleHook is not null:
                    if (command.Scope != 0)
                    {
                        bool anyChanged = false;
                        foreach (var player in _setupLifecycle!.Current.Combat.Players)
                        {
                            bool changed = command.Op == "changeHp"
                                ? _setupLifecycle!.ApplyRoleHookHp(player.PartyIndex, command.Amount)
                                : _setupLifecycle!.ApplyRoleHookMp(player.PartyIndex, command.Amount);
                            if (changed) anyChanged = true;
                        }
                        if (command.Op == "changeHp") ScriptSuccess = anyChanged;
                    }
                    else
                    {
                        // script.c 0x001B/0x001C: wEventObjectID names the player role, never the
                        // hook that started the invocation, so a nested callee routes by its caller.
                        int routedParty = HookPartyIndex(command);
                        bool roleHookChanged = command.Op == "changeHp"
                            ? _setupLifecycle!.ApplyRoleHookHp(routedParty, command.Amount)
                            : _setupLifecycle!.ApplyRoleHookMp(routedParty, command.Amount);
                        if (!roleHookChanged) ScriptSuccess = false;
                    }
                    _address = Next(command);
                    break;
                case "boostStat" when _battleHook is not null:
                {
                    int targetPartyIndex = command.RoleOperand == 0
                        ? HookPartyIndex(command)
                        : PartyIndexForRole(command.RoleOperand - 1, command);
                    _setupLifecycle!.ApplyRoleHookStatBoost(targetPartyIndex, command.StatField, command.Amount);
                    _address = Next(command);
                    break;
                }
                case "startBattle" when _battleContent is not null:
                {
                    var configuration = new BattleConfiguration(command.EnemyTeamId, command.IsBoss, _world?.Battlefield ?? 0,
                        Next(command), command.LossAddress, command.FleeAddress, command.BattleSource);
                    BattleStarting?.Invoke(this, configuration);
                    var data = new BattleDataRepository(_battleContent, _events, _language, ObjectTable,
                        EnemyTemplates?.CaptureRecords(), BattlefieldMagicEffects, StoreZeroItems, _loggerFactory);
                    var setup = CaptureBattleSetup(data.DataVersion, configuration);
                    var session = BattleSession.StartPresented(setup, data, _loggerFactory);
                    PendingBattle = new TriggerBattleRequest(Guid.NewGuid(), Caller, command.Position, command.EnemyTeamId, command.IsBoss,
                        Next(command), command.LossAddress, command.FleeAddress, setup, data, session);
                    Phase = TriggerScriptPhase.WaitingForBattle;
                    EventsLog.ScriptBattleRequested(_logger, command.EnemyTeamId, command.IsBoss, Caller);
                    BattleStarted?.Invoke(PendingBattle);
                    return;
                }
                case "removeItem" when InventoryLiveState is not null && EquipmentState is not null && _roleLiveState is not null && PartyPoisons is not null:
                    // script.c 0x0020 does not write ScriptSuccess, even after allowed partial removal.
                    _address = EquipmentState.TryRemoveItem(command.ObjectId, command.Amount, command.TargetAddress is null,
                        InventoryLiveState, _roleLiveState, PartyPoisons) ? Next(command) : command.TargetAddress!.Value;
                    break;
                case "restoreScreen":
                    // script.c 0x008E: PAL_ClearDialog(TRUE) + VIDEO_RestoreScreen + VIDEO_UpdateScreen.
                    Context = Context with { Box = "upper", PortraitId = 0 };
                    ScreenRestoreCount++;
                    _world?.RequestScreenRestore();
                    _address = Next(command);
                    break;
                case "showDialog":
                    var content = ReadDisplay(ref _address);
                    var display = new DialogueDisplaySession(content.Block, Context.Color, 0, Context.DelayMilliseconds, Context.Box);
                    if (display.Current.Phase == DialogueDisplayPhase.Completed && !display.Current.ClearDisplay)
                    {
                        Context = Context with { Color = display.TextColor, DelayMilliseconds = display.DelayMilliseconds };
                        break;
                    }
                    PendingDisplay = new TriggerDialogueRequest(Guid.NewGuid(), Context, content.References, content.Block, display);
                    CurrentPosition = _events.CommandAt(_address).Position;
                    Phase = TriggerScriptPhase.WaitingForDisplay;
                    return;
                case "waitUpdate" when _world is not null || _battleScriptState is not null:
                    // script.c 0x0009: the real scene update advances once per due tick while the
                    // call parks; the world's update owner is the single advancing authority.
                    PendingSceneWait = new TriggerSceneWaitRequest(Guid.NewGuid(), command.Position,
                        command.Frames == 0 ? 1 : command.Frames, command.RunTriggers != 0, command.UpdateGestures != 0);
                    _address = Next(command); // resume after the wait when its frames complete
                    Phase = TriggerScriptPhase.WaitingForSceneWait;
                    return;
                case "redraw" when _world is not null:
                {
                    // script.c 0x0005: when PAL_DialogIsPlayingRNG(), restore RNG backup frame instead of redrawing map
                    // so subsequent 0x0037 playRng overlays on the preserved still frame.
                    bool restoreRngBackup = Context.PlayingRng;
                    ScreenTransitionSpec? fadeInSpec = null;
                    if (restoreRngBackup)
                    {
                        _world.CutsceneCanvas.Restore();
                        _world.RequestScreenRestore();
                    }
                    else if (ActiveBattle is null)
                    {
                        if (command.UpdateGestures != 0)
                            _world.ResetPartyGesturesToStanding();
                        if (_world.NeedToFadeIn)
                        {
                            // script.c 0x0005 -> PAL_MakeScene (scene.c:503-508):
                            // redraw draws the scene and fades the palette back in when NeedToFadeIn is armed.
                            _world.NeedToFadeIn = false;
                            fadeInSpec = ScreenTransitionSpec.FadeIn(1, _world.PaletteId, _world.NightPalette);
                        }
                    }
                    PendingTransition = TriggerTransitionRequest.Redraw(command, restoreRngBackup, fadeInSpec);
                    _address = Next(command);
                    Phase = TriggerScriptPhase.WaitingForTransition;
                    return;
                }
                case "showBuyMenu" when CashLiveState is not null && InventoryLiveState is not null && _battleContent?.ShopObjects.Count > 0:
                    // script.c 0x0026: the script blocks inside PAL_BuyMenu until the player
                    // cancels; the host owns the menu over the shared cash/inventory owners.
                    if (!_battleContent.Stores.TryGetValue(command.StoreId, out _))
                        throw new InvalidDataException($"{command.Position}: showBuyMenu store {command.StoreId} is not authored.");
                    PendingShopRequest = new TriggerShopRequest(Guid.NewGuid(), command.Position, true, command.StoreId);
                    _address = Next(command);
                    Phase = TriggerScriptPhase.WaitingForShop;
                    return;
                case "showSellMenu" when CashLiveState is not null && InventoryLiveState is not null && _battleContent?.ShopObjects.Count > 0:
                    // script.c 0x0027: PAL_SellMenu reads the player's bag (no store row).
                    PendingShopRequest = new TriggerShopRequest(Guid.NewGuid(), command.Position, false, 0);
                    _address = Next(command);
                    Phase = TriggerScriptPhase.WaitingForShop;
                    return;
                case "teleportParty" when _world is not null || _battleScriptState is not null:
                {
                    // script.c 0x0038: synchronously invoke current scene's onTeleport (caller 0xFFFF);
                    // if in battle or no onTeleport script, markFailed and jump to operand[0].
                    int onTeleport = _world is not null ? _world.GetSceneOnTeleport(_world.EffectiveSceneId)
                        : _battleScriptState!.GetSceneOnTeleport(_battleScriptState.EffectiveSceneId);
                    if (PendingBattle is null && _setupLifecycle is null && onTeleport != 0)
                    {
                        if (_battleScriptState is not null)
                            ValidateCapabilityClosure(onTeleport, TriggerScriptContext.Event, caller: LastCaller);
                        _callFrames.Push(new CallFrame(Next(command), Caller));
                        Caller = LastCaller;
                        ScriptSuccess = true;
                        Context = Context with { DelayMilliseconds = 24 };
                        _address = onTeleport;
                    }
                    else
                    {
                        ScriptSuccess = false;
                        _address = command.TargetAddress!.Value;
                    }
                    break;
                }
                default:
                {
                    var ctx = new SharedExecutionContext
                    {
                        IsTrigger = true,
                        Caller = Caller,
                        World = _world,
                        BattleScriptState = _battleScriptState,
                        PlayingRng = Context.PlayingRng,
                        CashLiveState = CashLiveState,
                        InventoryLiveState = InventoryLiveState,
                        Random = _battleRandom,
                        SetMusic = music => Music = music,
                        SetFadedToRed = () => FadedToRed = true,
                        MarkFailed = () => ScriptSuccess = false,
                        SetScriptSuccess = ok => ScriptSuccess = ok,
                        LostBattleContext = _lostBattleContext,
                        RoleLiveState = _roleLiveState ?? _world?.RoleLiveState,
                        EquipmentState = EquipmentState,
                        PartyPoisons = PartyPoisons,
                        ObjectTable = ObjectTable,
                        StoreZeroItems = StoreZeroItems,
                        GetCurrentEquipPart = () => _currentEquipPart,
                        SetCurrentEquipPart = part => _currentEquipPart = part,
                        RunPoisonPlayerScript = RunNestedPoisonPlayerScript,
                        RunPoisonEnemyScript = RunNestedPoisonEnemyScript,
                        RecordTransformedItem = itemId => LastTransformedItemId = itemId,
                        ReplayEquipments = ReplayAllEquipmentsIfBound,
                        Battle = ActiveBattle,
                        MagicTable = MagicTable,
                        EnemyTemplates = EnemyTemplates,
                        BattlefieldMagicEffects = BattlefieldMagicEffects
                    };
                    if (!SharedScriptInterpreter.TryExecute(command, in ctx, out var outcome))
                        throw new InvalidDataException($"{command.Position}: unsupported trigger command/context '{command.Op}'.");
                    if (outcome.LostReload is { } reload)
                    {
                        PendingLostReload = reload;
                        Phase = TriggerScriptPhase.WaitingForLostReload;
                        return;
                    }
                    if (outcome.Ending is { } ending)
                    {
                        PendingEnding = ending;
                        Phase = TriggerScriptPhase.WaitingForEnding;
                        return;
                    }
                    if (outcome.Transition is { } transition)
                    {
                        PendingTransition = transition;
                        _address = outcome.NextAddress;
                        Phase = TriggerScriptPhase.WaitingForTransition;
                        return;
                    }
                    if (outcome.Movement is { } movement)
                    {
                        PendingMovement = movement;
                        Phase = TriggerScriptPhase.WaitingForMovement;
                        return;
                    }
                    _address = outcome.NextAddress;
                    break;
                }
            }
        }
    }

    /// <summary>Battle-owned scripts recurse into PAL_RunTriggerScript with their own script-entry
    /// depth, so the caller's 0x0004 frames are set aside for the duration of the hook/end run.</summary>
    private void EnterBattleOwnedInvocation()
    {
        _parkedCallFrames = _callFrames.ToArray();
        _callFrames.Clear();
    }

    /// <summary>Restores the event's call frames after the battle-owned invocation finishes; a
    /// nested callee inside that invocation already popped its own frames.</summary>
    private void ExitBattleOwnedInvocation()
    {
        if (_parkedCallFrames is null) return;
        for (int i = _parkedCallFrames.Length - 1; i >= 0; i--) _callFrames.Push(_parkedCallFrames[i]);
        _parkedCallFrames = null;
    }

    /// <summary>Pops one script.c 0x0004 call frame; the callee's return entry is discarded and the
    /// caller keeps its own word (wLastEventObject is not restored). False for the outermost frame.</summary>
    private bool EndFrame()
    {
        if (_callFrames.Count == 0) return false;
        _currentEquipPart = -1;
        EndDialog();
        var frame = _callFrames.Pop();
        Caller = frame.Caller;
        _address = frame.Continuation;
        return true;
    }

    private int RunNestedPoisonPlayerScript(int scriptEntry, int roleId)
    {
        if (scriptEntry == 0) return 0;
        if (SetupPrivateNestedRunner is not null) return SetupPrivateNestedRunner(scriptEntry, roleId);
        if (SetupNestedRunner is not null && ActiveBattle is { } battle)
            return SetupNestedRunner(scriptEntry, roleId, battle).NextEntry;
        var nested = _world is not null
            ? new TriggerScriptSession(_events, _language, _world, Context.Color, CashLiveState, InventoryLiveState,
                _battleRandom, _roleLiveState ?? _world.RoleLiveState, EquipmentState, PartyPoisons, ObjectTable, StoreZeroItems)
            : new TriggerScriptSession(_events, _language, Context.Color, CashLiveState, InventoryLiveState,
                _battleRandom, _roleLiveState, EquipmentState, PartyPoisons, ObjectTable, StoreZeroItems);
        nested.MagicTable = MagicTable;
        nested._isEquipmentReplay = _isEquipmentReplay;
        nested.EnemyTemplates = EnemyTemplates;
        nested.BattlefieldMagicEffects = BattlefieldMagicEffects;
        nested.BindBattle(ActiveBattle);
        nested.StartAtAddress(scriptEntry, roleId);
        return nested.ReturnEntry;
    }

    private int RunNestedPoisonEnemyScript(int scriptEntry, int enemySlot)
    {
        if (scriptEntry == 0) return 0;
        if (SetupPrivateNestedRunner is not null) return SetupPrivateNestedRunner(scriptEntry, enemySlot);
        if (SetupNestedRunner is not null && ActiveBattle is { } battle)
            return SetupNestedRunner(scriptEntry, enemySlot, battle).NextEntry;
        var nested = _world is not null
            ? new TriggerScriptSession(_events, _language, _world, Context.Color, CashLiveState, InventoryLiveState,
                _battleRandom, _roleLiveState ?? _world.RoleLiveState, EquipmentState, PartyPoisons, ObjectTable, StoreZeroItems)
            : new TriggerScriptSession(_events, _language, Context.Color, CashLiveState, InventoryLiveState,
                _battleRandom, _roleLiveState, EquipmentState, PartyPoisons, ObjectTable, StoreZeroItems);
        nested.MagicTable = MagicTable;
        nested.EnemyTemplates = EnemyTemplates;
        nested.BattlefieldMagicEffects = BattlefieldMagicEffects;
        nested.BindBattle(ActiveBattle);
        nested.StartAtAddress(scriptEntry, enemySlot);
        return nested.ReturnEntry;
    }

    private void ReplayAllEquipmentsIfBound()
    {
        if (SetupEquipmentReplayer is not null) { SetupEquipmentReplayer(); return; }
        var roles = _roleLiveState ?? _world?.RoleLiveState;
        if (ObjectTable is not null && roles is not null && EquipmentState is not null)
            ReplayEquipments(_events, _language, ObjectTable, roles, EquipmentState, InventoryLiveState,
                PartyPoisons, _world, _battleRandom, CashLiveState, MagicTable, _loggerFactory);
    }

    /// <summary>script.c's wNextScriptEntry is local to each PAL_RunTriggerScript invocation: a
    /// nested call's 0x0001/0x0002/0x0008 never overwrites its caller's word, while the active
    /// root (event call, role hook or battle-end script) keeps its own. The public ReturnEntry is
    /// the selected host entry's word and stays untouched by battle-owned invocations.</summary>
    private void PublishReturn(int value)
    {
        if (_callFrames.Count > 0) return;
        if (_battleHook is not null) { _hookReturnEntry = value; return; }
        if (_battleEndScript is not null) return; // battle.c ignores the returned entry
        ReturnEntry = value;
    }

    /// <summary>script.c 0x001B/0x001C/0x0030 apply the single-role word to wEventObjectID, which
    /// the reference documents as the current player role; a callee's literal caller can therefore
    /// target another participant, and a non-participant caller is rejected before any effect.</summary>
    private int HookPartyIndex(TriggerCommand command) => PartyIndexForRole(Caller, command);

    private int PartyIndexForRole(int roleId, TriggerCommand command)
    {
        foreach (var player in _setupLifecycle!.Current.Combat.Players)
            if (player.RoleId == roleId) return player.PartyIndex;
        throw new InvalidDataException($"{command.Position}: role hook caller {roleId} is not a battle participant.");
    }

    /// <summary>script.c 0x0002/0x0003 idle gate: zero is unconditional, otherwise the caller's
    /// event object counts up to the limit and the first failure resets it and falls through.</summary>
    private bool TakeIdleGate(TriggerCommand command)
    {
        if (command.Limit == 0) return true;
        if (_battleScriptState is not null)
            return _battleScriptState.TakeIdleGate(Caller, command.Limit, command.Position);
        if (Caller == 0 && _world is not null)
        {
            if (++_unboundIdleCount < command.Limit) return true;
            _unboundIdleCount = 0;
            return false;
        }
        var owner = (_world ?? throw new InvalidDataException($"{command.Position}: counted {command.Op} requires a bound scene with event object {Caller}."))
            .Find(Caller) ?? throw new InvalidDataException($"{command.Position}: counted {command.Op} requires event object {Caller} in the bound scene.");
        if (++owner.TriggerIdleCount < command.Limit) return true;
        owner.TriggerIdleCount = 0;
        return false;
    }

    private static int Next(TriggerCommand command) => command.NextAddress
        ?? throw new InvalidDataException($"{command.Position}: execution requires a next command.");

    private void Complete()
    {
        // script.c:3478: g_iCurEquipPart = -1 on every PAL_RunTriggerScript exit.
        _currentEquipPart = -1;
        // A finished role hook resumes its paused battle; a finished enemy post-victory script
        // advances the battle's settlement. The outer call stays parked on its startBattle
        // command and keeps the script's final dialog context (the reference dialog state is global).
        if (_battleHook is not null)
        {
            LastBattleOwnedReturnEntry = _hookReturnEntry;
            if (_battleHookOwner is { } owner)
            {
                if (_world is not null) _world.SetObjectScript(owner.NameObjectId, _hookReturnEntry, owner.SlotIndex);
                else _battleScriptState!.ObjectScripts[(owner.NameObjectId, owner.SlotIndex)] = _hookReturnEntry;
            }
            _battleHookOwner = null;
            _battleHook = null;
            _hookReturnEntry = 0;
            ExitBattleOwnedInvocation();
            if (SetupRoleHookReceipt is not null) SetupRoleHookReceipt();
            else _setupLifecycle!.AcknowledgeRoleHook();
            Caller = _parkedCaller; // the parked outer call keeps its own caller (PAL_RunTriggerScript state)
            Phase = TriggerScriptPhase.WaitingForBattle;
            return;
        }
        if (_battleEndScript is not null)
        {
            _battleEndScript = null;
            ExitBattleOwnedInvocation();
            _setupLifecycle!.AcknowledgeBattleEndScript();
            Caller = _parkedCaller;
            Phase = TriggerScriptPhase.WaitingForBattle;
            return;
        }
        Phase = TriggerScriptPhase.Completed;
        EndDialog();
        EventsLog.ScriptCompleted(_logger, _startedScriptEntry, Phase, ScriptSuccess, ReturnEntry);
    }

    // Only PAL_EndDialog clears the RNG mode; changing boxes does not end the dialogue.
    private void SetDialogContext(TriggerCommand command) => Context = Context with
    {
        Box = command.Box!,
        PortraitId = command.PortraitId,
        Color = command.Color == 0 ? Context.Color : command.Color,
        PlayingRng = Context.PlayingRng || command.StartsRngDialog
    };

    private void EndDialog() =>
        Context = new TriggerDialogueContext("upper", 0, DialogueTextTokenizer.DefaultColor, false, Context.DelayMilliseconds);
}

public sealed record TriggerDialogueContext(string Box, int PortraitId, int Color, bool PlayingRng, int DelayMilliseconds);
/// <summary>The formal music-state transition (script.c 0x0043): the world WORD and its play mode.</summary>
public sealed record TriggerMusicState(int MusicId, int Mode);
/// <summary>The parked 0x004E reload boundary: where it was requested and which enemy team's
/// battle actually lost; EnemyTeamId is null when no lost battle preceded the request.</summary>
public sealed record TriggerLostReloadRequest(TriggerPosition Position, int? EnemyTeamId, bool IsBoss);
/// <summary>The parked 0x0009 scene-updating wait: frames are real update ticks, each advancing
/// the whole scene (vanish countdowns, autos, optional gestures/triggers) before the receipt.</summary>
public sealed class TriggerSceneWaitRequest(Guid id, TriggerPosition position, int framesRemaining, bool runTriggers, bool updateGestures)
{
    public Guid Id { get; } = id;
    public TriggerPosition Position { get; } = position;
    public int FramesRemaining { get; internal set; } = framesRemaining;
    public bool RunTriggers { get; } = runTriggers;
    public bool UpdateGestures { get; } = updateGestures;
}
public enum TriggerMovementKind { NpcWalk, PartyWalk, RideEventObject }

/// <summary>The parked 0x0010/0x0011/0x007C/0x0082/partyWalk/ride counted movement: world tile target in PAL coordinates;
/// the world's update owner advances one step per due tick until arrival.</summary>
public sealed record TriggerMovementRequest(Guid Id, TriggerPosition Position, int ObjectId, int TargetX, int TargetY, int NextAddress,
    int Speed = 3, bool UseFrameParity = false, TriggerMovementKind Kind = TriggerMovementKind.NpcWalk);
/// <summary>The parked presentation transition (0x0005 redraw, 0x0037 playRng, 0x0050/0x0051/0x0073/0x0080/0x008C/0x0093/0x009B fades,
/// 0x004D waitForAnyKey, 0x0085 delay, or 0x0092 showMagicCastAnimation), optionally carrying a unified explicit-time
/// ScreenTransitionSpec, RngPlaybackSpec, or BattleMagicCastSegmentSpec.</summary>
public sealed record TriggerTransitionRequest(Guid Id, TriggerPosition Position, string Kind, int Parameter,
    ScreenTransitionSpec? ScreenTransition = null, RngPlaybackSpec? RngPlayback = null, bool RestoreRngBackup = false,
    BattleMagicCastSegmentSpec? MagicCastSegment = null)
{
    internal static TriggerTransitionRequest Redraw(TriggerCommand command, bool restoreRng, ScreenTransitionSpec? fadeIn = null) =>
        new(Guid.NewGuid(), command.Position, command.Op, restoreRng ? 0 : Math.Max(1, command.Frames) * 60,
            ScreenTransition: fadeIn, RestoreRngBackup: restoreRng);

    /// <summary>Scene-driven transitions advance on the world clock, not a host delay.</summary>
    public int SceneFrameCount => ScreenTransition is { RequiresSceneUpdatePerStep: true } spec
        ? spec.StepCount : Kind == "moveViewport" ? Parameter : 0;
    public int SceneFramesCompleted { get; internal set; }
}
/// <summary>The parked 0x00A0 quitGame ending sequence (WIN95 PAL_EndingScreen, excluding PAL_AdditionalCredits).</summary>
public sealed record TriggerEndingRequest(Guid Id, TriggerPosition Position, EndingSequenceSession Session);
internal sealed class PrivateScriptExternalInputException : Exception;
/// <summary>The parked 0x0026/0x0027 shop menu: IsBuy names PAL_BuyMenu over the authored store
/// row (StoreId = lprgStore index), otherwise PAL_SellMenu over the player's bag (StoreId 0).</summary>
public sealed record TriggerShopRequest(Guid Id, TriggerPosition Position, bool IsBuy, int StoreId);
/// <summary>The parked 0x000A yes/no confirmation menu (script.c PAL_ConfirmMenu).</summary>
public sealed record TriggerConfirmRequest(Guid Id, TriggerPosition Position, int YesAddress, int NoAddress);
public sealed record TriggerMessageReference(TriggerPosition Position, int StartMessageId, int Span);
public sealed record TriggerDialogueRequest(Guid Id, TriggerDialogueContext Context, IReadOnlyList<TriggerMessageReference> MessageReferences,
    DialogueMessageBlock Content, DialogueDisplaySession Display);
