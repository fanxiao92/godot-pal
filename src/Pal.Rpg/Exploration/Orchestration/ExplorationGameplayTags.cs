using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Exploration.Orchestration;

/// <summary>
/// Pre-parsed immutable <see cref="GameplayTag"/> instances for exploration event orchestration.
/// </summary>
public static class ExplorationGameplayTags
{
    /// <summary>
    /// Canonical session-scoped exploration input block tag (<c>Input.Block.Exploration</c>).
    /// </summary>
    public static GameplayTag InputBlockExploration { get; } =
        GameplayTag.Parse(ExplorationTagIds.InputBlockExploration);
}

/// <summary>
/// Standard <see cref="GrantSource.Category"/> values used to distinguish exploration input lock owners.
/// </summary>
public static class ExplorationInputLockSourceCategories
{
    public const string Event = "ExplorationEvent";
    public const string Battle = "Battle";
    public const string SceneTransition = "SceneTransition";
    public const string LoadSave = "LoadSave";
}