namespace Pal.Gameplay.GAS;

/// <summary>
/// Synchronous game-side C# execution handler interface for custom ability logic injected
/// without modifying <c>Pal.Gameplay.GAS</c>.
/// </summary>
public interface IAbilityExecutionHandler
{
    void Execute(AbilityExecutionContext context);
}
