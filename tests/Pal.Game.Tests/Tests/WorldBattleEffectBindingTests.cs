using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Game.Battle;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Battle")]
public class WorldBattleEffectBindingTests
{
    [TestCase(0, "normal", Timeout = 20000)]
    [TestCase(3, "normal", Timeout = 20000)]
    [TestCase(0, "missing", Timeout = 20000)]
    [TestCase(3, "missing", Timeout = 20000)]
    [TestCase(3, "zero-frames", Timeout = 20000)]
    public async Task Fire_sprites_are_submitted_only_for_bound_frames(int effect, string binding)
    {
        using var fixture = Campaign(effect, summon: false).Build();
        string path = $"{fixture.FireSpritesDirectoryUri}/Sprites/{effect}.res";
        // Fault injections bypass preparation. The host alone cannot distinguish a missing file
        // from an empty MKF chunk; the archive-aware closure audit must do so before launch.
        if (binding == "missing") System.IO.File.Delete(ProjectSettings.GlobalizePath(path));
        if (binding == "zero-frames")
            AssertThat(ResourceSaver.Save(new PalSprite { SpriteId = effect }, path)).IsEqual(Error.Ok);
        AssertThat(ResourceLoader.Exists(path)).IsEqual(binding != "missing");
        AssertThat(ResourceLoader.Exists($"{fixture.FireSpritesDirectoryUri}/Sprites/1.res")).IsTrue();

        var samples = await Cast(fixture, summon: false);
        var effects = samples.Where(s => s.Draw.SortedSprites.Any(e => e.Kind == StoryBattleSpriteKind.Magic)).ToArray();
        if (binding == "normal")
        {
            AssertThat(effects.SelectMany(s => s.Draw.SortedSprites).Where(e => e.Kind == StoryBattleSpriteKind.Magic)
                .Select(e => (e.SlotOrIndex, e.Frame)).Distinct().ToArray())
                .ContainsExactly((effect, 0), (effect, 1), (effect, 2), (effect, 3));
            AssertThat(effects.All(s => s.Submitted == 3)).IsTrue();
        }
        else
        {
            AssertThat(samples.All(s => s.Submitted == 2)).IsTrue();
            if (binding == "missing") AssertThat(effects.Length).IsEqual(0);
        }
    }

