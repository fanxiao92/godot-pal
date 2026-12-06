using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Buffers.Binary;
using GdUnit4;
using Godot;
using Pal.Core;
using Pal.Game.Editor;
using Pal.Game.Profiles;
using static GdUnit4.Assertions;
using Pal.Core.Battle;
using Pal.Core.Events;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Profiles")]
public class AuthoredBattlePackageTests
{
    [TestCase("Win")]
    [TestCase("Loss")]
    public void CommittedAuthoredContentPreparesLoadsAndResumesRealResult(string scenario)
    {
        string repository = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../.."));
        string source = Path.Combine(repository, "samples/authored-battle", scenario);
        string input = Path.Combine(Path.GetTempPath(), "pal-authored-" + Guid.NewGuid().ToString("N"));
        string uri = "res://Assets/RuntimeTests/authored-" + Guid.NewGuid().ToString("N");
        string output = ProjectSettings.GlobalizePath(uri);
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        try
        {
            string staticOutput = Path.Combine(output, "Static/Scenes");
            Directory.CreateDirectory(staticOutput);
            File.Copy(GameProjectMount.GameSamplePath("Samples/AuthoredBattle/Static/Scenes/Scene.tscn"), Path.Combine(staticOutput, "Scene.tscn"));
            string numericUri = PrepareBattleData.Prepare(Path.Combine(source, "Numbers"), Path.Combine(output, "Numbers"));
            Directory.CreateDirectory(Path.Combine(input, "events"));
            foreach (string path in Directory.GetFiles(Path.Combine(source, "Story/events")))
                File.Copy(path, Path.Combine(input, "events", Path.GetFileName(path)));
            var metadata = JsonNode.Parse(File.ReadAllText(Path.Combine(source, "Story/story-package.json")))!;
            metadata["staticResources"] = uri + "/Static";
            metadata["battleContentUri"] = numericUri;
            File.WriteAllText(Path.Combine(input, "story-package.json"), metadata.ToJsonString());
            (string StoryUri, string VisualUri) prepared;
            using (GameProjectMount.StageSamplesInTestProject())
                prepared = PrepareStoryPackage.Prepare(input, Path.Combine(output, "Story"));
            foreach (string language in new[] { "zh-Hans", "en" })
            {
                var story = NativeStoryProfile.Load(prepared.StoryUri, language);
                var visual = NativeBattleVisualProfile.Load(prepared.VisualUri, story);
                visual.RequireReferencePresentation();
                visual.RequireNumberPresentation();
                AssertThat(visual.NumberSprite!.FrameCount).IsEqual(1);
                AssertThat(visual.YellowNumberFrames[0].Index).IsEqual(19);
                AssertThat(visual.BlueNumberFrames[0].Index).IsEqual(29);
                AssertThat(visual.CyanNumberFrames[9].Index).IsEqual(65);
                AssertThat(visual.BlueNumberFrames[0].Width).IsEqual(6);
                AssertThat(visual.BlueNumberFrames[0].Height).IsEqual(8);
                AssertThat(visual.YellowNumberFrames[0].Indices[1]).IsEqual((byte)5);
                AssertThat(visual.BlueNumberFrames[0].Indices[1]).IsEqual((byte)1);
                AssertThat(visual.CyanNumberFrames[0].Indices[1]).IsEqual((byte)4);
                AssertThat(visual.BlueNumberFrames[0].Indices[7 * 6 + 2]).IsEqual((byte)79);
                AssertThat(visual.BlueNumberFrames[0].Alpha[0]).IsEqual((byte)0);
                AssertThat(visual.BlueNumberFrames[0].Alpha[1]).IsEqual((byte)255);
                AssertThat(visual.ResourceSha256.ContainsKey("res://Samples/AuthoredBattle/Visual/Numbers.tres")).IsTrue();
                AssertThat(visual.Players[0].AttackEffectIndex).IsEqual(0);
                AssertThat(visual.Teams[18].EnemySlots[0].IdleAnimSpeed).IsEqual(2);
                AssertThat(visual.Players[0].AttackEffectFrames.Select(x => x.Index).SequenceEqual(new[] { 0, 1, 2 })).IsTrue();
                AssertThat(visual.Players[0].AttackEffectFrames[0].Indices[4 * 16 + 6]).IsEqual((byte)5);
                AssertThat(visual.Players[0].AttackEffectFrames[1].Indices[6 * 16 + 8]).IsEqual((byte)79);
                AssertThat(visual.Players[0].AttackEffectFrames[2].Indices[8 * 16 + 10]).IsEqual((byte)5);
                AssertThat(visual.Players[0].AttackEffectFrames[0].Alpha[0]).IsEqual((byte)0);
                AssertThat(visual.Players[0].AttackEffectFrames[1].Alpha[6 * 16 + 8]).IsEqual((byte)255);
                AssertThat(visual.Players[0].AttackEffectFrames[0].Indices.SequenceEqual(visual.Players[0].AttackEffectFrames[1].Indices)).IsFalse();
                AssertThat(visual.ResourceSha256.ContainsKey("res://Samples/AuthoredBattle/Visual/AttackEffect.tres")).IsTrue();
                AssertThat(story.Events.InstructionCount).IsEqual(10);
                var bytes = new byte[80];
                for (int i = 0; i < 10; i++)
                {
                    var instruction = story.Events.GetSource(i);
                    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 8), checked((ushort)instruction.Opcode));
                    for (int n = 0; n < 3; n++) BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 8 + 2 + n * 2), checked((ushort)instruction.Operands[n]));
                }
                AssertThat(Convert.ToHexStringLower(SHA256.HashData(bytes))).IsEqual("0ad42c6e02646a69b76934eb478f4a917ac11e81436f61c35cd91f65e61f7ca8");
                AssertThat(story.Exploration.Rules.IsBlocked(320, 320)).IsFalse();
                var match = story.Exploration.Rules.FindSearchTarget(story.Exploration.Leader)!;
                AssertThat(match.ObjectId).IsEqual(1);
                AssertThat(match.SampleIndex).IsEqual(1);
                AssertThat(story.Exploration.Rules.IsBlocked(0, 0)).IsTrue();
                AssertThat(story.Language.Resolve(1, 0).Parts[0].Text!).IsEqual(language == "en" ? "FIGHT" : "战");
                AssertThat(story.Language.Resolve(2, 0).Parts[0].Text!).IsEqual(language == "en" ? "WIN" : "胜");
                AssertThat(story.Language.Resolve(3, 0).Parts[0].Text!).IsEqual(language == "en" ? "LOSE" : "败");
                // #49 added the U+0020 space glyph for dialogue word spacing; its bitmap is
                // legitimately all zero, so the nonblank pin skips exactly that codepoint and
                // instead pins the space glyph's blank semantics directly.
                var space = story.Font.GetGlyph(' ');
                AssertThat(space.Bitmap.All(b => b == 0)).IsTrue();
                for (int y = 0; y < space.Height; y++)
                    for (int x = 0; x < space.Width; x++)
                        AssertThat(space.IsSet(x, y)).IsFalse();
                foreach (var glyph in story.Font.Glyphs)
                    if (glyph.Codepoint != ' ')
                        AssertThat(glyph.Bitmap.Any(b => b != 0)).IsTrue();
                AssertThat(story.Font.GetGlyph('F').IsSet(2, 1)).IsTrue();
                AssertThat(story.Palette[79]).IsEqual(new Color(1, 248f / 255, 224f / 255));
                AssertThat(visual.Players[0].PlayerSprite.SpriteId).IsEqual(41);
                AssertThat(visual.Players[0].PlayerSprite.Frames.Count).IsEqual(12);
                AssertThat(visual.Players[0].PlayerSprite.Frames[0].Indices[10 * 16 + 6]).IsEqual((byte)4);
                AssertThat(visual.Players[0].PlayerSprite.Frames[0].Texture.GetImage().GetPixel(6, 10)).IsEqual(new Color(64f / 255, 224f / 255, 240f / 255));
                AssertThat(visual.Teams[18].EnemySlots[0].EnemySprite!.Frames[0].Indices[10 * 24 + 6]).IsEqual((byte)6);
                AssertThat(visual.Teams[18].Background.PaletteIndices[0]).IsEqual((byte)1);
                AssertThat(visual.Teams[18].Background.PaletteIndices[120 * 320 + 32]).IsEqual((byte)3);
                AssertThat(visual.Teams[18].EnemySlots[0].ActWaitFrames).IsEqual(0);
                // Preserve the original numeric rule oracle with its declared random input.
                // Formal trigger entry captures only the original LCG state.
                var legacyRules = new ClassicBattleLifecycleSession(story.BattleContent.InitialRoles.Values.ToArray(),
                    story.BattleContent.Players, story.BattleContent.EnemyTeams[18], story.BattleContent.GrowthByRole,
                    new VerificationRandom(), BattleEquipmentState.Initialize(story.BattleContent), isBossBattle: true);
                legacyRules.SelectAttack(0, 0);
                AssertThat(legacyRules.ResolveNextAction()).IsTrue();
                AssertThat(legacyRules.Current.Combat.Phase).IsEqual(scenario == "Win" ? ClassicBattlePhase.Won : ClassicBattlePhase.Lost);
                AssertThat(legacyRules.Current.Roles[0].Hp).IsEqual(scenario == "Win" ? 125 : 0);
                AssertThat(legacyRules.Current.Roles[0].Mp).IsEqual(scenario == "Win" ? 35 : 20);
                using var originalRandom = new OriginalBattleRandom(1);
                var script = new TriggerScriptSession(story.Events, story.Language, story.BattleContent, originalRandom);
                script.Start("arena", "challenge", match.ObjectId);
                FinishDisplay(script, 1);
                var request = script.PendingBattle!;
                // lsrand mixes seed1 once; the capture exports this continuation state.
                AssertThat(request.Setup.RandomState).IsEqual(1015568748u);
                AssertThat(script.AcknowledgeBattle(request.Id, null)).IsFalse();
                request.Session.SelectAttack(0, 0);
                AssertThat(request.Session.Advance()).IsTrue();
                var completion = request.Session.Result!;
                AssertThat(request.Session.OwnsResult(completion)).IsTrue();
                AssertThat(completion.Outcome).IsEqual(scenario == "Win" ? ClassicBattlePhase.Won : ClassicBattlePhase.Lost);
                AssertThat(request.Session.Role().Hp).IsEqual(scenario == "Win" ? 125 : 0);
                AssertThat(request.Session.Role().Mp).IsEqual(scenario == "Win" ? 35 : 20);
                AssertThat(script.AcknowledgeBattle(request.Id, completion)).IsTrue();
                AssertThat(originalRandom.CurrentState).IsEqual(completion.RandomState);
                FinishDisplay(script, scenario == "Win" ? 2 : 3);
                AssertThat(script.Phase).IsEqual(TriggerScriptPhase.Completed);
                AssertThat(script.CurrentPosition!.SourceAddress).IsEqual(scenario == "Win" ? 6 : 9);
                AssertThat(script.AcknowledgeBattle(request.Id, completion)).IsFalse();
            }
        }
        finally
        {
            Directory.Delete(input, true);
            Directory.Delete(output, true);
        }
    }

    private static void FinishDisplay(TriggerScriptSession script, int messageId)
    {
        AssertThat(script.Phase).IsEqual(TriggerScriptPhase.WaitingForDisplay);
        var display = script.PendingDisplay!;
        AssertThat(display.Content.StartMessageId).IsEqual(messageId);
        display.Display.Update(24, false, true);
        display.Display.Update(100, true, false);
        AssertThat(script.AcknowledgeDisplay(display.Id)).IsTrue();
    }

    // Verification input only; never part of authored production data or preparation.
    private sealed class VerificationRandom : IBattleRandom
    {
        public int NextInclusive(int from, int to) => from == 0 && to == 5 ? 1 : from;
        public float NextInclusive(float from, float to) => 1;
    }
}
