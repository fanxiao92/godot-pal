using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.State;
using Pal.Game.Battle;
using Pal.Game.Profiles;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M8-9 (#293) Godot runtime integration tests verifying PalStoryBattleView presentation
/// against live ClassicBattleSession + TriggerScriptSession combat scripts (0x0030 boostStat,
/// 0x005C setBattleHidingTime, 0x006B blowAwayEnemies, 0x008A enableAutoBattle, 0x009C enemyDivide).</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("Battle")]
public class CombatScriptBattleViewTests
{
    private sealed class FixedRandom : IBattleRandom
    {
        public int NextInclusive(int from, int to) => from;
        public float NextInclusive(float from, float to) => from;
    }

    [TestCase]
    public void Portrait_uses_last_highest_visible_poison_and_ignores_persistent_equipment_effects()
    {
        using var fixture = new NativeBattleVisualProfileFixture();
        fixture.AddUiSprite();
        var profile = fixture.Load();
        var battle = ClassicBattleSession.CreateWithCombatScripts(new([new(0, 100, 100, 40, 20, 20)],
            [new(7, 2, 90, 15, 10, 12, 1)]), new FixedRandom());
        battle.BindMagicContext(new RuntimeObjectUnionTable([
            new(0, ObjectUnionKind.Undetermined),
            new(1, ObjectUnionKind.Poison, Poison: new(99, 0x10, 0, 0)),
            new(2, ObjectUnionKind.Poison, Poison: new(3, 0x40, 0, 0)),
            new(3, ObjectUnionKind.Poison, Poison: new(3, 0x72, 0, 0)),
            new(4, ObjectUnionKind.Poison, Poison: new(1, 0x20, 0, 0))]), null);
        var view = new PalStoryBattleView();
        try
        {
            view.Initialize(fixture.StoryPalette, SyntheticFont.Create(), new Dictionary<int, string>(), [100],
                profile, profile.Teams.Keys.Single());
            void Present() => view.Present(battle.Current, StoryBattlePresentation.Resolving, [new StoryEnemyIdleState(1, 1)]);
            battle.ApplyPoisonToPlayer(0, 1);
            Present();
            AssertThat(view.HudLayer!.PoisonFaceCount).IsEqual(0);
            battle.ApplyPoisonToPlayer(0, 2);
            battle.ApplyPoisonToPlayer(0, 3);
            battle.ApplyPoisonToPlayer(0, 4);
            Present();
            AssertThat(view.HudLayer.PoisonFaceCount).IsEqual(1);
            AssertThat(view.HudLayout!.StatusBoxes[0].PoisonColor).IsEqual((byte)0x72);
            battle.CurePoisonForPlayer(0, 3);
            Present();
            AssertThat(view.HudLayout!.StatusBoxes[0].PoisonColor).IsEqual((byte)0x40);
        }
        finally { view.ReleaseTextures(); view.Free(); }
    }

    [TestCase]
    public void Simultaneous_status_words_draw_in_their_own_palette_slots_and_clear_on_recovery()
    {
        using var fixture = new NativeBattleVisualProfileFixture();
        fixture.AddUiSprite();
        var profile = fixture.Load();
        var battle = ClassicBattleSession.CreateWithCombatScripts(new([new(0, 100, 100, 40, 20, 20)],
            [new(7, 2, 90, 15, 10, 12, 1)]), new FixedRandom());
        var view = new PalStoryBattleView();
        try
        {
            view.Initialize(fixture.StoryPalette, SyntheticFont.Create(), new Dictionary<int, string>
                { [29] = "C", [27] = "P", [28] = "S", [26] = "Q" }, [100], profile, profile.Teams.Keys.Single());
            for (int status = 0; status < 4; status++)
                battle.TrySetPlayerStatus(0, status, 2);
            view.Present(battle.Current, StoryBattlePresentation.Resolving, [new StoryEnemyIdleState(1, 1)]);
            var text = view.HudLayer!.TextBuffer;
            AssertThat(text.DrawnGlyphCount).IsEqual(4);
            AssertThat(text.GetPixel(127, 186).Index).IsEqual((byte)0x5F);
            AssertThat(text.GetPixel(136, 179).Index).IsEqual((byte)0xBF);
            AssertThat(text.GetPixel(146, 168).Index).IsEqual((byte)0x0E);
            AssertThat(text.GetPixel(147, 187).Index).IsEqual((byte)0x3C);
            battle.RemovePlayerStatus(0, (int)BattleStatus.Sleep);
            view.Present(battle.Current, StoryBattlePresentation.Resolving, [new StoryEnemyIdleState(1, 1)]);
            AssertThat(text.GetPixel(146, 168).Alpha).IsEqual((byte)0);
        }
        finally { view.ReleaseTextures(); view.Free(); }
    }

    private static TriggerEventCollection BuildCombatEvents()
    {
        var cmds = new JsonArray();
        const int total = 7;
        for (int i = 0; i < total; i++)
        {
            string? next = i == total - 1 ? null : $"L{i + 1:D4}";
            var node = i == 0
                ? JsonNode.Parse($$$"""{"label":"L0000","op":"raw","next":"{{{next}}}","source":{"index":0,"opcode":134,"operands":[0,65535,8]}}""")!
                : JsonNode.Parse($$$"""{"label":"L{{{i:D4}}}","op":"end","mode":"keep","next":{{{(next is null ? "null" : $"\"{next}\"")}}},"source":{"index":{{{i}}},"opcode":0,"operands":[0,0,0]}}""")!;
            cmds.Add(node);
        }
        void Set(int index, int opcode, string body)
        {
            var obj = JsonNode.Parse(body)!.AsObject();
            obj["label"] = $"L{index:D4}";
            obj["next"] = index == total - 1 ? null : $"L{index + 1:D4}";
            obj["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""")!;
            cmds[index] = obj;
        }
        Set(1, 0x0030, """{"op":"boostStat","field":17,"percent":50,"roleOperand":0}""");
        Set(2, 0x005C, """{"op":"setBattleHidingTime","units":2}""");
        Set(3, 0x006B, """{"op":"blowAwayEnemies","strength":16}""");
        Set(4, 0x008A, """{"op":"enableAutoBattle"}""");
        Set(5, 0x009C, """{"op":"enemyDivide","copies":2,"failTarget":null}""");

        var file = new JsonObject
        {
            ["formatVersion"] = 1, ["profile"] = "faithful", ["fileId"] = "combat",
            ["entries"] = JsonNode.Parse("""[{"id":"run","owner":{"type":"eventObject","id":1},"slot":"wTriggerScript","kind":"trigger","target":"L0001","sourceAddress":1}]""")!,
            ["commands"] = cmds
        };
        var index = new JsonObject
        {
            ["formatVersion"] = 1, ["profile"] = "faithful",
            ["source"] = new JsonObject
            {
                ["archive"] = "SSS.MKF", ["chunk"] = 4, ["byteOrder"] = "little",
                ["instructionCount"] = total, ["byteLength"] = total * 8,
                ["sha256"] = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
            },
            ["files"] = new JsonArray("combat")
        };
        return TriggerEventCollection.Parse(index.ToJsonString(), new Dictionary<string, string> { ["combat"] = file.ToJsonString() });
    }

    [TestCase(Timeout = 30000)]
    public void PalStoryBattleView_reflects_hiding_blowOffset_autoBattle_boostStat_and_enemyDivide()
    {
        using var fixture = new NativeBattleVisualProfileFixture();
        fixture.AddUiSprite();
        var checkedVisual = fixture.Load();
        int teamId = 0;
        foreach (int id in checkedVisual.Teams.Keys) { teamId = id; break; }

        var view = new PalStoryBattleView();
        try
        {
            view.Initialize(fixture.StoryPalette, SyntheticFont.Create(), new Dictionary<int, string>(), [100], checkedVisual, teamId, ["P1"]);
            var player = new ClassicBattlePlayer(0, 100, 100, 40, 20, 20);
            var enemy = new ClassicBattleEnemy(7, 2, 90, 15, 10, 12, 1) { ObjectId = 200, MaxHealth = 90 };
            var battle = ClassicBattleSession.CreateWithCombatScripts(new([player], [enemy]), new FixedRandom());

            var idle = new[] { new StoryEnemyIdleState(0, 0) };
            view.Present(battle.Current, StoryBattlePresentation.AttackMenu, idle);
            var before = view.DrawSnapshot;
            AssertThat(before.PartyVisible).IsTrue();
            AssertThat(before.BlowOffset).IsEqual(0);
            AssertThat(before.AutoBattle).IsFalse();
            AssertThat(before.PartyBoosts.Count).IsEqual(0);

            var lang = new DialogueLanguagePackage("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("OK")])]);
            var runner = new TriggerScriptSession(BuildCombatEvents(), lang, random: new FixedRandom());
            runner.RunBattleScript(1, 0, battle);

            view.Present(battle.Current, StoryBattlePresentation.Resolving, idle);
            var after = view.DrawSnapshot;
            AssertThat(after.PartyVisible).IsFalse();
            AssertThat(after.BlowOffset).IsEqual(16);
            AssertThat(after.AutoBattle).IsTrue();
            AssertThat(after.PartyBoosts.Count).IsEqual(1);
            AssertThat(after.PartyBoosts[0]).IsEqual(20);
            AssertThat(after.PartyEnemies.Count).IsEqual(3);
            AssertThat(after.SortedSprites.Where(s => s.Kind == StoryBattleSpriteKind.Enemy)
                .Select(s => s.SlotOrIndex).Order().ToArray()).IsEqual(new[] { 0, 1, 2 });
            AssertThat(after.EnemyIdleFrames.Count).IsEqual(3);
            AssertThat(view.Compositor!.BattleSpriteCount).IsEqual(3);
            AssertThat(after.PartyEnemies[0].Hp).IsEqual(30);
            AssertThat(after.PartyEnemies[1].Hp).IsEqual(30);
            AssertThat(after.PartyEnemies[2].Hp).IsEqual(30);
            AssertThat(after.PartyEnemies[0].Position).IsEqual(checkedVisual.Teams[teamId].EnemySlots[0].EnemyPosition + new Vector2(16, 8));
        }
        finally
        {
            view.ReleaseTextures();
            view.Free();
        }
    }
}