    [TestCase(9, Timeout = 20000)]
    [TestCase(8, Timeout = 20000)]
    public async Task Attack_effect_submits_only_the_available_tail_of_the_selected_slice(int frameCount)
    {
        using var fixture = Campaign(0, summon: false).WithPreMagicIndices(0).Build();
        var data = ResourceLoader.Load<PalCampaignData>(fixture.CampaignDataUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
        data.BattleEffectAttackIndices = [2]; // DATA 10: frames 6, 7, 8
        AssertThat(ResourceSaver.Save(data, fixture.CampaignDataUri)).IsEqual(Error.Ok);
        string path = $"{fixture.EffectSpritesDirectoryUri}/Sprites/10.res";
        var sprite = ResourceLoader.Load<PalSprite>(path, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
        while (sprite.Frames.Count > frameCount) sprite.Frames.RemoveAt(sprite.Frames.Count - 1);
        sprite.FrameCount = frameCount;
        AssertThat(ResourceSaver.Save(sprite, path)).IsEqual(Error.Ok);
        int[] expected = frameCount == 9 ? [6, 7, 8] : [6, 7];
        AssertThat(sprite.Frames.Skip(6).Select(f => f.Index).ToArray()).ContainsExactly(expected);
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en",
            saveDirectory: $"user://attack-effect-{fixture.Guid}", battleSeed: 1));
        var main = host.Main;
        await host.AwaitUpdates(1);
        var frames = new List<(int? Effect, int Submitted)>();
        void Capture()
        {
            if (main.WorldBattleView is { } view)
                frames.Add((view.DrawSnapshot.EffectFrame, view.Compositor!.BattleSpriteCount));
        }
        main.UpdateCompleted += Capture;
        try
        {
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "attack menu");
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.TargetMenu, "attack target");
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldBattle!.Current.Round == 1 && main.WorldBattleMode == StoryBattlePresentation.AttackMenu,
                "attack resolution");
            var effects = frames.Where(f => f.Effect.HasValue).Distinct().ToArray();
            AssertThat(effects.Select(f => f.Effect!.Value).ToArray()).ContainsExactly(0, 1, 2);
            AssertThat(effects.Where(f => f.Submitted == 3).Select(f => 6 + f.Effect!.Value).ToArray()).ContainsExactly(expected);
            host.AssertHealthy();
        }
        finally { main.UpdateCompleted -= Capture; }
    }

    [TestCase(Timeout = 20000)]
    public async Task Summon_requests_two_distinct_backups_across_the_party_and_summon_layers()
    {
        using var fixture = Campaign(0, summon: true).Build();
        var frames = await Cast(fixture, summon: true);
        int first = frames.FindIndex(s => s.Draw.ActiveSpell is { BackupScreenRequested: true });
        AssertThat(first).IsGreater(0);
        int second = frames.FindIndex(first + 1, s => s.Draw.ActiveSpell is { BackupScreenRequested: true });
        AssertThat(second).IsGreater(first);
        // The compositor schedules a copy. Only GPU readback can tell which pixels it captured.
        var bright = frames[first - 1];
        AssertThat(bright.Draw.SortedSprites.Single(s => s.Kind == StoryBattleSpriteKind.Player).ColorShift).IsEqual(10);
        AssertThat(frames[first].Backups).IsEqual(bright.Backups + 1);
        AssertThat(frames[first].Fade).IsEqual(0);
        AssertThat(frames[second].Backups).IsEqual(bright.Backups + 2);
        AssertThat(frames[second].Fade).IsEqual(-1);
        var summoned = frames.GetRange(first, second - first + 1);
        AssertThat(summoned.All(s => s.Draw.SortedSprites.Any(e => e.Kind == StoryBattleSpriteKind.Summon && e.SlotOrIndex == 10)
            && !s.Draw.SortedSprites.Any(e => e.Kind == StoryBattleSpriteKind.Player) && s.Submitted == 2)).IsTrue();
        var returned = frames.Skip(second + 1).Where(s => s.Fade >= 0).ToArray();
        AssertThat(returned.All(s => s.Draw.SortedSprites.Any(e => e.Kind == StoryBattleSpriteKind.Player)
            && !s.Draw.SortedSprites.Any(e => e.Kind == StoryBattleSpriteKind.Summon) && s.Submitted == 2)).IsTrue();
        AssertThat(summoned.Where(s => s.Fade >= 0).Select(s => s.Fade).Distinct().ToArray()).ContainsExactly(Enumerable.Range(0, 72).ToArray());
        AssertThat(returned.Select(s => s.Fade).Distinct().ToArray()).ContainsExactly(Enumerable.Range(0, 72).ToArray());
        AssertThat(frames.All(s => s.Draw.WaveLevel == 0 && s.Draw.ShakeOffsetY == 0 && s.Draw.FadeStep == s.Fade)).IsTrue();
        AssertThat(frames[^1].Backups).IsEqual(bright.Backups + 2);
        AssertThat(frames[^1].Fade).IsEqual(-1);
    }

    private sealed record Sample(StoryBattleDrawSnapshot Draw, int Submitted, int Backups, int Fade);

    private static async Task<List<Sample>> Cast(SyntheticCampaignFixture fixture, bool summon)
    {
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en",
            saveDirectory: $"user://battle-effect-{fixture.Guid}", battleSeed: 1));
        var main = host.Main;
        await host.AwaitUpdates(1);
        var samples = new List<Sample>();
        void Capture()
        {
            if (main.WorldBattleView is { } view && view.Compositor is { } compositor)
                samples.Add(new(view.DrawSnapshot, compositor.BattleSpriteCount, compositor.BackupCount, compositor.FadeStep));
        }
        main.UpdateCompleted += Capture;
        try
        {
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "first command");
            var battle = main.WorldBattle!;
            AssertThat(battle.QueryCommands(0).Options.Any(o => o.Command.ObjectId == 300)).IsTrue();
            host.Tap(Key.M);
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.MagicMenu, "magic menu");
            host.Tap(Key.Enter);
            if (!summon)
            {
                await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.TargetMenu, "spell target");
                host.Tap(Key.Enter);
            }
            await host.WaitFor(() => battle.Current.Round == 1 && main.WorldBattleMode == StoryBattlePresentation.AttackMenu,
                "selection after spell");
            AssertThat(battle.Current.Players[0].Mp).IsEqual(40);
            AssertThat(main.WorldBattleSpellCompletions).IsEqual(1);
            host.AssertHealthy();
            return samples;
        }
        finally { main.UpdateCompleted -= Capture; }
    }

    private static SyntheticCampaignBuilder Campaign(int effect, bool summon) => SyntheticCampaignFixture.Create()
        .WithEventObject1Trigger(1)
        .WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """)
        .WithRoles(roles => roles[0].Magics[0] = 300)
        .WithEnemies(enemies => { enemies[0].Health = 2000; enemies[0].MagicId = 0xFFFF; enemies[0].MagicRate = 10; })
        .WithFireEffects(3).WithFighterSprites(10)
        .WithObjects(objects => objects.Add(new() { ObjectId = 300, View = "magic", RawWords = [30, 0, 0, 0, 0, 0, summon ? 26 : 10] }))
        .WithMagics(magics => magics.Add(new()
        {
            MagicId = 30, BaseDamage = 25, CostMp = 10, Effect = effect,
            Type = (int)(summon ? BattleMagicType.Summon : BattleMagicType.Normal)
        }));
}
