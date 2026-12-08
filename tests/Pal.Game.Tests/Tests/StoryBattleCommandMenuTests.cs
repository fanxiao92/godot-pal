using System;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.State;
using Pal.Game.Battle;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Battle")]
public class StoryBattleCommandMenuTests
{
    [TestCase(Key.M, StoryBattlePresentation.MagicMenu, BattleCommandKind.Magic, Timeout = 60000)]
    [TestCase(Key.I, StoryBattlePresentation.ItemMenu, BattleCommandKind.UseItem, Timeout = 60000)]
    [TestCase(Key.T, StoryBattlePresentation.ItemMenu, BattleCommandKind.ThrowItem, Timeout = 60000)]
    [TestCase(Key.C, StoryBattlePresentation.TargetMenu, BattleCommandKind.CooperativeMagic, Timeout = 60000)]
    public async Task Story_catalog_commands_open_their_real_menu_on_the_first_input_update(
        Key key, StoryBattlePresentation expectedMenu, BattleCommandKind kind)
    {
        var objects = new RuntimeObjectUnionTable(Enumerable.Range(0, 301).Select(id => id switch
        {
            101 => new ObjectUnionRecord(id, ObjectUnionKind.Item,
                Item: new(0, 0, 0, 0, 0, 0, 13), RawWords: [0, 0, 0, 0, 0, 0, 13]),
            300 => new ObjectUnionRecord(id, ObjectUnionKind.Magic,
                Magic: new(30, 0, 0, 0, 10), RawWords: [30, 0, 0, 0, 0, 0, 10]),
            _ => new ObjectUnionRecord(id, ObjectUnionKind.Undetermined, RawWords: [0, 0, 0, 0, 0, 0, 0])
        }).ToArray());
        using var fixture = new AuthoredStoryFixture("Win", enemyHp: 1000, cooperativeMagic: 300,
            battleMagics: [new BattleMagicRecord(30, 25, costMp: 5)], battleObjects: objects, battleCatalog: true);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.FromArguments(
            "--story-profile", fixture.StoryUri, "--battle-visual-profile", fixture.VisualUri, "--battle-seed", "1"));
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.Dialogue?.Session?.PendingDisplay is not null);
        await host.Wait(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.AttackMenu);
        var request = host.Main.Dialogue!.Session!.PendingBattle!;
        AssertThat(request.Session.QueryCommands(0).Options.Any(option => option.Command.Kind == kind)).IsTrue();
        bool sampled = false;
        StoryBattlePresentation? firstMenu = null;
        void CaptureFirstUpdate()
        {
            if (sampled) return;
            sampled = true;
            firstMenu = host.Main.StoryBattleMode;
        }
        host.Main.UpdateCompleted += CaptureFirstUpdate;
        try
        {
            host.Tap(key);
            await host.Wait(() => sampled);
            AssertThat(firstMenu).OverrideFailureMessage(
                "Every catalog command must be expressible through the active story battle menu.")
                .IsEqual((StoryBattlePresentation?)expectedMenu);
            AssertThat(request.Session.Current.Round).IsEqual(0);
            host.AssertHealthy();
        }
        finally { host.Main.UpdateCompleted -= CaptureFirstUpdate; }
    }
}
