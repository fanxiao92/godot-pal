// COMPLETE REPLACEMENT SUPPORT, PROPOSAL ONLY. No product edits or execution.
using System.Text.Json;
using System.Text.Json.Nodes;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Xunit;

namespace Pal.Core.Tests;

public sealed partial class MidbattleRoleHookTests
{
    private sealed class CompleteFormalRig : IDisposable
    {
        public required TriggerScriptSession Outer;
        public required TriggerBattleRequest Request;
        public required DynamicEventWorld World;
        public required OriginalBattleRandom Random;
        public required TriggerBattleContent Content;
        public required TriggerEventCollection Events;
        public required TriggerDialogueRequest? Prefix;
        public required int OwnerName;
        public required int Slot;
        public required int Entry;
        public required int Target;
        public required ClassicBattleHookKind Kind;
        public required uint InitialRandom;
        public required int StartAddress;
        public required int NextAddress;
        public required KeyValuePair<(int ObjectId, int SlotIndex), int>[] OriginalBank;
        public required string OriginalRoles;
        public required Guid OriginalCallId;
        public Guid CallId => OriginalCallId;
        public void Dispose() => Random.Dispose();
    }

    private static string CompleteJson<T>(T value) => JsonSerializer.Serialize(value);
    private static KeyValuePair<(int ObjectId, int SlotIndex), int>[] CompleteBank(DynamicEventWorld world) =>
        world.ObjectScripts.OrderBy(x => x.Key).ToArray();
    private static KeyValuePair<(int ObjectId, int SlotIndex), int>[] CompleteBank(BattleStateSnapshot state) =>
        state.ObjectScripts.Select(row => new KeyValuePair<(int ObjectId, int SlotIndex), int>(
            (row.ObjectId, row.SlotIndex), row.Entry)).OrderBy(x => x.Key).ToArray();

