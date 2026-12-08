using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.State;
using Pal.Game.Battle;
using Pal.Game.Dialogue;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

internal static partial class TriggerDialogueCurrentHookContracts
{
    // Associated low rule construction for the original first zero-display inputs. Formal
    // Original cannot expose call counters, so retain their exact zero-call tuple HERE as
    // well as freezing the actual formal stream in the original test. No battle is started
    // through a Trigger session with this fake; these are caller-owned Classic rules.
    internal static void ZeroDrawConstruction(TriggerEventCollection events, DialogueLanguagePackage language,
        TriggerBattleContent content)
    {
        var random = new RejectAnyRandomCall();
        var roles = new RoleLiveState(content.InitialRoles.Values.ToArray());
        var equipment = BattleEquipmentState.Initialize(content);
        var party = content.Players.Select(player => player.RoleId).ToArray();
        var context = new BattleScriptContext(new(party, party[0], roles.Roles.Values.ToArray(), equipment.Capture(),
            party.Select(role => new BattlePoisonRow(role, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray())).ToArray(),
            null, null, [], [], new(0, 0, false, 28, 28, [], [])));
        var battle = new ClassicBattleLifecycleSession(content.InitialRoles.Values.ToArray(), content.Players,
            content.EnemyTeams[18], content.GrowthByRole, random, equipment, runEnemyBattleEndScripts: true, isBossBattle: true);
        var script = TriggerScriptSession.ForBattleScript(events, language, content, random, roles, context,
            28, 28, battle, equipment: equipment);
        AssertThat(script.Phase).IsEqual(TriggerScriptPhase.WaitingForBattle);
        AssertThat(script.Caller).IsEqual(28);
        AssertThat((random.IntCalls, random.FloatCalls, random.IntDraws, random.FloatDraws).Equals((0, 0, 0, 0))).IsTrue();
    }

    private sealed class RejectAnyRandomCall : IBattleRandom
    {
        internal int IntCalls { get; private set; }
        internal int FloatCalls { get; private set; }
        internal int IntDraws { get; private set; }
        internal int FloatDraws { get; private set; }
        public int NextInclusive(int from, int to)
        { IntCalls++; if (from != to) IntDraws++; throw new InvalidOperationException("Zero-display construction called integer RNG."); }
        public float NextInclusive(float from, float to)
        { FloatCalls++; if (from != to) FloatDraws++; throw new InvalidOperationException("Zero-display construction called float RNG."); }
    }

