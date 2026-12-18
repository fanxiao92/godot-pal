using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pal.Core.State;
using Pal.Core.Battle;

namespace Pal.Core.Save;

/// <summary>The prepared-content closure one role-domain restore is validated against. The host
/// derives every set from the prepared content the save's <see cref="PlayerSaveV2.ContentIdentity"/>
/// names.</summary>
public sealed record PlayerSaveRestoreContent(
    IReadOnlyDictionary<int, BattleEquipmentObject> EquipmentObjects,
    IReadOnlySet<int> MagicObjects,
    IReadOnlySet<int> ItemObjects,
    IReadOnlyDictionary<int, int> PoisonLevels,
    IReadOnlyDictionary<int, BattleRoleSnapshot>? BaselineRoles = null);

/// <summary>The role-domain restore candidate: freshly constructed live owners seeded from one
/// decoded v2 snapshot (D2–D9).</summary>
public sealed record PlayerSaveRestoreCandidate(
    RoleLiveState Roles,
    BattleEquipmentState Equipment,
    InventoryLiveState Inventory,
    CashLiveState Cash,
    PartyPoisonState Poisons,
    IReadOnlyList<int> PartyRoleIds);

/// <summary>Role/party/inventory/economy restore plan: preserves D8 poison clear, D9 single
/// equipment recalculation (no double-stacking), strict closure validation, and no clamping.</summary>
public static class PlayerSaveRestorePlan
{
    /// <summary>Builds the complete role-domain candidate from one decoded v2 snapshot. Throws
    /// <see cref="InvalidDataException"/> with a <c>$.</c>-prefixed locatable diagnostic when
    /// the snapshot references content the supplied closure does not declare.</summary>
    public static PlayerSaveRestoreCandidate Build(PlayerSaveV2 save, PlayerSaveRestoreContent content,
        ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(save);
        ArgumentNullException.ThrowIfNull(content);
        var logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger(typeof(PlayerSaveRestorePlan).FullName!);
        ValidateContentClosures(save, content, logger);

        var ordered = save.Roles.OrderBy(role => role.RoleId).ToArray();
        var roles = new RoleLiveState(ordered.Select(role => RoleRecord(role, content.BaselineRoles)).ToArray());
        var equipment = BattleEquipmentState.Initialize(
            ordered.Select(role => role.Equipment).ToArray(), content.EquipmentObjects);

        var zeroRow = Enumerable.Repeat(new PoisonSlot(0, 0), PlayerSaveContract.PoisonCapacity).ToArray();
        var poisons = new PartyPoisonState(save.PartyRoleIds,
            save.PartyRoleIds.Select(_ => (IReadOnlyList<PoisonSlot>)zeroRow).ToArray(),
            content.PoisonLevels);

        var inventory = new InventoryLiveState(save.Inventory
            .Select(slot => new InventorySlot(slot.ItemId, slot.Amount, slot.AmountInUse)).ToArray());
        inventory.Compress();
        var cash = new CashLiveState(save.Cash);

        SaveLog.SaveRoleRestoreBuilt(logger, save.SaveSlot, ordered.Length, save.PartyRoleIds.Count, save.Inventory.Count);
        return new(roles, equipment, inventory, cash, poisons,
            Array.AsReadOnly(save.PartyRoleIds.ToArray()));
    }

    private static void ValidateContentClosures(PlayerSaveV2 save, PlayerSaveRestoreContent content, ILogger logger)
    {
        foreach (var role in save.Roles)
            foreach (int magic in role.Magics)
                if (magic != 0 && !content.MagicObjects.Contains(magic))
                {
                    SaveLog.SaveRoleRestoreRejected(logger, save.SaveSlot, "magic_not_in_closure");
                    throw new InvalidDataException($"$.roles.magics: magic object {magic} is not in the prepared magic closure.");
                }
        foreach (var slot in save.Inventory)
            if (!content.ItemObjects.Contains(slot.ItemId))
            {
                SaveLog.SaveRoleRestoreRejected(logger, save.SaveSlot, "item_not_in_closure");
                throw new InvalidDataException($"$.inventory.itemId: item object {slot.ItemId} is not in the prepared item closure.");
            }
    }

    private static BattleRoleSnapshot RoleRecord(
        PlayerSaveRole role,
        IReadOnlyDictionary<int, BattleRoleSnapshot>? baselineRoles)
    {
        BattleRoleSnapshot? baseline = baselineRoles is not null && baselineRoles.TryGetValue(role.RoleId, out var row)
            ? row
            : null;
        return new(
            role.RoleId, role.Level, role.Hp, role.MaxHp, role.Mp, role.MaxMp,
            new BattleExperienceSnapshot(role.PrimaryExperience.Value, role.PrimaryExperience.Level, role.PrimaryExperience.Count),
            role.HiddenExperience.ToDictionary(pair => pair.Key,
                pair => new BattleExperienceSnapshot(pair.Value.Value, pair.Value.Level, pair.Value.Count), StringComparer.Ordinal),
            role.Equipment, role.Magics, new int[PlayerSaveContract.RoleStatusCount], role.CoveredByRoleId,
            role.Attack, role.MagicPower, role.Defense, role.Dexterity, role.FleeRate)
        {
            Avatar = role.Avatar ?? baseline?.Avatar ?? 0,
            BattleSprite = role.BattleSprite ?? baseline?.BattleSprite ?? 0,
            SpriteNum = role.SpriteNum ?? baseline?.SpriteNum ?? 0,
            NameWord = role.NameWord ?? baseline?.NameWord ?? 0,
            AttackAll = role.AttackAll ?? baseline?.AttackAll ?? 0,
            PoisonResistance = role.PoisonResistance ?? baseline?.PoisonResistance ?? 0,
            ElementalResistance = role.ElementalResistance ?? baseline?.ElementalResistance ?? new int[5],
            WalkFrames = role.WalkFrames ?? baseline?.WalkFrames ?? 0,
            CooperativeMagic = role.CooperativeMagic ?? baseline?.CooperativeMagic ?? 0,
            DeathSound = role.DeathSound ?? baseline?.DeathSound,
            AttackSound = role.AttackSound ?? baseline?.AttackSound,
            WeaponSound = role.WeaponSound ?? baseline?.WeaponSound,
            CriticalSound = role.CriticalSound ?? baseline?.CriticalSound,
            MagicSound = role.MagicSound ?? baseline?.MagicSound,
            CoverSound = role.CoverSound ?? baseline?.CoverSound,
            DyingSound = role.DyingSound ?? baseline?.DyingSound,
        };
    }
}
