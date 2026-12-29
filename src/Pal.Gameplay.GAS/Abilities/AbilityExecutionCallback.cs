namespace Pal.Gameplay.GAS;

/// <summary>
/// Synchronous game-side C# execution callback invoked after an ability commits its costs and cooldown.
/// </summary>
public delegate void AbilityExecutionCallback(AbilityExecutionContext context);
