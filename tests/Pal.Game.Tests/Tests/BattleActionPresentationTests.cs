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

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Battle")]
public class BattleActionPresentationTests
{
    private static SyntheticCampaignBuilder Campaign() => SyntheticCampaignFixture.Create()
        .WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setParty","roleId0":1,"roleId1":2,"roleId2":3,"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,2,3]}},
              {"label":"L0002","op":"addItem","itemId":101,"count":1,"next":"L0003","source":{"index":2,"opcode":31,"operands":[101,1,0]}},
              {"label":"L0003","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0004","source":{"index":3,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"stealFromEnemy","stealRate":10,"next":"L0006","source":{"index":5,"opcode":106,"operands":[10,0,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":"L0007","source":{"index":6,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0007","op":"setStatusPlayer","status":0,"rounds":3,"next":"L0008","source":{"index":7,"opcode":45,"operands":[0,3,0]}},
              {"label":"L0008","op":"end","mode":"keep","next":null,"source":{"index":8,"opcode":0,"operands":[0,0,0]}}
            ]
            """)
        .WithEventObject1Trigger(1)
        .WithEnemies(enemies => enemies[0].Health = 2000)
        .WithFireEffects(3)
        .WithObjects(objects => objects.Add(new PalCampaignObject
        {
            ObjectId = 300, View = "magic", RawWords = [30, 0, 0, 0, 0, 0, 10],
        }))
        .WithMagics(magics => magics.Add(new PalCampaignMagic
        {
            MagicId = 30, BaseDamage = 25, CostMp = 10, Effect = 3, Type = (int)BattleMagicType.Normal,
        }));

    private static async Task<List<StoryBattleDrawSnapshot>> PlayRound(SyntheticCampaignFixture fixture,
        Action<BattleSession> select, Action<Main>? observe = null)
    {
        using var host = new MultiSceneWorldHostTests.WorldHost(fixture.CreateConfiguration(language: "en", battleSeed: 1));
        var main = host.Main;
        await host.Wait(() => main.Dynamic is { Phase: DynamicEventPhase.Exploring });
        host.Tap(Key.Enter);
        await host.Wait(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
        var battle = main.WorldBattle!;
        int round = battle.Current.Round;
        var frames = new List<StoryBattleDrawSnapshot>();
        void Sample()
        {
            if (main.WorldBattleMode == StoryBattlePresentation.Feedback)
            {
                frames.Add(main.WorldBattleView!.DrawSnapshot);
                observe?.Invoke(main);
            }
        }
        main.UpdateCompleted += Sample;
        try
        {
            select(battle);
            while (battle.Current.SelectingPlayerIndex is int next) battle.SelectDefend(next);
            await host.Wait(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu && battle.Current.Round > round, 2400);
            frames.Add(main.WorldBattleView!.DrawSnapshot);
            return frames;
        }
        finally { main.UpdateCompleted -= Sample; }
    }

    [TestCase(false, Timeout = 30000)]
    [TestCase(true, Timeout = 30000)]
    public async Task Summon_holds_through_follow_up_and_impact_then_fades_back_to_the_party(bool followUp)
    {
        using var fixture = Campaign().WithFighterSprites(10).WithRoles(roles => roles[0].Magics[0] = 301)
            .WithObjects(objects => objects.Add(new PalCampaignObject
            {
                ObjectId = 301, View = "magic", RawWords = [31, 0, 0, 0, 0, 0, 26],
            }))
            .WithMagics(magics => magics.Add(new PalCampaignMagic
            {
                MagicId = 31, Type = (int)BattleMagicType.Summon, Effect = followUp ? 30 : 0,
                EffectTimes = 3, BaseDamage = 25, SummonEffect = 0,
            }))
            .WithEnemies(enemies => { enemies[0].MagicId = 0xFFFF; enemies[0].MagicRate = 10; }).Build();
        var outputs = new List<(int Backups, int Fade, int Completions)>();
        var frames = await PlayRound(fixture, battle => battle.SelectMagic(0, 301), main =>
        {
            var compositor = main.WorldBattleView!.Compositor!;
            outputs.Add((compositor.BackupCount, compositor.FadeStep, main.WorldBattleSpellCompletions));
        });
        int summon = frames.FindIndex(f => f.ActiveSpell is { SummonChunkIndex: 10, SummonColorShift: false });
        AssertThat(summon >= 0).IsTrue();
        int backup = frames.FindIndex(summon, f => f.ActiveSpell is { BackupScreenRequested: true });
        AssertThat(backup > summon).IsTrue();
        var visible = frames.GetRange(summon, backup - summon + 1);
        AssertThat(visible.All(f => f.BackgroundColorShift == 3 && f.SortedSprites.Any(s => s.Kind == StoryBattleSpriteKind.Summon)
            && !f.SortedSprites.Any(s => s.Kind == StoryBattleSpriteKind.Player))).IsTrue();
        AssertThat(visible.Any(f => f.ActiveSpell?.FireEffectId == 3)).IsEqual(followUp);
        AssertThat(visible.Any(f => f.EnemyColorShift == 6 && f.NumberDigits.Count > 0)).IsTrue();
        AssertThat(outputs[backup].Backups).IsEqual(outputs[summon].Backups + 1);
        var exit = frames.Skip(backup + 1).Where(f => f.FadeStep >= 0).ToArray();
        AssertThat(exit.Select(f => f.FadeStep).Distinct().ToArray()).IsEqual(Enumerable.Range(0, 72).ToArray());
        AssertThat(exit.All(f => f.BackgroundColorShift == 0 && f.PlayerPosition == new Vector2(180, 180)
            && f.SortedSprites.Count(s => s.Kind == StoryBattleSpriteKind.Player) == 3 && f.ActiveSpell?.SummonChunkIndex == -1)).IsTrue();
        AssertThat(outputs.Skip(backup).All(o => o.Backups == outputs[backup].Backups && o.Completions == 0)).IsTrue();
        AssertThat(outputs.Select(o => o.Fade).SequenceEqual(frames.Take(outputs.Count).Select(f => f.FadeStep))).IsTrue();
        AssertThat(frames[^1].FadeStep).IsEqual(-1);
        AssertThat(frames[^1].ActiveSpell).IsNull();
    }

    [TestCase(Timeout = 30000)]
    public async Task Confused_member_dashes_to_the_resolved_ally_and_returns_without_enemy_strike_effects()
    {
        using var fixture = Campaign().WithRoles(roles => roles[0].Dexterity = 500)
            .WithObjects(objects => objects.Single(o => o.ObjectId == 101).RawWords = [0, 0, 7, 0, 0, 0, 9])
            .WithEnemies(enemies => { enemies[0].MagicId = 0xFFFF; enemies[0].MagicRate = 10; }).Build();
        ClassicBattleAction? strike = null;
        var frames = await PlayRound(fixture, battle =>
        {
            battle.SelectItem(0, 101, 1);
            battle.SelectAttack(1, 0);
        }, main =>
        {
            if (main.WorldBattle!.Current.LastAction is { FriendlyFire: true } action) strike = action;
        });
        AssertThat(strike is { Attacker: ClassicBattleSide.Player, ActorIndex: 1, Damage: > 0 }).IsTrue();
        int target = strike!.TargetIndex;
        Vector2 home = frames[^1].PartyPlayers[target].Position;
        Vector2 contact = home + new Vector2(30, 12);
        int dash = frames.FindIndex(f => f.PartyPlayers[1].Position == contact && f.PartyPlayers[1].Frame == 8);
        AssertThat(dash > 0).IsTrue();
        AssertThat(frames[dash].PartyPlayers[target].Hp).IsEqual(100);
        int flash = frames.FindIndex(f => f.PartyPlayers[1].Frame == 9 && f.PartyPlayers[target].ColorShift == 6);
        AssertThat(flash > dash).IsTrue();
        AssertThat(frames[flash].PartyPlayers[target].Position).IsEqual(home - new Vector2(12, 6));
        AssertThat(frames[flash].PartyPlayers[1].Position).IsEqual(contact);
        AssertThat(frames.Skip(flash + 1).Any(f => f.NumberDigits.Count > 0 && f.PartyPlayers[target].Hp == 100 - strike.Damage)).IsTrue();
        AssertThat(frames.All(f => f.EffectFrame == null && f.EnemyColorShift == 0)).IsTrue();
        AssertThat(frames[^1].PartyPlayers[1].Position).IsEqual(new Vector2(234, 170));
    }

    private static SyntheticCampaignBuilder Theft(int item, int count) => Campaign()
        .WithRoles(roles => { roles[1].Magics[0] = 300; roles[1].Dexterity = 500; })
        .WithObjects(objects =>
        {
            objects.Single(o => o.ObjectId == 300).RawWords[2] = 5;
            objects.Single(o => o.ObjectId == 101).RawWords[6] = 9;
        })
        .WithMagics(magics => magics.Single().BaseDamage = 0)
        .WithWords("en", words => { words[34] = "Took"; words[101] = "Herb"; words[10] = "Coins"; })
        .WithEnemies(enemies =>
        {
            enemies[0].StealItemId = item;
            enemies[0].StealItemCount = count;
            // Keep the follow-up action but isolate this round from physical MISS/CRIT banners.
            enemies[0].MagicId = 0xFFFF;
            enemies[0].MagicRate = 10;
        });

    private static void TrySteal(BattleSession battle)
    {
        battle.SelectDefend(0);
        battle.SelectMagic(1, 300, 0);
        battle.SelectItem(2, 101, 0);
    }

    [TestCase(101, 1, Timeout = 30000)]
    [TestCase(0, 30, Timeout = 30000)]
    [TestCase(0, 1, Timeout = 30000)]
    public async Task Theft_shows_localized_loot_once_after_return_only_for_positive_gains(int item, int count)
    {
        using var fixture = Theft(item, count).Build();
        var banners = new List<string?>();
        BattleStealResult? result = null;
        bool centered = false;
        var frames = await PlayRound(fixture, TrySteal, main =>
        {
            result ??= main.WorldBattle!.Current.LastStealResult;
            var view = main.WorldBattleView!;
            banners.Add(view.HudLayout!.FeedbackBanner?.Text);
            if (banners[^1] is not null)
                centered |= view.HudLayer!.ActiveBoxPlans.Any(p => p.BodyRect.Position.Y == 40 && Math.Abs(p.BodyRect.GetCenter().X - 160) <= 1)
                    && view.HudLayer.TextBuffer.DrawnGlyphCount > 0;
        });
        AssertThat(result?.Succeeded == true).IsTrue();
        AssertThat(frames.Any(f => f.PartyPlayers[1].Frame == 10)).IsTrue();
        if (item == 0 && count == 1)
        {
            AssertThat(result!.StolenCash).IsEqual(0);
            AssertThat(banners.All(text => text is null)).IsTrue();
            return;
        }
        string expected = item == 101 ? "Took Herb" : $"Took {result!.StolenCash} Coins";
        int first = banners.FindIndex(text => text != null);
        int last = banners.FindLastIndex(text => text != null);
        AssertThat(first > frames.FindLastIndex(f => f.PartyPlayers[1].Frame == 10)).IsTrue();
        AssertThat(banners.Skip(first).Take(last - first + 1).All(text => text == expected)).IsTrue();
        AssertThat(centered).IsTrue();
        AssertThat(last < frames.FindIndex(f => f.PartyPlayers[2].Frame == 5)).IsTrue();
    }

    [TestCase(Timeout = 30000)]
    public async Task Empty_pockets_still_show_the_attempt_once_without_a_reward_banner()
    {
        using var fixture = Theft(101, 0).Build();
        bool banner = false;
        var frames = await PlayRound(fixture, TrySteal, main => banner |= main.WorldBattleView!.HudLayout!.FeedbackBanner != null);
        var attempt = frames.Where(f => f.PartyPlayers[1].Frame == 10).ToArray();
        AssertThat(attempt.Select(f => (int)f.PartyPlayers[1].Position.X).Distinct().ToArray())
            .IsEqual(new[] { 172, 164, 155, 145, 134, 122, 121 });
        AssertThat(attempt.Any(f => f.PartyPlayers[1].Position == new Vector2(122, 114) && f.EnemyColorShift == 6)).IsTrue();
        AssertThat(frames.Zip(frames.Skip(1)).Count(pair => pair.First.PartyPlayers[1].Frame != 10 && pair.Second.PartyPlayers[1].Frame == 10)).IsEqual(1);
        AssertThat(frames.FindIndex(f => f.PartyPlayers[2].Frame == 5) > frames.FindLastIndex(f => f.PartyPlayers[1].Frame == 10)).IsTrue();
        AssertThat(banner).IsFalse();
    }

    [TestCase(false, Timeout = 30000)]
    [TestCase(true, Timeout = 30000)]
    public async Task Item_use_steps_forward_and_tints_only_the_selected_targets(bool all)
    {
        using var fixture = Campaign().WithObjects(objects => objects.Single(o => o.ObjectId == 101).RawWords[6] = all ? 25 : 9).Build();
        var frames = await PlayRound(fixture, battle => battle.SelectItem(0, 101, all ? -1 : 2));
        var usingItem = frames.Where(f => f.PlayerFrame == 5 && f.PlayerPosition == new Vector2(165, 173)).ToArray();
        AssertThat(usingItem.Length > 0).IsTrue();
        int peak = Array.FindIndex(usingItem, f => f.PartyPlayers[2].ColorShift == 6);
        AssertThat(peak > 0).IsTrue();
        AssertThat(usingItem[peak].PartyPlayers[0].ColorShift).IsEqual(all ? 6 : 0);
        AssertThat(usingItem[peak].PartyPlayers[1].ColorShift).IsEqual(all ? 6 : 0);
        AssertThat(usingItem[^1].PartyPlayers[2].ColorShift).IsEqual(0);
        AssertThat(frames[^1].PlayerPosition).IsEqual(new Vector2(180, 180));
    }

    [TestCase(Timeout = 30000)]
    public async Task Thrown_item_has_a_release_pose_instead_of_a_physical_strike()
    {
        using var fixture = Campaign().WithObjects(objects => objects.Single(o => o.ObjectId == 101).RawWords[6] = 4).Build();
        var frames = await PlayRound(fixture, battle => battle.SelectItem(0, 101, 0, isThrow: true));
        var steps = frames.Where(f => f.PlayerPosition == new Vector2(170, 176)).Select(f => f.PlayerFrame).Distinct().ToArray();
        AssertThat(steps).IsEqual(new[] { 0, 5, 6 });
        AssertThat(frames.Any(f => f.EffectFrame.HasValue || f.ActiveSpell != null)).IsFalse();
        AssertThat(frames[^1].PlayerPosition).IsEqual(new Vector2(180, 180));
    }

    private static SyntheticCampaignBuilder EnemyCast() => Campaign().WithEnemies(enemies =>
    {
        enemies[0].MagicId = 300;
        enemies[0].MagicRate = 10;
        enemies[0].MagicFrames = 2;
        enemies[0].ActWaitFrames = 2;
    });

    [TestCase(Timeout = 30000)]
    public async Task Enemy_spell_reveals_damage_at_impact_and_recoils_only_the_struck_ally()
    {
        using var fixture = EnemyCast().Build();
        var frames = await PlayRound(fixture, _ => { });
        int fire = frames.FindLastIndex(f => f.ActiveSpell?.FireEffectId == 3);
        AssertThat(fire >= 0).IsTrue();
        var final = frames[^1].PartyPlayers;
        int target = Enumerable.Range(0, 3).Single(i => final[i].Hp < 100);
        AssertThat(frames.Take(fire + 1).All(f => f.PartyPlayers[target].Hp == 100 && f.NumberDigits.Count == 0)).IsTrue();
        var impact = frames[fire + 1];
        AssertThat(impact.PartyPlayers[target].Hp).IsEqual(final[target].Hp);
        AssertThat(impact.PartyPlayers[target].Frame).IsEqual(4);
        AssertThat(impact.PartyPlayers[target].ColorShift).IsEqual(6);
        AssertThat(impact.NumberDigits.Count > 0).IsTrue();
        var hits = frames.Skip(fire + 1).Select(f => f.PartyPlayers[target]);
        AssertThat(hits.Any(p => p.Position == final[target].Position + new Vector2(6, 3) && p.ColorShift == 6)).IsTrue();
        AssertThat(hits.Any(p => p.Position == final[target].Position + new Vector2(7, 3) && p.ColorShift == 0)).IsTrue();
        AssertThat(frames.All(f => f.PartyPlayers.Where((_, i) => i != target).All(p => p.ColorShift == 0 && p.Frame != 4))).IsTrue();
    }

    [TestCase(Timeout = 30000)]
    public async Task Enemy_steps_forward_and_uses_its_magic_then_attack_frames_at_fire_delay()
    {
        using var fixture = EnemyCast().WithMagics(magics => magics[0].FireDelay = 2).Build();
        var frames = await PlayRound(fixture, _ => { });
        int fire = frames.FindIndex(f => f.ActiveSpell?.FireEffectId == 3);
        AssertThat(fire >= 0).IsTrue();
        AssertThat(frames.Take(fire).Any(f => f.EnemyPosition == new Vector2(112, 126))).IsTrue();
        AssertThat(frames.Take(fire).Where(f => f.EnemyPosition == new Vector2(116, 128))
            .Select(f => f.EnemyFrame).Distinct().ToArray()).IsEqual(new[] { 0, 1, 2 });
        AssertThat(frames[fire].EnemyFrame).IsEqual(2);
        AssertThat(frames.First(f => f.ActiveSpell?.FireFrameIndex == 2).EnemyFrame).IsEqual(3);
        AssertThat(frames[^1].EnemyPosition).IsEqual(new Vector2(100, 120));
    }

    [TestCase(Timeout = 30000)]
    public async Task Offensive_magic_holds_defeated_slot_through_flash_then_clears_it_without_hitting_other_slots()
    {
        using var fixture = Campaign().WithRoles(roles => roles[0].Magics[0] = 300)
            .WithEnemies(enemies => enemies[0].Health = 1)
            .WithEnemyTeams(teams => teams[0].Enemies = [1, 1]).Build();
        var frames = await PlayRound(fixture, battle => battle.SelectMagic(0, 300, 0));
        int fire = frames.FindLastIndex(f => f.ActiveSpell?.FireEffectId == 3);
        AssertThat(fire >= 0).IsTrue();
        AssertThat(frames[fire].EnemyVisible && frames[fire].DisplayedEnemyHp == 1).IsTrue();
        var recoil = frames.Skip(fire + 1).TakeWhile(f => f.EnemyVisible).ToArray();
        AssertThat(recoil.Select(f => (int)f.EnemyPosition.X).Distinct().ToArray()).IsEqual(new[] { 92, 96, 94, 100 });
        AssertThat(recoil.Any(f => f.EnemyColorShift == 6 && f.EnemyPosition.X == 96 && f.DisplayedEnemyHp == 0)).IsTrue();
        AssertThat(recoil.All(f => f.PartyEnemies[1].ColorShift == 0 && f.PartyEnemies[1].Position.X == 100)).IsTrue();
        AssertThat(frames[^1].EnemyVisible).IsFalse();
    }

    [TestCase(Timeout = 30000)]
    public async Task Ordinary_cast_walks_forward_plays_ten_preparation_frames_then_releases_fire()
    {
        using var fixture = Campaign().WithPreMagicIndices(0, 1, 0).WithRoles(roles => roles[1].Magics[0] = 300).Build();
        var frames = await PlayRound(fixture, battle =>
        {
            battle.SelectDefend(0);
            battle.SelectMagic(1, 300, 0);
        });
        int fire = frames.FindIndex(f => f.ActiveSpell?.FireEffectId == 3);
        AssertThat(fire >= 0).IsTrue();
        var preparation = frames.Take(fire).SelectMany(f => f.SortedSprites)
            .Where(s => s.Kind == StoryBattleSpriteKind.PreMagic).ToArray();
        AssertThat(preparation.Select(s => s.Frame).Distinct().ToArray()).IsEqual(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 });
        AssertThat(preparation.All(s => s.SlotOrIndex == 1 && s.Position == new Vector2(224, 166))).IsTrue();
        AssertThat(frames.Take(fire).Any(f => f.PartyPlayers[1].Position == new Vector2(230, 168))).IsTrue();
        AssertThat(frames.Take(fire).Any(f => f.PartyPlayers[1].Frame == 5)).IsTrue();
        AssertThat(frames[fire].PartyPlayers[1].Frame).IsEqual(6);
        AssertThat(frames.Skip(fire).SelectMany(f => f.SortedSprites).Any(s => s.Kind == StoryBattleSpriteKind.PreMagic)).IsFalse();
        AssertThat(frames[^1].PartyPlayers[1].Position).IsEqual(new Vector2(234, 170));
    }

    [TestCase(Timeout = 30000)]
    public async Task Cooperation_moves_only_actual_contributors_before_fire_and_returns_them_afterwards()
    {
        using var fixture = Campaign().WithRoles(roles =>
        {
            roles[0].CooperativeMagic = 300;
            roles[1].Hp = 10;
            roles[2].Hp = 25; // eligible before the cost, dying afterwards
        }).Build();
        var frames = await PlayRound(fixture, battle => battle.SelectCooperativeMagic(0, 0));
        int fire = frames.FindIndex(frame => frame.ActiveSpell?.FireEffectId == 3);
        AssertThat(fire >= 0).IsTrue();
        AssertThat(frames.Take(fire).Any(frame => frame.PlayerPosition == new Vector2(184, 176))).IsTrue();
        AssertThat(frames.Take(fire).Any(frame => frame.PlayerFrame == 5 && frame.PlayerColorShift == 6)).IsTrue();
        AssertThat(frames[fire].PlayerPosition).IsEqual(new Vector2(208, 157));
        AssertThat(frames[fire].PlayerFrame).IsEqual(6);
        AssertThat(frames[fire].PartyPlayers[2].Position).IsEqual(new Vector2(260, 183));
        AssertThat(frames[fire].PartyPlayers[2].Frame).IsEqual(5);
        AssertThat(frames.Where(f => f.ActiveSpell != null).All(f => f.PartyPlayers[1].Frame != 5)).IsTrue();
        AssertThat(frames.Skip(fire).Any(frame => frame.PlayerPosition == new Vector2(184, 176))).IsTrue();
        AssertThat(frames[^1].PlayerPosition).IsEqual(new Vector2(180, 180));
        AssertThat(frames[^1].PartyPlayers[2].Position).IsEqual(new Vector2(270, 146));
    }
}
