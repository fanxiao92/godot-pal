using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.State;

namespace Pal.Core.Tests;

/// <summary>Pure rule fixture. It owns the classic lifecycle and uses the same script binding as
/// BattleExecution; formal entry/ownership tests use TriggerBattleRequest.Session directly.</summary>
internal static class BattleScriptRuleFixture
{
    internal static (TriggerScriptSession Script, ClassicBattleLifecycleSession Battle) Create(
        TriggerEventCollection events, DialogueLanguagePackage language, TriggerBattleContent content,
        IBattleRandom random, int caller = 28, bool isBossBattle = false)
    {
        var roles = new RoleLiveState(content.InitialRoles.Values.ToArray());
        var equipment = BattleEquipmentState.Initialize(content);
        var party = content.Players.Select(player => player.RoleId).ToArray();
        var poisonRows = party.Select(role => new BattlePoisonRow(role,
            Enumerable.Repeat(new PoisonSlot(0, 0), PartyPoisonState.Capacity).ToArray())).ToArray();
        var context = new BattleScriptContext(new(party, party[0], roles.Roles.Values.ToArray(), equipment.Capture(),
            poisonRows, null, null, [], [], new(0, 0, false, caller, caller, [], [])));
        var battle = new ClassicBattleLifecycleSession(content.InitialRoles.Values.ToArray(), content.Players,
            content.EnemyTeams[18], content.GrowthByRole, random, equipment, runEnemyBattleEndScripts: true,
            isBossBattle: isBossBattle);
        var script = TriggerScriptSession.ForBattleScript(events, language, content, random, roles, context,
            caller, caller, battle, equipment: equipment);
        return (script, battle);
    }
}
