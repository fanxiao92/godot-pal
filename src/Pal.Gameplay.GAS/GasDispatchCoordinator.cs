namespace Pal.Gameplay.GAS;

internal readonly record struct GasDispatchItem(string TargetName, Action Deliver);

/// <summary>
/// Internal FIFO notification dispatch seam shared by standalone <see cref="GameplayTagSet"/>,
/// standalone <see cref="AttributeSet"/>, and composite <see cref="AbilitySystem"/> instances so
/// re-entrant callbacks drain deterministically in FIFO order with a bounded cycle guard.
/// </summary>
internal interface IGasDispatchCoordinator
{
    void EnqueueAndDrain(ReadOnlySpan<GasDispatchItem> items);

    void EnqueueAndDrain(List<GasDispatchItem> items);
}

internal sealed class FifoGasDispatchCoordinator : IGasDispatchCoordinator
{
    private const int DiagnosticCaptureTailRounds = 4;

    private readonly int _maxReentrancyRounds;
    private readonly Queue<GasDispatchItem> _queue = new();
    private bool _isDraining;

    public FifoGasDispatchCoordinator(int maxReentrancyRounds)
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

    public void EnqueueAndDrain(ReadOnlySpan<GasDispatchItem> items)
    {
        if (items.IsEmpty)
        {
            return;
        }

        for (var i = 0; i < items.Length; i++)
        {
            _queue.Enqueue(items[i]);
        }

        DrainIfOuter();
    }

    public void EnqueueAndDrain(List<GasDispatchItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        if (items.Count == 0)
        {
            return;
        }

        for (var i = 0; i < items.Count; i++)
        {
            _queue.Enqueue(items[i]);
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
}
