using Pal.Core.Events;
using Pal.Core.State;

namespace Pal.Core.Battle;

/// <summary>An ordered inventory transaction. StoreId explicitly assumes access to that real
/// store when a missing copy must be purchased; it never proves current story reachability.</summary>
public sealed record BattleEquipmentReplacement(int RoleId, int Slot, int ItemId, int? StoreId = null);
public enum EquipmentPlanRejection { StepLimit, NestingLimit, InteractiveDecision }
public sealed class EquipmentPlanRejectedException : InvalidOperationException
{
    public EquipmentPlanRejection Reason { get; }
    internal EquipmentPlanRejectedException(EquipmentPlanRejection reason) : base("Equipment plan exceeds its declared replay scope.") => Reason = reason;
}

public sealed partial class BattleDataRepository
{
    /// <summary>One plan's combined original instructions and virtual presentation receipts,
    /// shared across every replacement and nested equipment recalculation.</summary>
    public const int EquipmentPlanStepLimit = 4096;
    public const int EquipmentPlanNestingLimit = 16;
    /// <summary>Runs the same item equip scripts and inventory exchange rules as an explicit
    /// player loadout change. All owners, entropy and script globals belong to a private copy.</summary>
    public BattleSetup ApplyEquipmentPlan(BattleSetup setup, IReadOnlyList<BattleEquipmentReplacement> plan)
    {
        ArgumentNullException.ThrowIfNull(setup);
        ArgumentNullException.ThrowIfNull(plan);
        var copy = BattleSetupJson.Deserialize(BattleSetupJson.Serialize(setup));
        var fixedData = Resolve(copy.DataVersion);
        return plan.Count == 0 ? copy : new EquipmentPlanExecution(copy, fixedData).Apply(plan);
    }

    private sealed class EquipmentPlanExecution
    {
        private readonly BattleSetup setup;
        private readonly BattleFixedData fixedData;
        private readonly RoleLiveState roles;
        private readonly BattleEquipmentState equipment;
        private readonly InventoryLiveState inventory;
        private readonly CashLiveState? cash;
        private readonly OriginalBattleRandom random;
        private readonly PartyPoisonState poisons;
        private readonly BattleMagicTable magics;
        private readonly BattleScriptContext context;
        private readonly IReadOnlyDictionary<int, int> fixedPoisonLevels;
        private int caller, lastCaller;
        private int steps, nesting;

        private void ConsumeStep()
        {
            if (++steps > EquipmentPlanStepLimit) throw new EquipmentPlanRejectedException(EquipmentPlanRejection.StepLimit);
        }

        internal EquipmentPlanExecution(BattleSetup setup, BattleFixedData fixedData)
        {
            this.setup = setup;
            this.fixedData = fixedData;
            var state = setup.State;
            roles = new(state.Roles);
            equipment = BattleEquipmentState.FromSnapshot(state.Equipment);
            inventory = state.Inventory is null ? throw new InvalidDataException("Equipment plans require known inventory.") : new(state.Inventory);
            cash = state.Cash is uint balance ? new(balance) : null;
            random = OriginalBattleRandom.FromState(setup.RandomState);
            context = new(state);
            caller = state.Script.Caller;
            lastCaller = state.Script.LastCaller;
            magics = fixedData.Content.CreateMagicTable();
            foreach (var damage in state.MagicDamage) magics.GetOrCreate(damage.MagicNumber).BaseDamage = damage.BaseDamage;
            fixedPoisonLevels = fixedData.Objects?.ExtractPoisonLevels() ?? new Dictionary<int, int>();
            var levels = fixedPoisonLevels.ToDictionary(p => p.Key, p => p.Value);
            foreach (var level in state.PoisonLevels) levels[level.PoisonId] = level.Level;
            poisons = new(state.PartyRoleIds, state.PartyRoleIds.Select(id => state.Poisons.Single(p => p.RoleId == id).Slots).ToArray(), levels);
        }

