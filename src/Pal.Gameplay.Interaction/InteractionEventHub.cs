namespace Pal.Gameplay.Interaction;

internal interface IInteractionEventHub
{
    bool HasSubscribers { get; }
}

/// <summary>
/// Internal synchronous event subscription hub with copy-on-mutate delivery snapshots and
/// idempotent <see cref="IDisposable"/> subscription handles.
/// </summary>
internal sealed class InteractionEventHub<TEvent> : IInteractionEventHub
{
    private readonly List<SubscriberEntry> _subscribers = [];
    private Action<TEvent>[] _snapshot = [];
    private bool _snapshotDirty;
    private ulong _nextSubscriptionId;

    public bool HasSubscribers => _subscribers.Count > 0;

    public void Add(Action<TEvent>? handler)
    {
        if (handler is null)
        {
            return;
        }

        _nextSubscriptionId++;
        _subscribers.Add(new SubscriberEntry(_nextSubscriptionId, handler));
        _snapshotDirty = true;
    }

    public void Remove(Action<TEvent>? handler)
    {
        if (handler is null)
        {
            return;
        }

        for (var i = _subscribers.Count - 1; i >= 0; i--)
        {
            if (_subscribers[i].Handler == handler)
            {
                _subscribers.RemoveAt(i);
                _snapshotDirty = true;
                break;
            }
        }
    }

    public IDisposable Subscribe(Action<TEvent> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        _nextSubscriptionId++;
        var id = _nextSubscriptionId;
        _subscribers.Add(new SubscriberEntry(id, handler));
        _snapshotDirty = true;
        return new SubscriptionScope(this, id);
    }

    public void Publish(TEvent changedEvent)
    {
        if (_snapshotDirty)
        {
            if (_subscribers.Count == 0)
            {
                _snapshot = [];
            }
            else
            {
                var copy = new Action<TEvent>[_subscribers.Count];
                for (var i = 0; i < _subscribers.Count; i++)
                {
                    copy[i] = _subscribers[i].Handler;
                }

                _snapshot = copy;
            }

            _snapshotDirty = false;
        }

        var handlers = _snapshot;
        for (var i = 0; i < handlers.Length; i++)
        {
            handlers[i](changedEvent);
        }
    }

    private void UnsubscribeById(ulong subscriptionId)
    {
        for (var i = 0; i < _subscribers.Count; i++)
        {
            if (_subscribers[i].Id == subscriptionId)
            {
                _subscribers.RemoveAt(i);
                _snapshotDirty = true;
                break;
            }
        }
    }

    private readonly record struct SubscriberEntry(ulong Id, Action<TEvent> Handler);

    private sealed class SubscriptionScope : IDisposable
    {
        private InteractionEventHub<TEvent>? _owner;
        private readonly ulong _subscriptionId;

        public SubscriptionScope(InteractionEventHub<TEvent> owner, ulong subscriptionId)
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