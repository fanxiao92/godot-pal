using System;
using Pal.Core.Collections;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class BoundedLruCacheTests
{
    [Fact]
    public void Count_limit_evicts_least_recently_used_and_tryget_promotes_to_mru()
    {
        var cache = new BoundedLruCache<int, string>(maxEntries: 3);

        Assert.True(cache.Set(1, "one"));
        Assert.True(cache.Set(2, "two"));
        Assert.True(cache.Set(3, "three"));
        Assert.Equal(3, cache.Count);
        Assert.Equal(0, cache.EvictionCount);

        // Promote key 1 to MRU; key 2 becomes LRU.
        Assert.True(cache.TryGet(1, out string? v1));
        Assert.Equal("one", v1);

        // Inserting key 4 must evict key 2, keeping {4, 1, 3}.
        Assert.True(cache.Set(4, "four"));
        Assert.Equal(3, cache.Count);
        Assert.Equal(1, cache.EvictionCount);
        Assert.False(cache.ContainsKey(2));
        Assert.True(cache.ContainsKey(1));
        Assert.True(cache.ContainsKey(3));
        Assert.True(cache.ContainsKey(4));

        // Reinserting previously evicted key 2 evicts key 3 (current LRU).
        Assert.True(cache.Set(2, "two-reloaded"));
        Assert.Equal(3, cache.Count);
        Assert.Equal(2, cache.EvictionCount);
        Assert.False(cache.ContainsKey(3));
        Assert.True(cache.TryGet(2, out string? v2));
        Assert.Equal("two-reloaded", v2);
    }

    [Fact]
    public void Byte_budget_evicts_lru_entries_and_rejects_oversized_single_entry()
    {
        var cache = new BoundedLruCache<int, string>(maxEntries: 16, maxBytes: 5000);

        Assert.True(cache.Set(1, "a", byteSize: 2000));
        Assert.True(cache.Set(2, "b", byteSize: 2000));
        Assert.Equal(2, cache.Count);
        Assert.Equal(4000, cache.TotalBytes);
        Assert.Equal(0, cache.EvictionCount);

        // Touch key 1 so key 2 is LRU.
        Assert.True(cache.TryGet(1, out _));

        // Inserting 2000 bytes exceeds 5000 -> evicts key 2 (LRU).
        Assert.True(cache.Set(3, "c", byteSize: 2000));
        Assert.Equal(2, cache.Count);
        Assert.Equal(4000, cache.TotalBytes);
        Assert.Equal(1, cache.EvictionCount);
        Assert.False(cache.ContainsKey(2));
        Assert.True(cache.ContainsKey(1));
        Assert.True(cache.ContainsKey(3));

        // Oversized single entry (> MaxBytes) is not retained and does not corrupt existing totals.
        Assert.False(cache.Set(99, "huge", byteSize: 6000));
        Assert.False(cache.ContainsKey(99));
        Assert.Equal(2, cache.Count);
        Assert.Equal(4000, cache.TotalBytes);
    }

    [Fact]
    public void Lowering_limits_and_clearing_trim_and_reset_residency()
    {
        var cache = new BoundedLruCache<int, string>(maxEntries: 5, maxBytes: 10000);
        for (int i = 1; i <= 5; i++)
            cache.Set(i, $"v{i}", byteSize: 1000);

        Assert.Equal(5, cache.Count);
        Assert.Equal(5000, cache.TotalBytes);

        // Lower entry limit -> immediately trims oldest 2 entries (keys 1, 2).
        cache.MaxEntries = 3;
        Assert.Equal(3, cache.Count);
        Assert.Equal(3000, cache.TotalBytes);
        Assert.Equal(2, cache.EvictionCount);
        Assert.False(cache.ContainsKey(1));
        Assert.False(cache.ContainsKey(2));

        // Lower byte limit -> immediately trims key 3.
        cache.MaxBytes = 2500;
        Assert.Equal(2, cache.Count);
        Assert.Equal(2000, cache.TotalBytes);
        Assert.Equal(3, cache.EvictionCount);
        Assert.False(cache.ContainsKey(3));

        cache.Clear();
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.TotalBytes);
        Assert.Equal(3, cache.EvictionCount);
    }

    [Fact]
    public void Invalid_limits_and_negative_byte_size_throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BoundedLruCache<int, int>(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BoundedLruCache<int, int>(1, maxBytes: 0));

        var cache = new BoundedLruCache<int, int>(2, maxBytes: 100);
        Assert.Throws<ArgumentOutOfRangeException>(() => cache.MaxEntries = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => cache.MaxBytes = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => cache.Set(1, 1, byteSize: -1));
    }
}