        internal BattleSetup Apply(IReadOnlyList<BattleEquipmentReplacement> plan)
        {
            foreach (var change in plan)
            {
                if (change is null || !roles.Roles.TryGetValue(change.RoleId, out var role) || change.Slot is < 0 or >= BattleEquipmentState.SlotCount ||
                    change.ItemId is < 0 or > 65535 || change.StoreId is < 0 or > 65535)
                    throw new InvalidDataException("Equipment plan is invalid.");
                if (!role.Equipment.SequenceEqual(equipment.Equipment(change.RoleId)))
                    throw new InvalidDataException("Equipment plan requires agreeing role and equipment owners.");
                if (change.ItemId == 0)
                {
                    if (change.StoreId.HasValue) throw new InvalidDataException("Unloading does not purchase an item.");
                    int worn = role.Equipment[change.Slot];
                    equipment.RemoveEquippedItem(change.RoleId, change.Slot, roles, poisons);
                    if (worn != 0 && inventory.AddItem(worn, 1) <= 0) throw new InvalidDataException("No inventory space.");
                    continue;
                }
                var record = fixedData.Objects is { } objects && objects.TryGet(change.ItemId, out var found) ? found : null;
                if (record?.Kind != ObjectUnionKind.Item || record.Item is not { IsEquipable: true } item || !item.CanRoleEquip(change.RoleId))
                    throw new InvalidDataException("Equipment plan requires a real eligible item.");
                if (role.Equipment[change.Slot] != change.ItemId && Available(change.ItemId) < 1)
                    PurchaseAssumedCopy(change, item);
                int entry = fixedData.Objects!.GetScriptSlot(change.ItemId, 1, context.State.ObjectScripts);
                if (entry == 0) throw new InvalidDataException("Equipment item has no active equip script.");
                int returned = Run(entry, change.RoleId);
                context.State.ObjectScripts[(change.ItemId, 1)] = returned;
                if (roles.Roles[change.RoleId].Equipment[change.Slot] != change.ItemId)
                    throw new InvalidDataException("The real equipment script did not install the requested slot.");
            }
            var state = setup.State with
            {
                PartyRoleIds = context.State.PartyRoles.ToArray(), LeaderRoleId = context.State.LeaderRoleId,
                Roles = roles.Roles.Values.OrderBy(r => r.RoleId).ToArray(), Equipment = equipment.Capture(),
                Inventory = inventory.Slots.Where(i => i.ItemId != 0).ToArray(), Cash = cash?.Cash,
                Poisons = poisons.PartyRoleIds.Select(id => new BattlePoisonRow(id, poisons.Slots(id).ToArray())).ToArray(),
                PoisonLevels = poisons.CaptureLevels(fixedPoisonLevels).OrderBy(p => p.Key).Select(p => new BattlePoisonLevel(p.Key, p.Value)).ToArray(),
                ObjectScripts = context.State.ObjectScripts.OrderBy(p => p.Key.ObjectId).ThenBy(p => p.Key.SlotIndex)
                    .Select(p => new BattleObjectScript(p.Key.ObjectId, p.Key.SlotIndex, p.Value)).ToArray(),
                MagicDamage = magics.CaptureRecords().Select(m => new BattleMagicDamage(m.MagicNumber, m.BaseDamage)).ToArray(),
                Script = context.State.Capture(caller, lastCaller),
                ScriptEffects = setup.State.ScriptEffects.Concat(context.State.Effects.Select((e, index) =>
                    e with { Sequence = setup.State.ScriptEffects.Count + index + 1 })).ToArray()
            };
            return BattleSetupJson.Deserialize(BattleSetupJson.Serialize(setup with { State = state, RandomState = random.CurrentState }));
        }

        private int Available(int itemId) => inventory.Slots.Where(i => i.ItemId == itemId).Sum(i => Math.Max(0, i.Amount - i.AmountInUse));

