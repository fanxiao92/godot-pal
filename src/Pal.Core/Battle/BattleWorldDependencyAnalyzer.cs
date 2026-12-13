using Pal.Core.Events;
using Pal.Core.State;

namespace Pal.Core.Battle;

internal sealed record BattleWorldDependenciesResult(
    IReadOnlySet<int> ObjectStateIds,
    IReadOnlySet<int> TeleportSceneIds,
    IReadOnlySet<int> IdleCounterObjectIds,
    IReadOnlySet<(int ObjectId, int SlotIndex)> RelevantObjectScripts)
{
    internal bool HasExternalConditions =>
        ObjectStateIds.Count > 0 || TeleportSceneIds.Count > 0 || IdleCounterObjectIds.Count > 0;
}

/// <summary>Statically walks only scripts reachable from a single battle to compute its minimal
/// external world read dependencies and relevant object-script slots.</summary>
internal static class BattleWorldDependencyAnalyzer
{
    internal static BattleWorldDependenciesResult Analyze(
        TriggerEventCollection? events,
        TriggerBattleContent content,
        BattleConfiguration configuration,
        RuntimeObjectUnionTable? objectTable,
        BattleEnemyTemplateTable? enemyTemplates,
        IReadOnlyDictionary<(int ObjectId, int SlotIndex), int>? objectScripts,
        IReadOnlyList<BattleRoleSnapshot> roles,
        IReadOnlyList<int> partyRoleIds,
        IReadOnlyList<InventorySlot>? inventory,
        IReadOnlyList<BattlePoisonRow> poisons,
        IReadOnlyList<int>? storeZeroItems,
        int initialSceneId,
        int initialCaller,
        int initialLastCaller,
        Func<int, int>? getSceneOnTeleport = null)
    {
        var objectStateIds = new HashSet<int>();
        var teleportSceneIds = new HashSet<int>();
        var idleCounterObjectIds = new HashSet<int>();
        var relevantScripts = new HashSet<(int ObjectId, int SlotIndex)>();
        var reachableScenes = new HashSet<int>();
        if (initialSceneId > 0) reachableScenes.Add(initialSceneId);

        int ResolveSlot(int objectId, int slot, int fallback = 0)
        {
            relevantScripts.Add((objectId, slot));
            if (objectScripts is not null && objectScripts.TryGetValue((objectId, slot), out int entry))
                return entry;
            return objectTable?.GetScriptSlot(objectId, slot) ?? fallback;
        }

        var pending = new Stack<(int Address, int Caller, int LastCaller, bool IsBattleEnd)>();
        var visited = new HashSet<(int Address, int Caller, int LastCaller, bool IsBattleEnd)>();
        var seenEnemies = new HashSet<int>();
        var seenMagics = new HashSet<int>();
        var seenItems = new HashSet<int>();
        var seenPoisons = new HashSet<int>();
        var seenRoles = new HashSet<int>();

        void Enqueue(int address, int caller, int lastCaller, bool isBattleEnd = false)
        {
            if (events is null || address <= 0 || address >= events.InstructionCount) return;
            if (visited.Add((address, caller, lastCaller, isBattleEnd)))
                pending.Push((address, caller, lastCaller, isBattleEnd));
        }

        void EnqueueMagic(int magicObjectId, int casterCaller)
        {
            if (magicObjectId <= 0 || !seenMagics.Add(magicObjectId)) return;
            int onUse = ResolveSlot(magicObjectId, 1);
            int onSuccess = ResolveSlot(magicObjectId, 0);
            Enqueue(onUse, casterCaller, casterCaller);
            Enqueue(onSuccess, casterCaller, casterCaller);
            Enqueue(onSuccess, 0, 0);
        }

        void EnqueueItem(int itemObjectId, bool includeEquip = false)
        {
            if (itemObjectId <= 0 || !seenItems.Add(itemObjectId)) return;
            int onUse = ResolveSlot(itemObjectId, 0);
            int onThrow = ResolveSlot(itemObjectId, 2);
            Enqueue(onUse, 0, 0);
            Enqueue(onThrow, 0, 0);
            if (includeEquip)
            {
                int onEquip = ResolveSlot(itemObjectId, 1);
                Enqueue(onEquip, 0, 0);
            }
        }

        void EnqueuePoison(int poisonId, bool player, bool enemy)
        {
            if (poisonId <= 0) return;
            if (player && seenPoisons.Add(poisonId * 2))
                Enqueue(ResolveSlot(poisonId, 0), 0, 0);
            if (enemy && seenPoisons.Add(poisonId * 2 + 1))
                Enqueue(ResolveSlot(poisonId, 2), 0, 0);
        }

        void EnqueueEnemy(ClassicBattleEnemy enemy, int slot)
        {
            if (enemy.IsEmpty) return;
            int objectId = enemy.ObjectId != 0 ? enemy.ObjectId : enemy.Id;
            bool hasObject = enemy.ObjectId != 0 || objectTable?.GetEnemy(objectId) is not null;
            int turnStart = hasObject ? ResolveSlot(objectId, 0, enemy.TurnStartScript) : enemy.TurnStartScript;
            int battleEnd = hasObject ? ResolveSlot(objectId, 1, enemy.BattleEndScript) : enemy.BattleEndScript;
            int ready = hasObject ? ResolveSlot(objectId, 2, enemy.ReadyScript) : enemy.ReadyScript;
            Enqueue(turnStart, slot, slot);
            Enqueue(ready, slot, slot);
            Enqueue(battleEnd, slot, slot, isBattleEnd: true);
            if (enemy.MagicId > 0 && enemy.MagicId != 0xFFFF) EnqueueMagic(enemy.MagicId, 0);
            if (enemy.AttackEquivItem > 0) EnqueueItem(enemy.AttackEquivItem);
            if (enemy.StealItem > 0) EnqueueItem(enemy.StealItem);
            foreach (int p in enemy.Poisons) EnqueuePoison(p, player: false, enemy: true);
        }

        void EnqueueEnemyByObjectId(int objectId)
        {
            if (objectId <= 0 || !seenEnemies.Add(objectId)) return;
            var info = objectTable?.GetEnemy(objectId);
            int enemyId = info?.EnemyId ?? objectId;
            if (enemyTemplates is not null && enemyTemplates.TryGet(enemyId, out var template) && template is not null)
                EnqueueEnemy(template with { ObjectId = objectId }, 0);
            else if (info is not null)
            {
                Enqueue(ResolveSlot(objectId, 0, info.ScriptOnTurnStart), 0, 0);
                Enqueue(ResolveSlot(objectId, 1, info.ScriptOnBattleEnd), 0, 0, isBattleEnd: true);
                Enqueue(ResolveSlot(objectId, 2, info.ScriptOnReady), 0, 0);
            }
        }

        void EnqueueRole(int roleId)
        {
            if (!seenRoles.Add(roleId)) return;
            var role = roles.FirstOrDefault(r => r.RoleId == roleId);
            if (role is null) return;
            var player = content.Players.FirstOrDefault(p => p.RoleId == roleId);
            if (player is not null)
            {
                int name = role.NameWord != 0 ? role.NameWord : (player.NameObjectId ?? 0);
                if (name > 0)
                {
                    Enqueue(ResolveSlot(name, 0, player.FriendDeathScript), roleId, roleId);
                    Enqueue(ResolveSlot(name, 1, player.DyingScript), roleId, roleId);
                }
                Enqueue(player.FriendDeathScript, roleId, roleId);
                Enqueue(player.DyingScript, roleId, roleId);
            }
            foreach (int magicId in role.Magics) EnqueueMagic(magicId, roleId);
            foreach (int itemId in role.Equipment)
                if (itemId > 0) relevantScripts.Add((itemId, 1));
            if (content.GrowthByRole.TryGetValue(roleId, out var growth))
                foreach (var learn in growth.LevelUpMagics) EnqueueMagic(learn.MagicId, roleId);
        }

        // Seed all direct battle script roots.
        foreach (int roleId in partyRoleIds) EnqueueRole(roleId);
        foreach (var player in content.Players) EnqueueRole(player.RoleId);
        if (content.EnemyTeams.TryGetValue(configuration.EnemyTeamId, out var team))
            for (int slot = 0; slot < team.Count; slot++) EnqueueEnemy(team[slot], slot);
        if (inventory is not null)
            foreach (var slot in inventory)
                if (slot.ItemId > 0 && slot.Amount > 0) EnqueueItem(slot.ItemId);
        foreach (var row in poisons)
            foreach (var slot in row.Slots)
                if (slot.PoisonId > 0)
                {
                    EnqueuePoison(slot.PoisonId, player: true, enemy: false);
                    if (slot.ScriptEntry > 0) Enqueue(slot.ScriptEntry, row.RoleId, row.RoleId);
                }

        bool sawTeleport = false;
        var dynamicTeleports = new HashSet<int>();
        while (pending.Count > 0)
        {
            var (address, caller, lastCaller, isBattleEnd) = pending.Pop();
            var cmd = events!.CommandAt(address);
            int next = cmd.NextAddress ?? 0;

            switch (cmd.Op)
            {
                case "end":
                    if (cmd.Mode == "redirect" && cmd.Limit != 0)
                    {
                        if (caller > 0) idleCounterObjectIds.Add(caller);
                        Enqueue(next, caller, lastCaller, isBattleEnd);
                    }
                    break;
                case "goto":
                    if (cmd.Limit != 0)
                    {
                        if (caller > 0) idleCounterObjectIds.Add(caller);
                        Enqueue(next, caller, lastCaller, isBattleEnd);
                    }
                    Enqueue(events.ResolveControlTarget(cmd), caller, lastCaller, isBattleEnd);
                    break;
                case "call":
                {
                    int calleeCaller = cmd.EventObjectId switch
                    {
                        0 => caller,
                        0xffff => lastCaller,
                        _ => cmd.EventObjectId
                    };
                    Enqueue(next, caller, calleeCaller, isBattleEnd);
                    Enqueue(events.ResolveControlTarget(cmd), calleeCaller, calleeCaller, isBattleEnd);
                    break;
                }
                case "randomJump":
                case "confirmNoJump":
                case "changeCash":
                case "itemShortageJump":
                case "playerLacksPoisonJump":
                case "notPoisonedJump":
                case "partyHpNotFullJump":
                case "roleInPartyJump":
                case "itemNotEquippedJump":
                case "setStatusEnemy":
                case "collectEnemyForItems":
                case "playerFlee":
                case "enemyLacksPoisonJump":
                case "enemyHpAboveJump":
                case "enemyTurnJump":
                case "notFirstOfKindJump":
                case "sceneMatchJump":
                case "notFacingObjectJump":
                case "objectOutOfZoneJump":
                case "placeUsedItem":
                    Enqueue(next, caller, lastCaller, isBattleEnd);
                    if (cmd.TargetAddress is int jt) Enqueue(jt, caller, lastCaller, isBattleEnd);
                    break;
                case "stateMatchJump":
                {
                    int objId = cmd.EventObjectId is 0 or 65535 ? caller : cmd.EventObjectId;
                    if (objId > 0) objectStateIds.Add(objId);
                    Enqueue(next, caller, lastCaller, isBattleEnd);
                    if (cmd.TargetAddress is int stateTarget) Enqueue(stateTarget, caller, lastCaller, isBattleEnd);
                    break;
                }
                case "syncState":
                {
                    int objId = cmd.EventObjectId is 0 or 65535 ? caller : cmd.EventObjectId;
                    if (objId > 0) objectStateIds.Add(objId);
                    Enqueue(next, caller, lastCaller, isBattleEnd);
                    break;
                }
                case "teleportParty":
                    Enqueue(next, caller, lastCaller, isBattleEnd);
                    if (cmd.TargetAddress is int teleportTarget) Enqueue(teleportTarget, caller, lastCaller, isBattleEnd);
                    if (!isBattleEnd)
                    {
                        sawTeleport = true;
                        foreach (int s in reachableScenes)
                        {
                            teleportSceneIds.Add(s);
                            if (getSceneOnTeleport is not null)
                                Enqueue(getSceneOnTeleport(s), lastCaller, lastCaller, isBattleEnd);
                        }
                        foreach (int entry in dynamicTeleports)
                            Enqueue(entry, lastCaller, lastCaller, isBattleEnd);
                    }
                    break;
                case "changeScene":
                    if (cmd.SceneId is >= 1 and <= 300)
                    {
                        reachableScenes.Add(cmd.SceneId);
                        if (sawTeleport)
                        {
                            teleportSceneIds.Add(cmd.SceneId);
                            if (getSceneOnTeleport is not null)
                                Enqueue(getSceneOnTeleport(cmd.SceneId), lastCaller, lastCaller, isBattleEnd);
                        }
                    }
                    Enqueue(next, caller, lastCaller, isBattleEnd);
                    break;
                case "setSceneScripts":
                    if (cmd.SceneId > 0 && cmd.OnTeleport > 0)
                    {
                        dynamicTeleports.Add(cmd.OnTeleport);
                        if (sawTeleport) Enqueue(cmd.OnTeleport, lastCaller, lastCaller, isBattleEnd);
                    }
                    Enqueue(next, caller, lastCaller, isBattleEnd);
                    break;
                case "randomBranch":
                {
                    int count = Math.Max(1, cmd.Frames);
                    for (int offset = 1; offset <= count && address + offset < events.InstructionCount; offset++)
                        Enqueue(address + offset, caller, lastCaller, isBattleEnd);
                    break;
                }
                case "removeItem":
                case "enemyDivide":
                case "enemySummon":
                    if (cmd.Op == "enemySummon" && cmd.ObjectId is > 0 and < 65535)
                        EnqueueEnemyByObjectId(cmd.ObjectId);
                    Enqueue(next, caller, lastCaller, isBattleEnd);
                    if (cmd.TargetAddress is int ft) Enqueue(ft, caller, lastCaller, isBattleEnd);
                    break;
                case "enemyTransform":
                    if (cmd.ObjectId is > 0 and < 65535) EnqueueEnemyByObjectId(cmd.ObjectId);
                    Enqueue(next, caller, lastCaller, isBattleEnd);
                    break;
                case "enemyUseMagic":
                    if (cmd.ObjectId is > 0 and < 65535) EnqueueMagic(cmd.ObjectId, 0);
                    Enqueue(next, caller, lastCaller, isBattleEnd);
                    break;
                case "addMagic":
                    EnqueueMagic(cmd.ObjectId, caller);
                    Enqueue(next, caller, lastCaller, isBattleEnd);
                    break;
                case "addItem":
                    EnqueueItem(cmd.ObjectId);
                    Enqueue(next, caller, lastCaller, isBattleEnd);
                    break;
                case "transformCollectedEnemies":
                    if (storeZeroItems is not null)
                        foreach (int item in storeZeroItems) EnqueueItem(item);
                    Enqueue(next, caller, lastCaller, isBattleEnd);
                    if (cmd.TargetAddress is int tt) Enqueue(tt, caller, lastCaller, isBattleEnd);
                    break;
                case "applyPoisonToPlayer":
                    EnqueuePoison(cmd.ObjectId, player: true, enemy: false);
                    Enqueue(next, caller, lastCaller, isBattleEnd);
                    break;
                case "applyPoisonToEnemy":
                    EnqueuePoison(cmd.ObjectId, player: false, enemy: true);
                    Enqueue(next, caller, lastCaller, isBattleEnd);
                    break;
                case "setParty":
                    foreach (int r in new[] { cmd.Role0, cmd.Role1, cmd.Role2 })
                        if (r > 0) EnqueueRole(r - 1);
                    Enqueue(next, caller, lastCaller, isBattleEnd);
                    break;
                case "equipItem":
                    EnqueueItem(cmd.ObjectId, includeEquip: true);
                    Enqueue(next, caller, lastCaller, isBattleEnd);
                    break;
                case "setObjectScript":
                    relevantScripts.Add((cmd.ObjectId, cmd.SlotIndex));
                    if (cmd.Value > 0) Enqueue(cmd.Value, caller, lastCaller, isBattleEnd);
                    Enqueue(next, caller, lastCaller, isBattleEnd);
                    break;
                case "requestReload":
                case "quitGame":
                    break;
                default:
                    Enqueue(next, caller, lastCaller, isBattleEnd);
                    break;
            }
        }

        // Preserve any already-modified battle-domain object scripts (player NameWord hooks, equipable items, magics, enemies, poisons).
        if (objectScripts is not null)
        {
            foreach (var role in roles)
                if (role.NameWord > 0)
                {
                    relevantScripts.Add((role.NameWord, 0));
                    relevantScripts.Add((role.NameWord, 1));
                }
            if (objectTable is not null)
            {
                foreach (var key in objectScripts.Keys)
                {
                    if (objectTable.TryGet(key.ObjectId, out var rec) && rec is not null
                        && rec.Kind is ObjectUnionKind.Player or ObjectUnionKind.Item or ObjectUnionKind.Magic
                            or ObjectUnionKind.Enemy or ObjectUnionKind.Poison)
                        relevantScripts.Add(key);
                }
            }
        }

        return new(objectStateIds, teleportSceneIds, idleCounterObjectIds, relevantScripts);
    }
}