    // Core-rule/native-resource transport companion, hosted in Game.Tests to retain the
    // identical loaded event/numeric/language inputs. This is NOT formal entry/owner evidence.
    internal static async Task ExactRule(bool first, string mode)
    {
        using var input = new TriggerDialogueCurrentHookInput(first, mode);
        var random = new ExactRandom(first, input.Friend, input.RandomBranch);
        var initial = input.Content.InitialRoles.Values.OrderBy(role => role.RoleId).Select(role => role with
        {
            Hp = first ? role.Hp - 3 : role.Hp,
            Mp = first ? role.Mp - 3 : role.Mp,
            NameWord = input.Content.Players.Single(player => player.RoleId == role.RoleId).NameObjectId ?? role.NameWord
        }).ToArray();
        var owner = new RoleLiveState(initial);
        var equipment = BattleEquipmentState.Initialize(input.Content);
        int fd = first ? 0xA9B5 : 0;
        var bank = new[] { new BattleObjectScript(0, 0, 0), new BattleObjectScript(0, 1, input.Dying),
            new BattleObjectScript(37, 0, fd), new BattleObjectScript(37, 1, 0) };
        var party = input.Content.Players.Select(player => player.RoleId).ToArray();
        var context = new BattleScriptContext(new(party, 0, initial, equipment.Capture(),
            party.Select(role => new BattlePoisonRow(role, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray())).ToArray(),
            null, null, bank, [], new(0, 0, false, input.Caller, input.Caller, [], [])));
        // Classic's public rule constructor consumes explicit hook entries. The Game/Main
        // companion independently proves Name-bank reads and 0090 changes, including FD32.
        // Project the exact selected rule addresses; do not mutate the loaded content's seeds.
        var players = input.Content.Players.Select(player => player with
        {
            Hp = initial.Single(role => role.RoleId == player.RoleId).Hp,
            MaxHp = initial.Single(role => role.RoleId == player.RoleId).MaxHp,
            DyingScript = player.RoleId == 1 ? input.Dying : player.DyingScript,
            FriendDeathScript = input.Friend && player.RoleId == 0 ? 32 : player.FriendDeathScript
        }).ToArray();
        var lifecycle = new ClassicBattleLifecycleSession(initial, players, input.Content.EnemyTeams[18],
            input.Content.GrowthByRole, random, equipment, runEnemyBattleEndScripts: true, isBossBattle: first);
        var script = TriggerScriptSession.ForBattleScript(input.Events, input.Language, input.Content, random,
            owner, context, input.Caller, input.Caller, lifecycle, equipment: equipment);
        AssertThat(input.Content.PanelDeclaredRoles.Count).IsEqual(0);
        AssertThat(input.Content.Players.Select(player => player.NameObjectId).SequenceEqual(new int?[] { 37, 0 })).IsTrue();
        AssertThat(input.Content.Players[0].DyingScript).IsEqual(0);
        AssertThat(input.Content.Players[0].FriendDeathScript).IsEqual(fd);
        AssertThat(input.Content.Players[1].DyingScript).IsEqual(first ? 0xA96E : 40);
        AssertThat(input.Content.Players[1].FriendDeathScript).IsEqual(0);
        AssertThat((initial[0].Hp, initial[1].Hp, initial[0].Mp, initial[1].Mp)
            .Equals(first ? (97, 57, 17, 7) : (100, 60, 20, 10))).IsTrue();
        AssertThat((initial[0].MaxHp, initial[1].MaxHp, initial[0].MaxMp, initial[1].MaxMp).Equals((200, 240, 50, 240))).IsTrue();
        AssertThat(input.Content.Players[1].CoveredByRoleId).IsEqual(0);
        AssertThat(input.Content.EnemyTeams[18].Count).IsEqual(first || input.Friend ? 2 : 1);
        AssertThat(random.Tuple.Equals((0, 0, 0, 0, random.Total))).IsTrue();
        lifecycle.SelectAttack(0, 0); lifecycle.SelectAttack(1, first ? 1 : 0);
        int initiative = first || input.Friend ? 4 : 3;
        AssertThat(random.Tuple.Equals((0, initiative, 0, initiative, random.Total - initiative))).IsTrue();
        AssertThat(lifecycle.ResolveNextAction()).IsTrue();
        int wounded = first ? 13 : 16;
        AssertThat(lifecycle.Current.Combat.Players.Select(player => player.Hp).SequenceEqual(new[] { first ? 97 : 100, wounded })).IsTrue();
        AssertThat(lifecycle.Current.Roles[1].Hp).IsEqual(wounded);
        AssertThat(lifecycle.Current.Combat.Enemies.Select(enemy => enemy.Hp).SequenceEqual(first ? new[] { 43, 1 } : input.Friend ? new[] { 43, 43 } : new[] { 43 })).IsTrue();
        AssertThat(lifecycle.Completion is null).IsTrue();
        AssertThat(random.Tuple.Equals((5, initiative, 5, initiative, input.Friend ? 5 : first ? input.RandomBranch ? 10 : 9 : input.RandomBranch ? 6 : 5))).IsTrue();
        using var runner = ISceneRunner.Load("res://Tests/DialogueDisplayFixture.tscn", true);
        var display = (PalDialogueDisplay)runner.Scene()!;
        Exception? failure = null;
        void Fail(Exception error) => failure ??= error;
        display.Failed += Fail;
        try
        {
            async Task RunHook(bool friend)
            {
                var hook = script.PendingBattleHook ?? throw new InvalidOperationException("Missing rule hook.");
                AssertThat(hook.Kind).IsEqual(friend ? ClassicBattleHookKind.FriendDeath : ClassicBattleHookKind.Dying);
                AssertThat(hook.PartyIndex).IsEqual(friend ? 0 : 1);
                AssertThat(hook.RoleId).IsEqual(friend ? 0 : 1);
                AssertThat(hook.ScriptAddress).IsEqual(friend ? 32 : input.Dying);
                script.StartBattleHook(); // supported public seam over this caller-owned lifecycle
                var pending = script.PendingDisplay ?? throw new InvalidOperationException("Missing rule display.");
                AssertThat(script.Caller).IsEqual(friend ? 0 : 1);
                AssertThat(ReferenceEquals(script.RunningBattleHook, hook)).IsTrue();
                AssertThat(pending.Context.PortraitId).IsEqual(first ? 0 : 7);
                AssertThat(pending.MessageReferences[0].StartMessageId).IsEqual(friend ? 67 : input.HookMessage);
                var before = (lifecycle.Current, context.ObjectScripts.OrderBy(pair => pair.Key).ToArray(), random.Tuple);
                AssertThat(script.AcknowledgeDisplay(pending.Id)).IsFalse();
                AssertThat(ReferenceEquals(lifecycle.Current, before.Current)).IsTrue();
                AssertThat(random.Tuple.Equals(before.Tuple)).IsTrue();
                display.Start(pending, input.Font, Portrait(input, pending.Context.PortraitId), Prompts(input), Palette(input));
                var observer = new DisplayPollObserver(display);
                try
                {
                    await Wait(runner, () => observer.FirstNonTyping is not null, () => failure);
                    AssertThat(observer.FirstNonTyping!.Phase).IsEqual(DialogueDisplayPhase.WaitingForAdvance);
                    AssertThat(observer.FirstNonTyping.VisibleText).IsEqual(friend ? input.FriendText : input.HookText);
                    if (input.Title) AssertThat(observer.FirstNonTyping.TitleText).IsEqual(first ? "Z:" : "G:");
                    var waiting = (lifecycle.Current, script.Caller, script.ReturnEntry, script.Context,
                        Bank: BankWords(context.ObjectScripts), Entropy: random.Tuple, Roles: RoleWords(owner));
                    observer.Arm(() => (lifecycle.Current, script.Caller, script.ReturnEntry, script.Context,
                        Bank: BankWords(context.ObjectScripts), Entropy: random.Tuple, Roles: RoleWords(owner)));
                    runner.SimulateKeyPress(Key.Space); runner.SimulateKeyRelease(Key.Space);
                    await Wait(runner, () => observer.Eligible is not null, () => failure);
                    observer.AssertCompleted(pending.Display);
                    AssertThat(observer.EligibleOwner!.Equals(waiting)).IsTrue();
                    AssertThat(script.AcknowledgeDisplay(pending.Id)).IsTrue();
                    AssertThat(script.AcknowledgeDisplay(pending.Id)).IsFalse();
                }
                finally { observer.Dispose(); }
                AssertThat(script.PendingDisplay is null && script.PendingBattleHook is null && script.RunningBattleHook is null).IsTrue();
                AssertThat(script.Caller).IsEqual(input.Caller);
                AssertThat(lifecycle.Current.Combat.Phase).IsEqual(ClassicBattlePhase.Resolving);
                int end = friend || input.RandomBranch ? 34 : input.SecondOrder ? 27 : input.Future ? 26 : input.Seed ? first ? 0xA970 : 42 : 22;
                AssertThat(script.CurrentPosition!.SourceAddress).IsEqual(end);
                AssertThat(context.ObjectScripts[(0, 1)]).IsEqual(input.Dying);
                AssertThat(context.ObjectScripts[(37, 0)]).IsEqual(input.SecondOrder ? 32 : fd);
                AssertThat(context.ObjectScripts[(0, 0)]).IsEqual(0);
                AssertThat(context.ObjectScripts[(37, 1)]).IsEqual(0);
            }
            if (input.Zero)
            {
                AssertThat(script.PendingBattleHook is null && script.RunningBattleHook is null && script.PendingDisplay is null).IsTrue();
                AssertThat(script.Phase).IsEqual(TriggerScriptPhase.WaitingForBattle);
                AssertThat(script.Caller).IsEqual(input.Caller);
            }
            else await RunHook(false);
            int hookInts = input.RandomBranch ? 6 : 5;
            AssertThat(random.Tuple.Equals((hookInts, initiative, hookInts, initiative, input.Friend ? 5 : first ? 9 : 5))).IsTrue();
            if (input.Friend)
            {
                AssertThat(lifecycle.ResolveNextAction()).IsTrue();
                AssertThat(lifecycle.Current.Combat.Players.Select(player => player.Hp).SequenceEqual(new[] { first ? 97 : 100, 0 })).IsTrue();
                AssertThat(lifecycle.Current.Combat.LastAction!.Damage).IsEqual(wounded);
                AssertThat(lifecycle.Current.Combat.LastAction.CovererPartyIndex is null).IsTrue();
                AssertThat(random.Tuple.Equals((10, 4, 10, 4, 0))).IsTrue();
                await RunHook(true);
                AssertThat(lifecycle.Completion is null).IsTrue();
                AssertThat(context.ObjectScripts[(37, 0)]).IsEqual(32);
                return; // bounded two-hook case remains active; no invented victory
            }
            AssertThat(lifecycle.ResolveNextAction()).IsTrue();
            AssertThat(lifecycle.Current.Combat.LastAction!.Damage).IsEqual(43);
            AssertThat(lifecycle.Current.Combat.LastAction.ActorIndex).IsEqual(0);
            AssertThat(lifecycle.Current.Combat.LastAction.Critical).IsFalse();
            if (first)
            {
                AssertThat(lifecycle.Current.Combat.Enemies.Select(enemy => enemy.Hp).SequenceEqual(new[] { 0, 1 })).IsTrue();
                AssertThat(lifecycle.Completion is null).IsTrue();
                AssertThat(random.Tuple.Equals((input.RandomBranch ? 10 : 9, 5, input.RandomBranch ? 10 : 9, 5, 4))).IsTrue();
                AssertThat(lifecycle.ResolveNextAction()).IsTrue();
                AssertThat(lifecycle.Current.Combat.LastAction!.Damage).IsEqual(7);
            }
            else
            {
                AssertThat(lifecycle.Current.Combat.Players[0].Counts.Attack).IsEqual(1);
                AssertThat(lifecycle.Current.Combat.Players[0].Counts.Health).IsEqual(2);
                AssertThat(lifecycle.Current.Combat.Players.Select(player => player.Hp).SequenceEqual(new[] { 100, 16 })).IsTrue();
            }
            AssertThat(lifecycle.Current.Combat.Phase).IsEqual(ClassicBattlePhase.Won);
            AssertThat(lifecycle.Current.Combat.Enemies.All(enemy => enemy.Hp == 0)).IsTrue();
            var completion = lifecycle.Completion ?? throw new InvalidOperationException("Missing actual rule completion.");
            AssertThat(lifecycle.OwnsCompletion(completion)).IsTrue();
            AssertThat(completion.ExperienceGranted).IsEqual(0); AssertThat(completion.CashGranted).IsEqual(0);
            AssertThat(lifecycle.VictorySettlement!.ExperienceGranted).IsEqual(0);
            AssertThat(lifecycle.VictorySettlement.CashGranted).IsEqual(0);
            AssertThat(lifecycle.PendingBattleEndScript is null).IsTrue();
            var final = lifecycle.Current.Roles;
            AssertThat((final[0].Hp, final[1].Hp, final[0].Mp, final[1].Mp).Equals(first ? (148, 126, 33, 123) : (150, 128, 35, 125))).IsTrue();
            AssertThat(RoleWords(owner)).IsEqual(JsonSerializer.Serialize(initial.OrderBy(role => role.RoleId)));
            int finalInts = first ? input.RandomBranch ? 13 : 12 : input.RandomBranch ? 10 : 9;
            int finalFloats = first ? 6 : 4;
            AssertThat(random.Tuple.Equals((finalInts, finalFloats, finalInts, finalFloats, 0))).IsTrue();
        }
        finally
        {
            display.Failed -= Fail;
            runner.SimulateKeyRelease(Key.Space);
            var children = display.GetChildren().ToArray();
            runner.Dispose();
            AssertThat(GodotObject.IsInstanceValid(display)).IsFalse();
            foreach (var child in children) AssertThat(GodotObject.IsInstanceValid(child)).IsFalse();
        }
    }