        private void PurchaseAssumedCopy(BattleEquipmentReplacement change, ItemObjectInfo item)
        {
            if (change.StoreId is not int storeId || !fixedData.Content.Stores.TryGetValue(storeId, out var store) ||
                !store.Items.Contains(change.ItemId) || !fixedData.Content.ShopObjects.TryGetValue(change.ItemId, out var quote) ||
                quote.Price != item.Price || item.Price < 0 || cash is null || cash.Cash < (uint)item.Price)
                throw new InvalidDataException("A missing copy requires an explicit matching store quote and sufficient known cash.");
            if (inventory.AddItem(change.ItemId, 1) <= 0 || Available(change.ItemId) < 1)
                throw new InvalidDataException("No inventory space for the assumed purchase.");
            cash.RestoreBalance(cash.Cash - (uint)item.Price);
        }

        private int Run(int entry, int scriptCaller)
        {
            ConsumeStep();
            if (++nesting > EquipmentPlanNestingLimit) throw new EquipmentPlanRejectedException(EquipmentPlanRejection.NestingLimit);
            try { return RunInvocation(entry, scriptCaller); }
            finally { nesting--; }
        }

        private int RunInvocation(int entry, int scriptCaller)
        {
            if (fixedData.Scripts is null || fixedData.Language is null) throw new InvalidDataException("Equipment scripts are unavailable.");
            var trigger = TriggerScriptSession.ForBattleScript(fixedData.Scripts, fixedData.Language, fixedData.Content,
                random, roles, context, caller, lastCaller, cash: cash, inventory: inventory, equipment: equipment,
                poisons: poisons, objects: fixedData.Objects, storeZeroItems: fixedData.StoreZeroItems);
            trigger.RestoreSetupOwnedGlobals(context.State);
            trigger.MagicTable = magics;
            trigger.EnemyTemplates = fixedData.EnemyTemplates;
            trigger.BattlefieldMagicEffects = fixedData.BattlefieldMagicEffects;
            trigger.SetupInstructionObserved = (_, _) => ConsumeStep();
            trigger.SetupPrivateNestedRunner = Run;
            trigger.SetupEquipmentReplayer = () => TriggerScriptSession.UpdateSetupEquipments(roles, equipment,
                item => fixedData.Objects!.GetScriptSlot(item, 1, context.State.ObjectScripts),
                (address, role) => Run(address, role), (item, address) => context.State.ObjectScripts[(item, 1)] = address);
            try { trigger.StartAtAddress(entry, scriptCaller); }
            catch (InvalidDataException error) when (error.InnerException is PrivateScriptExternalInputException)
            { throw new EquipmentPlanRejectedException(EquipmentPlanRejection.InteractiveDecision); }
            while (trigger.Phase != TriggerScriptPhase.Completed)
            {
                ConsumeStep();
                if (trigger.PendingDisplay is { } display)
                {
                    while (display.Display.Current.Phase != Dialogue.DialogueDisplayPhase.Completed)
                    {
                        ConsumeStep();
                        display.Display.Update(1000, advancePressed: true, acceleratePressed: true);
                    }
                    trigger.AcknowledgeDisplay(display.Id);
                }
                else if (trigger.PendingTransition is { } transition)
                {
                    if (transition.RngPlayback is not null) context.State.CompleteRngPlayback();
                    trigger.AcknowledgeTransition(transition.Id);
                }
                else if (trigger.PendingSceneWait is { } wait)
                {
                    context.State.StepSceneWait(wait);
                    trigger.AcknowledgeSceneWait(wait.Id);
                }
                else if (trigger.PendingMovement is { } movement)
                    trigger.AcknowledgeMovement(movement.Id, context.State.StepMovement(movement));
                else throw new EquipmentPlanRejectedException(EquipmentPlanRejection.InteractiveDecision);
            }
            caller = trigger.Caller;
            lastCaller = trigger.LastCaller;
            context.State.CaptureOwnedGlobals(trigger);
            return trigger.ReturnEntry;
        }
    }
}
