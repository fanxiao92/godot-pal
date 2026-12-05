#if DEBUG
using Godot;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Game.Battle;
using Pal.Game.Profiles;

namespace Pal.Game;

public sealed record BattleSetupExportReceipt(string SetupPath, string FixedDataPath, string DataVersion);

public partial class Main
{
    private BattleSetupExporter? battleSetupExporter;
    public BattleSetup? LastBattleSetup { get; private set; }
    public BattleSetupExportReceipt? LastBattleSetupExport { get; private set; }

    private void ObserveBattleSetupExport(TriggerScriptSession trigger, NativeCampaignData campaign,
        DialogueLanguagePackage language)
    {
        trigger.BattleStarting += (owner, config) =>
        {
            // Freeze the slice already bound when this trigger was created. Its battlefield ID
            // may since have changed in the script; replacing it with a fresh lookup changes rules.
            var fixedData = new BattleDataRepository(campaign.BattleContent, owner.Events, language,
                owner.ObjectTable, owner.EnemyTemplates?.CaptureRecords(), owner.BattlefieldMagicEffects, owner.StoreZeroItems);
            var setup = owner.CaptureBattleSetup(fixedData.DataVersion, config);
            battleSetupExporter ??= new(ProjectSettings.GlobalizePath("res://"), configuration!.BattleExportDirectory!);
            var receipt = battleSetupExporter.Export(setup, fixedData);
            LastBattleSetup = setup;
            LastBattleSetupExport = receipt;
        };
    }
}
#endif
