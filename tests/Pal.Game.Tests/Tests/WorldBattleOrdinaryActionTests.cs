using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Game.Battle;
using Pal.Game.Resources;
using static GdUnit4.Assertions;
using WorldHost = Pal.Game.Tests.MultiSceneWorldHostTests.WorldHost;
using Campaign = Pal.Game.Tests.WorldBattleCommandsTests.SyntheticBattleCommandsFixture;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Battle")]
public class WorldBattleOrdinaryActionTests
{
    private const string Commands = """
        [
          {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
          {"label":"L0001","op":"setParty","roleId0":1,"roleId1":2,"roleId2":0,"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,2,0]}},
          {"label":"L0002","op":"addItem","itemId":101,"count":1,"next":"L0003","source":{"index":2,"opcode":31,"operands":[101,1,0]}},
          {"label":"L0003","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0004","source":{"index":3,"opcode":7,"operands":[1,0,0]}},
          {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
          {"label":"L0005","op":"changeHp","scope":0,"amount":30,"next":"L0006","source":{"index":5,"opcode":27,"operands":[0,30,0]}},
          {"label":"L0006","op":"end","mode":"keep","next":"L0007","source":{"index":6,"opcode":0,"operands":[0,0,0]}},
          {"label":"L0007","op":"removeMagic","magicId":201,"roleOperand":1,"next":"L0008","source":{"index":7,"opcode":86,"operands":[201,1,0]}},
          {"label":"L0008","op":"end","mode":"keep","next":"L0009","source":{"index":8,"opcode":0,"operands":[0,0,0]}},
          {"label":"L0009","op":"setStatusPlayer","status":3,"rounds":3,"next":"L000A","source":{"index":9,"opcode":45,"operands":[3,3,0]}},
          {"label":"L000A","op":"end","mode":"keep","next":"L000B","source":{"index":10,"opcode":0,"operands":[0,0,0]}},
          {"label":"L000B","op":"inflictDamageToEnemy","scope":1,"damage":1000,"next":"L000C","source":{"index":11,"opcode":33,"operands":[1,1000,0]}},
          {"label":"L000C","op":"end","mode":"keep","next":null,"source":{"index":12,"opcode":0,"operands":[0,0,0]}}
        ]
        """;

