using Pal.Core.Battle;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class RuntimeObjectUnionTableTests
{
    [Fact]
    public void ParseJson_reads_all_six_views_and_resolves_script_slots_with_runtime_overrides()
    {
        const string json = """
        {
          "formatVersion": 1,
          "profile": "faithful",
          "fileId": "object",
          "records": [
            {"view":"undetermined","data":[0,0,0,0,0,0,0]},
            {"view":"player","reserved":[1,2],"scriptOnFriendDeath":101,"scriptOnDying":102,"padding":[0,0,0]},
            {"view":"item","bitmap":5,"price":200,"scriptOnUse":201,"scriptOnEquip":202,"scriptOnThrow":203,"scriptDesc":204,"flags":13},
            {"view":"magic","magicId":12,"reserved1":0,"scriptOnSuccess":301,"scriptOnUse":302,"scriptDesc":303,"reserved2":0,"flags":17},
            {"view":"enemy","enemyId":7,"resistanceToSorcery":4,"scriptOnTurnStart":401,"scriptOnBattleEnd":402,"scriptOnReady":403,"padding":[0,0]},
            {"view":"poison","poisonLevel":2,"color":55,"playerScript":501,"reserved":0,"enemyScript":502,"padding":[0,0]}
          ]
        }
        """;

        var table = RuntimeObjectUnionTable.ParseJson(json);
        Assert.Equal(6, table.Count);

        var player = table.GetPlayer(1);
        Assert.NotNull(player);
        Assert.Equal(101, player.ScriptOnFriendDeath);
        Assert.Equal(102, player.ScriptOnDying);

        var item = table.GetItem(2);
        Assert.NotNull(item);
        Assert.Equal(5, item.Bitmap);
        Assert.Equal(200, item.Price);
        Assert.Equal(201, item.ScriptOnUse);
        Assert.Equal(202, item.ScriptOnEquip);
        Assert.Equal(203, item.ScriptOnThrow);
        Assert.Equal(204, item.ScriptDesc);
        Assert.Equal(13, item.Flags);
        Assert.True(item.IsUsable);
        Assert.False(item.IsEquipable);
        Assert.True(item.IsThrowable);
        Assert.True(item.IsConsuming);

        var magic = table.GetMagic(3);
        Assert.NotNull(magic);
        Assert.Equal(12, magic.MagicId);
        Assert.Equal(301, magic.ScriptOnSuccess);
        Assert.Equal(302, magic.ScriptOnUse);
        Assert.True(magic.IsUsableOutsideBattle);
        Assert.True(magic.IsApplyToAll);

        var enemy = table.GetEnemy(4);
        Assert.NotNull(enemy);
        Assert.Equal(7, enemy.EnemyId);
        Assert.Equal(4, enemy.ResistanceToSorcery);
        Assert.Equal(403, enemy.ScriptOnReady);

        var poison = table.GetPoison(5);
        Assert.NotNull(poison);
        Assert.Equal(2, poison.PoisonLevel);
        Assert.Equal(501, poison.PlayerScript);
        Assert.Equal(502, poison.EnemyScript);

        // Static script slot resolution (rgwData[2 + slotIndex])
        Assert.Equal(201, table.GetScriptSlot(2, 0));
        Assert.Equal(202, table.GetScriptSlot(2, 1));
        Assert.Equal(501, table.GetScriptSlot(5, 0));
        Assert.Equal(502, table.GetScriptSlot(5, 2));

        // Runtime 0x0090 override takes precedence over static slot
        var overrides = new Dictionary<(int ObjectId, int SlotIndex), int> { [(2, 1)] = 999 };
        Assert.Equal(999, table.GetScriptSlot(2, 1, overrides));
        Assert.Equal(201, table.GetScriptSlot(2, 0, overrides));

        // ExtractPoisonLevels returns all poison records
        var levels = table.ExtractPoisonLevels();
        Assert.Single(levels);
        Assert.Equal(2, levels[5]);
    }

    [Fact]
    public void BattleRoleSnapshot_carries_persistent_extended_fields_with_defaults_and_freeze()
    {
        var baseRole = new BattleRoleSnapshot(
            0, 1, 100, 100, 50, 50,
            new BattleExperienceSnapshot(0, 1, 0),
            new Dictionary<string, BattleExperienceSnapshot>(),
            new int[6], new int[32], new int[9], 0,
            Attack: 20, MagicPower: 10, Defense: 15, Dexterity: 12, FleeRate: 5)
        {
            Avatar = 1,
            BattleSprite = 2,
            SpriteNum = 3,
            NameWord = 36,
            AttackAll = 0,
            PoisonResistance = 25,
            ElementalResistance = [10, 20, 30, 40, 50],
            WalkFrames = 4,
            CooperativeMagic = 395
        };

        var live = new RoleLiveState([baseRole]);
        var frozen = live.Roles[0];
        Assert.Equal(1, frozen.Avatar);
        Assert.Equal(2, frozen.BattleSprite);
        Assert.Equal(3, frozen.SpriteNum);
        Assert.Equal(36, frozen.NameWord);
        Assert.Equal(25, frozen.PoisonResistance);
        Assert.Equal(new[] { 10, 20, 30, 40, 50 }, frozen.ElementalResistance);
        Assert.Equal(4, frozen.WalkFrames);
        Assert.Equal(395, frozen.CooperativeMagic);

        // Equipment state supports elemental resistance & generic field registers
        var equip = BattleEquipmentState.CreateEmpty();
        equip.SetEffectRegisterField(0, 1, 17, 15); // body attack +15
        equip.SetEffectRegisterField(0, 1, 23, 30); // body wind resistance +30
        Assert.Equal(35, equip.EffectiveAttack(0, frozen.Attack));
        Assert.Equal(40, equip.EffectiveElementalResistance(0, 0, frozen.ElementalResistance[0]));
    }
}
