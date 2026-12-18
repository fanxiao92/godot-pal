using Pal.Core.Events;
using Pal.Core.Cutscene;
using Pal.Core.Audio;
using Pal.Core.State;

namespace Pal.Core.Battle;

/// <summary>A private script value domain shared by nested calls in one battle. It has no world,
/// presentation owner or random stream; the caller supplies those battle-local rule owners.</summary>
public sealed class BattleScriptContext
{
    internal BattleScriptState State { get; }

    public BattleScriptContext(BattleStateSnapshot state)
    {
        ArgumentNullException.ThrowIfNull(state);
        State = new(state.Script, state.ExternalConditions,
            state.ObjectScripts.ToDictionary(row => (row.ObjectId, row.SlotIndex), row => row.Entry),
            state.PartyRoleIds, state.LeaderRoleId);
    }

    public BattleScriptSnapshot Capture(int caller, int lastCaller) => State.Capture(caller, lastCaller);
    public BattleExternalConditions? CaptureExternalConditions() => State.CaptureExternalConditions();
    public IReadOnlyList<BattleWorldEffect> WorldEffects => State.WorldEffects;
    public IReadOnlyDictionary<(int ObjectId, int SlotIndex), int> ObjectScripts =>
        new System.Collections.ObjectModel.ReadOnlyDictionary<(int ObjectId, int SlotIndex), int>(
            State.ObjectScripts.ToDictionary(pair => pair.Key, pair => pair.Value));
}

/// <summary>Minimal battle-local script state. World mutations are emitted as declarative WorldEffects
/// and presentation commands are emitted as ScriptEffects without carrying a world snapshot or audio/palette state machine.</summary>
public static class BattleWorldEffects
{
    public static IReadOnlySet<string> SupportedOps { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        // Audio & presentation effects replayed to world / trigger globals
        "setMusic", "stopMusic", "playCdMusic", "setBattleMusic", "playSound",
        "shakeScreen", "waveScreen", "fadeToRed",
        "useDayPalette", "useNightPalette", "setPalette", "toggleDayNightPalette",
        "fadeOut", "fadeIn", "sceneFade", "fadeScene", "fadeToScene", "colorFade", "redraw",
        "setPlayingRng", "playRng",
        "backupScreen", "restoreScreen", "showFbp", "setDialog",
        // Battle-domain writes with world/scene side effects
        "setObjectScript", "setParty", "setPlayerSprite", "setBattlefield",
        // World object, party, viewport, chase, and scene mutations
        "setState", "setStateRange", "hide", "syncState", "setSceneScripts", "changeScene", "changeSceneMap",
        "setAutoEntry", "setTriggerEntry", "setTriggerMode",
        "setObjectPosition", "setObjectPositionRelativeToParty", "setObjectGesture", "setObjectFacing",
        "setObjectLayer", "moveObject", "nullifyObject", "walkStep", "face", "walkNpcStep", "animateObject",
        "setPartyPos", "setPartyFacing", "moveParty", "gatherParty", "setFollower",
        "moveViewport", "pauseEnemyChasing", "speedUpEnemyChasing",
        // Exploration multi-tick/chase opcodes recorded during battle (no-op on world replay)
        "waitUpdate", "chasePlayer", "walkTo", "walkToSlow", "walkToFast", "walkToFastest",
        "partyWalkToSlow", "partyWalkTo", "partyWalkToFast", "rideEventObjectSlow", "rideEventObject", "rideEventObjectFast"
    };
}

internal sealed class BattleScriptState
{
    private BattleScriptSnapshot state;
    private readonly Dictionary<int, int> objectStates = new();
    private readonly Dictionary<int, int> sceneTeleports = new();
    private readonly Dictionary<int, int> triggerIdleCounts = new();
    private readonly List<BattleScriptEffect> effects = new();
    private readonly List<BattleWorldEffect> worldEffects = new();
    private readonly bool hasExternalConditions;
    private int currentPlayingRng;

