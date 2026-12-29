namespace Pal.Gameplay.Inventory;

/// <summary>
/// Internal synchronous event subscription hub with copy-on-mutate delivery snapshots and
/// idempotent <see cref="IDisposable"/> subscription handles.
/// </summary>
internal sealed class InventoryEventHub
{
    private readonly List<SubscriberEntry> _subscribers = [];
    private Action<InventoryChangedEvent>[] _snapshot = [];
    private bool _snapshotDirty;
    private ulong _nextSubscriptionId;

    public bool HasSubscribers => _subscribers.Count > 0;

    public IDisposable Subscribe(Action<InventoryChangedEvent> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        _nextSubscriptionId++;
        ulong id = _nextSubscriptionId;
        _subscribers.Add(new SubscriberEntry(id, handler));
        _snapshotDirty = true;
        return new SubscriptionScope(this, id);
    }

    public void Publish(InventoryChangedEvent changedEvent)
    {
        if (_snapshotDirty)
        {
            if (_subscribers.Count == 0)
            {
                _snapshot = [];
            }
            else
            {
                var copy = new Action<InventoryChangedEvent>[_subscribers.Count];
                for (int i = 0; i < _subscribers.Count; i++)
                {
                    copy[i] = _subscribers[i].Handler;
                }

                _snapshot = copy;
            }

            _snapshotDirty = false;
        }

        var handlers = _snapshot;
        for (int i = 0; i < handlers.Length; i++)
        {
            handlers[i](changedEvent);
        }
    }

    private void UnsubscribeById(ulong subscriptionId)
    {
        for (int i = 0; i < _subscribers.Count; i++)
        {
            if (_subscribers[i].Id == subscriptionId)
            {
                _subscribers.RemoveAt(i);
                _snapshotDirty = true;
                break;
            }
        }
    }

    private readonly record struct SubscriberEntry(ulong Id, Action<InventoryChangedEvent> Handler);

    private sealed class SubscriptionScope : IDisposable
    {
        private InventoryEventHub? _owner;
        private readonly ulong _subscriptionId;

        public SubscriptionScope(InventoryEventHub owner, ulong subscriptionId)
        {
            _owner = owner;
            _subscriptionId = subscriptionId;
        }

        public void Dispose()
        {
            var owner = _owner;
            if (owner is null)
            {
                return;
            }

            _owner = null;
            owner.UnsubscribeById(_subscriptionId);
        }
    }
}