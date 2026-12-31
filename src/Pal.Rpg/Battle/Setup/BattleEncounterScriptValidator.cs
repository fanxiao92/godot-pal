using System.Collections.ObjectModel;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Battle.Setup;

/// <summary>
/// Offline static whitelist validator for all <see cref="PlayBattleScriptActionSpec"/> entries
/// declared on a <see cref="BattleEncounterSpec"/> or across an entire <see cref="BattleEncounterCatalogSpec"/>.
/// </summary>
public static class BattleEncounterScriptValidator
{
    public static IReadOnlyList<BattleSetupError> Validate(
        BattleEncounterSpec encounter,
        IBattleScriptCatalog? scriptCatalog)
    {
        ArgumentNullException.ThrowIfNull(encounter);

        var errors = new List<BattleSetupError>();
        ValidateInto(encounter, scriptCatalog, errors);
        return errors.Count == 0
            ? ReadOnlyCollection<BattleSetupError>.Empty
            : Array.AsReadOnly(errors.ToArray());
    }

    public static IReadOnlyList<BattleSetupError> Validate(
        BattleEncounterCatalogSpec catalog,
        IBattleScriptCatalog? scriptCatalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        var errors = new List<BattleSetupError>();
        string[] sortedIds = catalog.Encounters.Keys.OrderBy(static id => id, StringComparer.Ordinal).ToArray();
        for (int i = 0; i < sortedIds.Length; i++)
        {
            ValidateInto(catalog.Encounters[sortedIds[i]], scriptCatalog, errors);
        }

        return errors.Count == 0
            ? ReadOnlyCollection<BattleSetupError>.Empty
            : Array.AsReadOnly(errors.ToArray());
    }

    internal static void ValidateInto(
        BattleEncounterSpec encounter,
        IBattleScriptCatalog? scriptCatalog,
        List<BattleSetupError> errors)
    {
        if (encounter.DirectorRules is null || encounter.DirectorRules.Count == 0)
        {
            return;
        }

        string encounterScope = string.IsNullOrWhiteSpace(encounter.EncounterId)
            ? "Encounter"
            : $"Encounter['{encounter.EncounterId}']";

        for (int r = 0; r < encounter.DirectorRules.Count; r++)
        {
            EncounterDirectorRuleSpec? rule = encounter.DirectorRules[r];
            if (rule is null || rule.Actions is null || rule.Actions.Count == 0)
            {
                continue;
            }

            string ruleScope = string.IsNullOrWhiteSpace(rule.RuleId)
                ? $"[{r}]"
                : $"['{rule.RuleId}']";

            for (int a = 0; a < rule.Actions.Count; a++)
            {
                if (rule.Actions[a] is not PlayBattleScriptActionSpec scriptAction)
                {
                    continue;
                }

                string actionPath = $"{encounterScope}.DirectorRules{ruleScope}.Actions[{a}]";
                ValidateScriptAction(scriptAction, scriptCatalog, actionPath, errors);
            }
        }
    }

    private static void ValidateScriptAction(
        PlayBattleScriptActionSpec scriptAction,
        IBattleScriptCatalog? scriptCatalog,
        string actionPath,
        List<BattleSetupError> errors)
    {
        if (scriptCatalog is null)
        {
            errors.Add(new BattleSetupError(
                BattleSetupErrorCode.BattleScriptCatalogMissing,
                $"{actionPath}.ScriptId"));
            return;
        }

        if (string.IsNullOrWhiteSpace(scriptAction.ScriptId)
            || !scriptCatalog.TryGetScript(scriptAction.ScriptId, out BattleScriptDescriptor? descriptor)
            || descriptor is null)
        {
            errors.Add(new BattleSetupError(
                BattleSetupErrorCode.InvalidBattleScriptId,
                $"{actionPath}.ScriptId"));
            return;
        }

        if (scriptAction.EntryNode is not null
            && (string.IsNullOrWhiteSpace(scriptAction.EntryNode)
                || !descriptor.EntryNodes.Contains(scriptAction.EntryNode)))
        {
            errors.Add(new BattleSetupError(
                BattleSetupErrorCode.InvalidBattleScriptEntryNode,
                $"{actionPath}.EntryNode"));
        }

        IReadOnlyList<BattleScriptCommandUsage> commands = descriptor.Commands;
        for (int c = 0; c < commands.Count; c++)
        {
            BattleScriptCommandUsage? command = commands[c];
            if (command is null || command.Context != BattleScriptCommandContext.BattleAllowed)
            {
                string commandPath = command is null || string.IsNullOrWhiteSpace(command.CommandName)
                    ? $"{actionPath}.Commands[{c}]"
                    : $"{actionPath}.Commands[{c}]['{command.CommandName}']";
                errors.Add(new BattleSetupError(
                    BattleSetupErrorCode.UnauthorizedBattleScriptCommand,
                    commandPath));
            }
        }
    }
}