    private static PalDialogueIndexedImage? Portrait(TriggerDialogueCurrentHookInput input, int id) => id == 0 ? null :
        input.First ? input.FirstResources!.Portraits[id] : input.Story!.Portraits[id];
    private static PalDialogueIndexedImage[] Prompts(TriggerDialogueCurrentHookInput input) =>
        input.First ? input.FirstResources!.Prompts.ToArray() : input.Story!.Prompts.ToArray();
    private static Color[] Palette(TriggerDialogueCurrentHookInput input) => input.First
        ? Enumerable.Range(0, 256).Select(index => new Color(input.StaticFiles!.Static.Scene.Palette.Rgb[index * 3] / 255f,
            input.StaticFiles.Static.Scene.Palette.Rgb[index * 3 + 1] / 255f, input.StaticFiles.Static.Scene.Palette.Rgb[index * 3 + 2] / 255f)).ToArray()
        : input.Story!.Palette.ToArray();
    private static string RoleWords(RoleLiveState owner) => JsonSerializer.Serialize(owner.Roles.Values.OrderBy(role => role.RoleId));
    private static string BankWords(System.Collections.Generic.IReadOnlyDictionary<(int ObjectId, int SlotIndex), int> bank) =>
        JsonSerializer.Serialize(bank.OrderBy(pair => pair.Key).Select(pair => (pair.Key.ObjectId, pair.Key.SlotIndex, pair.Value).ToString()));

