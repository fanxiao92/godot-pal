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
    // A child clears Dialogue.Session during _ExitTree before Main can unsubscribe.
    // Retain only the current dialogue trigger, not every short-lived World trigger.
    private TriggerScriptSession? dialogueBattleSetupExportTrigger;
    public BattleSetup? LastBattleSetup { get; private set; }
    public BattleSetupExportReceipt? LastBattleSetupExport { get; private set; }

    private void ObserveBattleSetupExport(TriggerScriptSession trigger, NativeCampaignData campaign,
        DialogueLanguagePackage language) => ObserveBattleSetupExport(trigger);

    private void ObserveBattleSetupExport(TriggerScriptSession trigger)
    {
        if (configuration?.BattleExportDirectory is null) return;
        trigger.BattleStarted -= ExportAcceptedBattleSetup;
        trigger.BattleStarted += ExportAcceptedBattleSetup;
    }

    private void StopObservingBattleSetupExport(TriggerScriptSession? trigger)
    {
        if (trigger is not null) trigger.BattleStarted -= ExportAcceptedBattleSetup;
    }

    private void ObserveDialogueBattleSetupExport(TriggerScriptSession trigger)
    {
        if (configuration?.BattleExportDirectory is null) return;
        ObserveBattleSetupExport(trigger);
        if (!ReferenceEquals(dialogueBattleSetupExportTrigger, trigger))
            StopObservingBattleSetupExport(dialogueBattleSetupExportTrigger);
        dialogueBattleSetupExportTrigger = trigger;
    }

    private void StopObservingDialogueBattleSetupExport()
    {
        StopObservingBattleSetupExport(dialogueBattleSetupExportTrigger);
        dialogueBattleSetupExportTrigger = null;
    }

    private void ExportAcceptedBattleSetup(TriggerBattleRequest request)
    {
        battleSetupExporter ??= new(ProjectSettings.GlobalizePath("res://"), configuration!.BattleExportDirectory!);
        var receipt = battleSetupExporter.Export(request.Setup, request.Data);
        LastBattleSetup = request.Setup;
        LastBattleSetupExport = receipt;
    }
}
#endif
