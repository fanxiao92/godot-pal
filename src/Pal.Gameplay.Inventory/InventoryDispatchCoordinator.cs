namespace Pal.Gameplay.Inventory;

internal readonly record struct InventoryDispatchItem(string TargetName, Action Deliver);

/// <summary>
/// Call-frame scoped deterministic FIFO notification dispatcher shared across single-container and
/// cross-container re-entrant callbacks. Always cleans up its thread-local dispatch session in a
/// top-level <c>finally</c> block so zero mutable global state persists between operations or tests.
/// </summary>
internal static class InventoryDispatchCoordinator
{
    private const int DiagnosticCaptureTailRounds = 4;

    [ThreadStatic]
    private static DispatchSession? t_activeSession;

    internal static void EnqueueAndDrain(
        int maxReentrancyRounds,
        InventoryDispatchItem first,
        InventoryDispatchItem? second = null)
    {
        var active = t_activeSession;
        if (active is not null)
        {
            active.Enqueue(first);
            if (second.HasValue)
            {
                active.Enqueue(second.Value);
            }

            return;
        }

        var session = new DispatchSession(maxReentrancyRounds);
        session.Enqueue(first);
        if (second.HasValue)
        {
            session.Enqueue(second.Value);
        }

        RunTopLevelSession(session);
    }

    private static void RunTopLevelSession(DispatchSession session)
    {
        t_activeSession = session;
        try
        {
            session.Drain();
        }
        finally
        {
            session.Clear();
            t_activeSession = null;
        }
    }

    private sealed class DispatchSession
    {
        private readonly int _maxReentrancyRounds;
        private readonly Queue<InventoryDispatchItem> _queue = new();

        public DispatchSession(int maxReentrancyRounds)
        {
            _maxReentrancyRounds = maxReentrancyRounds;
        }

        public void Enqueue(InventoryDispatchItem item) => _queue.Enqueue(item);

        public void Clear() => _queue.Clear();

        public void Drain()
        {
            int rounds = 0;
            int captureStartRound = Math.Max(1, _maxReentrancyRounds - DiagnosticCaptureTailRounds + 1);
            List<string>? recentTargets = null;
            HashSet<string>? seenTargets = null;

            while (_queue.Count > 0)
            {
                rounds++;
                if (rounds > _maxReentrancyRounds)
                {
                    while (_queue.Count > 0)
                    {
                        RecordTarget(_queue.Dequeue().TargetName, ref recentTargets, ref seenTargets);
                    }

                    throw new InventoryReentrancyLimitExceededException(
                        _maxReentrancyRounds,
                        recentTargets ?? []);
                }

                int waveCount = _queue.Count;
                for (int i = 0; i < waveCount; i++)
                {
                    var item = _queue.Dequeue();
                    if (rounds >= captureStartRound)
                    {
                        RecordTarget(item.TargetName, ref recentTargets, ref seenTargets);
                    }

                    item.Deliver();
                }
            }
        }

        private static void RecordTarget(
            string targetName,
            ref List<string>? recentTargets,
            ref HashSet<string>? seenTargets)
        {
            recentTargets ??= new List<string>();
            seenTargets ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (seenTargets.Add(targetName))
            {
                recentTargets.Add(targetName);
            }
        }
    }
}
