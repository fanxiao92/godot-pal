namespace Pal.Gameplay.GAS;

internal readonly record struct AttributeDispatchItem(string TargetName, Action Deliver);

/// <summary>
/// Internal FIFO notification dispatch seam allowing standalone <see cref="AttributeSet"/>
/// and composite coordinators (such as <c>AbilitySystem</c>) to share reentrancy draining and cycle limits.
/// </summary>
internal interface IAttributeDispatchCoordinator
{
    void EnqueueAndDrain(ReadOnlySpan<AttributeDispatchItem> items);
}

internal sealed class StandaloneAttributeDispatchCoordinator : IAttributeDispatchCoordinator
{
    private const int DiagnosticCaptureTailRounds = 4;

    private readonly int _maxReentrancyRounds;
    private readonly Queue<AttributeDispatchItem> _queue = new();
    private bool _isDraining;

    public StandaloneAttributeDispatchCoordinator(int maxReentrancyRounds)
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

    public void EnqueueAndDrain(ReadOnlySpan<AttributeDispatchItem> items)
    {
        if (items.IsEmpty)
        {
            return;
        }

        for (var i = 0; i < items.Length; i++)
        {
            _queue.Enqueue(items[i]);
        }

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
}