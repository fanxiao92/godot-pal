using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Input;
using Pal.Game.Battle;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using Pal.Tests.Fixtures;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Battle")]
public class WorldBattleFeedbackBoundaryTests
{
    [TestCase(Timeout = 20000)]
    public async Task Round_receipt_is_not_a_command_menu_even_when_auto_attack_is_enabled()
    {
        using var fixture = Campaign();
        using var host = Start(fixture);
        var main = host.Main;
        var frames = new List<Frame>();
        void Observe() => frames.Add(Capture(main));
        main.UpdateCompleted += Observe;
        try
        {
            var battle = await EnterBattle(host);
            host.Tap(Key.A);
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.Feedback, "last player attack");
            AssertThat(main.WorldBattleAutoBattle).IsTrue();
            AssertThat(battle.Current.LastAction!.Attacker).IsEqual(ClassicBattleSide.Player);
            AssertThat(battle.Current.EnemyHp > 0 && battle.Current.Players[0].Hp > 0).IsTrue();
            AssertThat(battle.PendingPause?.Category == BattlePauseCategory.RoundBoundary).IsTrue();
            AssertThat(battle.QueryCommands(0).Options.Count).IsEqual(0);
            await host.WaitFor(() => battle.Events.Any(e => e.Kind == "roundContinued"), "round acknowledged");
            AssertThat(battle.Current.Phase).IsEqual(ClassicBattlePhase.Resolving);
            AssertThat(frames.Any(f => f.Mode == StoryBattlePresentation.RoundBoundary)).IsTrue();
            AssertThat(frames.Any(f => f.Pause == BattlePauseCategory.RoundBoundary && f.Menu)).IsFalse();
        }
        finally { main.UpdateCompleted -= Observe; }
        host.AssertHealthy();
    }

    [TestCase(false, false, Timeout = 20000)]
    [TestCase(true, false, Timeout = 20000)]
    [TestCase(false, true, Timeout = 20000)]
    public async Task Escape_cancels_only_future_player_auto_attacks(bool afterReceipt, bool story)
    {
        using var fixture = Campaign(story);
        using var host = Start(fixture);
        var main = host.Main;
        var frames = new List<Frame>();
        var history = new List<RoundSnapshot>();
        (int Update, ulong ProcessFrame)? firstContinuation = null;
        void Observe()
        {
            frames.Add(Capture(main));
            history.Add(SampleRound(main));
            if (firstContinuation is null && main.WorldBattle is { PendingPause: null } session
                && session.Events.Any(e => e.Kind == "roundContinued"))
                firstContinuation = (host.UpdateCount, Engine.GetProcessFrames());
        }
        main.UpdateCompleted += Observe;
        try
        {
            var battle = await EnterBattle(host);
            if (!story)
            {
                host.Tap(Key.Escape);
                await host.AwaitUpdates(1);
                AssertThat(battle.QueryCommands(0).Options.Count > 0).IsTrue();
                host.Tap(Key.A);
            }
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.Feedback, "auto attack before receipt");
            AssertThat(main.WorldBattleAutoBattle).IsTrue();
            AssertThat(battle.Current.EnemyHp > 0 && battle.Current.Players[0].Hp > 0).IsTrue();
            AssertThat(battle.Current.LastAction!.Attacker).IsEqual(ClassicBattleSide.Player);
            AssertThat(battle.PendingPause?.Category == BattlePauseCategory.RoundBoundary).IsTrue();
            int receipt = battle.PendingPause!.Sequence;
            if (!afterReceipt)
            {
                host.Tap(Key.Escape);
                host.Tap(Key.Escape);
                host.AssertHealthy();
                AssertThat(battle.PendingPause!.Sequence).IsEqual(receipt);
            }
            int rounds = afterReceipt ? 2 : 1;
            bool sent = false;
            ulong deadline = Time.GetTicksMsec() + 10000;
            if (afterReceipt)
            {
                await host.WaitUntil(() => firstContinuation.HasValue, "first unpaused round continuation", deadline);
                var edge = firstContinuation!.Value;
                AssertThat(host.UpdateCount).IsEqual(edge.Update);
                AssertThat(Engine.GetProcessFrames() > edge.ProcessFrame).IsTrue();
                AssertThat(main.LogicalInput.HasEdge(LogicalKey.Cancel)).IsFalse();
                host.Tap(Key.Escape);
                sent = true;
            }
            await host.WaitUntil(() => battle.Events.Count(e => e.Kind == "roundContinued") == rounds,
                "auto rounds completed", deadline);
            AssertThat(sent).IsEqual(afterReceipt);
            AssertThat(battle.Acknowledge(receipt)).IsFalse();
            AssertThat(main.WorldBattleAutoBattle).IsEqual(story);
            AssertAutoRounds(battle, history, rounds, receipt, story);
            AssertThat(frames.Any(f => f.Menu && f.Pause != null)).IsFalse();
            if (!story)
            {
                AssertThat(main.WorldBattleMode == StoryBattlePresentation.AttackMenu).IsTrue();
                AssertThat(battle.QueryCommands(0).Options.Count > 0).IsTrue();
                host.Tap(Key.D);
                await host.WaitFor(() => battle.Current.Round > rounds, "first manual command");
                await host.WaitFor(() => battle.Events.Count(e => e.Kind == "roundContinued") > rounds, "defend replay");
                AssertThat(battle.Events.SelectMany(e => e.Sounds).Count(s => s.Kind == BattleSfxKind.PlayerDefend)).IsEqual(1);
                AssertThat(battle.Events.Count(e => e.Kind == "action")).IsEqual(2 * (rounds + 1));
            }
        }
        finally { main.UpdateCompleted -= Observe; }
        host.AssertHealthy();
    }

    private readonly record struct RoundSnapshot(int LastSequence, int Round, int? Pending, int Actions, bool AutoBattle);

    private static RoundSnapshot SampleRound(Main main) => main.WorldBattle is { } battle
        ? new(battle.Events[^1].Sequence, battle.Current.Round, battle.PendingPause?.Sequence,
            battle.Events.Count(e => e.Kind == "action"), battle.Current.AutoBattle)
        : default;

    private static void AssertAutoRounds(BattleSession battle, List<RoundSnapshot> history, int rounds, int receipt, bool story)
    {
        // A single runner wait can return after the next automatic round has already attacked.
        // Locate each ACK by its event sequence, then account for the entire live suffix too.
        var continued = battle.Events.Where(e => e.Kind == "roundContinued").ToArray();
        AssertThat(continued.Length).IsEqual(rounds);
        for (int i = 0; i < rounds; i++)
        {
            int sequence = continued[i].Sequence;
            int index = history.FindIndex(s => s.LastSequence >= sequence);
            AssertThat(index > 0).IsTrue();
            AssertThat(history[index - 1].Pending ?? -1).IsEqual(receipt + i);
            bool automatic = story || i + 1 < rounds;
            var expected = new RoundSnapshot(sequence, automatic ? i + 2 : i + 1, null, 2 * (i + 1), automatic);
            var actual = history[index];
            AssertThat(actual == expected).OverrideFailureMessage(
                $"round={i + 1}, receipt={receipt + i}, actual={actual}, expected={expected}").IsTrue();
        }
        int resolved = rounds;
        if (battle.PendingPause is { } pending)
        {
            AssertThat(story).IsTrue();
            AssertThat(pending.Category).IsEqual(BattlePauseCategory.RoundBoundary);
            AssertThat(pending.Sequence).IsEqual(receipt + rounds);
            resolved++;
        }
        var actions = battle.Events.Where(e => e.Kind == "action").ToArray();
        AssertThat(actions.Length).IsEqual(2 * resolved);
        for (int i = 0; i < resolved; i++)
        {
            int start = i == 0 ? battle.Events[0].Sequence : continued[i - 1].Sequence;
            AssertThat(actions[2 * i].Sequence).IsEqual(start + 1);
            AssertThat(actions[2 * i + 1].Sequence).IsEqual(start + 2);
            AssertThat(actions[2 * i].Combat.Round).IsEqual(i + 1);
            AssertThat(actions[2 * i + 1].Combat.Round).IsEqual(i + 1);
            AssertThat(actions[2 * i + 1].Combat.LastAction is { Attacker: ClassicBattleSide.Player } hit && hit.Round == i + 1).IsTrue();
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Escape_during_poison_preview_neither_answers_the_line_nor_queues_another_attack()
    {
        using var fixture = Campaign(poisonLines: 1);
        using var host = Start(fixture);
        var main = host.Main;
        var frames = new List<Frame>();
        void Observe() => frames.Add(Capture(main));
        main.UpdateCompleted += Observe;
        try
        {
            var battle = await EnterBattle(host);
            host.Tap(Key.A);
            await host.WaitFor(() => main.WorldBattleMode is StoryBattlePresentation.Feedback or StoryBattlePresentation.HookDialogue,
                "poison preview");
            AssertThat(main.WorldBattleMode == StoryBattlePresentation.Feedback).IsTrue();
            AssertThat(battle.PendingPause?.Category == BattlePauseCategory.Display).IsTrue();
            AssertThat(main.WorldBattleAutoBattle).IsTrue();
            int receipt = battle.PendingPause!.Sequence;
            host.Tap(Key.Escape);
            await host.WaitFor(() => main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance, "poison still needs confirmation");
            AssertThat(battle.PendingPause?.Sequence ?? -1).IsEqual(receipt);
            host.Tap(Key.Enter);
            await host.WaitFor(() => battle.Events.Any(e => e.Kind == "roundContinued"), "manual after poison");
            AssertThat(main.WorldBattleAutoBattle).IsFalse();
            AssertThat(FeedbackStarts(frames)).IsEqual(1);
            AssertThat(battle.QueryCommands(0).Options.Count > 0).IsTrue();
            host.Tap(Key.D);
            await host.WaitFor(() => battle.Current.Round == 2, "manual defense");
        }
        finally { main.UpdateCompleted -= Observe; }
        host.AssertHealthy();
    }

    [TestCase(0, false, Timeout = 30000)]
    [TestCase(0, true, Timeout = 30000)]
    [TestCase(1, false, Timeout = 30000)]
    [TestCase(2, true, Timeout = 30000)]
    public async Task Both_strikes_and_the_death_sound_precede_the_first_command(int poisonLines, bool turnStart)
    {
        using var fixture = Campaign(dual: true, poisonLines: poisonLines, turnStart: turnStart);
        using var host = Start(fixture);
        var main = host.Main;
        var frames = new List<Frame>();
        void Observe() => frames.Add(Capture(main));
        main.UpdateCompleted += Observe;
        try
        {
            var battle = await EnterBattle(host);
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.TargetMenu, "first enemy targeted");
            host.Tap(Key.Enter);
            await FinishRound(host, frames, poisonLines, turnStart);
            var actions = battle.Events.Where(e => e.Kind == "action").ToArray();
            AssertThat(actions.Length).IsEqual(4);
            AssertThat(actions.Take(2).All(e => e.Combat.LastAction == null)).IsTrue();
            AssertThat(actions[2].Combat.LastAction!.SecondStrike).IsFalse();
            AssertThat(actions[3].Combat.LastAction!.SecondStrike).IsTrue();
            AssertThat(actions[3].Combat.Enemies[0].ObjectId).IsEqual(0);
            AssertThat(actions[3].Combat.Enemies[1].Hp).IsEqual(43);
            AssertThat(battle.Events.SelectMany(e => e.Sounds).Count(s => s.Kind == BattleSfxKind.EnemyDeath)).IsEqual(1);
            AssertThat(main.AudioSnapshot!.RecentSfxEvents.Count(s => s.Tag == nameof(BattleSfxKind.EnemyDeath) && s.SoundId == 29)).IsEqual(1);
            AssertNumbers(frames, actions[2].Combat.LastAction!.Damage, actions[3].Combat.LastAction!.Damage);
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.TargetMenu, "survivor targeted");
            AssertThat(main.WorldBattleSelectedTargetSlot).IsEqual(1);
            host.Tap(Key.Enter);
            await host.WaitFor(() => battle.Current.Round == 2, "second attack accepted");
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.Settlement, "last enemy defeated");
            var all = battle.Events.Where(e => e.Kind == "action").ToArray();
            AssertThat(all.Length).IsEqual(6);
            // The survivor's pass retains the previous strike, not a second delivery.
            AssertThat(ReferenceEquals(all[4].Combat.LastAction, all[3].Combat.LastAction)).IsTrue();
            AssertThat(all[5].Combat.LastAction!.TargetIndex).IsEqual(1);
            AssertThat(FeedbackStarts(frames)).IsEqual(3);
            AssertThat(battle.Events.SelectMany(e => e.Sounds).Count(s => s.Kind == BattleSfxKind.EnemyDeath)).IsEqual(2);
        }
        finally { main.UpdateCompleted -= Observe; }
        host.AssertHealthy();
    }

    [TestCase(Timeout = 30000)]
    public async Task A_second_spell_with_its_own_script_dialogue_is_presented_after_that_receipt_before_selection()
    {
        using var fixture = Campaign(enemySpell: "dialogue");
        using var host = Start(fixture);
        var main = host.Main;
        var frames = new List<Frame>();
        void Observe() => frames.Add(Capture(main));
        main.UpdateCompleted += Observe;
        try
        {
            var battle = await EnterBattle(host);
            host.Tap(Key.D);
            await host.WaitFor(() => main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance
                || battle.Current.Round == 1 && main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "second spell script");
            AssertThat(battle.PendingPause?.ScriptAddress ?? -1).IsEqual(15);
            AssertThat(FeedbackStarts(frames)).IsEqual(1);
            AssertThat(main.WorldBattleSpellCompletions).IsEqual(1);
            host.Tap(Key.Enter);
            await FinishRound(host, frames, 0, false);
            AssertThat(main.WorldBattleSpellCompletions).IsEqual(2);
            var spells = battle.Events.Where(e => e.Kind == "action" && e.Combat.LastAction?.MagicObjectId == 300).ToArray();
            AssertThat(spells.Length).IsEqual(2);
            AssertNumbers(frames, spells[0].Combat.LastAction!.Damage, spells[1].Combat.LastAction!.Damage);
            host.Tap(Key.D);
            await host.WaitFor(() => battle.Current.Round == 2, "defend after replayed spell");
        }
        finally { main.UpdateCompleted -= Observe; }
        host.AssertHealthy();
    }

    [TestCase("ready", 0, false, Timeout = 30000)]
    [TestCase("use", 1, false, Timeout = 30000)]
    [TestCase("success", 0, true, Timeout = 30000)]
    [TestCase("none", 2, true, Timeout = 30000)]
    public async Task Two_enemy_spells_leave_no_displaced_caster_or_shake(string blow, int poisonLines, bool turnStart)
    {
        using var fixture = Campaign(poisonLines: poisonLines, turnStart: turnStart, enemySpell: blow);
        using var host = Start(fixture);
        var main = host.Main;
        var frames = new List<Frame>();
        void Observe() => frames.Add(Capture(main));
        main.UpdateCompleted += Observe;
        try
        {
            var battle = await EnterBattle(host);
            var home = main.WorldBattleView!.DrawSnapshot.EnemyPosition;
            host.Tap(Key.D);
            await FinishRound(host, frames, poisonLines, turnStart);
            var actions = battle.Events.Where(e => e.Kind == "action").ToArray();
            AssertThat(actions.Length).IsEqual(3);
            AssertThat(actions[0].Combat.LastAction is null).IsTrue();
            AssertThat(actions.Skip(1).All(e => e.Combat.LastAction is { Attacker: ClassicBattleSide.Enemy, MagicObjectId: 300, Damage: > 0 })).IsTrue();
            AssertThat(main.WorldBattleSpellCompletions).IsEqual(2);
            AssertThat(battle.Events.SelectMany(e => e.Sounds).Count(s => s.Kind == BattleSfxKind.EnemyMagicCast)).IsEqual(2);
            AssertThat(battle.Events.SelectMany(e => e.Sounds).Count(s => s.Kind == BattleSfxKind.EnemyDeath)).IsEqual(0);
            AssertNumbers(frames, actions[1].Combat.LastAction!.Damage, actions[2].Combat.LastAction!.Damage);
            AssertThat(frames.Any(f => f.Shake != 0)).IsTrue();
            AssertThat(frames.All(f => f.Mode == StoryBattlePresentation.Feedback || f.Shake == 0)).IsTrue();
            AssertThat(battle.Events.Count(e => e.Script?.Op == "blowAwayEnemies")).IsEqual(blow == "none" ? 0 : 1);
            AssertThat(actions[1].Combat.BlowOffset).IsEqual(blow is "use" or "success" ? 16 : 0);
            AssertThat(frames.Where(f => f.Mode == StoryBattlePresentation.Feedback).All(f =>
                f.Enemy == home || f.Enemy == home + new Vector2(12, 6) || f.Enemy == home + new Vector2(16, 8))).IsTrue();
            AssertThat(actions[2].Combat.BlowOffset).IsEqual(0);
            AssertThat(main.WorldBattleView.DrawSnapshot.EnemyPosition).IsEqual(home);
            int command = frames.Count;
            host.Tap(Key.D);
            await host.WaitFor(() => battle.Current.Round == 2, "defense accepted after both spell impacts");
            AssertThat(frames[command].Mode == StoryBattlePresentation.Resolving).IsTrue();
            AssertThat(frames[command].Enemy).IsEqual(home);
        }
        finally { main.UpdateCompleted -= Observe; }
        host.AssertHealthy();
    }

    private static async Task FinishRound(WorldBoundaryHost host, List<Frame> frames, int poisonLines, bool turnStart)
    {
        var main = host.Main;
        var battle = main.WorldBattle!;
        var expected = new[] { 10, 12 }.Take(poisonLines);
        if (turnStart) expected = expected.Append(15);
        foreach (int address in expected)
        {
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.HookDialogue
                && main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance
                || (battle.Current.Round == 1 && main.WorldBattleMode == StoryBattlePresentation.AttackMenu), "line or premature command");
            AssertThat(battle.PendingPause?.ScriptAddress ?? -1).IsEqual(address);
            AssertThat(battle.QueryCommands(0).Options.Count).IsEqual(0);
            AssertThat(FeedbackStarts(frames)).IsEqual(2);
            AssertThat(frames.SelectMany(f => f.Digits).Select(d => (d.Slot, d.BornAt)).Distinct().Count()).IsEqual(2);
            if (battle.Current.Enemies.Count == 2)
                AssertThat(main.AudioSnapshot!.RecentSfxEvents.Count(s => s.Tag == nameof(BattleSfxKind.EnemyDeath))).IsEqual(1);
            int receipt = battle.PendingPause!.Sequence;
            host.Tap(Key.Enter);
            await host.WaitFor(() => battle.PendingPause?.Sequence != receipt, "dialogue acknowledged");
            AssertThat(battle.Acknowledge(receipt)).IsFalse();
        }
        await host.WaitFor(() => battle.Current.Round == 1 && main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "manual selection");
        AssertThat(FeedbackStarts(frames)).IsEqual(2);
        AssertThat(frames.Any(f => f.Mode is StoryBattlePresentation.Feedback or StoryBattlePresentation.RoundBoundary or StoryBattlePresentation.HookDialogue && (f.Menu || f.CanSelect))).IsFalse();
        AssertThat(battle.QueryCommands(0).Options.Count > 0).IsTrue();
        AssertThat(battle.Events.Count(e => e.Kind == "roundContinued")).IsEqual(1);
    }

    private static int FeedbackStarts(List<Frame> frames) => frames.Zip(frames.Skip(1)).Count(p =>
        p.First.Mode != StoryBattlePresentation.Feedback && p.Second.Mode == StoryBattlePresentation.Feedback);

    private static void AssertNumbers(List<Frame> frames, int first, int second)
    {
        var numbers = frames.SelectMany(f => f.Digits).GroupBy(d => (d.Slot, d.BornAt)).ToArray();
        AssertThat(numbers.Length).IsEqual(2);
        AssertThat(numbers.All(n => n.All(d => d.Color == StoryNumberColor.Blue))).IsTrue();
        var visible = frames.SelectMany(f => f.Digits.GroupBy(d => (d.Slot, d.BornAt)))
            .DistinctBy(g => g.Key).Select(g => g.Reverse().Aggregate(0, (n, d) => n * 10 + d.Digit)).ToArray();
        AssertThat(visible).ContainsExactly(first, second);
    }

    private sealed record Frame(StoryBattlePresentation? Mode, BattlePauseCategory? Pause, bool Menu, bool CanSelect,
        IReadOnlyList<StoryNumberDigit> Digits, Vector2 Enemy, int Shake);

    private static Frame Capture(Main main) => new(main.WorldBattleMode, main.WorldBattle?.PendingPause?.Category,
        main.WorldBattleView?.HudLayout?.CommandMenuVisible == true, main.WorldBattle?.QueryCommands(0).Options.Count > 0,
        main.WorldBattleView?.NumberDigits.ToArray() ?? [], main.WorldBattleView?.DrawSnapshot.EnemyPosition ?? Vector2.Zero,
        main.WorldBattleView?.Compositor?.ShakeOffsetY ?? 0);

    [TestCase(false, true, "en", Timeout = 20000)]
    [TestCase(false, false, "zh-Hans", Timeout = 20000)]
    [TestCase(true, false, "en", Timeout = 20000)]
    public async Task Only_boss_rewards_have_the_long_deadline_and_each_confirm_advances_one_page(bool boss, bool confirm, string language)
    {
        using var fixture = SyntheticCampaignFixture.Create().WithEventObject1Trigger(1)
            .WithEnemies(enemies => { enemies[0].Exp = 120; enemies[0].Cash = 150; })
            .WithObjects(objects => objects.Add(new() { ObjectId = 300, View = "magic", RawWords = [30, 0, 0, 0, 0, 0, 10] }))
            .WithMagics(magics => magics.Add(new() { MagicId = 30, BaseDamage = 25, Effect = 3 }))
            .WithFireEffects(3)
            .WithWords("en", words => { words[300] = "Frost"; words[33] = "Learn:"; })
            .WithWords("zh-Hans", words => { words[300] = "寒霜"; words[33] = "习得:"; })
            .WithCommandsJson($$$"""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {{{(boss ? BossBattle : OrdinaryBattle)}}},
                  {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
        var data = ResourceLoader.Load<PalCampaignData>(fixture.CampaignDataUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        data.Roles[0].LevelUpMagicLevels = [2];
        data.Roles[0].LevelUpMagicIds = [300];
        AssertThat(ResourceSaver.Save(data, fixture.CampaignDataUri)).IsEqual(Error.Ok);
        using var logs = new FakeLoggerFactory();
        using var host = Start(fixture, language, logs);
        var main = host.Main;
        const string advanceEvent = "WorldBattleSettlementPageAdvanced";
        var pages = new List<(ulong Time, StoryBattleSettlementPage? Page, int Advances)>();
        void Observe() => pages.Add((Time.GetTicksMsec(), main.WorldBattleView?.SettlementPage,
            logs.Events.Count(e => e.EventId.Name == advanceEvent)));
        bool DuringUpdate(int index, uint tick) =>
            unchecked(tick - (uint)pages[index - 1].Time) <= pages[index].Time - pages[index - 1].Time;
        main.UpdateCompleted += Observe;
        try
        {
            var battle = await EnterBattle(host);
            host.Tap(Key.A);
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.Settlement, "reward page");
            var view = main.WorldBattleView!;
            AssertThat(view.SettlementPage is StoryBattleSettlementPage.Rewards { Experience: 120, Cash: 150 }).IsTrue();
            int pageIndex = 0;
            uint? lastAdvance = null;
            async Task Next(bool byKey, uint duration)
            {
                var current = view.SettlementPage;
                int start = pages.FindIndex(p => ReferenceEquals(p.Page, current));
                AssertThat(start > 0).IsTrue();
                if (byKey) host.Tap(Key.Enter);
                await host.WaitFor(() => !main.WorldBattleActive || !ReferenceEquals(current, view.SettlementPage), "one page transition");
                int end = pages.FindIndex(start, p => !ReferenceEquals(p.Page, current));
                AssertThat(end > start).IsTrue();
                var advances = logs.Events.Where(e => e.EventId.Name == advanceEvent).ToArray();
                AssertThat(pages[start].Advances).IsEqual(pageIndex);
                AssertThat(pages[end - 1].Advances).IsEqual(pageIndex);
                AssertThat(pages[end].Advances).IsEqual(pageIndex + 1);
                AssertThat(advances.Length).IsEqual(pageIndex + 1);
                var entry = advances[pageIndex];
                AssertThat(entry.Properties["PageIndex"]).IsEqual(pageIndex);
                AssertThat(entry.Properties["Confirmed"]).IsEqual(byKey);
                uint shown = (uint)entry.Properties["ShownAt"]!;
                uint previous = (uint)entry.Properties["PreviousTick"]!;
                uint now = (uint)entry.Properties["CurrentTick"]!;
                uint elapsed = unchecked(now - shown);
                uint priorElapsed = unchecked(previous - shown);
                string timing = $"{entry.Message}, deadline={duration}, priorElapsed={priorElapsed}, elapsed={elapsed}, "
                    + $"completed={pages[start - 1].Time}/{pages[start].Time}/{pages[end - 1].Time}/{pages[end].Time}";
                // Completion brackets each decision, but drawing and audio can delay it by different amounts.
                AssertThat(DuringUpdate(start, shown) && DuringUpdate(end - 1, previous) && DuringUpdate(end, now))
                    .OverrideFailureMessage(timing).IsTrue();
                if (lastAdvance is uint prior) AssertThat(shown).IsEqual(prior);
                if (byKey)
                {
                    AssertThat(elapsed < duration).OverrideFailureMessage(timing).IsTrue();
                    AssertThat(pages[end].Time - pages[start].Time < duration).OverrideFailureMessage(timing).IsTrue();
                }
                else
                {
                    AssertThat(priorElapsed < duration).OverrideFailureMessage(timing).IsTrue();
                    AssertThat(elapsed >= duration).OverrideFailureMessage(timing).IsTrue();
                    AssertThat(pages[end].Time - pages[start - 1].Time >= duration).OverrideFailureMessage(timing).IsTrue();
                }
                lastAdvance = now;
                pageIndex++;
            }
            await Next(confirm, boss ? 5500u : 3000u);
            AssertThat(view.SettlementPage is StoryBattleSettlementPage.LevelUp { Rows.Count: 8 }).IsTrue();
            await Next(confirm, 3000);
            foreach (var gain in battle.Settlement!.Growth.Single().HiddenGains)
            {
                AssertThat(view.SettlementPage is StoryBattleSettlementPage.HiddenGain page && page.Amount == gain.Amount).IsTrue();
                await Next(true, 3000);
            }
            AssertThat(view.SettlementPage is StoryBattleSettlementPage.LearnedMagic).IsTrue();
            var learned = (StoryBattleSettlementPage.LearnedMagic)view.SettlementPage!;
            AssertThat(learned.Verb).IsEqual(language == "en" ? "Learn:" : "习得:");
            AssertThat(learned.MagicName).IsEqual(language == "en" ? "Frost" : "寒霜");
            AssertThat(view.HudLayer!.TextBuffer.DrawnGlyphCount).IsEqual(learned.RoleName.Length + learned.Verb.Length + learned.MagicName.Length);
            await Next(true, 3000);
            AssertThat(main.WorldBattlesCompleted).IsEqual(1);
            AssertThat(main.WorldCash!.Cash).IsEqual(150u);
        }
        finally { main.UpdateCompleted -= Observe; }
        host.AssertHealthy();
    }

    private const string BossBattle = """{"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}}""";
    private const string OrdinaryBattle = """{"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":false,"fleeTarget":"L0002","next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,2]}}""";

    private static WorldBoundaryHost Start(SyntheticCampaignFixture fixture, string language = "en", FakeLoggerFactory? logs = null)
    {
        var data = ResourceLoader.Load<PalCampaignData>(fixture.CampaignDataUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        AssertThat(data.ObjectVariant).IsEqual("win95");
        AssertThat(data.SourceSha256).IsEqual(fixture.SourceIdentity);
        return new(fixture.CreateConfiguration(language: language, saveDirectory: $"user://battle-feedback-{fixture.Guid}", battleSeed: 1), logs);
    }

    private static async Task<BattleSession> EnterBattle(WorldBoundaryHost host)
    {
        await host.AwaitUpdates(1);
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.WorldBattleActive, "story battle");
        if (!host.Main.WorldBattleAutoBattle)
            AssertThat(host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu).IsTrue();
        return host.Main.WorldBattle!;
    }

    private static SyntheticCampaignFixture Campaign(bool story = false, bool dual = false, int poisonLines = 0,
        bool turnStart = false, string? enemySpell = null) => SyntheticCampaignFixture.Create()
        .WithEventObject1Trigger(poisonLines > 0 ? 4 : story ? 1 : 2)
        .WithRoles(roles => { roles[0].AttackStrength = 45; roles[0].Dexterity = enemySpell is null ? 5 : 500; })
        .WithEnemies(enemies =>
        {
            var enemy = enemies[0];
            enemy.Health = dual ? 43 : 1000;
            enemy.Level = enemy.Defense = 0;
            enemy.PhysicalResistance = 1;
            enemy.Dexterity = 180;
            enemy.MagicId = enemySpell is null ? 0xFFFF : 300;
            if (enemySpell is not null)
            {
                enemy.DualMove = 1;
                enemy.MagicFrames = enemy.ActWaitFrames = 2;
            }
            enemy.MagicRate = 10;
            enemy.DeathSound = 29;
        })
        .WithEnemyTeams(teams => teams[0].Enemies = dual ? [301, 302] : [301])
        .WithFireEffects(3)
        .WithMagics(magics => magics.Add(new() { MagicId = 30, BaseDamage = 25, Effect = 3, Shake = 2, Type = (int)BattleMagicType.Normal }))
        .WithObjects(objects =>
        {
            objects.Add(new() { ObjectId = 301, View = "enemy", RawWords = [1, 0, dual ? 6 : turnStart ? 14 : 0, 0, enemySpell == "ready" ? 17 : 0, 0, 0] });
            int use = enemySpell switch { "use" => 17, "dialogue" => 14, _ => 0 };
            objects.Add(new() { ObjectId = 300, View = "magic", RawWords = [30, 0, enemySpell == "success" ? 17 : 0, use, 0, 0, 10] });
            if (dual) objects.Add(new() { ObjectId = 302, View = "enemy", RawWords = [1, 0, turnStart ? 14 : 0, 0, 0, 0, 0] });
            objects.Add(new() { ObjectId = 161, View = "poison", RawWords = [4, 0, 9, 0, 0, 0, 0] });
        })
        .WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"enableAutoBattle","next":"L0002","source":{"index":1,"opcode":138,"operands":[0,0,0]}},
              {"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"applyPoisonToPlayer","scope":1,"objectId":161,"next":"L0005","source":{"index":4,"opcode":41,"operands":[1,161,0]}},
              {"label":"L0005","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0006","source":{"index":5,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0006","op":"setStatusPlayer","status":8,"rounds":1,"next":"L0007","source":{"index":6,"opcode":45,"operands":[8,1,0]}},
              {"label":"L0007","op":"end","mode":"advance","next":"L0008","source":{"index":7,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0008","op":"end","mode":"keep","next":"L0009","source":{"index":8,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0009","op":"end","mode":"advance","next":"L000A","source":{"index":9,"opcode":1,"operands":[0,0,0]}},
              {"label":"L000A","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L000B","source":{"index":10,"opcode":65535,"operands":[1,0,0]}},
              {{{(poisonLines == 2 ? BetweenLines : EndPoison)}}},
              {"label":"L000C","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L000D","source":{"index":12,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L000D","op":"end","mode":"keep","next":"L000E","source":{"index":13,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000E","op":"end","mode":"advance","next":"L000F","source":{"index":14,"opcode":1,"operands":[0,0,0]}},
              {"label":"L000F","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0010","source":{"index":15,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0010","op":"end","mode":"keep","next":"L0011","source":{"index":16,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0011","op":"blowAwayEnemies","strength":16,"next":"L0012","source":{"index":17,"opcode":107,"operands":[16,0,0]}},
              {"label":"L0012","op":"end","mode":"advance","next":"L0013","source":{"index":18,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0013","op":"end","mode":"keep","next":null,"source":{"index":19,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();

    private const string BetweenLines = """{"label":"L000B","op":"changeCash","amount":7,"to":"L000C","next":"L000C","source":{"index":11,"opcode":30,"operands":[7,12,0]}}""";
    private const string EndPoison = """{"label":"L000B","op":"end","mode":"keep","next":"L000C","source":{"index":11,"opcode":0,"operands":[0,0,0]}}""";
}