    internal Dictionary<(int ObjectId, int SlotIndex), int> ObjectScripts { get; }
    internal IReadOnlyList<int> PartyRoles { get; private set; }
    internal int LeaderRoleId { get; private set; }
    internal int EffectiveSceneId => state.EffectiveSceneId;
    internal int CollectValue
    {
        get => state.CollectValue;
        set => state = state with { CollectValue = ScriptWorldUpdateRules.CollectValueWord(value) };
    }
    internal bool AutoBattle { get => state.AutoBattle; set => state = state with { AutoBattle = value }; }
    internal IReadOnlyList<BattleScriptEffect> Effects => Array.AsReadOnly(effects.ToArray());
    internal IReadOnlyList<BattleWorldEffect> WorldEffects => Array.AsReadOnly(worldEffects.ToArray());

    internal BattleScriptState(BattleScriptSnapshot source, BattleExternalConditions? external,
        Dictionary<(int ObjectId, int SlotIndex), int> objectScripts, IReadOnlyList<int> partyRoles, int leaderRoleId)
    {
        state = source;
        hasExternalConditions = external is not null;
        if (external is not null)
        {
            foreach (var row in external.ObjectStates) objectStates[row.ObjectId] = row.State;
            foreach (var row in external.SceneTeleports) sceneTeleports[row.SceneId] = row.OnTeleport;
            foreach (var row in external.TriggerIdleCounts) triggerIdleCounts[row.ObjectId] = row.Count;
        }
        ObjectScripts = objectScripts;
        PartyRoles = Array.AsReadOnly(partyRoles.ToArray());
        LeaderRoleId = leaderRoleId;
    }

    internal void CaptureOwnedGlobals(TriggerScriptSession trigger) =>
        state = state with { ScriptSuccess = trigger.ScriptSuccess };

    internal void RecordWorldEffect(TriggerCommand command, int caller)
    {
        if (!BattleWorldEffects.SupportedOps.Contains(command.Op))
            throw new InvalidDataException($"{command.Position}: unregistered world effect op '{command.Op}'.");
        worldEffects.Add(new(worldEffects.Count + 1, command.Position.SourceAddress, caller,
            command.Op, BattleSetupJson.Canonical(command.Content)));
    }

    internal BattleScriptSnapshot Capture(int caller, int lastCaller) => state with
    {
        Caller = caller,
        LastCaller = lastCaller
    };

    internal BattleExternalConditions? CaptureExternalConditions()
    {
        if (!hasExternalConditions && objectStates.Count == 0 && sceneTeleports.Count == 0 && triggerIdleCounts.Count == 0)
            return null;
        return new()
        {
            ObjectStates = Array.AsReadOnly(objectStates.OrderBy(p => p.Key)
                .Select(p => new BattleExternalObjectState(p.Key, p.Value)).ToArray()),
            SceneTeleports = Array.AsReadOnly(sceneTeleports.OrderBy(p => p.Key)
                .Select(p => new BattleSceneTeleport(p.Key, p.Value)).ToArray()),
            TriggerIdleCounts = Array.AsReadOnly(triggerIdleCounts.OrderBy(p => p.Key)
                .Select(p => new BattleIdleCounter(p.Key, p.Value)).ToArray())
        };
    }

    internal bool HasIdleCounter(int id) => triggerIdleCounts.ContainsKey(id);
    internal int GetSceneOnTeleport(int scene) => sceneTeleports.GetValueOrDefault(scene, 0);

    internal bool TakeIdleGate(int caller, int limit, TriggerPosition position)
    {
        if (limit == 0) return true;
        if (!triggerIdleCounts.TryGetValue(caller, out int count))
            throw new InvalidDataException($"{position}: missing external idle counter for event object {caller}.");
        int next = count + 1;
        bool taken = next < limit;
        triggerIdleCounts[caller] = taken ? next : 0;
        return taken;
    }

