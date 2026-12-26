using System;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class MemoryBudgetTests
{
    [Fact]
    public void BoundedResourceCache_evicts_oldest_until_inside_byte_budget()
    {
        var cache = new BoundedResourceCache<string, byte[]>(8, maxBytes: 100, sizeOf: static v => v.Length);
        cache.Set("a", new byte[40]);
        cache.Set("b", new byte[40]);
        cache.Set("a", new byte[60]);
        Assert.Equal(2, cache.Count);
        cache.Set("c", new byte[30]);
        Assert.False(cache.TryGet("b", out _));
        Assert.True(cache.TryGet("a", out _));
        cache.Set("d", new byte[500]);
        Assert.Equal(1, cache.Count);
        cache.Remove("d");
        cache.Set("e", new byte[60]);
        cache.Set("f", new byte[40]);
        Assert.Equal(2, cache.Count);
        cache.Clear();
        cache.Set("g", new byte[60]);
        cache.Set("h", new byte[40]);
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public void BoundedLru_evicts_least_recently_used_until_inside_byte_budget()
    {
        var cache = new BoundedLru<string, byte[]>(8, maxBytes: 100, sizeOf: static v => v.Length);
        cache.Set("a", new byte[40]);
        cache.Set("b", new byte[40]);
        Assert.True(cache.TryGet("a", out _));
        cache.Set("c", new byte[40]);
        Assert.False(cache.TryGet("b", out _));
        Assert.Equal(2, cache.Count);
        cache.Set("a", new byte[60]);
        Assert.Equal(2, cache.Count);
        Assert.True(cache.TryAdd(0, "d", new byte[500]));
        Assert.Equal(1, cache.Count);
        cache.Clear();
        cache.Set("e", new byte[60]);
        cache.Set("f", new byte[40]);
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public void PixelChain_joins_levels_in_order_without_copying_a_single_level()
    {
        var top = new byte[] { 1, 2, 3, 4 };
        Assert.Same(top, PixelChain.Join([top]));
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, PixelChain.Join([top, [5]]));
    }
}
