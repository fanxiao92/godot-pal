namespace Pal.Gameplay.GAS;

/// <summary>
/// Shared per-<see cref="AbilitySystem"/> FIFO notification dispatcher unifying both
/// <see cref="ITagDispatchCoordinator"/> and <see cref="IAttributeDispatchCoordinator"/> so
/// cross-submodule callbacks drain deterministically in FIFO order with a shared bounded
/// reentrancy cycle guard.
/// </summary>
internal sealed class AbilitySystemDispatchCoordinator : ITagDispatchCoordinator, IAttributeDispatchCoordinator
{
    private const int DiagnosticCaptureTailRounds = 4;

    private readonly int _maxReentrancyRounds;
    private readonly Queue<DispatchItem> _queue = new();
    private bool _isDraining;

    public AbilitySystemDispatchCoordinator(int maxReentrancyRounds)
    {
        if (maxReentrancyRounds <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxReentrancyRounds),
                maxReentrancyRounds,
                "Maximum reentrancy rounds must be greater than zero.");
        }

        _maxReentrancyRounds = maxReentrancyRounds;
    }

    public void EnqueueAndDrain(ReadOnlySpan<TagDispatchItem> items)
    {
        if (items.IsEmpty)
        {
            return;
        }

        for (var i = 0; i < items.Length; i++)
        {
            _queue.Enqueue(new DispatchItem(items[i].TargetName, items[i].Deliver));
        }

        DrainIfOuter();
    }

    public void EnqueueAndDrain(ReadOnlySpan<AttributeDispatchItem> items)
    {
        if (items.IsEmpty)
        {
            return;
        }

        for (var i = 0; i < items.Length; i++)
        {
            _queue.Enqueue(new DispatchItem(items[i].TargetName, items[i].Deliver));
        }

        DrainIfOuter();
    }

    public void EnqueueAndDrain(List<TagDispatchItem> tagItems, List<AttributeDispatchItem> attributeItems)
    {
        ArgumentNullException.ThrowIfNull(tagItems);
        ArgumentNullException.ThrowIfNull(attributeItems);

        if (tagItems.Count == 0 && attributeItems.Count == 0)
        {
            return;
        }

        for (var i = 0; i < tagItems.Count; i++)
        {
            _queue.Enqueue(new DispatchItem(tagItems[i].TargetName, tagItems[i].Deliver));
        }

        for (var i = 0; i < attributeItems.Count; i++)
        {
            _queue.Enqueue(new DispatchItem(attributeItems[i].TargetName, attributeItems[i].Deliver));
        }

        DrainIfOuter();
    }

    private void DrainIfOuter()
    {
        if (_isDraining)
        {
            return;
        }

        _isDraining = true;
        var rounds = 0;
        var captureStartRound = Math.Max(1, _maxReentrancyRounds - DiagnosticCaptureTailRounds + 1);
        List<string>? recentTargets = null;
        HashSet<string>? seenTargets = null;

        try
        {
            while (_queue.Count > 0)
            {
                rounds++;
                if (rounds > _maxReentrancyRounds)
                {
                    recentTargets ??= new List<string>();
                    seenTargets ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    while (_queue.Count > 0)
                    {
                        var pending = _queue.Dequeue();
                        if (seenTargets.Add(pending.TargetName))
                        {
                            recentTargets.Add(pending.TargetName);
                        }
                    }

                    throw new GasReentrancyLimitExceededException(_maxReentrancyRounds, recentTargets);
                }

                var waveCount = _queue.Count;
                for (var i = 0; i < waveCount; i++)
                {
                    var item = _queue.Dequeue();
                    if (rounds >= captureStartRound)
                    {
                        recentTargets ??= new List<string>();
                        seenTargets ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        if (seenTargets.Add(item.TargetName))
                        {
                            recentTargets.Add(item.TargetName);
                        }
                    }

                    item.Deliver();
                }
            }
        }
        finally
        {
            _queue.Clear();
            _isDraining = false;
        }
    }

    private readonly record struct DispatchItem(string TargetName, Action Deliver);
}