    private static async Task Wait(ISceneRunner runner, Func<bool> condition, Func<Exception?> error)
    {
        for (int i = 0; i < 120; i++)
        {
            if (error() is { } failure) throw new InvalidOperationException("Dialogue transport failed.", failure);
            if (condition()) return;
            await runner.SimulateFrames(1);
        }
        if (error() is { } last) throw new InvalidOperationException("Dialogue transport failed.", last);
        AssertThat(condition()).IsTrue();
    }

    // Tracks every actual update from session birth; never waits for a correct state as proof
    // of the first callback. The first post-input AND first eligible100ms callback are latched.
    private sealed class DisplayPollObserver : IDisposable
    {
        private readonly PalDialogueDisplay display;
        private DialogueDisplaySession? previous;
        private DialogueDisplayPhase? previousPhase;
        private uint remainder;
        private readonly System.Collections.Generic.Dictionary<DialogueDisplaySession,
            (DialogueDisplayPhase? Phase, uint Remainder, DialogueDisplaySnapshot? First)> sessions = new();
        private Func<object>? capture;
        private object? waiting;
        private bool armed;
        internal DialogueDisplaySnapshot? FirstNonTyping { get; private set; }
        internal DialogueDisplaySession? ObservedProducer => previous;
        internal DialogueDisplaySnapshot? First { get; private set; }
        internal DialogueDisplaySnapshot? Eligible { get; private set; }
        internal DialogueDisplaySession? EligibleProducer { get; private set; }
        internal object? EligibleOwner { get; private set; }
        private bool firstPoll;
        private bool earlyChange;
        internal DisplayPollObserver(PalDialogueDisplay display) { this.display = display; display.UpdateCompleted += Sample; }
        private void Sample()
        {
            bool same = ReferenceEquals(previous, display.Session);
            if (!same)
            {
                if (previous is not null) sessions[previous] = (previousPhase, remainder, FirstNonTyping);
                var saved = display.Session is not null && sessions.TryGetValue(display.Session, out var found) ? found : default;
                previousPhase = saved.Phase; remainder = saved.Remainder; FirstNonTyping = saved.First;
                same = previousPhase is not null;
            }
            if (FirstNonTyping is null && display.Current is { Phase: not DialogueDisplayPhase.Typing } current)
                FirstNonTyping = current;
            uint elapsed = (uint)Math.Clamp((long)Math.Round(display.GetProcessDeltaTime() * 1000), 0L, uint.MaxValue);
            bool poll = false;
            if (same && previousPhase == DialogueDisplayPhase.WaitingForAdvance)
            { ulong total = (ulong)remainder + elapsed; poll = total >= 100; remainder = (uint)(total % 100); }
            else remainder = 0;
            previous = display.Session; previousPhase = display.Current?.Phase;
            if (!armed) return;
            var owner = capture!();
            if (First is null) { First = display.Current; firstPoll = poll; }
            if (poll)
            {
                Eligible = display.Current; EligibleProducer = display.Session; EligibleOwner = owner;
                armed = false;
            }
            else if (display.Current?.Phase != DialogueDisplayPhase.WaitingForAdvance || !owner.Equals(waiting)) earlyChange = true;
        }
        internal void Arm(Func<object> capture)
        {
            this.capture = capture; waiting = capture(); First = null; Eligible = null;
            EligibleProducer = null; EligibleOwner = null; firstPoll = false; earlyChange = false; armed = true;
        }
        internal void AssertCompleted(DialogueDisplaySession producer)
        {
            AssertThat(First is not null).IsTrue();
            if (!firstPoll) AssertThat(First!.Phase).IsEqual(DialogueDisplayPhase.WaitingForAdvance);
            AssertThat(earlyChange).IsFalse();
            AssertThat(ReferenceEquals(EligibleProducer, producer)).IsTrue();
            AssertThat(Eligible!.Phase).IsEqual(DialogueDisplayPhase.Completed);
        }
        public void Dispose() => display.UpdateCompleted -= Sample;
    }

