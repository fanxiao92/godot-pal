#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.State;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using Pal.Game.Battle;
using Pal.Game.Tests.E2E;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Battle")]
public class BattlePresentationModeTests
{
    [TestCase]
    public void Presentation_setup_arguments_choose_direct_battle_without_world_or_story()
    {
        GameSceneConfiguration? selection = null;
        Exception? rejected = null;
        try
        {
            selection = GameSceneConfiguration.CreateBattlePresentation(
                new BattlePresentationSelection(
                    ".artifacts/presentation/setup.json",
                    ".artifacts/presentation/data.json",
                    ".artifacts/presentation/plan.json"));
        }
        catch (Exception error) { rejected = error; }
        AssertThat(rejected is null && selection is not null)
            .OverrideFailureMessage("Debug presentation setup must be accepted without a map or story selection.")
            .IsTrue();
    }

    [TestCase]
    public void PresentationRejectsLegacyPaletteBeforePublishingBattle()
    {
        using var fixture = new PresentationFixture();
        var plan = JsonNode.Parse(File.ReadAllText(fixture.PlanPath))!;
        string palette = plan["paletteUri"]!.GetValue<string>();
        string legacy = palette[..^4] + ".tres";
        var resource = ResourceLoader.Load<PalPalette>(palette, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        AssertThat(ResourceSaver.Save(resource, legacy)).IsEqual(Error.Ok);
        plan["paletteUri"] = legacy;
        File.WriteAllText(fixture.PlanPath, plan.ToJsonString());
        var main = new Main();
        main.Configure(fixture.Configuration);
        using var runner = ISceneRunner.Load(main, autoFree: true);
        AssertThat(main.Failure is not null && main.WorldBattleView is null)
            .OverrideFailureMessage("Expected legacy presentation palette rejection before battle").IsTrue();
        AssertThat(main.Failure!).Contains(legacy);
        AssertThat(main.Failure!.Split("make assets-pack").Length).IsEqual(2);
    }

    [TestCase(Timeout = 60000)]
    public void Setup_json_starts_the_accepted_battle_without_loading_a_map_or_trigger()
    {
        using var fixture = new PresentationFixture();
        var main = new Main();
        main.Configure(fixture.Configuration);
        using var runner = ISceneRunner.Load(main, autoFree: true);
        AssertThat(main.WorldBattle is not null && main.Failure is null)
            .OverrideFailureMessage("Setup JSON must start its accepted battle without loading a map or trigger.")
            .IsTrue();
        AssertThat(main.Dynamic is null && main.Dialogue is null && main.Exploration is null).IsTrue();
        AssertThat(BattleSetupJson.Serialize(main.WorldBattle!.Setup)).IsEqual(BattleSetupJson.Serialize(fixture.Setup));
        AssertThat(main.WorldBattle.Current.Enemies[0].Id).IsEqual(1);
        AssertThat(main.WorldBattleView).IsNotNull();
    }

    [TestCase(Timeout = 60000)]
    public async Task Accepted_plan_selects_the_first_declared_command_at_the_actual_update()
    {
        using var fixture = new PresentationFixture();
        var main = new Main();
        main.Configure(fixture.Configuration);
        bool updated = false, accepted = false;
        void Sample()
        {
            updated = true;
            accepted = main.WorldBattle?.Current.LastAction is not null
                || main.WorldBattle?.Current.Phase == ClassicBattlePhase.Resolving;
            main.SetProcess(false);
        }
        main.UpdateCompleted += Sample;
        var container = new Node();
        container.AddChild(main);
        using var runner = ISceneRunner.Load(container, autoFree: true);
        try
        {
            for (int frame = 0; frame < 240 && !updated; frame++) await runner.AwaitIdleFrame();
            AssertThat(main.Failure).IsNull();
            AssertThat(updated).OverrideFailureMessage("The direct host must complete a production update before checking the command.").IsTrue();
            AssertThat(accepted)
                .OverrideFailureMessage("Declared presentation command must reach the accepted session at its first completed update.")
                .IsTrue();
        }
        finally { main.UpdateCompleted -= Sample; }
    }

    [TestCase(Timeout = 60000)]
    public void Illegal_plan_is_rejected_before_any_view_is_published()
    {
        using var fixture = new PresentationFixture();
        string path = fixture.PlanPath;
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"Attack\"", "\"Magic\"", StringComparison.Ordinal));
        var main = new Main();
        main.Configure(fixture.Configuration);
        using var runner = ISceneRunner.Load(main, autoFree: true);
        AssertThat(main.Failure?.Contains("illegal command", StringComparison.Ordinal) == true && main.WorldBattleView is null)
            .OverrideFailureMessage("Illegal presentation commands must fail before a battle view is published.")
            .IsTrue();
    }

    [TestCase(Timeout = 60000)]
    public void Template_generates_the_selected_party_magic_enemy_and_battlefield_without_mutating_its_basis()
    {
        using var fixture = new PresentationFixture(template: true);
        string original = BattleSetupJson.Serialize(fixture.Setup);
        var main = new Main();
        main.Configure(fixture.Configuration);
        using var runner = ISceneRunner.Load(main, autoFree: true);
        var accepted = main.BattlePresentationSession?.Setup;
        AssertThat(main.Failure is null && accepted is not null && accepted.State.PartyRoleIds.SequenceEqual(new[] { 1, 0 })
            && accepted.State.LeaderRoleId == 1 && accepted.Configuration.EnemyTeamId == 2
            && accepted.Configuration.Battlefield == 4 && accepted.RandomState == 99
            && accepted.State.Roles.Single(role => role.RoleId == 1).Magics.Where(id => id != 0).SequenceEqual(new[] { 201 })
            && accepted.State.Roles.Single(role => role.RoleId == 0).Magics.All(id => id == 0))
            .OverrideFailureMessage("Presentation template must generate the selected party, magic, enemy team, battlefield, and seed.")
            .IsTrue();
        AssertThat(BattleSetupJson.Serialize(fixture.Setup)).IsEqual(original);
        AssertThat(File.ReadAllText(fixture.SetupPath)).IsEqual(original);
    }

    [TestCase(Timeout = 60000)]
    public void Template_with_max_level_elevates_selected_party_stats_for_presentation()
    {
        using var fixture = new PresentationFixture(template: true);
        string path = fixture.PlanPath;
        var plan = JsonNode.Parse(File.ReadAllText(path))!;
        plan["template"]!["maxLevel"] = true;
        File.WriteAllText(path, plan.ToJsonString());
        var main = new Main();
        main.Configure(fixture.Configuration);
        using var runner = ISceneRunner.Load(main, autoFree: true);
        var accepted = main.BattlePresentationSession?.Setup;
        AssertThat(main.Failure).IsNull();
        AssertThat(accepted).IsNotNull();
        var partyRole = accepted!.State.Roles.Single(role => role.RoleId == 1);
        AssertThat(partyRole.Level).IsGreaterEqual(BattlePresentationTemplate.PresentationMaxLevel);
        AssertThat(partyRole.MaxHp).IsGreaterEqual(BattlePresentationTemplate.PresentationMaxStat);
        AssertThat(partyRole.MaxMp).IsGreaterEqual(BattlePresentationTemplate.PresentationMaxStat);
        AssertThat(partyRole.Hp).IsEqual(partyRole.MaxHp);
        AssertThat(partyRole.Mp).IsEqual(partyRole.MaxMp);
    }

    [TestCase(Timeout = 60000)]
    public void Native_template_builds_a_versioned_setup_without_setup_or_data_json()
    {
        using var fixture = new PresentationFixture(template: true, nativeTemplate: true);
        Main? main = null;
        Exception? rejected = null;
        ISceneRunner? runner = null;
        try
        {
            main = new Main();
            main.Configure(fixture.Configuration);
            runner = ISceneRunner.Load(main, autoFree: true);
        }
        catch (Exception error) { rejected = error; }
        using (runner)
        {
            var accepted = main?.BattlePresentationSession?.Setup;
            AssertThat(rejected is null && main?.Failure is null && accepted is not null
                && accepted.DataVersion == main.BattlePresentationFixedData?.DataVersion
                && accepted.State.PartyRoleIds.SequenceEqual(new[] { 1, 0 })
                && accepted.Configuration.EnemyTeamId == 2 && accepted.Configuration.Battlefield == 4
                && accepted.State.Roles.Single(role => role.RoleId == 1).Magics[0] == 201
                && main.BattlePresentationSetupSource == "native-template-authored-empty-context"
                && main.Dynamic is null && main.Exploration is null && main.Dialogue is null)
                .OverrideFailureMessage("Native presentation template must build an accepted versioned battle without setup/data JSON, a map, or a trigger.")
                .IsTrue();
        }
    }

    [TestCase(Timeout = 60000)]
    public void Template_rejects_unknown_magic_before_publishing_a_view()
    {
        using var fixture = new PresentationFixture(template: true);
        string path = fixture.PlanPath;
        var plan = JsonNode.Parse(File.ReadAllText(path))!;
        plan["template"]!["magics"]![0]!["magicObjectIds"]![0] = 65535;
        File.WriteAllText(path, plan.ToJsonString());
        var main = new Main();
        main.Configure(fixture.Configuration);
        using var runner = ISceneRunner.Load(main, autoFree: true);
        AssertThat(main.Failure?.Contains("magic", StringComparison.OrdinalIgnoreCase) == true && main.WorldBattleView is null)
            .OverrideFailureMessage("Unknown template magic must fail closed before publishing any native battle view.")
            .IsTrue();
    }

    [TestCase(false, Timeout = 60000)]
    [TestCase(true, Timeout = 60000)]
    public async Task Finite_sequence_finishes_only_after_its_receipts_and_preserves_owned_battle_end(bool wholeBattle)
    {
        using var fixture = new PresentationFixture(wholeBattle: wholeBattle);
        string path = fixture.PlanPath;
        var plan = JsonNode.Parse(File.ReadAllText(path))!;
        plan["stepMilliseconds"] = 1000;
        plan["endCondition"] = wholeBattle ? "battle" : "sequence";
        File.WriteAllText(path, plan.ToJsonString());
        var expected = BattlePresentationPlan.Deserialize(File.ReadAllText(path)).Validate(fixture.Setup, fixture.Data);
        var main = new Main();
        main.Configure(fixture.Configuration);
        int updates = 0;
        void Sample() { updates++; if (main.BattlePresentationCompleted || main.Failure is not null) main.SetProcess(false); }
        main.UpdateCompleted += Sample;
        var container = new Node(); container.AddChild(main);
        using var runner = ISceneRunner.Load(container, autoFree: true);
        try
        {
            for (int frame = 0; frame < 240 && !main.BattlePresentationCompleted && main.Failure is null; frame++)
                await runner.AwaitIdleFrame();
            AssertThat(main.Failure).IsNull();
            AssertThat(updates > 0 && main.BattlePresentationCompleted)
                .OverrideFailureMessage("The finite native sequence must complete within the declared 240-update observation scope.")
                .IsTrue();
            var accepted = main.BattlePresentationSession!;
            AssertThat(accepted.PendingPause).IsNull();
            AssertThat(accepted.EventHash).IsEqual(expected.EventHash);
            AssertThat(main.BattlePresentationResult is not null).IsEqual(wholeBattle);
            if (wholeBattle)
            {
                AssertThat(accepted.OwnsResult(main.BattlePresentationResult)).IsTrue();
                AssertThat(main.BattlePresentationResult!.Outcome).IsEqual(ClassicBattlePhase.Won);
                AssertThat(accepted.Settlement).IsNotNull();
            }
            else AssertThat(accepted.Current.SelectingPlayerIndex).IsNotNull();
        }
        finally { main.UpdateCompleted -= Sample; }
    }

    [TestCase(Timeout = 60000)]
    public void Native_template_accepts_independent_campaign_and_archive_content_identities()
    {
        using var fixture = new PresentationFixture(template: true, nativeTemplate: true, differentIdentities: true);
        var main = new Main();
        main.Configure(fixture.Configuration);
        using var runner = ISceneRunner.Load(main, autoFree: true);
        AssertThat(main.Failure is null && main.BattlePresentationSession is not null
            && main.BattlePresentationSession.Setup.DataVersion == main.BattlePresentationFixedData?.DataVersion)
            .OverrideFailureMessage("Native authoring must bind exact fixed content without equating hashes from different export domains.")
            .IsTrue();
    }

    [TestCase(Timeout = 60000)]
    public async Task Summon_checkpoint_requires_a_visible_native_summon_instead_of_the_brighten_stage()
    {
        using var fixture = new PresentationFixture(spell: true, checkpoints: true, summon: true);
        string path = fixture.PlanPath;
        var plan = JsonNode.Parse(File.ReadAllText(path))!;
        plan["checkpoints"]![1]!["name"] = "summon";
        plan["checkpoints"]![1]!["stage"] = "summon";
        plan["rounds"]![0]!["commands"]![0]!["targetSlot"] = -1;
        File.WriteAllText(path, plan.ToJsonString());
        var main = new Main();
        main.Configure(fixture.Configuration);
        bool held = false, nativeSummon = false;
        void Sample()
        {
            if (main.BattlePresentationPendingCheckpoint != "summon") return;
            held = true;
            nativeSummon = main.WorldBattleView?.DrawSnapshot.ActiveSpell is { SummonChunkIndex: 10, SummonFrameIndex: 0, SummonColorShift: false };
            main.SetProcess(false);
        }
        main.UpdateCompleted += Sample;
        var container = new Node(); container.AddChild(main);
        using var runner = ISceneRunner.Load(container, autoFree: true);
        try
        {
            AssertThat(main.Failure).IsNull();
            runner.SimulateKeyPress(Key.Enter); runner.SimulateKeyRelease(Key.Enter);
            for (int frame = 0; frame < 240 && !held; frame++) await runner.AwaitIdleFrame();
            AssertThat(held).OverrideFailureMessage("The summon checkpoint must be observed within its original 240-frame scope.").IsTrue();
            AssertThat(nativeSummon)
                .OverrideFailureMessage("A summon checkpoint must hold an actual native summon sprite, not the earlier brighten stage with frame zero.")
                .IsTrue();
        }
        finally { main.UpdateCompleted -= Sample; }
    }

    [TestCase(Timeout = 60000)]
    public async Task Accepted_magic_action_drives_the_native_spell_presentation_at_its_completed_update()
    {
        using var fixture = new PresentationFixture(spell: true);
        var main = new Main();
        main.Configure(fixture.Configuration);
        bool actionObserved = false, spellObserved = false;
        void Sample()
        {
            if (main.BattlePresentationSession?.Current.LastAction?.MagicObjectId != 201) return;
            actionObserved = true;
            spellObserved = main.WorldBattleView?.DrawSnapshot.ActiveSpell is not null;
            main.SetProcess(false);
        }
        main.UpdateCompleted += Sample;
        var container = new Node(); container.AddChild(main);
        using var runner = ISceneRunner.Load(container, autoFree: true);
        try
        {
            for (int frame = 0; frame < 240 && !actionObserved; frame++) await runner.AwaitIdleFrame();
            AssertThat(main.Failure).IsNull();
            AssertThat(actionObserved).OverrideFailureMessage("The accepted session must publish magic action201 before checking its native presentation.").IsTrue();
            AssertThat(spellObserved)
                .OverrideFailureMessage("Accepted magic action201 must drive the shared native spell presentation, not physical strike feedback.")
                .IsTrue();
        }
        finally { main.UpdateCompleted -= Sample; }
    }

    [TestCase(Timeout = 60000)]
    public async Task Declared_checkpoints_hold_the_native_frame_until_a_real_confirm_input()
    {
        using var fixture = new PresentationFixture(spell: true, checkpoints: true);
        var main = new Main();
        main.Configure(fixture.Configuration);
        int updates = 0;
        bool fire = false;
        void Sample()
        {
            updates++;
            if (!ProbeSnapshot.Capture(main, updates, 0).Evaluate("presentation.checkpoint == fire", out _)) return;
            fire = true;
            main.SetProcess(false);
        }
        main.UpdateCompleted += Sample;
        var container = new Node(); container.AddChild(main);
        using var runner = ISceneRunner.Load(container, autoFree: true);
        try
        {
            AssertThat(main.Failure is null && ProbeSnapshot.Capture(main, updates, 0).Evaluate("presentation.checkpoint == ready", out _))
                .OverrideFailureMessage("Declared native presentation checkpoints must hold the ready frame before the first command.")
                .IsTrue();
            for (int frame = 0; frame < 240 && updates < 2; frame++) await runner.AwaitIdleFrame();
            AssertThat(updates >= 2).IsTrue();
            AssertThat(main.BattlePresentationUpdates).IsEqual(0);
            runner.SimulateKeyPress(Key.Enter); runner.SimulateKeyRelease(Key.Enter);
            for (int frame = 0; frame < 240 && !fire; frame++) await runner.AwaitIdleFrame();
            AssertThat(main.Failure).IsNull();
            AssertThat(fire).OverrideFailureMessage("Confirm must release only its local checkpoint and reach the accepted native fire frame.").IsTrue();
            AssertThat(main.WorldBattleView!.DrawSnapshot.ActiveSpell!.MagicObjectId).IsEqual(201);
            AssertThat(main.WorldBattleView.DrawSnapshot.ActiveSpell.FireFrameIndex).IsEqual(0);
        }
        finally { main.UpdateCompleted -= Sample; }
    }

    [TestCase(false, Timeout = 60000)]
    [TestCase(true, Timeout = 60000)]
    public async Task Direct_battle_frame_probe_observes_the_active_native_spell(bool summon)
    {
        using var fixture = new PresentationFixture(spell: true, checkpoints: true, summon: summon);
        string checkpoint = summon ? "summon" : "fire";
        if (summon)
        {
            string path = fixture.PlanPath;
            var plan = JsonNode.Parse(File.ReadAllText(path))!;
            plan["checkpoints"]![1]!["name"] = "summon";
            plan["checkpoints"]![1]!["stage"] = "summon";
            plan["rounds"]![0]!["commands"]![0]!["targetSlot"] = -1;
            File.WriteAllText(path, plan.ToJsonString());
        }
        var main = new Main();
        main.Configure(fixture.Configuration);
        ProbeSnapshot? observed = null;
        bool nativeVisible = false;
        void Sample()
        {
            if (main.BattlePresentationPendingCheckpoint != checkpoint) return;
            nativeVisible = main.WorldBattleView?.DrawSnapshot.SortedSprites.Any(sprite =>
                sprite.Kind == (summon ? StoryBattleSpriteKind.Summon : StoryBattleSpriteKind.Magic)) == true;
            observed = ProbeSnapshot.Capture(main, 0);
            main.SetProcess(false);
        }
        main.UpdateCompleted += Sample;
        var container = new Node(); container.AddChild(main);
        using var runner = ISceneRunner.Load(container, autoFree: true);
        try
        {
            AssertThat(main.Failure).IsNull();
            runner.SimulateKeyPress(Key.Enter); runner.SimulateKeyRelease(Key.Enter);
            for (int frame = 0; frame < 240 && observed is null; frame++) await runner.AwaitIdleFrame();
            AssertThat(main.Failure).IsNull();
            AssertThat(observed is not null && nativeVisible)
                .OverrideFailureMessage("The direct battle must publish its native spell sprite within the original 240-frame observation scope.")
                .IsTrue();
            bool reported = summon ? observed!.BattleHasSummonSprite : observed!.BattleHasMagicSprite;
            AssertThat(reported)
                .OverrideFailureMessage(summon
                    ? "Direct battle L1 probes must report the visible native summon sprite at UpdateCompleted."
                    : "Direct battle L1 probes must report the visible native magic sprite at UpdateCompleted.")
                .IsTrue();
        }
        finally { main.UpdateCompleted -= Sample; }
    }

    [TestCase(Timeout = 60000)]
    public void Native_template_preserves_equipped_roles_and_all_six_private_equipment_rows()
    {
        using var fixture = new PresentationFixture(template: true, nativeTemplate: true);
        var selection = fixture.Configuration;
        var nativeData = ResourceLoader.Load<PalCampaignData>(selection.CampaignData!, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        nativeData.Roles.Single(role => role.RoleId == 0).Equipment = [0, 0, 0, 101, 0, 0];
        nativeData.Roles.Single(role => role.RoleId == 1).Equipment = [0, 0, 0, 101, 0, 0];
        AssertThat(ResourceSaver.Save(nativeData, selection.CampaignData!, ResourceSaver.SaverFlags.Compress)).IsEqual(Error.Ok);
        byte[] before = File.ReadAllBytes(ProjectSettings.GlobalizePath(selection.CampaignData!));
        var main = new Main();
        main.Configure(selection);
        using var runner = ISceneRunner.Load(main, autoFree: true);
        var accepted = main.BattlePresentationSession?.Setup;
        bool preserved = false;
        if (accepted is not null)
        {
            var equipment = BattleEquipmentState.FromSnapshot(accepted.State.Equipment);
            preserved = accepted.State.Equipment.Declared
                && accepted.State.Roles.Single(role => role.RoleId == 0).Equipment[3] == 101
                && accepted.State.Roles.Single(role => role.RoleId == 1).Equipment[3] == 101
                && equipment.Equipment(0)[3] == 101 && equipment.Equipment(1)[3] == 101
                && Enumerable.Range(0, 6).All(role => equipment.Equipment(role).Count == 6)
                && Enumerable.Range(2, 4).All(role => equipment.Equipment(role).All(item => item == 0));
        }
        AssertThat(main.Failure is null && preserved)
            .OverrideFailureMessage("Native presentation templates must preserve equipped native roles and all six private equipment rows. "
                + $"Observed failure: {main.Failure ?? "none"}; accepted setup: {accepted is not null}; preserved equipment: {preserved}.")
            .IsTrue();
        AssertThat(File.ReadAllBytes(ProjectSettings.GlobalizePath(selection.CampaignData!)).SequenceEqual(before)).IsTrue();
        GC.KeepAlive(nativeData);
    }

    [TestCase(false, Timeout = 60000)]
    [TestCase(true, Timeout = 60000)]
    public async Task Terminal_magic_retains_its_native_frame_until_the_declared_checkpoint_is_confirmed(bool summon)
    {
        using var fixture = new PresentationFixture(spell: true, checkpoints: true, summon: summon, wholeBattle: true);
        string path = fixture.PlanPath;
        var plan = JsonNode.Parse(File.ReadAllText(path))!;
        plan["endCondition"] = "battle";
        string checkpoint = summon ? "summon" : "fire";
        if (summon)
        {
            plan["checkpoints"]![1]!["name"] = "summon";
            plan["checkpoints"]![1]!["stage"] = "summon";
            plan["rounds"]![0]!["commands"]![0]!["targetSlot"] = -1;
        }
        File.WriteAllText(path, plan.ToJsonString());
        var main = new Main();
        main.Configure(fixture.Configuration);
        int callbacks = 0, heldAt = 0, programUpdates = -1;
        bool nativeVisible = false, enemyDefeated = false, metadataAvailable = false;
        void Sample()
        {
            callbacks++;
            if (heldAt == 0 && main.BattlePresentationPendingCheckpoint == checkpoint)
            {
                heldAt = callbacks;
                programUpdates = main.BattlePresentationUpdates;
                var spell = main.WorldBattleView?.DrawSnapshot.ActiveSpell;
                nativeVisible = summon
                    ? spell is { SummonChunkIndex: 10, SummonFrameIndex: 0, SummonColorShift: false }
                    : spell is { MagicObjectId: 201, FireFrameIndex: 0 };
                enemyDefeated = main.BattlePresentationSession!.Current.Enemies[0].Hp == 0;
                metadataAvailable = main.BattlePresentationSession.ProjectMagicVisual(201)?.MagicObjectId == 201;
            }
            if (heldAt > 0 && callbacks >= heldAt + 2) main.SetProcess(false);
        }
        main.UpdateCompleted += Sample;
        var container = new Node(); container.AddChild(main);
        using var runner = ISceneRunner.Load(container, autoFree: true);
        try
        {
            runner.SimulateKeyPress(Key.Enter); runner.SimulateKeyRelease(Key.Enter);
            for (int frame = 0; frame < 240 && (heldAt == 0 || callbacks < heldAt + 2) && main.Failure is null; frame++)
                await runner.AwaitIdleFrame();
            AssertThat(main.Failure is null && heldAt > 0 && nativeVisible && enemyDefeated && metadataAvailable)
                .OverrideFailureMessage("Terminal accepted magic must retain native visual metadata and reach its declared native frame before completion. "
                    + $"Observed failure: {main.Failure ?? "none"}; checkpoint observed: {heldAt > 0}.")
                .IsTrue();
            AssertThat(callbacks >= heldAt + 2 && main.BattlePresentationUpdates == programUpdates
                && main.BattlePresentationPendingCheckpoint == checkpoint && !main.BattlePresentationCompleted)
                .OverrideFailureMessage("A terminal magic checkpoint must remain held across completed updates until real confirm input.")
                .IsTrue();
        }
        finally { main.UpdateCompleted -= Sample; }
    }

    internal sealed class PresentationFixture : IDisposable
    {
        private readonly List<Resource> resources = new();
        private readonly WorldBattleCommandsTests.SyntheticBattleCommandsFixture native;
        private readonly string artifacts;
        public BattleSetup Setup { get; }
        public BattleDataRepository Data { get; }
        public GameSceneConfiguration Configuration { get; }
        public string SetupPath => Path.Combine(artifacts, "setup.json");
        public string PlanPath => Path.Combine(artifacts, "plan.json");
        public string RootUri => native.RootUri;

        public PresentationFixture(bool template = false, bool spell = false, bool checkpoints = false,
            bool nativeTemplate = false, bool wholeBattle = false, bool differentIdentities = false, bool summon = false)
        {
            native = new(0, """
                [{"label":"L0000","op":"end","mode":"keep","next":null,"source":{"index":0,"opcode":0,"operands":[0,0,0]}}]
                """, rngDialogue: true, onSaved: (resource, _) => resources.Add(resource));
            if (template || wholeBattle || summon)
            {
                var nativeData = ResourceLoader.Load<PalCampaignData>(native.CampaignDataUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
                resources.Add(nativeData);
                if (template) nativeData.EnemyTeams.Add(new PalCampaignEnemyTeam { TeamId = 2, Enemies = [1] });
                if (wholeBattle) nativeData.Enemies.Single(enemy => enemy.EnemyId == 1).Health = 1;
                if (differentIdentities) nativeData.SourceSha256 = new string('4', 64);
                if (summon) nativeData.Magics.Single(magic => magic.MagicId == 10).Type = (int)BattleMagicType.Summon;
                if (ResourceSaver.Save(nativeData, native.CampaignDataUri, ResourceSaver.SaverFlags.Compress) != Error.Ok) throw new InvalidOperationException("Synthetic campaign save failed.");
            }
            var campaign = NativeCampaignData.Load(native.CampaignDataUri, "zh-Hans");
            Data = new(campaign.BattleContent, objects: campaign.ObjectTable);
            var state = new BattleStateSnapshot([0], 0, campaign.BattleContent.InitialRoles.Values.ToArray(),
                BattleEquipmentState.Initialize(campaign.BattleContent).Capture(),
                [new(0, Enumerable.Repeat(new PoisonSlot(0, 0), PartyPoisonState.Capacity).ToArray())],
                [], 0, [], [], new(1, 0, false, 0, 0));
            Setup = new(1, Data.DataVersion, new(1, false, 3, 0, null, null, BattleSource.Story), 1, state);
            artifacts = Path.Combine(ProjectSettings.GlobalizePath("res://"), ".artifacts", "presentation-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(artifacts);
            File.WriteAllText(Path.Combine(artifacts, "setup.json"), BattleSetupJson.Serialize(Setup));
            File.WriteAllText(Path.Combine(artifacts, "data.json"), Data.ExportJson());
            string palette = native.RootUri + "/Palettes/Palette-0.res";
            string background = Save(new PalFbpImage { FbpId = 3, Indices = Enumerable.Repeat((byte)10, 64000).ToArray() }, "Presentation/Background.res");
            foreach (var (directory, id, frames) in new[] { ("FighterSprites", 0, 12), ("EnemySprites", 1, 3), ("EffectSprite", 10, 3), ("UiSprite", 9, 500), ("FireEffects", 0, 3) })
            {
                var sprite = new PalSprite { SpriteId = id, FrameCount = frames, DecodedByteLength = frames * 64 };
                for (int frame = 0; frame < frames; frame++)
                    sprite.Frames.Add(new PalFrame { Index = frame, Width = 8, Height = 8,
                        Indices = Enumerable.Repeat((byte)30, 64).ToArray(), Alpha = Enumerable.Repeat((byte)255, 64).ToArray() });
                Save(sprite, $"{directory}/Sprites/{id}.res");
                if (summon && directory == "FighterSprites")
                {
                    var god = sprite.Duplicate() as PalSprite ?? throw new InvalidOperationException("Synthetic summon copy failed.");
                    god.SpriteId = 10;
                    Save(god, "FighterSprites/Sprites/10.res");
                }
                if (template && directory == "FighterSprites")
                {
                    var second = sprite.Duplicate() as PalSprite ?? throw new InvalidOperationException("Synthetic fighter copy failed.");
                    second.SpriteId = 1;
                    Save(second, "FighterSprites/Sprites/1.res");
                }
            }
            File.WriteAllText(Path.Combine(artifacts, "plan.json"), JsonSerializer.Serialize(new
            {
                formatVersion = 1, inputSource = "handwritten", endCondition = "sequence",
                paletteUri = palette, backgroundUri = background,
                rounds = new[] { new { round = 0, commands = new[] { new { kind = "Attack", partyIndex = 0, targetSlot = 0, objectId = 0 } } } }
            }));
            if (template)
            {
                string path = Path.Combine(artifacts, "plan.json");
                var plan = JsonNode.Parse(File.ReadAllText(path))!;
                plan["backgroundUri"] = Save(new PalFbpImage { FbpId = 4, Indices = Enumerable.Repeat((byte)11, 64000).ToArray() }, "Presentation/Background-4.res");
                plan["template"] = JsonSerializer.SerializeToNode(new { partyRoleIds = new[] { 1, 0 },
                    magics = new[] { new { roleId = 1, magicObjectIds = new[] { 201 } }, new { roleId = 0, magicObjectIds = Array.Empty<int>() } },
                    enemyTeamId = 2, battlefield = 4, randomState = 99, recover = true });
                plan["rounds"] = JsonSerializer.SerializeToNode(new[] { new { round = 0, commands = new[] {
                    new { kind = "Attack", partyIndex = 0, targetSlot = 0, objectId = 0 },
                    new { kind = "Attack", partyIndex = 1, targetSlot = 0, objectId = 0 } } } });
                File.WriteAllText(path, plan.ToJsonString());
            }
            if (spell)
            {
                string path = Path.Combine(artifacts, "plan.json");
                var plan = JsonNode.Parse(File.ReadAllText(path))!;
                plan["rounds"]![0]!["commands"]![0]!["kind"] = "Magic";
                plan["rounds"]![0]!["commands"]![0]!["objectId"] = 201;
                File.WriteAllText(path, plan.ToJsonString());
            }
            if (checkpoints)
            {
                string path = Path.Combine(artifacts, "plan.json");
                var plan = JsonNode.Parse(File.ReadAllText(path))!;
                plan["checkpoints"] = JsonSerializer.SerializeToNode(new[] {
                    new { name = "ready", stage = "ready", magicObjectId = (int?)null, frame = 0 },
                    new { name = "fire", stage = "fire", magicObjectId = (int?)201, frame = 0 },
                    new { name = "complete", stage = "complete", magicObjectId = (int?)null, frame = 0 } });
                File.WriteAllText(path, plan.ToJsonString());
            }
            if (nativeTemplate)
            {
                string path = Path.Combine(artifacts, "plan.json");
                var plan = JsonNode.Parse(File.ReadAllText(path))!;
                plan["nativeContext"] = "authored-empty";
                File.WriteAllText(path, plan.ToJsonString());
                File.Delete(Path.Combine(artifacts, "setup.json"));
                File.Delete(Path.Combine(artifacts, "data.json"));
                Configuration = GameSceneConfiguration.CreateBattlePresentation(
                    new BattlePresentationSelection(null, null, Path.Combine(artifacts, "plan.json"), native.ManifestUri),
                    assetRootUri: native.RootUri);
            }
            else
            {
                Configuration = GameSceneConfiguration.CreateBattlePresentation(
                    new BattlePresentationSelection(
                        Path.Combine(artifacts, "setup.json"),
                        Path.Combine(artifacts, "data.json"),
                        Path.Combine(artifacts, "plan.json")),
                    assetRootUri: native.RootUri);
            }
        }

        private string Save(Resource resource, string relative)
        {
            resources.Add(resource);
            string uri = native.RootUri + "/" + relative;
            Directory.CreateDirectory(Path.GetDirectoryName(ProjectSettings.GlobalizePath(uri))!);
            if (ResourceSaver.Save(resource, uri, ResourceSaver.SaverFlags.Compress) != Error.Ok) throw new InvalidOperationException("Synthetic resource save failed.");
            return uri;
        }

        public void Dispose()
        {
            List<Exception> errors = [];
            try { native.Dispose(); }
            catch (Exception error) { errors.Add(error); }
            try { if (Directory.Exists(artifacts)) Directory.Delete(artifacts, true); }
            catch (Exception error) { errors.Add(error); }
            GC.KeepAlive(resources);
            if (errors.Count > 0) throw new AggregateException("PresentationFixture cleanup failed.", errors);
        }
    }
}
#endif
