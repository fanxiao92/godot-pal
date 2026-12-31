namespace Pal.Gameplay.Interaction;

internal readonly record struct InteractionDispatchItem(
    string TargetName,
    IInteractionEventHub Hub,
    Action Deliver)
{
    public bool HasSubscribers => Hub.HasSubscribers;
}

/// <summary>
/// Internal FIFO notification dispatch coordinator ensuring state transitions commit before
/// synchronous callbacks run, with deterministic wave-based reentrancy cycle protection and
/// deferred batching scopes for multi-step atomic cascades.
/// </summary>
internal sealed class InteractionDispatchCoordinator
{
    private const int DiagnosticCaptureTailRounds = 4;

    private readonly int _maxReentrancyRounds;
    private readonly Queue<InteractionDispatchItem> _queue = new();
    private bool _isDraining;
    private int _deferDepth;

    public InteractionDispatchCoordinator(int maxReentrancyRounds)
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

    public int MaxReentrancyRounds => _maxReentrancyRounds;

    public void BeginDeferral()
    {
        _deferDepth++;
    }

    public void EndDeferralAndDrain()
    {
        if (_deferDepth > 0)
        {
            _deferDepth--;
        }

        if (_deferDepth == 0)
        {
            DrainIfOuter();
        }
    }

    public void Enqueue(InteractionDispatchItem item)
    {
        _queue.Enqueue(item);
    }

    public void EnqueueAndDrain(InteractionDispatchItem item)
    {
        _queue.Enqueue(item);
        DrainIfOuter();
    }

    public void EnqueueAndDrain(List<InteractionDispatchItem> items)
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
        if (_isDraining || _deferDepth > 0 || _queue.Count == 0)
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
                if (!HasAnySubscribedItemInQueue())
                {
                    _queue.Clear();
                    break;
                }

                rounds++;
                if (rounds > _maxReentrancyRounds)
                {
                    recentTargets ??= new List<string>();
                    seenTargets ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    while (_queue.Count > 0)
                    {
                        var pending = _queue.Dequeue();
                        if (pending.HasSubscribers && seenTargets.Add(pending.TargetName))
                        {
                            recentTargets.Add(pending.TargetName);
                        }
                    }

                    throw new InteractionReentrancyLimitExceededException(_maxReentrancyRounds, recentTargets);
                }

                var waveCount = _queue.Count;
                for (var i = 0; i < waveCount; i++)
                {
                    var item = _queue.Dequeue();
                    if (!item.HasSubscribers)
                    {
                        continue;
                    }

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

    private bool HasAnySubscribedItemInQueue()
    {
        foreach (var item in _queue)
        {
            if (item.HasSubscribers)
            {
                return true;
            }
        }

        return false;
    }
}