    // Each ranged request is checked before consuming its independently authored literal.
    private sealed class ExactRandom : IBattleRandom
    {
        private readonly (bool Float, float From, float To, float Value)[] draws;
        private int next;
        private int ints, floats, intDraws, floatDraws;
        internal int Total => draws.Length;
        internal (int Ints, int Floats, int IntDraws, int FloatDraws, int Remaining) Tuple => (ints, floats, intDraws, floatDraws, draws.Length - next);
        internal ExactRandom(bool first, bool friend, bool randomTarget)
        {
            (bool, float, float, float)[] queue = Enumerable.Repeat((true, .9f, 1.1f, 1f), first || friend ? 4 : 3).ToArray();
            (bool, float, float, float)[] hit = [(false, 0, 1, 1), (false, 0, 16, 0), (false, 0, 2, 0), (false, 0, 1, 0), (false, 1, 10, 1)];
            (bool, float, float, float)[] strike = [(false, 1, 2, 1), (false, 0, 5, 1), (false, 0, 11, 11), (true, 1, 1.125f, 1), (false, 2, 3, 2)];
            (bool, float, float, float)[] second = [(false, 1, 2, 1), (false, 0, 5, 1), (true, 1, 1.125f, 1), (false, 2, 3, 2)];
            draws = friend ? [.. queue, .. hit, .. hit] : randomTarget
                ? [.. queue, .. hit, (false, 1, 100, 50), .. strike, .. (first ? second : [])]
                : [.. queue, .. hit, .. strike, .. (first ? second : [])];
        }
        public int NextInclusive(int from, int to) { ints++; if (from == to) return from; intDraws++; return (int)Take(false, from, to); }
        public float NextInclusive(float from, float to) { floats++; if (from == to) return from; floatDraws++; return Take(true, from, to); }
        private float Take(bool floating, float from, float to)
        {
            if (next >= draws.Length || draws[next].Float != floating || draws[next].From != from || draws[next].To != to)
                throw new InvalidOperationException($"Unexpected current-hook rule draw {next}: {floating}/{from}..{to}.");
            return draws[next++].Value;
        }
    }
}
