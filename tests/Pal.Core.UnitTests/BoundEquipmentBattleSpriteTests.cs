using System.Text.Json.Nodes;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.Tests;

// Artificial equipment and event fixtures: no retail resources or checkpoint mutations.
public sealed class BoundEquipmentBattleSpriteTests
{
    private const int RoleId = 2;
    private const int FirstItem = 700;
    private const int OtherItem = 701;

    [Fact]
    public void Bound_sprite_starts_the_real_trigger_battle_and_keeps_the_binding_frozen()
    {
        int[] suppliedBindings = [6];
        var content = Content(suppliedBindings);
        suppliedBindings[0] = 5;
        var owner = new RoleLiveState(content.InitialRoles.Values.ToArray());
        var equipment = BattleEquipmentState.Initialize(content);
        var random = OriginalBattleRandom.FromState(12345u);
        var script = CreateScript(content, owner, equipment, random);

        script.Start("shared", "npc", 60);

        var battle = Assert.IsType<TriggerBattleRequest>(script.PendingBattle);
        Assert.Equal(18, battle.EnemyTeamId);
        var player = Assert.Single(battle.Session.Current.Players);
        Assert.Equal(RoleId, player.RoleId);
        Assert.Equal(50, player.Attack); // Authored base 40 plus the independently declared +10.
        Assert.Equal(ClassicBattlePhase.Selecting, battle.Session.Current.Phase);
        Assert.Equal(6, equipment.BattleSprite(RoleId, 2));
        Assert.Contains(6, content.BoundEquipmentBattleSpriteIds);
        Assert.DoesNotContain(5, content.BoundEquipmentBattleSpriteIds);
        Assert.NotNull(script.Music); // The preceding command ran only after closure preflight.
        Assert.Equal(12345u, random.CurrentState);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(5)]
    public void Missing_or_wrong_sprite_binding_rejects_before_music_random_or_battle(int? boundSprite)
    {
        var content = Content(boundSprite is int id ? new[] { id } : null);
        var owner = new RoleLiveState(content.InitialRoles.Values.ToArray());
        var equipment = BattleEquipmentState.Initialize(content);
        var random = OriginalBattleRandom.FromState(12345u);
        var script = CreateScript(content, owner, equipment, random);

        Assert.Equal(6, equipment.BattleSprite(RoleId, 2));
        Assert.Throws<InvalidDataException>(() => script.Start("shared", "npc", 60));

        Assert.Null(script.PendingBattle);
        Assert.Null(script.Music);
        Assert.Equal(12345u, random.CurrentState);
        Assert.Equal(100, owner.Roles[RoleId].Hp);
        Assert.Equal(9, owner.Roles[RoleId].HiddenExperience["attack"].Count);
        Assert.Equal(FirstItem, owner.Roles[RoleId].Equipment[3]);
    }

    [Fact]
    public void Equipment_changed_after_binding_is_rechecked_before_any_battle_side_effect()
    {
        var content = Content([6]);
        var owner = new RoleLiveState(content.InitialRoles.Values.ToArray());
        var equipment = BattleEquipmentState.Initialize(content);
        var random = OriginalBattleRandom.FromState(12345u);
        var script = CreateScript(content, owner, equipment, random);
        var inventory = new InventoryLiveState([new InventorySlot(OtherItem, 1, 0)]);
        var poisons = new PartyPoisonState([RoleId],
            [Enumerable.Repeat(new PoisonSlot(0, 0), PartyPoisonState.Capacity).ToArray()],
            new Dictionary<int, int>());

        // Use the production equipment operation. Both live owners agree on the new item;
        // the failure must be the unbound effective sprite 7, not a stale equipment grid.
        equipment.EquipItem(RoleId, 3, OtherItem, content.EquipmentObjects, inventory, owner, poisons);
        Assert.Equal(OtherItem, owner.Roles[RoleId].Equipment[3]);
        Assert.Equal(owner.Roles[RoleId].Equipment.ToArray(), equipment.Equipment(RoleId).ToArray());
        Assert.Equal(7, equipment.BattleSprite(RoleId, 2));
        Assert.Equal(0, inventory.GetAmount(OtherItem));
        Assert.Equal(1, inventory.GetAmount(FirstItem));

        Assert.Throws<InvalidDataException>(() => script.Start("shared", "npc", 60));

        Assert.Null(script.PendingBattle);
        Assert.Null(script.Music);
        Assert.Equal(12345u, random.CurrentState);
        Assert.Equal(100, owner.Roles[RoleId].Hp);
        Assert.Equal(9, owner.Roles[RoleId].HiddenExperience["attack"].Count);
        Assert.Equal(OtherItem, owner.Roles[RoleId].Equipment[3]);
        Assert.Equal(0, inventory.GetAmount(OtherItem));
        Assert.Equal(1, inventory.GetAmount(FirstItem));
    }

