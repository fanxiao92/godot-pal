using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Audio;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Game.Battle;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using Pal.Tests.Fixtures;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Battle")]
public class WorldBattleScriptResultTests
{
    private sealed record Delivery(bool Victory, int Experience, int Cash, int StoryExperience, int StoryCash,
        int RoleExperience, uint Balance, uint WorldBalance, int Hp, int Mp, int EndScripts, bool Settlement, bool VictoryMusic);

    [TestCase(1000, 3, 34, 46, Timeout = 30000)]
    [TestCase(3, 3, 17, 23, Timeout = 30000)]
    [TestCase(1, 5, 0, 0, Timeout = 30000)]
    [TestCase(65535, 7, 0, 0, Timeout = 30000)]
    public async Task Surviving_enemy_ready_script_controls_the_next_attack_and_world_return(
        int word, int branch, int experience, int cash)
    {
        using var fixture = Campaign(word);
        using var log = new FakeLoggerFactory();
        using var host = Start(fixture, log);
        var main = host.Main;
        var frames = new List<(int Music, int? Pending, bool Settlement, int? HostMusic, int? HostPending)>();
        void Capture() => frames.Add((main.Dynamic!.World.Audio.MusicId, main.Dynamic.World.Audio.PendingMusicId,
            main.WorldBattleMode == StoryBattlePresentation.Settlement, main.AudioSnapshot?.CurrentBgmId, main.AudioSnapshot?.PendingBgmId));
        await host.AwaitUpdates(1);
        main.UpdateCompleted += Capture;
        try
        {
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "story command");
            var trigger = main.Dynamic!.Trigger!;
            var request = trigger.PendingBattle!;
            var battle = request.Session;
            await Attack(host);
            await host.WaitFor(() => !main.WorldBattleActive || main.WorldBattleMode == StoryBattlePresentation.Settlement
                || (battle.Current.Round == 1 && main.WorldBattleMode == StoryBattlePresentation.AttackMenu), "ready result");
            AssertThat(battle.Current.Enemies[0].ObjectId).IsEqual(0);
            AssertThat(battle.Current.Enemies[1].Hp).IsEqual(43);
            AssertThat(battle.Current.ScriptBattleResult!.Value).IsEqual(word);
            if (word == 1000)
            {
                AssertThat(battle.Result is null && battle.Settlement is null).IsTrue();
                AssertThat(main.WorldCash!.Cash).IsEqual(0u);
                AssertThat(frames.Any(f => f.Settlement || f.Music == 3 || f.Pending == 3)).IsFalse();
                AssertVictoryMusic(log, false);
                await Attack(host);
            }
            await ReturnToWorld(host);
            var result = battle.Result!;
            AssertThat(battle.OwnsResult(result)).IsTrue();
            AssertThat(trigger.AcknowledgeBattle(request.Id, result)).IsFalse();
            AssertThat(result.BranchAddress).IsEqual(branch);
            AssertThat(battle.Current.Round).IsEqual(word == 1000 ? 2 : 1);
            AssertThat(result.ScriptOutcomes.Count(s => s.ScriptAddress == 9)).IsEqual(1);
            bool won = experience > 0;
            int marker = branch switch { 5 => 100, 7 => 200, _ => 10 };
            var role = main.RoleLiveState!.Roles[0];
            var actual = new Delivery(result.Outcome == ClassicBattlePhase.Won, result.ExperienceGranted, result.CashGranted,
                main.StoryExperienceGranted, main.StoryCashGranted, role.PrimaryExperience.Value, result.State.Cash!.Value,
                main.WorldCash!.Cash, role.Hp, role.Mp, result.ScriptOutcomes.Count(s => s.Context == "battleEnd"),
                frames.Any(f => f.Settlement), frames.Any(f => f.Music == 3 || f.Pending == 3));
            uint balance = (uint)(cash + (won ? 7 : 0));
            var expected = new Delivery(won, experience, cash, experience, cash, experience,
                balance, balance + (uint)marker, won ? 80 : 60, won ? 35 : 20, won ? 1 : 0, won, won);
            AssertThat(actual == expected).OverrideFailureMessage($"word={word}, actual={actual}, expected={expected}").IsTrue();
            AssertThat(frames.Any(f => f.HostMusic == 3 || f.HostPending == 3)).IsEqual(won);
            AssertVictoryMusic(log, won);
        }
        finally { main.UpdateCompleted -= Capture; }
    }

    [TestCase(false, Timeout = 30000)]
    [TestCase(true, Timeout = 30000)]
    public async Task Dying_hook_loss_yields_to_the_queued_attack_or_actual_enemy_clear(bool clearEnemy)
    {
        using var fixture = Campaign(1, dying: true, clearEnemy: clearEnemy);
        using var log = new FakeLoggerFactory();
        using var host = Start(fixture, log, seed: 4);
        var main = host.Main;
        await host.AwaitUpdates(1);
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "first player command");
        var battle = main.Dynamic!.Trigger!.PendingBattle!.Session;
        await Attack(host);
        await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "second player command");
        AssertThat(battle.Current.SelectingPlayerIndex == 1).IsTrue();
        host.Tap(Key.D);
        await ReturnToWorld(host);
        var result = battle.Result!;
        var hook = battle.Events.Single(e => e.Kind == "roleHookCompleted");
        AssertThat(hook.Combat.ScriptBattleResult!.Value).IsEqual(1);
        AssertThat(hook.Combat.Players.Select(p => p.Hp).Order().ToArray()).ContainsExactly(19, 20);
        var voice = battle.Events.SelectMany(e => e.Sounds).Single(s => s.Kind == BattleSfxKind.PlayerDying);
        AssertThat(voice.SoundId).IsEqual(28);
        var dispatched = main.AudioSnapshot!.RecentSfxEvents.Single(s => s.Tag == nameof(BattleSfxKind.PlayerDying));
        AssertThat(dispatched.SoundId).IsEqual(28);
        AssertThat(dispatched.Source).IsEqual(AudioSoundSource.Battle);
        AssertThat(dispatched.StreamLoaded).IsTrue();
        AssertThat(hook.Combat.EnemyHp).IsEqual(clearEnemy ? 0 : 43);
        AssertThat(hook.Combat.Phase).IsEqual(clearEnemy ? ClassicBattlePhase.Won : ClassicBattlePhase.Resolving);
        AssertThat(battle.Events.Any(e => e.Sequence > hook.Sequence && e.Kind == "action"
            && e.Combat.LastAction?.Attacker == ClassicBattleSide.Player && e.Combat.EnemyHp == 0)).IsEqual(!clearEnemy);
        AssertThat(result.ScriptOutcomes.Count(s => s.Context == "roleHook")).IsEqual(1);
        AssertThat(result.Outcome).IsEqual(ClassicBattlePhase.Won);
        AssertThat(result.BranchAddress).IsEqual(3);
        AssertThat(result.ExperienceGranted).IsEqual(17);
        AssertThat(main.WorldCash!.Cash).IsEqual(40u);
        AssertVictoryMusic(log, true);
    }

    [TestCase(false, Timeout = 30000)]
    [TestCase(true, Timeout = 30000)]
    public async Task Dying_hook_sound_is_presented_once_and_recorded_without_redispatch_on_return(bool playSound)
    {
        using var fixture = Campaign(1, dying: true, playSound: playSound);
        using var log = new FakeLoggerFactory();
        using var host = Start(fixture, log, seed: 4);
        var main = host.Main;
        await host.AwaitUpdates(1);
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "first player command");
        var battle = main.Dynamic!.Trigger!.PendingBattle!.Session;
        await Attack(host);
        await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "second player command");
        var deliveries = new List<(bool InBattle, long Sequence, int Slot, ulong Playback)>();
        int queuedAtCommit = -1;
        var world = main.Dynamic.World;
        void OnCommit()
        {
            if (queuedAtCommit < 0 && battle.Result is not null)
                queuedAtCommit = world.Audio.PendingSounds.Count(s => s.SoundId == 45);
        }
        void Capture()
        {
            foreach (var sound in main.AudioSnapshot!.RecentSfxEvents.Where(s => s.Source == AudioSoundSource.Script && s.SoundId == 45))
            {
                if (deliveries.Count != 0 && deliveries[^1].Sequence >= sound.Sequence) continue;
                var voice = main.AudioHost!.SfxPlayers[sound.PoolSlot];
                deliveries.Add((main.WorldBattleActive, sound.Sequence, sound.PoolSlot,
                    voice.Playing ? voice.GetStreamPlayback().GetInstanceId() : 0));
            }
        }
        main.UpdateCompleted += Capture;
        world.WorldChanged += OnCommit;
        try
        {
            host.Tap(Key.D);
            await ReturnToWorld(host);
            await host.AwaitUpdates(1);
        }
        finally
        {
            main.UpdateCompleted -= Capture;
            world.WorldChanged -= OnCommit;
        }
        AssertThat(main.WorldCash!.Cash).IsEqual(40u);
        AssertThat(battle.Result!.ExperienceGranted).IsEqual(17);
        AssertThat(battle.Events.Count(e => e.Script?.Audio?.Kind == ScriptAudioKind.PlaySound)).IsEqual(playSound ? 1 : 0);
        AssertThat(world.SoundRequests.Select(s => s.SoundId).ToArray()).IsEqual(playSound ? new[] { 45 } : Array.Empty<int>());
        AssertThat(main.AudioSnapshot!.RecentSfxEvents.Count(s => s.Tag == nameof(BattleSfxKind.PlayerDying))).IsEqual(1);
        AssertThat(deliveries.Count(d => d.InBattle && d.Playback != 0)).IsEqual(playSound ? 1 : 0);
        AssertThat(deliveries.Count(d => !d.InBattle)).OverrideFailureMessage(
            $"queued at commit: {queuedAtCommit}, deliveries: {string.Join(", ", deliveries)}").IsEqual(0);
        AssertThat(queuedAtCommit).IsEqual(0);
    }

    [TestCase(Timeout = 30000)]
    public async Task Outer_script_sound_after_battle_still_dispatches_after_presented_hook_sound()
    {
        using var fixture = Campaign(1, dying: true, playSound: true, outerPlaySound: true);
        using var log = new FakeLoggerFactory();
        using var host = Start(fixture, log, seed: 4);
        var main = host.Main;
        await host.AwaitUpdates(1);
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "first player command");
        var battle = main.Dynamic!.Trigger!.PendingBattle!.Session;
        await Attack(host);
        await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "second player command");
        var deliveries = new List<(bool InBattle, long Sequence, int SoundId)>();
        var world = main.Dynamic.World;
        void Capture()
        {
            foreach (var sound in main.AudioSnapshot!.RecentSfxEvents.Where(s => s.Source == AudioSoundSource.Script && s.SoundId == 45))
            {
                if (deliveries.Count != 0 && deliveries[^1].Sequence >= sound.Sequence) continue;
                deliveries.Add((main.WorldBattleActive, sound.Sequence, sound.SoundId));
            }
        }
        main.UpdateCompleted += Capture;
        try
        {
            host.Tap(Key.D);
            await ReturnToWorld(host);
            await host.AwaitUpdates(1);
        }
        finally
        {
            main.UpdateCompleted -= Capture;
        }
        AssertThat(world.SoundRequests.Select(s => s.SoundId).ToArray()).ContainsExactly(45, 45);
        AssertThat(deliveries.Count(d => d.InBattle)).IsEqual(1);
        AssertThat(deliveries.Count(d => !d.InBattle)).IsEqual(1);
    }

    [TestCase("setMusicOneShot", Timeout = 30000)]
    [TestCase("stopMusic", Timeout = 30000)]
    [TestCase("playCdMusic", Timeout = 30000)]
    public async Task Battle_hook_music_opcodes_commit_persisted_words_and_exit_battle_restores_loop(string variant)
    {
        string hookCmd = variant switch
        {
            "setMusicOneShot" => """{"label":"L0010","op":"setMusic","musicId":1,"mode":1,"next":"L0011","source":{"index":16,"opcode":67,"operands":[1,1,0]}}""",
            "stopMusic" => """{"label":"L0010","op":"stopMusic","fadeUnits":2,"next":"L0011","source":{"index":16,"opcode":119,"operands":[2,0,0]}}""",
            _ => """{"label":"L0010","op":"playCdMusic","track":4,"musicId":1,"next":"L0011","source":{"index":16,"opcode":163,"operands":[4,1,0]}}"""
        };
        using var fixture = Campaign(1, dying: true, hookCommandOverride: hookCmd);
        using var log = new FakeLoggerFactory();
        using var host = Start(fixture, log, seed: 4);
        var main = host.Main;
        await host.AwaitUpdates(1);
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "first player command");
        await Attack(host);
        await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "second player command");
        host.Tap(Key.D);
        await ReturnToWorld(host);
        var world = main.Dynamic!.World;
        int expectedPersistedId = variant == "stopMusic" ? 0 : 1;
        int expectedPersistedMode = variant == "setMusicOneShot" ? 1 : 0;
        AssertThat(world.Audio.PersistedMusic).IsEqual(new TriggerMusicState(expectedPersistedId, expectedPersistedMode));
        AssertThat(world.Audio.CdTrack is null).IsTrue();
        // Advance past battle.c:1849's 1.0s exit-battle fade to inspect settled post-battle state.
        main.AudioHost!.Sync(1.2);
        var snap = main.AudioSnapshot!;
        AssertThat(snap.CurrentBgmId).IsEqual(expectedPersistedId);
        AssertThat(snap.CdTrack is null).IsTrue();
        if (expectedPersistedId > 0)
            AssertThat(snap.BgmLoop).IsTrue();
        else
            AssertThat(snap.IsPlaying).IsFalse();
    }

    private static void AssertVictoryMusic(FakeLoggerFactory log, bool won)
    {
        var requests = log.Events.Where(e => e.EventId.Name == "BattleAudioStateChanged"
            && e.Properties["Transition"] is "BattleVictory").ToArray();
        AssertThat(requests.Length).IsEqual(won ? 1 : 0);
        if (won) AssertThat((int)requests.Single().Properties["MusicId"]!).IsEqual(3);
    }

    private static WorldBoundaryHost Start(SyntheticCampaignFixture fixture, FakeLoggerFactory log, ulong seed = 1)
    {
        // Keep the victory cue longer than a single generator fill.
        string uri = $"{fixture.RootUri}/Audio/Bgm/bgm_0003.res";
        var track = ResourceLoader.Load<PalRixTrack>(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        AssertThat(track.TrackId).IsEqual(3);
        AssertThat(track.SourceSha256).IsEqual(fixture.SourceIdentity);
        AssertThat(track.SourceArchive).IsEqual("mus.mkf");
        AssertThat(track.SampleRate).IsEqual(SyntheticAudio.DefaultRixSampleRate);
        byte[] bytes = track.RixBytes;
        AssertThat(bytes.SequenceEqual(SyntheticAudio.CreateMinimalRixBytes())).IsTrue();
        // One second (70 updates) needs both delay bytes.
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(^4), 14 * RixSequencer.TickRateHz);
        AssertThat(RixSequencer.Validate(bytes).PatternByteLength).IsEqual(4);
        track.RixBytes = bytes;
        AssertThat(ResourceSaver.Save(track, uri)).IsEqual(Error.Ok);
        var data = ResourceLoader.Load<PalCampaignData>(fixture.CampaignDataUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        AssertThat(data.ObjectVariant).IsEqual("win95");
        AssertThat(data.SourceSha256).IsEqual(fixture.SourceIdentity);
        return new(fixture.CreateConfiguration(language: "en", saveDirectory: $"user://battle-result-{fixture.Guid}", battleSeed: seed), log);
    }

    private static async Task Attack(WorldBoundaryHost host)
    {
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu, "attack target");
        host.Tap(Key.Enter);
    }

    private static async Task ReturnToWorld(WorldBoundaryHost host)
    {
        var main = host.Main;
        await host.WaitFor(() =>
        {
            if (main.WorldBattleMode == StoryBattlePresentation.Settlement) host.Tap(Key.Enter);
            return !main.WorldBattleActive && main.Dynamic?.Phase == DynamicEventPhase.Exploring;
        }, "parent script returned");
        int x = main.Exploration!.Leader.X;
        host.Press(Key.Right);
        await host.WaitFor(() => main.Exploration.Leader.X > x, "movement after result");
        host.Release(Key.Right);
        AssertThat(main.WorldBattlesCompleted).IsEqual(1);
        host.AssertHealthy();
    }

    private const string ClearEnemy = """{"label":"L0010","op":"inflictDamageToEnemy","scope":1,"damage":43,"next":"L0011","source":{"index":16,"opcode":33,"operands":[1,43,0]}}""";
    private const string KeepEnemy = """{"label":"L0010","op":"end","mode":"keep","next":"L0011","source":{"index":16,"opcode":0,"operands":[0,0,0]}}""";

    private const string HookSound = """{"label":"L0010","op":"playSound","soundId":45,"next":"L0011","source":{"index":16,"opcode":71,"operands":[45,0,0]}}""";
    private const string OuterCash = """{"label":"L0003","op":"changeCash","amount":10,"to":"L0004","next":"L0004","source":{"index":3,"opcode":30,"operands":[10,4,0]}}""";
    private const string OuterSound = """{"label":"L0003","op":"playSound","soundId":45,"next":"L0004","source":{"index":3,"opcode":71,"operands":[45,0,0]}}""";

    private static SyntheticCampaignFixture Campaign(int word, bool dying = false, bool clearEnemy = false,
        bool playSound = false, bool outerPlaySound = false, string? hookCommandOverride = null) => SyntheticCampaignFixture.Create()
        .WithEventObject1Trigger(dying ? 1 : 2)
        .WithRoles(roles =>
        {
            roles[0].Hp = 60;
            roles[0].Mp = 20;
            if (!dying) return;
            for (int i = 0; i < 2; i++)
            {
                roles[i].Hp = 20;
                roles[i].Defense = 100;
                roles[i].NameWord = 36 + i;
                roles[i].CoveredBy = 1 - i;
                roles[i].DyingSound = 28;
            }
        })
        .WithWords("en", words =>
        {
            if (!dying) return;
            words[36] = "A";
            words[37] = "B";
        })
        .WithEnemies(enemies =>
        {
            var enemy = enemies[0];
            enemy.Health = 43;
            enemy.Level = enemy.Defense = 0;
            enemy.PhysicalResistance = 1;
            enemy.Exp = 17;
            enemy.Cash = 23;
            if (dying) enemy.Dexterity = 1000;
            else
            {
                enemy.MagicId = 65535;
                enemy.MagicRate = 10;
            }
        })
        .WithEnemyTeams(teams => teams[0].Enemies = dying ? [301] : [301, 302])
        .WithObjects(objects =>
        {
            objects.Add(new() { ObjectId = 301, View = "enemy", RawWords = [1, 0, 0, 13, 0, 0, 0] });
            if (dying)
            {
                for (int i = 0; i < 2; i++)
                    objects.Add(new() { ObjectId = 36 + i, View = "player", RawWords = [0, 0, 0, 15, 0, 0, 0] });
            }
            else objects.Add(new() { ObjectId = 302, View = "enemy", RawWords = [1, 0, 0, 0, 9, 0, 0] });
        })
        .WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setParty","roleId0":1,"roleId1":2,"roleId2":0,"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,2,0]}},
              {"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":"L0005","isBoss":false,"fleeTarget":"L0007","next":"L0003","source":{"index":2,"opcode":7,"operands":[1,5,7]}},
              {{{(outerPlaySound ? OuterSound : OuterCash)}}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"changeCash","amount":100,"to":"L0006","next":"L0006","source":{"index":5,"opcode":30,"operands":[100,6,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":"L0007","source":{"index":6,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0007","op":"changeCash","amount":200,"to":"L0008","next":"L0008","source":{"index":7,"opcode":30,"operands":[200,8,0]}},
              {"label":"L0008","op":"end","mode":"keep","next":"L0009","source":{"index":8,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0009","op":"setBattleResult","result":1,"next":"L000A","source":{"index":9,"opcode":137,"operands":[1,0,0]}},
              {"label":"L000A","op":"setBattleResult","result":{{{word}}},"next":"L000B","source":{"index":10,"opcode":137,"operands":[{{{word}}},0,0]}},
              {"label":"L000B","op":"end","mode":"advance","next":"L000C","source":{"index":11,"opcode":1,"operands":[0,0,0]}},
              {"label":"L000C","op":"end","mode":"keep","next":"L000D","source":{"index":12,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000D","op":"changeCash","amount":7,"to":"L000E","next":"L000E","source":{"index":13,"opcode":30,"operands":[7,14,0]}},
              {"label":"L000E","op":"end","mode":"keep","next":"L000F","source":{"index":14,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000F","op":"setBattleResult","result":1,"next":"L0010","source":{"index":15,"opcode":137,"operands":[1,0,0]}},
              {{{(hookCommandOverride ?? (clearEnemy ? ClearEnemy : playSound ? HookSound : KeepEnemy))}}},
              {"label":"L0011","op":"end","mode":"keep","next":null,"source":{"index":17,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();
}