    // The Name value is changed by a REAL enemy-ready script, before the real incoming
    // action. This is the live private path, not an initial player-entry projection.
    // Fixed states are authored inputs, not a seed search or Original adapter.
    private static CompleteFormalRig CompleteFormalStart(ClassicBattleHookKind kind, int ownerName,
        int target, int initialEntry, int privateReadyEntry, int handlerEntry = 5,
        string exit = "keep", bool alias = false, DynamicEventWorld? existingWorld = null,
        int declaredEntry = 0, bool nextBattle = false, bool terminalFirst = false, bool showPrefix = true)
    {
        var source = Content(kind == ClassicBattleHookKind.FriendDeath ? 40 : 60);
        int callerRole = kind == ClassicBattleHookKind.FriendDeath ? 0 : target;
        int slot = kind == ClassicBattleHookKind.FriendDeath ? 0 : 1;
        int name0 = alias ? ownerName : callerRole == 0 ? ownerName : 0;
        int name1 = alias ? ownerName : callerRole == 1 ? ownerName : ownerName == 0 ? 65535 : 0;
        var rows = source.InitialRoles.Values.Select(row =>
        {
            var player = source.Players.Single(value => value.RoleId == row.RoleId);
            return row with { NameWord = row.RoleId == 0 ? name0 : name1,
                Attack = player.Attack, Defense = player.Defense, Dexterity = player.Dexterity,
                MagicPower = player.MagicPower, FleeRate = player.FleeRate };
        }).ToArray();
        var players = source.Players.Select(player => player with
        {
            NameObjectId = player.RoleId == 0 ? name0 : name1,
            FriendDeathScript = 0,
            DyingScript = 0
        }).ToArray();
        if (alias && target == 0)
        {
            rows = rows.Select(row => row.RoleId == 0 ? row with { Hp = 40, MaxHp = 200, CoveredByRoleId = 1 } : row).ToArray();
            players[0] = players[0] with { Hp = 40, MaxHp = 200, CoveredByRoleId = 1 };
        }
        players = players.Select(player =>
        {
            bool owns = player.NameObjectId == ownerName;
            return !owns ? player : kind == ClassicBattleHookKind.FriendDeath
                ? player with { FriendDeathScript = declaredEntry }
                : player with { DyingScript = declaredEntry };
        }).ToArray();
        if (kind == ClassicBattleHookKind.FriendDeath && handlerEntry == 31
            && initialEntry == 31 && privateReadyEntry == 0)
            players = players.Select(player => player with { FriendDeathScript = 31 }).ToArray();
        // Prefix display is the same real outer boundary for every mapped case;
        // handler31 retains its original authored random-band body untouched.
        var fixture = CapturedKeepFixture(ownerName, slot);
        if (!showPrefix)
            fixture.Commands[2] = ProposalCommand(2, 0x3c, "setDialog", new()
                { ["box"] = "upper", ["portraitId"] = 0, ["color"] = 0, ["rngWord"] = 0 });
        // The formal fixture ends after the hook and a real player strike, without
        // a second online rules path. Its enemy HP1 is deliberately protocol-only;
        // all old HP43/hit44/queue518 words remain in linked ScriptedRandom rules.
        var enemy = source.EnemyTeams[18][0] with { Hp = 1, ObjectId = 7, ReadyScript = 60,
            Attack = terminalFirst ? 80 : source.EnemyTeams[18][0].Attack };
        int startAddress = terminalFirst ? 2 : 3;
        int nextAddress = terminalFirst ? 3 : 4;
        if (terminalFirst)
        {
            fixture.Commands[2] = StartBattle(2);
            fixture.Commands[3] = StartBattle(3);
        }
        else if (nextBattle)
        {
            fixture.Commands[4] = StartBattle(4);
            fixture.Commands[4]!["next"] = "L0009";
            fixture.Commands[9] = ProposalCommand(9, 0, "end", new() { ["mode"] = "keep" });
        }
        if (exit == "pc-zero")
            fixture.Commands[7] = ProposalCommand(7, 6, "randomJump", new() { ["rate"] = 0, ["to"] = "L0000" });
        while (fixture.Commands.Count < 66)
            fixture.Commands.Add(ProposalCommand(fixture.Commands.Count, 0, "end", new() { ["mode"] = "keep" }));
        fixture.Index["source"]!["instructionCount"] = 66;
        fixture.Index["source"]!["byteLength"] = 66 * 8;
        fixture.Commands[60] = ProposalCommand(60, 0x90, "setObjectScript", new()
            { ["objectId"] = ownerName, ["value"] = privateReadyEntry, ["slotIndex"] = slot });
        fixture.Commands[61] = ProposalCommand(61, 0, "end", new() { ["mode"] = "keep" });
        if (terminalFirst)
        {
            // First physical KO has no dying hook; its script-produced Name entry
            // and ready continuation are part of the owned result for battle two.
            fixture.Commands[61] = ProposalCommand(61, 0x90, "setObjectScript", new()
                { ["objectId"] = 7, ["value"] = 64, ["slotIndex"] = 2 });
            fixture.Commands[62] = ProposalCommand(62, 0, "end", new() { ["mode"] = "keep" });
            fixture.Commands[64] = ProposalCommand(64, 0x30, "boostStat", new()
                { ["field"] = 19, ["percent"] = 9999, ["roleOperand"] = 1 });
            fixture.Commands[65] = ProposalCommand(65, 0, "end", new() { ["mode"] = "keep" });
        }
        fixture.Commands[59]!["next"] = "L003C";
        fixture.Commands[65]!["next"] = null;
        if (exit == "cross-file")
        {
            fixture.Index["files"] = new JsonArray("hooks", "rolehooks");
            var roleCommands = new JsonArray();
            while (fixture.Commands.Count > 5)
            {
                roleCommands.Add(fixture.Commands[5]!.DeepClone());
                fixture.Commands.RemoveAt(5);
            }
            fixture.Commands[4]!["next"] = "rolehooks#L0005";
            fixture.Files["hooks"]["entries"]![1]!["target"] = "rolehooks#L0005";
            fixture.Files["hooks"]["entries"]![2]!["target"] = "rolehooks#L001F";
            fixture.Files.Add("rolehooks", new JsonObject { ["formatVersion"] = 1,
                ["profile"] = "faithful", ["fileId"] = "rolehooks", ["entries"] = new JsonArray(), ["commands"] = roleCommands });
        }
        var content = new TriggerBattleContent(rows, players, source.GrowthByRole,
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = [enemy] },
            source.RoleEquipment, source.EquipmentObjects.Values.ToArray(), source.PanelDeclaredRoles.ToArray(),
            allowFullRoster: true);
        var world = existingWorld ?? DynamicEventWorld.ForHost(new DynamicEventSessionTests.DynamicFixture().Rules(),
            DynamicEventSessionTests.DynamicFixture.Leader(), 1, 11, 12);
        Assert.Null(world.RoleLiveState); // preserve the old bank-only host domain
        if (existingWorld is null)
        {
            var partyFixture = new DynamicEventSessionTests.DynamicFixture();
            partyFixture.Commands[1] = ProposalCommand(1, 0x75, "setParty", new()
                { ["roleId0"] = 1, ["roleId1"] = 2, ["roleId2"] = 0 });
            partyFixture.Commands[2] = ProposalCommand(2, 0, "end", new() { ["mode"] = "keep" });
            var partyScript = new TriggerScriptSession(partyFixture.Load(), Language(), world);
            partyScript.Start("scene", "npc", 5);
            Assert.Equal(TriggerScriptPhase.Completed, partyScript.Phase);
        }
        Assert.Equal(new[] { 0, 1 }, world.PartyRoles);
        world.SetObjectScript(ownerName, initialEntry, slot);
        uint state = target == 0 ? 1u : 0x12345678u;
        var random = OriginalBattleRandom.FromState(state);
        var events = fixture.Load();
        var outer = new TriggerScriptSession(events, Language(), content, random, world);
        outer.Start("hooks", "npc", 28);
        TriggerDialogueRequest? prefix = null;
        if (!terminalFirst && showPrefix)
        {
            prefix = Assert.IsType<TriggerDialogueRequest>(outer.PendingDisplay);
            Assert.NotEqual(Guid.Empty, prefix.Id);
            Assert.Equal((10, 10), (prefix.Content.StartMessageId, prefix.Content.EndMessageId));
            Assert.Equal(new TriggerPosition("hooks", "L0002", 2), Assert.Single(prefix.MessageReferences).Position);
            FinishDisplay(outer);
            Assert.Equal(DialogueDisplayPhase.Completed, prefix.Display.Current.Phase);
        }
        var request = Assert.IsType<TriggerBattleRequest>(outer.PendingBattle);
        var rig = new CompleteFormalRig { Outer = outer, Request = request, World = world, Random = random,
            Content = content, Events = events, Prefix = prefix, OwnerName = ownerName, Slot = slot,
            Entry = handlerEntry, Target = target, Kind = kind, InitialRandom = state,
            StartAddress = startAddress, NextAddress = nextAddress, OriginalBank = CompleteBank(world),
            OriginalRoles = CompleteJson(outer.BattleRoles), OriginalCallId = outer.CallId };
        CompleteAssertFrame(rig, request, startAddress, nextAddress);
        Assert.NotEqual(Guid.Empty, outer.CallId);
        Assert.NotEqual(Guid.Empty, request.Id);
        Assert.NotEqual(outer.CallId, request.Id);
        Assert.Equal(initialEntry, request.Setup.State.ObjectScripts.Single(row => row.ObjectId == ownerName && row.SlotIndex == slot).Entry);
        CompleteAssertBankDomain(rig);
        return rig;
    }

    private static void CompleteAssertFrame(CompleteFormalRig rig, TriggerBattleRequest request, int address, int next)
    {
        Assert.Same(request, rig.Outer.PendingBattle);
        Assert.Equal(rig.CallId, rig.Outer.CallId);
        Assert.Equal(TriggerScriptPhase.WaitingForBattle, rig.Outer.Phase);
        Assert.Equal(28, rig.Outer.Caller);
        Assert.Equal(28, request.Caller);
        Assert.Equal(1, rig.Outer.ReturnEntry);
        Assert.Equal(new TriggerPosition("hooks", $"L{address:X4}", address), rig.Outer.CurrentPosition);
        Assert.Equal(new TriggerPosition("hooks", $"L{address:X4}", address), request.Position);
        Assert.Equal(18, request.EnemyTeamId);
        Assert.True(request.IsBoss);
        Assert.Equal(next, request.NextAddress);
        Assert.Null(request.LossAddress);
        Assert.Null(request.FleeAddress);
        Assert.Null(rig.Outer.PendingDisplay);
        Assert.Null(rig.Outer.RunningBattleHook);
        Assert.Null(rig.Outer.RunningBattleEndScript);
        Assert.Null(rig.World.RoleLiveState);
    }

    private static void CompleteAssertBankDomain(CompleteFormalRig rig)
    {
        var names = rig.Content.Players.Select(p => p.NameObjectId!.Value).Distinct().Order().ToArray();
        Assert.Equal(names.Length * 2, rig.OriginalBank.Length);
        Assert.Equal(names.SelectMany(name => new[] { (name, 0), (name, 1) }).Order(),
            rig.OriginalBank.Select(row => row.Key));
        foreach (var row in rig.OriginalBank.Where(row => row.Key != (rig.OwnerName, rig.Slot)))
        {
            var declared = rig.Content.Players.First(player => player.NameObjectId == row.Key.ObjectId);
            Assert.Equal(row.Key.SlotIndex == 0 ? declared.FriendDeathScript : declared.DyingScript, row.Value);
        }
    }

    private static void CompleteAssertBankExceptOwner(CompleteFormalRig rig)
    {
        Assert.Equal(rig.OriginalBank.Where(row => row.Key != (rig.OwnerName, rig.Slot)),
            CompleteBank(rig.World).Where(row => row.Key != (rig.OwnerName, rig.Slot)));
        Assert.Equal(rig.OriginalBank.Length, rig.World.ObjectScripts.Count);
    }

    private static void CompleteAssertPrivateBankExceptOwner(CompleteFormalRig rig, BattleStateSnapshot state, int entry)
    {
        var bank = CompleteBank(state);
        Assert.Equal(rig.OriginalBank.Length, bank.Length);
        Assert.Equal(rig.OriginalBank.Where(row => row.Key != (rig.OwnerName, rig.Slot)),
            bank.Where(row => row.Key != (rig.OwnerName, rig.Slot)));
        Assert.Equal(entry, bank.Single(row => row.Key == (rig.OwnerName, rig.Slot)).Value);
    }

    private static void CompleteSelectAttacks(TriggerBattleRequest request)
    {
        request.Session.SelectAttack(0, 0);
        request.Session.SelectAttack(1, 0);
    }

    private static void CompleteAssertIncoming(CompleteFormalRig rig, int privateEntry, bool expectsHook)
    {
        CompleteSelectAttacks(rig.Request);
        Assert.True(rig.Request.Session.Advance());
        var combat = rig.Request.Session.Current;
        var action = Assert.IsType<ClassicBattleAction>(combat.LastAction);
        Assert.Equal((ClassicBattleSide.Enemy, 0, rig.Target, rig.Content.Players[rig.Target].RoleId),
            (action.Attacker, action.ActorIndex, action.TargetIndex, action.TargetId));
        Assert.False(action.Evaded);
        Assert.Null(action.CovererPartyIndex);
        Assert.Equal(1, combat.Enemies[0].Hp);
        Assert.Equal(rig.Content.InitialRoles[rig.Target].Hp - action.Damage, combat.Players[rig.Target].Hp);
        Assert.Equal(rig.OriginalRoles, CompleteJson(rig.Outer.BattleRoles));
        Assert.Equal(rig.InitialRandom, rig.Random.CurrentState);
        CompleteAssertPrivateBankExceptOwner(rig, rig.Request.Session.State, privateEntry);
        Assert.Contains(rig.Request.Session.Events, item => item.Script?.ScriptAddress == 60 && item.Script.Op == "setObjectScript");
        CompleteAssertFrame(rig, rig.Request, rig.StartAddress, rig.NextAddress);
        if (expectsHook)
        {
            int caller = rig.Kind == ClassicBattleHookKind.FriendDeath ? 0 : rig.Target;
            Assert.Equal(new ClassicBattleRoleHook(rig.Kind, caller, caller, rig.Entry), combat.PendingRoleHook);
            Assert.Equal(ClassicBattlePhase.RoleHook, combat.Phase);
            Assert.Equal(("roleHook", (int?)caller, rig.Entry),
                (rig.Request.Session.PendingPause!.Kind, rig.Request.Session.PendingPause.Caller, rig.Request.Session.PendingPause.ScriptAddress));
        }
        else
        {
            Assert.Null(combat.PendingRoleHook);
            Assert.Null(rig.Request.Session.PendingPause);
            Assert.Equal(ClassicBattlePhase.Resolving, combat.Phase);
        }
        Assert.Null(rig.Request.Session.Result);
    }

    private static void CompleteLiveCase(ClassicBattleHookKind kind, int owner, int initial, int current, int entry)
    {
        using var rig = CompleteFormalStart(kind, owner, 1, initial, current, entry,
            declaredEntry: initial, showPrefix: false);
        // Deliberate outside write mirrors the old incident; the formal effect must
        // be attributable to the recorded private ready script, not this write.
        rig.World.SetObjectScript(owner, current, rig.Slot);
        Assert.Equal(initial, rig.Request.Setup.State.ObjectScripts.Single(row => row.ObjectId == owner && row.SlotIndex == rig.Slot).Entry);
        CompleteAssertIncoming(rig, current, current != 0);
        Assert.Equal(current, rig.World.ObjectScripts[(owner, rig.Slot)]);
        CompleteAssertBankExceptOwner(rig);
        Assert.Null(rig.Outer.PendingBattleHook); // formal outer never owns the private lifecycle
    }

    private static BattlePause CompleteEnterHook(CompleteFormalRig rig, int outsideEntry = 31)
    {
        var boundary = Assert.IsType<BattlePause>(rig.Request.Session.PendingPause);
        Assert.Equal("roleHook", boundary.Kind);
        rig.World.SetObjectScript(rig.OwnerName, outsideEntry, rig.Slot);
        var hook = rig.Request.Session.Current.PendingRoleHook;
        Assert.True(rig.Request.Session.Acknowledge(boundary.Sequence));
        var display = Assert.IsType<BattlePause>(rig.Request.Session.PendingPause);
        Assert.Equal("display", display.Kind);
        Assert.Equal((11, 11), (display.Dialogue!.Content.StartMessageId, display.Dialogue.Content.EndMessageId));
        Assert.Equal(6, display.ScriptAddress);
        Assert.Equal(hook, rig.Request.Session.Current.PendingRoleHook);
        Assert.Equal(hook!.RoleId, display.Caller);
        Assert.False(rig.Request.Session.Acknowledge(boundary.Sequence));
        Assert.False(rig.Outer.AcknowledgeDisplay(Guid.Empty));
        if (rig.Prefix is not null) Assert.False(rig.Outer.AcknowledgeDisplay(rig.Prefix.Id));
        Assert.False(rig.Outer.AcknowledgeBattle(rig.Request.Id, null));
        Assert.False(rig.Request.Session.Advance());
        Assert.Null(rig.Request.Session.Result);
        CompleteAssertPrivateBankExceptOwner(rig, rig.Request.Session.State, 0);
        Assert.Equal(outsideEntry, rig.World.ObjectScripts[(rig.OwnerName, rig.Slot)]);
        CompleteAssertBankExceptOwner(rig);
        CompleteAssertFrame(rig, rig.Request, rig.StartAddress, rig.NextAddress);
        return display;
    }

    private static void CompleteResumeHook(CompleteFormalRig rig, BattlePause display, int outsideEntry = 31)
    {
        Assert.True(rig.Request.Session.Acknowledge(display.Sequence));
        Assert.False(rig.Request.Session.Acknowledge(display.Sequence));
        Assert.Null(rig.Request.Session.PendingPause);
        Assert.Null(rig.Request.Session.Current.PendingRoleHook);
        Assert.Equal(ClassicBattlePhase.Resolving, rig.Request.Session.Current.Phase);
        Assert.Null(rig.Request.Session.Result);
        CompleteAssertPrivateBankExceptOwner(rig, rig.Request.Session.State, 5);
        Assert.Equal(outsideEntry, rig.World.ObjectScripts[(rig.OwnerName, rig.Slot)]);
        Assert.Equal(rig.Kind == ClassicBattleHookKind.FriendDeath ? 0 : rig.Target,
            rig.Request.Session.State.Script.LastCaller);
        CompleteAssertFrame(rig, rig.Request, rig.StartAddress, rig.NextAddress);
        CompleteAssertBankExceptOwner(rig);
    }

    private static BattleResult CompleteFinishAndMerge(CompleteFormalRig rig, int outsideEntry = 0)
    {
        var request = rig.Request;
        Assert.True(request.Session.Advance()); // real queued player strike kills protocol enemy HP1
        var result = Assert.IsType<BattleResult>(request.Session.Result);
        Assert.Equal(ClassicBattlePhase.Won, result.Outcome);
        Assert.Equal((0, 0), (result.ExperienceGranted, result.CashGranted));
        var growth = Assert.IsType<ClassicBattleVictorySettlement>(result.Growth);
        Assert.Equal(new[] { 0, 1 }, growth.Growth.Select(row => row.RoleId));
        Assert.All(growth.Growth, row => { Assert.Equal((2, 2), (row.LevelBefore, row.LevelAfter)); Assert.Empty(row.LearnedMagics); });
        var outcome = Assert.Single(result.ScriptOutcomes.Where(row => row.Context == "roleHook"));
        Assert.Equal((5, rig.Kind == ClassicBattleHookKind.FriendDeath ? 0 : rig.Target, (int?)5),
            (outcome.ScriptAddress, outcome.Caller, outcome.ReturnEntry));
        Assert.Equal(outcome.Caller, result.State.Script.LastCaller);
        Assert.True(request.Session.OwnsResult(result));
        Assert.Equal(rig.OriginalRoles, CompleteJson(rig.Outer.BattleRoles));
        Assert.Equal(rig.InitialRandom, rig.Random.CurrentState);
        rig.World.SetObjectScript(rig.OwnerName, outsideEntry, rig.Slot);
        var worldBeforeBad = CompleteJson(CompleteBank(rig.World));
        Assert.False(rig.Outer.AcknowledgeBattle(rig.Outer.CallId, result));
        Assert.False(rig.Outer.AcknowledgeBattle(request.Id, null));
        Assert.Equal(worldBeforeBad, CompleteJson(CompleteBank(rig.World)));
        Assert.True(rig.Outer.AcknowledgeBattle(request.Id, result));
        Assert.Equal(result.RandomState, rig.Random.CurrentState);
        Assert.Equal(5, rig.World.ObjectScripts[(rig.OwnerName, rig.Slot)]);
        CompleteAssertBankExceptOwner(rig);
        Assert.Equal(CompleteJson(result.State.Roles.OrderBy(row => row.RoleId)),
            CompleteJson(rig.Outer.BattleRoles!.Values.OrderBy(row => row.RoleId)));
        Assert.Equal(TriggerScriptPhase.Completed, rig.Outer.Phase);
        Assert.Equal(new TriggerPosition("hooks", "L0004", 4), rig.Outer.CurrentPosition);
        Assert.Equal((28, 1), (rig.Outer.Caller, rig.Outer.ReturnEntry));
        rig.World.SetObjectScript(rig.OwnerName, 0, rig.Slot);
        Assert.False(rig.Outer.AcknowledgeBattle(request.Id, result));
        Assert.Equal(0, rig.World.ObjectScripts[(rig.OwnerName, rig.Slot)]);
        // Public wLastEventObject proof, not a guessed/caller-supplied capture word.
        rig.Outer.Start("hooks", "npc", 65535);
        Assert.NotEqual(rig.CallId, rig.Outer.CallId);
        Assert.Equal(outcome.Caller, rig.Outer.Caller);
        Assert.Equal(1, rig.Outer.ReturnEntry);
        Assert.Equal(TriggerScriptPhase.WaitingForDisplay, rig.Outer.Phase);
        return result;
    }

    private static void CompleteCapturedCase(ClassicBattleHookKind kind, int owner, int target,
        string exit = "keep", bool alias = false, bool foreign = false)
    {
        using var rig = CompleteFormalStart(kind, owner, target, 5, 5, exit: exit, alias: alias);
        CompleteAssertIncoming(rig, 5, true);
        var display = CompleteEnterHook(rig);
        TriggerScriptSession? other = null;
        TriggerDialogueRequest? foreignDisplay = null;
        DialogueDisplaySnapshot? foreignSnapshot = null;
        if (foreign)
        {
            var foreignFixture = CapturedKeepFixture(owner, rig.Slot);
            // Start directly on the real prefix display, with its continuation ending
            // before a battle. No fake Original or second hidden battle is involved.
            foreignFixture.Commands[1] = ProposalCommand(1, 0xffff, "showDialog", new()
                { ["messageId"] = 10, ["descriptionLineWord"] = 0 });
            foreignFixture.Commands[2] = ProposalCommand(2, 0, "end", new() { ["mode"] = "keep" });
            other = new TriggerScriptSession(foreignFixture.Load(), Language());
            other.Start("hooks", "npc", 43);
            Assert.NotEqual(Guid.Empty, other.CallId);
            foreignDisplay = Assert.IsType<TriggerDialogueRequest>(other.PendingDisplay);
            Assert.NotEqual(Guid.Empty, foreignDisplay.Id);
            Assert.NotEqual(rig.Prefix!.Id, foreignDisplay.Id);
            Assert.NotEqual(rig.CallId, other.CallId);
            CompleteCapturedKeepDisplay(foreignDisplay);
            foreignSnapshot = foreignDisplay.Display.Current;
            AssertForeign();
            Assert.False(rig.Outer.AcknowledgeDisplay(foreignDisplay.Id));
            AssertForeign();
        }
        var privateCopy = new BattleScriptContext(rig.Request.Session.State);
        Assert.Equal(0, privateCopy.ObjectScripts[(owner, rig.Slot)]);
        var laterWorldCopy = rig.World.CreateIsolatedCopy();
        Assert.Equal(31, laterWorldCopy.ObjectScripts[(owner, rig.Slot)]);
        CompleteResumeHook(rig, display);
        Assert.Equal(0, privateCopy.ObjectScripts[(owner, rig.Slot)]);
        Assert.Equal(31, laterWorldCopy.ObjectScripts[(owner, rig.Slot)]);
        if (foreignDisplay is not null) { Assert.False(rig.Outer.AcknowledgeDisplay(foreignDisplay.Id)); AssertForeign(); }
        CompleteFinishAndMerge(rig);
        Assert.Equal(0, privateCopy.ObjectScripts[(owner, rig.Slot)]);
        Assert.Equal(31, laterWorldCopy.ObjectScripts[(owner, rig.Slot)]);
        if (foreignDisplay is not null) { Assert.False(rig.Outer.AcknowledgeDisplay(foreignDisplay.Id)); AssertForeign(); }

        void AssertForeign()
        {
            Assert.Same(foreignDisplay, other!.PendingDisplay);
            Assert.Equal(foreignSnapshot, foreignDisplay!.Display.Current);
            Assert.Equal(DialogueDisplayPhase.Completed, foreignDisplay.Display.Current.Phase);
            Assert.Equal(TriggerScriptPhase.WaitingForDisplay, other.Phase);
            Assert.Equal((43, 1), (other.Caller, other.ReturnEntry));
            Assert.Null(other.PendingBattle);
            Assert.Null(other.PendingBattleHook);
            Assert.Null(other.RunningBattleHook);
        }
    }

    private static void CompleteCopyCase()
    {
        using var source = CompleteFormalStart(ClassicBattleHookKind.Dying, 65535, 1, 5, 0);
        var sourceRequest = source.Request;
        var sourceCallId = source.CallId;
        var copyWorld = source.World.CreateIsolatedCopy();
        Assert.Null(copyWorld.RoleLiveState);
        Assert.NotSame(source.World, copyWorld);
        Assert.Equal(CompleteBank(source.World), CompleteBank(copyWorld));
        source.World.SetObjectScript(65535, 0, 1);
        copyWorld.SetObjectScript(65535, 0, 1);
        Assert.Equal(0, source.World.ObjectScripts[(65535, 1)]);
        copyWorld.SetObjectScript(65535, 5, 1);
        using var copy = CompleteFormalStart(ClassicBattleHookKind.Dying, 65535, 1, 5, 5, existingWorld: copyWorld);
        Assert.NotSame(source.Random, copy.Random);
        Assert.NotEqual(source.Prefix!.Id, copy.Prefix!.Id);
        Assert.NotSame(source.Outer, copy.Outer);
        Assert.NotEqual(source.CallId, copy.CallId);
        Assert.NotSame(sourceRequest, copy.Request);
        Assert.NotSame(sourceRequest.Session, copy.Request.Session);
        Assert.NotEqual(sourceRequest.Id, copy.Request.Id);
        CompleteAssertIncoming(source, 0, false);
        var sourceState = CompleteJson(sourceRequest.Session.State);
        CompleteAssertIncoming(copy, 5, true);
        var pause = CompleteEnterHook(copy, outsideEntry: 5);
        // Unlike old shared-world behavior, the real World copy sees committed5;
        // a private value copy sees Y0 and remains0 after the source private return.
        var laterPrivate = new BattleScriptContext(copy.Request.Session.State);
        var laterWorld = copyWorld.CreateIsolatedCopy();
        Assert.Equal(0, laterPrivate.ObjectScripts[(65535, 1)]);
        Assert.Equal(5, laterWorld.ObjectScripts[(65535, 1)]);
        CompleteResumeHook(copy, pause, outsideEntry: 5);
        Assert.Equal(0, laterPrivate.ObjectScripts[(65535, 1)]);
        Assert.Equal(5, laterWorld.ObjectScripts[(65535, 1)]);
        Assert.Equal(sourceState, CompleteJson(sourceRequest.Session.State));
        Assert.Equal(sourceCallId, source.CallId);
        Assert.Same(sourceRequest, source.Outer.PendingBattle);
        CompleteAssertFrame(source, sourceRequest, 3, 4);
        Assert.Null(sourceRequest.Session.Current.PendingRoleHook);
        Assert.Null(sourceRequest.Session.Result);
        Assert.Equal(0, source.World.ObjectScripts[(65535, 1)]);
        CompleteAssertBankExceptOwner(source);
        CompleteFinishAndMerge(copy);
        Assert.Equal(sourceState, CompleteJson(sourceRequest.Session.State));
        Assert.Equal(0, source.World.ObjectScripts[(65535, 1)]);
    }

    private static void CompleteNewExecutorCase(int currentEntry, int secondDeclaredEntry)
    {
        using var first = CompleteFormalStart(ClassicBattleHookKind.Dying, 65535, 1, 5, 5);
        CompleteAssertIncoming(first, 5, true);
        var display = CompleteEnterHook(first, outsideEntry: 5);
        CompleteResumeHook(first, display, outsideEntry: 5);
        var firstState = CompleteJson(first.Request.Session.State);
        first.World.SetObjectScript(65535, currentEntry, 1);
        using var second = CompleteFormalStart(ClassicBattleHookKind.Dying, 65535, 1,
            currentEntry, currentEntry, existingWorld: first.World, declaredEntry: secondDeclaredEntry, showPrefix: false);
        Assert.NotSame(first.Outer, second.Outer);
        Assert.NotEqual(first.CallId, second.CallId);
        Assert.NotSame(first.Request, second.Request);
        Assert.NotSame(first.Request.Session, second.Request.Session);
        Assert.NotEqual(first.Request.Id, second.Request.Id);
        Assert.Null(first.World.RoleLiveState);
        Assert.Equal((60, 240), (second.Request.Session.State.Roles.Single(row => row.RoleId == 1).Hp,
            second.Request.Session.State.Roles.Single(row => row.RoleId == 1).MaxHp));
        Assert.Equal(currentEntry, second.Request.Setup.State.ObjectScripts.Single(row => row.ObjectId == 65535 && row.SlotIndex == 1).Entry);
        CompleteAssertIncoming(second, currentEntry, currentEntry != 0);
        Assert.Equal(firstState, CompleteJson(first.Request.Session.State));
        Assert.Same(first.Request, first.Outer.PendingBattle);
        CompleteAssertFrame(first, first.Request, 3, 4);
        Assert.Null(first.Request.Session.Result);
        Assert.Null(first.Request.Session.Current.PendingRoleHook);
        Assert.Equal(currentEntry, first.World.ObjectScripts[(65535, 1)]);
        CompleteAssertBankExceptOwner(first);
    }

    private static void CompleteNextOwnedCase()
    {
        using var rig = CompleteFormalStart(ClassicBattleHookKind.Dying, 65535, 1, 0, 5, terminalFirst: true);
        var first = rig.Request;
        var callId = rig.CallId;
        CompleteSelectAttacks(first);
        Assert.True(first.Session.Advance());
        Assert.Equal((100, 0), (first.Session.Current.Players[0].Hp, first.Session.Current.Players[1].Hp));
        Assert.Equal(60, first.Session.Current.LastAction!.Damage);
        Assert.Null(first.Session.PendingPause);
        Assert.Null(first.Session.Result);
        CompleteAssertFrame(rig, first, 2, 3);
        Assert.Equal(new[] { (ClassicBattleSide.Enemy, 0), (ClassicBattleSide.Player, 1), (ClassicBattleSide.Player, 0) },
            first.Session.Current.ActionQueue.Select(entry => (entry.Side, entry.ActorIndex)));
        var enemyAction = first.Session.Current.LastAction;
        Assert.True(first.Session.Advance()); // the dead role1 passes its existing queue slot
        Assert.Null(first.Session.PendingPause);
        Assert.Null(first.Session.Result);
        Assert.Equal(enemyAction, first.Session.Current.LastAction);
        Assert.Equal((100, 0), (first.Session.Current.Players[0].Hp, first.Session.Current.Players[1].Hp));
        Assert.True(first.Session.Advance());
        var owned = Assert.IsType<BattleResult>(first.Session.Result);
        Assert.Equal(ClassicBattlePhase.Won, owned.Outcome);
        Assert.Equal((0, 0), (owned.ExperienceGranted, owned.CashGranted));
        Assert.Equal((150, 35, 120, 125), (first.Session.Roles()[0].Hp, first.Session.Roles()[0].Mp,
            first.Session.Roles()[1].Hp, first.Session.Roles()[1].Mp));
        Assert.True(first.Session.OwnsResult(owned));
        Assert.Equal(5, owned.State.ObjectScripts.Single(row => row.ObjectId == 65535 && row.SlotIndex == 1).Entry);
        rig.World.SetObjectScript(65535, 5, 1); // external identical write is not the result's source
        Assert.False(rig.Outer.AcknowledgeBattle(first.Id, null));
        Assert.False(rig.Outer.AcknowledgeBattle(callId, owned));
        Assert.Equal(rig.OriginalRoles, CompleteJson(rig.Outer.BattleRoles));
        Assert.True(rig.Outer.AcknowledgeBattle(first.Id, owned));
        var second = Assert.IsType<TriggerBattleRequest>(rig.Outer.PendingBattle);
        Assert.NotSame(first, second);
        Assert.NotSame(first.Session, second.Session);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(callId, rig.CallId);
        CompleteAssertFrame(rig, second, 3, 4);
        Assert.Equal(CompleteJson(owned.State.Roles), CompleteJson(second.Setup.State.Roles));
        Assert.Equal((150, 120), (second.Session.Current.Players[0].Hp, second.Session.Current.Players[1].Hp));
        Assert.All(second.Session.State.Roles, row => Assert.All(row.HiddenExperience.Values, xp => Assert.Equal(0, xp.Count)));
        Assert.False(second.Session.OwnsResult(owned));
        Assert.False(rig.Outer.AcknowledgeBattle(first.Id, owned));
        Assert.False(rig.Outer.AcknowledgeBattle(second.Id, owned));
        Assert.False(rig.Outer.AcknowledgeBattle(second.Id, null));
        Assert.Same(owned, first.Session.Result);
        // Original continuation state is authoritative; no re-seeding to reproduce a fake draw.
        // Select legal defend commands while the enemy's private ready64 protects
        // the coverer with the existing temporary-defense opcode. The 32-action
        // bound is a finite input trace assertion, not a wall-clock timeout change.
        for (int action = 0; action < 32 && second.Session.PendingPause is null && second.Session.Result is null; action++)
        {
            if (second.Session.Current.Phase == ClassicBattlePhase.Selecting)
            {
                int actor = second.Session.Current.SelectingPlayerIndex!.Value;
                second.Session.SelectDefend(actor);
            }
            else Assert.True(second.Session.Advance());
        }
        Assert.Null(second.Session.Result);
        Assert.Equal(new ClassicBattleRoleHook(ClassicBattleHookKind.Dying, 1, 1, 5), second.Session.Current.PendingRoleHook);
        Assert.Equal(("roleHook", (int?)1, 5), (second.Session.PendingPause!.Kind,
            second.Session.PendingPause.Caller, second.Session.PendingPause.ScriptAddress));
        Assert.Equal(5, rig.World.ObjectScripts[(65535, 1)]);
        Assert.Equal(CompleteJson(owned.State.Roles), CompleteJson(rig.Outer.BattleRoles!.Values.OrderBy(row => row.RoleId)));
        // Full authored override bank, including ready continuation, is checked, not ignored.
        Assert.Equal(5, rig.World.ObjectScripts.Count);
        Assert.Equal(64, rig.World.ObjectScripts[(7, 2)]);
        Assert.Equal(0, rig.World.ObjectScripts[(0, 0)]);
        Assert.Equal(0, rig.World.ObjectScripts[(0, 1)]);
        Assert.Equal(0, rig.World.ObjectScripts[(65535, 0)]);
    }
}