    private static TriggerScriptSession CreateScript(TriggerBattleContent content, RoleLiveState owner,
        BattleEquipmentState equipment, IBattleRandom random) =>
        TriggerScriptSession.ForSharedRoles(Events(), TriggerScriptSessionTests.Language(),
            content, random, owner, equipmentState: equipment);

    private static TriggerEventCollection Events()
    {
        var fixture = new EventFixture();
        fixture.Commands[1] = JsonNode.Parse("""
            {"label":"L0001","op":"setMusic","musicId":5,"mode":3,"next":"L0002",
             "source":{"index":1,"opcode":67,"operands":[5,3,0]}}
            """);
        fixture.Commands[2] = JsonNode.Parse("""
            {"label":"L0002","op":"startBattle","enemyTeamId":18,"lossTarget":"L0004",
             "isBoss":true,"fleeTarget":null,"next":"L0003",
             "source":{"index":2,"opcode":7,"operands":[18,4,0]}}
            """);
        fixture.Commands[3] = JsonNode.Parse("""
            {"label":"L0003","op":"end","mode":"keep","next":"L0004",
             "source":{"index":3,"opcode":0,"operands":[0,0,0]}}
            """);
        return fixture.Load();
    }

    private static TriggerBattleContent Content(IReadOnlyCollection<int>? boundSprites)
    {
        int[] gear = [0, 0, 0, FirstItem, 0, 0];
        var hidden = new[] { "health", "magic", "attack", "magicPower", "defense", "dexterity", "flee" }
            .ToDictionary(name => name, _ => new BattleExperienceSnapshot(0, 1, 9));
        var role = new BattleRoleSnapshot(RoleId, 1, 100, 150, 20, 50,
            new BattleExperienceSnapshot(0, 1, 0), hidden, gear, new int[32], new int[9], 0,
            Attack: 40, MagicPower: 30, Defense: 20, Dexterity: 25, FleeRate: 15)
        {
            BattleSprite = 2
        };
        var player = new ClassicBattlePlayer(RoleId, 100, 150, 40, 20, 25)
        {
            Equipment = gear, Statuses = new int[9], Poisons = [],
            Mp = 20, MaxMp = 50, MagicPower = 30, FleeRate = 15,
            Magics = new int[32], CoveredByRoleId = 0
        };
        var grid = Enumerable.Range(0, BattleEquipmentState.RoleCount)
            .Select(id => (IReadOnlyList<int>)(id == RoleId ? gear : new int[6])).ToArray();
        var growth = new Dictionary<int, ClassicBattleGrowthData>
        {
            [RoleId] = new(Enumerable.Repeat(100, 100).ToArray(), [])
        };
        var teams = new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>>
        {
            [18] = [new ClassicBattleEnemy(7, 1, 100, 0, 0, 1, 1)]
        };
        return new TriggerBattleContent([role], [player], growth, teams, grid,
            [Equipment(FirstItem, 6), Equipment(OtherItem, 7)],
            boundEquipmentBattleSpriteIds: boundSprites);
    }

    private static BattleEquipmentObject Equipment(int itemId, int spriteId) =>
        new(itemId, Enumerable.Range(0, BattleEquipmentState.RoleCount)
            .Select(id => new BattleEquipmentEffect(id == RoleId ? 10 : 0, 0, 0,
                id == RoleId ? spriteId : 0, new int[BattleEquipmentState.StatusCount])).ToArray());
}