    [TestCase(false, Timeout = 30000)]
    [TestCase(true, Timeout = 30000)]
    public async Task Empty_or_disabled_lists_leave_the_turn_open_for_defend(bool disabled)
    {
        using var fixture = new Campaign(disabled ? 2 : 3, Commands, authorRole: role =>
        {
            if (disabled) role.Mp = 14;
            else role.Magic = new int[32];
        });
        if (disabled)
        {
            var data = ResourceLoader.Load<PalCampaignData>(fixture.CampaignDataUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
            data.Objects.Single(o => o.ObjectId == 101).RawWords = [0, 50, 0, 0, 0, 0, 0];
            Synthetic.SyntheticCampaignFixture.RewriteDomainResource(data, fixture.CampaignDataUri);
        }
        await InStoryBattle(fixture, async (host, battle) =>
        {
            AssertThat(battle.State.Roles.Single(r => r.RoleId == 0).Magics.Contains(201)).IsEqual(disabled);
            AssertThat(battle.State.Inventory!.Any(s => s.ItemId == 101 && s.Amount == 1)).IsEqual(disabled);
            AssertThat(battle.QueryCommands(0).Options.Any(o => o.Command.Kind is BattleCommandKind.Magic
                or BattleCommandKind.UseItem or BattleCommandKind.ThrowItem)).IsFalse();
            foreach (var key in new[] { Key.M, Key.I, Key.T })
            {
                host.Tap(key);
                int start = host.Updates;
                await host.Wait(() => host.Updates >= start + 3);
                AssertThat(host.Main.WorldBattleMode).IsEqual(StoryBattlePresentation.AttackMenu);
                AssertThat(battle.Current.Round).IsEqual(0);
                AssertThat(battle.Current.SelectingPlayerIndex == 0).IsTrue();
            }
            host.Tap(Key.D);
            await host.Wait(() => battle.Current.Round == 1 && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu, maxFrames: 600);
            AssertThat(battle.Current.Players[0].Counts.Defense).IsEqual(2);
            AssertThat(battle.Current.Players[0].Mp).IsEqual(disabled ? 14 : 50);
            AssertThat(battle.State.Inventory!.Any(s => s.ItemId == 101 && s.Amount == 1)).IsEqual(disabled);
        });
    }

    [TestCase(false, Timeout = 30000)]
    [TestCase(true, Timeout = 30000)]
    public async Task Enemy_ready_cannot_invalidate_single_target_until_confirmation(bool forget)
    {
        using var fixture = new Campaign(3, Commands);
        SetFastEnemy(fixture, forget ? 7 : 0);
        await InStoryBattle(fixture, async (host, battle) =>
        {
            host.Tap(Key.M);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.MagicMenu);
            AssertThat(host.Main.WorldBattleMagicChoices.ToArray()).ContainsExactly(201);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            int opened = host.Updates;
            await host.Wait(() => host.Updates >= opened + 8);
            AssertThat(battle.Current.Round).IsEqual(0);
            AssertThat(battle.Current.EnemyHp).IsEqual(1000);
            AssertThat(battle.Events.Any(e => e.Script?.ScriptAddress == 7)).IsFalse();
            AssertThat(battle.QueryCommands(0).Options.Any(o => o.Command == new BattleCommand(BattleCommandKind.Magic, 0, 0, 201))).IsTrue();
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.MagicMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => battle.Current.Round == 1 && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu, maxFrames: 600);
            AssertThat(battle.Events.Any(e => e.Script?.ScriptAddress == 7)).IsEqual(forget);
            AssertThat(battle.Current.Players[0].Mp).IsEqual(forget ? 50 : 35);
            AssertThat(battle.Current.Players[0].Counts.Attack).IsEqual(forget ? 1 : 0);
            AssertThat(battle.Current.Players[0].Counts.MagicPower).IsEqual(forget ? 0 : 1);
            AssertThat(battle.Current.EnemyHp).IsLess(1000);
            AssertThat(battle.QueryCommands(0).Options.Any(o => o.Command.Kind == BattleCommandKind.Magic)).IsEqual(!forget);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
        });
    }

    [TestCase(Timeout = 30000)]
    public async Task Cancel_cooperative_target_then_reserve_the_only_item_before_enemy_silence()
    {
        using var fixture = new Campaign(1, Commands, catalogRoutes: true);
        SetFastEnemy(fixture, 9);
        await InStoryBattle(fixture, async (host, battle) =>
        {
            host.Tap(Key.C);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            int opened = host.Updates;
            await host.Wait(() => host.Updates >= opened + 8);
            AssertThat(battle.QueryCommands(0).Options.Any(o => o.Command.Kind == BattleCommandKind.CooperativeMagic)).IsTrue();
            AssertThat(battle.Events.Any(e => e.Script?.ScriptAddress == 9)).IsFalse();
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            host.Tap(Key.I);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.ItemMenu);
            AssertThat(host.Main.WorldBattleItemChoices.ToArray()).ContainsExactly(101);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AllyTargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => battle.Current.SelectingPlayerIndex == 1);
            AssertThat(battle.State.Inventory!.Single(s => s.ItemId == 101).Amount).IsEqual(1);
            AssertThat(battle.QueryCommands(1).Options.Any(o => o.Command.ObjectId == 101)).IsFalse();
            host.Tap(Key.T);
            int pressed = host.Updates;
            await host.Wait(() => host.Updates >= pressed + 3);
            AssertThat(host.Main.WorldBattleMode).IsEqual(StoryBattlePresentation.AttackMenu);
            host.Tap(Key.D);
            await host.Wait(() => battle.Current.Round == 1 && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu, maxFrames: 600);
            AssertThat(battle.Events.Any(e => e.Script?.ScriptAddress == 9)).IsTrue();
            AssertThat(battle.Current.LastCooperativeMagic is null).IsTrue();
            AssertThat(battle.Current.Players[0].Mp).IsEqual(50);
            AssertThat(battle.Current.Players[0].Hp).IsGreater(100);
            AssertThat(battle.State.Inventory!.Single(s => s.ItemId == 101).Amount).IsEqual(0);
            AssertThat(battle.QueryCommands(0).Options.Any(o => o.Command.Kind == BattleCommandKind.CooperativeMagic)).IsFalse();
            host.Tap(Key.C);
            pressed = host.Updates;
            await host.Wait(() => host.Updates >= pressed + 3);
            AssertThat(host.Main.WorldBattleMode).IsEqual(StoryBattlePresentation.AttackMenu);
            host.Tap(Key.D);
            await host.Wait(() => battle.Current.SelectingPlayerIndex == 1);
        });
    }

    [TestCase(Timeout = 30000)]
    public async Task Ready_script_can_clear_the_last_target_only_after_the_command_leaves_selection()
    {
        using var fixture = new Campaign(3, Commands);
        SetFastEnemy(fixture, 11);
        await InStoryBattle(fixture, async (host, battle) =>
        {
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            int opened = host.Updates;
            await host.Wait(() => host.Updates >= opened + 8);
            AssertThat(battle.Current.EnemyHp).IsEqual(1000);
            AssertThat(battle.Current.Round).IsEqual(0);
            AssertThat(battle.Events.Any(e => e.Script?.ScriptAddress == 11)).IsFalse();
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.Settlement, maxFrames: 600);
            AssertThat(battle.Events.Any(e => e.Script?.ScriptAddress == 11)).IsTrue();
            AssertThat(battle.Current.EnemyHp).IsEqual(0);
            AssertThat(battle.Events.Any(e => e.Combat.LastAction?.Attacker == ClassicBattleSide.Player)).IsFalse();
            AssertThat(battle.QueryCommands(0).Options.Count).IsEqual(0);
        });
    }

    private static void SetFastEnemy(Campaign fixture, int readyScript)
    {
        var data = ResourceLoader.Load<PalCampaignData>(fixture.CampaignDataUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
        data.Enemies.Single().Dexterity = 400;
        data.Enemies.Single().Health = 1000;
        data.Objects.Add(new PalCampaignObject { ObjectId = 1, View = "enemy", RawWords = [1, 0, 0, 0, readyScript, 0, 0] });
        Synthetic.SyntheticCampaignFixture.RewriteDomainResource(data, fixture.CampaignDataUri);
    }

    private static async Task InStoryBattle(Campaign fixture, Func<WorldHost, BattleSession, Task> check)
    {
        string saves = "user://ordinary-battle-" + Guid.NewGuid().ToString("N");
        try
        {
            using var host = new WorldHost(GameSceneConfiguration.Create(assetRootUri: fixture.RootUri,
                titleMenu: false, language: "zh-Hans", saveDirectory: saves, battleSeed: 1));
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            var battle = host.Main.Dynamic!.Trigger!.PendingBattle!.Session;
            AssertThat(ReferenceEquals(host.Main.WorldBattle, battle)).IsTrue();
            await check(host, battle);
            host.AssertHealthy();
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
    }
}