    internal bool TryExecute(TriggerCommand command, in SharedExecutionContext context, out SharedExecutionOutcome outcome)
    {
        int next = command.NextAddress ?? 0;
        int id = command.EventObjectId is 0 or 65535 ? context.Caller : command.EventObjectId;
        outcome = new(next);
        switch (command.Op)
        {
            // Audio & visual presentation commands: record declarative intents + world effects, never hold host state machines.
            case "setMusic":
                context.SetMusic(new(command.MusicId, command.MusicMode));
                RecordWorldEffect(command, context.Caller);
                break;
            case "stopMusic":
                context.SetMusic(new(0, 0));
                RecordWorldEffect(command, context.Caller);
                break;
            case "playCdMusic":
                context.SetMusic(new(command.MusicId, 0));
                RecordWorldEffect(command, context.Caller);
                break;
            case "setBattleMusic":
            case "playSound":
            case "shakeScreen":
            case "waveScreen":
            case "useDayPalette":
            case "useNightPalette":
            case "setPalette":
            case "backupScreen":
            case "showFbp":
                RecordWorldEffect(command, context.Caller);
                break;
            case "fadeToRed":
                context.SetFadedToRed();
                RecordWorldEffect(command, context.Caller);
                outcome = new(next, Transition: new(Guid.NewGuid(), command.Position, command.Op, 0));
                break;
            case "setPlayingRng":
                currentPlayingRng = command.Value;
                RecordWorldEffect(command, context.Caller);
                break;
            case "playRng":
            {
                var playback = RngPlaybackSpec.FromScriptOperands(currentPlayingRng,
                    command.Frame, command.Frames, command.Speed);
                RecordWorldEffect(command, context.Caller);
                outcome = new(next, Transition: new(Guid.NewGuid(), command.Position, command.Op,
                    currentPlayingRng, RngPlayback: playback));
                break;
            }
            case "redraw":
                RecordWorldEffect(command, context.Caller);
                outcome = new(next, Transition: TriggerTransitionRequest.Redraw(command, context.PlayingRng));
                break;
            case "fadeOut":
            case "fadeIn":
            case "sceneFade":
            case "fadeScene":
            case "fadeToScene":
            case "toggleDayNightPalette":
            case "colorFade":
            {
                int transitionParameter = command.Op switch
                {
                    "fadeOut" or "colorFade" => command.FadeOutDelay == 0 ? 1 : command.FadeOutDelay,
                    "fadeIn" => (short)command.FadeOutDelay > 0 ? command.FadeOutDelay : 1,
                    "sceneFade" => command.Amount == 0 ? 1 : command.Amount,
                    "fadeScene" => command.FadeSpeed,
                    "fadeToScene" => 2,
                    "toggleDayNightPalette" => command.Value != 0 ? 0 : 1,
                    _ => throw new InvalidOperationException("Unknown transition.")
                };
                RecordWorldEffect(command, context.Caller);
                outcome = new(next, Transition: new(Guid.NewGuid(), command.Position, command.Op, transitionParameter));
                break;
            }

            // Minimal read-dependent external conditions.
            case "sceneMatchJump":
                outcome = new(EffectiveSceneId == command.SceneId ? command.TargetAddress!.Value : next);
                return true;
            case "stateMatchJump":
                if (!objectStates.TryGetValue(id, out int matchedState))
                    throw new InvalidDataException($"{command.Position}: missing external object state for event object {id}.");
                outcome = new(matchedState == command.State ? command.TargetAddress!.Value : next);
                return true;
            case "syncState":
                if (!objectStates.TryGetValue(id, out int sourceState))
                    throw new InvalidDataException($"{command.Position}: missing external object state for event object {id}.");
                if (sourceState == command.State)
                {
                    objectStates[context.Caller] = command.State;
                    RecordWorldEffect(command, context.Caller);
                }
                break;

            // Battle-relevant writes that also carry world side effects.
            case "setObjectScript":
                ObjectScripts[(command.ObjectId, command.SlotIndex)] = command.Value;
                RecordWorldEffect(command, context.Caller);
                break;
            case "setParty":
            {
                int[] nextParty = new[] { command.Role0, command.Role1, command.Role2 }
                    .Where(role => role != 0).Select(role => role - 1).Distinct().ToArray();
                if (nextParty.Length == 0) nextParty = [0];
                context.PartyPoisons?.ResetForPartyChange(nextParty);
                PartyRoles = Array.AsReadOnly(nextParty);
                LeaderRoleId = nextParty[0];
                context.ReplayEquipments?.Invoke();
                RecordWorldEffect(command, context.Caller);
                break;
            }
            case "setPlayerSprite":
                if (context.RoleLiveState?.Roles.ContainsKey(command.Role0) == true)
                    context.RoleLiveState.SetField(command.Role0, 2, command.Value);
                RecordWorldEffect(command, context.Caller);
                break;
            case "setBattlefield":
                state = state with { Battlefield = command.Frames };
                RecordWorldEffect(command, context.Caller);
                break;

            // World-state writes: update local read-after-write overlay (where applicable), emit WorldEffect, continue.
            case "setState":
                if (command.EventObjectId != 0)
                {
                    objectStates[id] = command.State;
                    RecordWorldEffect(command, context.Caller);
                }
                break;
            case "setStateRange":
                for (int objectId = command.EventObjectId; objectId <= command.ToEventObjectId; objectId++)
                    objectStates[objectId] = command.State;
                RecordWorldEffect(command, context.Caller);
                break;
            case "hide":
                if (objectStates.TryGetValue(context.Caller, out int prevState))
                    objectStates[context.Caller] = -prevState;
                RecordWorldEffect(command, context.Caller);
                break;
            case "setSceneScripts":
                if (command.SceneId != 0)
                {
                    bool clear = command.OnEnter == 0 && command.OnTeleport == 0;
                    if (clear || command.OnTeleport != 0)
                        sceneTeleports[command.SceneId] = command.OnTeleport;
                    RecordWorldEffect(command, context.Caller);
                }
                break;
            case "changeScene":
                if (command.SceneId is < 1 or > 300 || command.SceneId == state.EffectiveSceneId) return true;
                state = state with { EffectiveSceneId = command.SceneId };
                RecordWorldEffect(command, context.Caller);
                break;
            case "changeSceneMap":
            case "setAutoEntry":
            case "setTriggerEntry":
            case "setTriggerMode":
            case "setObjectPosition":
            case "setObjectPositionRelativeToParty":
            case "setObjectGesture":
            case "setObjectFacing":
            case "setObjectLayer":
            case "moveObject":
            case "nullifyObject":
            case "walkStep":
            case "face":
            case "walkNpcStep":
            case "animateObject":
            case "chasePlayer":
            case "walkTo":
            case "walkToSlow":
            case "walkToFast":
            case "walkToFastest":
            case "partyWalkToSlow":
            case "partyWalkTo":
            case "partyWalkToFast":
            case "rideEventObjectSlow":
            case "rideEventObject":
            case "rideEventObjectFast":
            case "setPartyPos":
            case "setPartyFacing":
            case "moveParty":
            case "gatherParty":
            case "setFollower":
            case "moveViewport":
            case "pauseEnemyChasing":
            case "speedUpEnemyChasing":
                RecordWorldEffect(command, context.Caller);
                break;

            // Exploration-only spatial checks have no battle map geometry: fail closed onto their miss arm.
            case "placeUsedItem":
            case "notFacingObjectJump":
            case "objectOutOfZoneJump":
                context.MarkFailed();
                outcome = new(command.TargetAddress!.Value);
                return true;

            default:
                return false;
        }
        effects.Add(new(effects.Count + 1, command.Position.SourceAddress, command.Op,
            BattleSetupJson.Canonical(command.Content))
        {
            Audio = ScriptAudioIntent.FromCommand(command),
            Visual = BattleVisualIntent.FromCommand(command, context.PlayingRng)
        });
        return true;
    }
}
