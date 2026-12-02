using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Pal.Core.Collections;

/// <summary>Deterministic bounded LRU cache supporting an explicit entry-count cap and an optional byte budget.
/// Used by native audio and cutscene manifests to bound transient resource residency while allowing
/// evicted items to be reloaded cleanly on demand.</summary>
public sealed class BoundedLruCache<TKey, TValue> where TKey : notnull
{
    private readonly record struct Entry(TKey Key, TValue Value, long ByteSize);

    private readonly Dictionary<TKey, LinkedListNode<Entry>> index = new();
    private readonly LinkedList<Entry> order = new(); // First = MRU, Last = LRU

    private int maxEntries;
    private long? maxBytes;

    public BoundedLruCache(int maxEntries, long? maxBytes = null)
    {
        if (maxEntries < 1)
            throw new ArgumentOutOfRangeException(nameof(maxEntries), "MaxEntries must be at least 1.");
        if (maxBytes.HasValue && maxBytes.Value < 1)
            throw new ArgumentOutOfRangeException(nameof(maxBytes), "MaxBytes must be at least 1.");

        this.maxEntries = maxEntries;
        this.maxBytes = maxBytes;
    }

    public int MaxEntries
    {
        get => maxEntries;
        set
        {
            if (value < 1)
                throw new ArgumentOutOfRangeException(nameof(value), "MaxEntries must be at least 1.");
            maxEntries = value;
            TrimToLimits();
        }
    }

    public long? MaxBytes
    {
        get => maxBytes;
        set
        {
            if (value.HasValue && value.Value < 1)
                throw new ArgumentOutOfRangeException(nameof(value), "MaxBytes must be at least 1.");
            maxBytes = value;
            TrimToLimits();
        }
    }

    public int Count => index.Count;
    public long TotalBytes { get; private set; }
    public int EvictionCount { get; private set; }

    public bool TryGet(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        if (index.TryGetValue(key, out var node))
        {
            if (!ReferenceEquals(node, order.First))
            {
                order.Remove(node);
                order.AddFirst(node);
            }

            value = node.Value.Value;
            return true;
        }

        value = default;
        return false;
    }

    public bool ContainsKey(TKey key) => index.ContainsKey(key);

    /// <summary>Inserts or updates <paramref name="key"/> as most-recently-used and evicts least-recently-used
    /// entries until both <see cref="MaxEntries"/> and <see cref="MaxBytes"/> are satisfied.
    /// Returns false without retaining the item if <paramref name="byteSize"/> alone exceeds <see cref="MaxBytes"/>.</summary>
    public bool Set(TKey key, TValue value, long byteSize = 0)
    {
        if (byteSize < 0)
            throw new ArgumentOutOfRangeException(nameof(byteSize), "ByteSize must be non-negative.");

        if (index.TryGetValue(key, out var existing))
        {
            TotalBytes -= existing.Value.ByteSize;
            order.Remove(existing);
            index.Remove(key);
        }

        if (maxBytes.HasValue && byteSize > maxBytes.Value)
            return false;

        var node = new LinkedListNode<Entry>(new Entry(key, value, byteSize));
        order.AddFirst(node);
        index[key] = node;
        TotalBytes += byteSize;

        TrimToLimits();
        return true;
    }

    public void Clear()
    {
        index.Clear();
        order.Clear();
        TotalBytes = 0;
    }

    private void TrimToLimits()
    {
        while (order.Last is not null &&
               (index.Count > maxEntries || (maxBytes.HasValue && TotalBytes > maxBytes.Value)))
        {
            var lru = order.Last;
            order.RemoveLast();
            index.Remove(lru.Value.Key);
            TotalBytes -= lru.Value.ByteSize;
            EvictionCount++;
        }
    }
}
