using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Game.Battle;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using WorldHost = Pal.Game.Tests.MultiSceneWorldHostTests.WorldHost;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Battle")]
public class CooperativeStoryTests
{
    private static SyntheticCampaignBuilder Campaign(int flags, int members = 2) => SyntheticCampaignFixture.Create()
        .WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setParty","roleId0":1,"roleId1":{{{(members >= 2 ? 2 : 0)}}},"roleId2":{{{(members == 3 ? 3 : 0)}}},"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,{{{(members >= 2 ? 2 : 0)}}},{{{(members == 3 ? 3 : 0)}}}]}},
              {"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}
            ]
            """)
        .WithEventObject1Trigger(1)
        .WithRoles(roles => roles[0].CooperativeMagic = 300)
        .WithEnemyTeams(teams => teams[0].Enemies = [1, 1])
        .WithEnemies(enemies => { enemies[0].Health = 2000; enemies[0].MagicId = 0xFFFF; enemies[0].MagicRate = 10; })
        .WithObjects(objects => objects.Add(new PalCampaignObject
        {
            ObjectId = 300, View = "magic", RawWords = [30, 0, 0, 0, 0, 0, flags]
        }));

    private static SyntheticCampaignBuilder Spell(int flags, int cost, BattleMagicType type, int members = 2) => Campaign(flags, members)
        .WithFireEffects(3)
        .WithMagics(magics => magics.Add(new PalCampaignMagic
        {
            MagicId = 30, BaseDamage = 25, CostMp = cost, Effect = 3, Type = (int)type
        }));

    private static async Task InBattle(SyntheticCampaignBuilder campaign, Func<WorldHost, BattleSession, Task> play)
    {
        using var fixture = campaign.Build();
        string saves = "user://cooperative-story-" + Guid.NewGuid().ToString("N");
        int fps = Engine.MaxFps;
        try
        {
            Engine.MaxFps = 60;
            using var host = new WorldHost(fixture.CreateConfiguration(language: "en", saveDirectory: saves, battleSeed: 1));
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            await play(host, host.Main.WorldBattle!);
            host.AssertHealthy();
        }
        finally { Engine.MaxFps = fps; SoakLifecycleTests.CleanupNamespace(saves); }
    }

    [TestCase(Timeout = 30000)]
    public async Task A_solo_member_cannot_submit_cooperation_and_can_still_choose_an_attack()
    {
        await InBattle(Spell(26, 10, BattleMagicType.AttackAll, members: 1), async (host, battle) =>
        {
            host.Tap(Key.C);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            AssertThat(battle.Current.Round).IsEqual(0);
            AssertThat(battle.Current.SelectingPlayerIndex == 0).IsTrue();
            AssertThat(battle.Current.LastCooperativeMagic is null).IsTrue();
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && battle.Current.Round == 1, 600);
            AssertThat(battle.Current.Enemies[0].Hp).IsLess(2000);
            AssertThat(battle.Current.Players[0].Hp).IsEqual(100);
        });
    }

    [TestCase(Timeout = 30000)]
    public async Task Winning_with_three_members_returns_to_exploration_with_the_recovered_party()
    {
        var campaign = Spell(26, 10, BattleMagicType.AttackAll, members: 3)
            .WithEnemies(enemies => { enemies[0].Health = 1; enemies[0].Exp = 0; enemies[0].Cash = 0; });
        await InBattle(campaign, async (host, battle) =>
        {
            host.Tap(Key.C);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.Settlement || !host.Main.WorldBattleActive, 600);
            if (host.Main.WorldBattleMode == StoryBattlePresentation.Settlement) host.Tap(Key.Enter);
            await host.Wait(() => !host.Main.WorldBattleActive && host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }, 600);
            AssertThat(host.Main.WorldBattlesCompleted).IsEqual(1);
            AssertThat(host.Main.LastWorldBattleOutcome == ClassicBattlePhase.Won).IsTrue();
            var cast = battle.Events.First(e => e.Kind == "action" && e.Combat.LastCooperativeMagic is not null).Combat;
            AssertThat(cast.LastCooperativeMagic!.ContributorPartyIndices.ToArray()).IsEqual(new[] { 0, 1, 2 });
            AssertThat(cast.Players.All(p => p.Hp == 90)).IsTrue();
            var roles = host.Main.Dynamic!.World.RoleLiveState!.Roles;
            foreach (int role in new[] { 0, 1, 2 })
            {
                AssertThat(roles[role].Hp).IsEqual(95);
                AssertThat(roles[role].Mp).IsEqual(50);
            }
        });
    }

    [TestCase(26, 10, false, Timeout = 30000)]
    [TestCase(26, 0, false, Timeout = 30000)]
    [TestCase(26, 10, true, Timeout = 30000)]
    [TestCase(18, 10, true, Timeout = 30000)]
    public async Task Only_enemy_hits_float_while_the_panel_and_roles_pay_the_cooperative_cost(int flags, int cost, bool group)
    {
        await InBattle(Spell(flags, cost, group ? BattleMagicType.AttackAll : BattleMagicType.Normal), async (host, battle) =>
        {
            var frames = await CastAndReturn(host, battle);
            AssertThat(frames.Any(f => f.ActiveSpell is { MagicObjectId: 300, FireEffectId: 3 })).IsTrue();
            AssertThat(host.Main.WorldBattleSpellCompletions).IsEqual(1);
            AssertThat(battle.Current.LastCooperativeMagic!.TargetSlot).IsEqual(group ? -1 : 0);
            AssertThat(battle.Current.Enemies[0].Hp).IsLess(2000);
            AssertThat(battle.Current.Enemies[1].Hp < 2000).IsEqual(group);
            AssertThat(battle.Current.Players.All(p => p.Hp == 100 - cost && p.Mp == 50)).IsTrue();
            foreach (int role in new[] { 0, 1 })
                AssertThat(battle.State.Roles.Single(r => r.RoleId == role).Hp).IsEqual(100 - cost);
            AssertThat(frames[^1].PartyPlayers.Select(p => p.Hp).ToArray()).IsEqual(new[] { 100 - cost, 100 - cost });
            AssertFormation(frames);
            var numbers = frames.SelectMany(f => f.NumberDigits).GroupBy(d => (d.Slot, d.BornAt)).ToArray();
            AssertThat(numbers.Length).IsEqual(group ? 2 : 1);
            AssertThat(numbers.All(n => n.All(d => d.Color == StoryNumberColor.Blue && d.Position.X < 180))).IsTrue();
        });
    }

    [TestCase(Timeout = 30000)]
    public async Task A_cooperative_object_without_a_visual_record_still_gathers_and_returns_without_inventing_a_spell()
    {
        await InBattle(Campaign(26), async (host, battle) =>
        {
            AssertThat(battle.ProjectMagicVisual(300) is null).IsTrue();
            var frames = await CastAndReturn(host, battle);
            AssertThat(battle.Current.LastCooperativeMagic!.ContributorPartyIndices.ToArray()).IsEqual(new[] { 0, 1 });
            AssertThat(battle.Current.Players.All(p => p.Hp == 100 && p.Mp == 50)).IsTrue();
            AssertThat(battle.Current.Enemies.All(e => e.Hp < 2000)).IsTrue();
            AssertThat(frames.All(f => f.ActiveSpell is null)).IsTrue();
            AssertThat(host.Main.WorldBattleSpellCompletions).IsEqual(0);
            AssertFormation(frames);
            AssertThat(frames.SelectMany(f => f.NumberDigits).Select(d => (d.Slot, d.BornAt)).Distinct().Count()).IsEqual(2);
        });
    }

    private static async Task<List<StoryBattleDrawSnapshot>> CastAndReturn(WorldHost host, BattleSession battle)
    {
        var frames = new List<StoryBattleDrawSnapshot>();
        void Sample() => frames.Add(host.Main.WorldBattleView!.DrawSnapshot);
        host.Main.UpdateCompleted += Sample;
        try
        {
            host.Tap(Key.C);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && battle.Current.Round == 1, 600);
            AssertThat(battle.Current.SelectingPlayerIndex == 0).IsTrue();
            return frames;
        }
        finally { host.Main.UpdateCompleted -= Sample; }
    }

    private static void AssertFormation(List<StoryBattleDrawSnapshot> frames)
    {
        AssertThat(frames.Any(f => f.PartyPlayers[0].Position == new Vector2(208, 157)
            && f.PartyPlayers[1].Position == new Vector2(234, 170))).IsTrue();
        AssertThat(frames[^1].PartyPlayers[0].Position).IsEqual(new Vector2(200, 176));
        AssertThat(frames[^1].PartyPlayers[1].Position).IsEqual(new Vector2(256, 152));
    }

    [TestCase(Timeout = 30000)]
    public async Task Canceling_a_cooperative_ally_target_returns_to_the_same_command_and_allows_reselection()
    {
        await InBattle(Spell(2, 10, BattleMagicType.Normal), async (host, battle) =>
        {
            host.Tap(Key.C);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AllyTargetMenu);
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.WorldBattleMode != StoryBattlePresentation.AllyTargetMenu);
            AssertThat(host.Main.WorldBattleMode.ToString()).IsEqual(nameof(StoryBattlePresentation.AttackMenu));
            AssertThat(battle.Current.SelectingPlayerIndex == 0).IsTrue();
            AssertThat(battle.Current.Round).IsEqual(0);
            AssertThat(battle.Current.Players.All(p => p.Hp == 100)).IsTrue();
            host.Tap(Key.C);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AllyTargetMenu);
            host.Tap(Key.Right);
            await host.Wait(() => host.Main.WorldBattleSelectedAllySlot == 1);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && battle.Current.Round == 1, 600);
            AssertThat(battle.Current.LastCooperativeMagic!.TargetSlot).IsEqual(1);
            AssertThat(battle.Current.Players.All(p => p.Hp == 90)).IsTrue();
            AssertThat(battle.Current.Enemies[0].Hp).IsEqual(2000);
            AssertThat(battle.Current.Enemies[1].Hp).IsLess(2000);
        });
    }
}
