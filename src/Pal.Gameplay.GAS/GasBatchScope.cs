namespace Pal.Gameplay.GAS;

/// <summary>
/// Idempotent one-shot disposable scope used for nested <c>BeginBatch</c> lifetimes across
/// <see cref="GameplayTagSet"/>, <see cref="AttributeSet"/>, and <see cref="AbilitySystem"/>.
/// </summary>
internal sealed class GasBatchScope : IDisposable
{
    private Action? _onDispose;

    public GasBatchScope(Action onDispose)
    {
        ArgumentNullException.ThrowIfNull(onDispose);
        _onDispose = onDispose;
    }

    public void Dispose()
    {
        var callback = _onDispose;
        if (callback is null)
        {
            return;
        }

        _onDispose = null;
        callback();
    }
}
