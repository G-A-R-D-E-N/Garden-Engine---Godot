using System;
using OpenCommonwealth.Core;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class CellUnloadMemoryTests
{
    [Fact]
    public void BoundedResourceCache_enforces_fifo_cap_and_tracks_evictions()
    {
        var cache = new BoundedResourceCache<string, string?>(maxEntries: 3, StringComparer.OrdinalIgnoreCase);
        cache.Set("a", "tex_a");
        cache.Set("b", "tex_b");
        cache.Set("c", "tex_c");
        Assert.Equal(3, cache.Count);
        Assert.Equal(0, cache.EvictionCount);

        cache.Set("d", "tex_d");
        Assert.Equal(3, cache.Count);
        Assert.Equal(1, cache.EvictionCount);
        Assert.False(cache.TryGet("a", out _));
        Assert.True(cache.TryGet("B", out var b));
        Assert.Equal("tex_b", b);
        Assert.True(cache.TryGet("d", out var d));
        Assert.Equal("tex_d", d);
    }

    [Fact]
    public void BoundedResourceCache_refreshing_existing_key_does_not_get_prematurely_evicted()
    {
        var cache = new BoundedResourceCache<string, string?>(maxEntries: 2, StringComparer.OrdinalIgnoreCase);
        cache.Set("first", "v1");
        cache.Set("second", "v1");
        cache.Set("first", "v2");
        cache.Set("third", "v1");

        Assert.Equal(2, cache.Count);
        Assert.Equal(1, cache.EvictionCount);
        Assert.False(cache.TryGet("second", out _));
        Assert.True(cache.TryGet("first", out var first));
        Assert.Equal("v2", first);
        Assert.True(cache.TryGet("third", out var third));
        Assert.Equal("v1", third);
    }

    [Fact]
    public void BoundedResourceCache_preserves_cached_null_values_and_supports_remove_and_clear()
    {
        var cache = new BoundedResourceCache<string, string?>(maxEntries: 4, StringComparer.OrdinalIgnoreCase);
        Assert.Null(cache.Set("missing_tex", null));
        Assert.True(cache.TryGet("MISSING_TEX", out var cached));
        Assert.Null(cached);

        Assert.True(cache.Remove("missing_tex"));
        Assert.False(cache.TryGet("missing_tex", out _));

        cache.Set("x", "1");
        cache.Set("y", "2");
        cache.Clear();
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void BoundedResourceCache_clamps_non_positive_capacity_to_one()
    {
        var cache = new BoundedResourceCache<string, int>(maxEntries: 0);
        Assert.Equal(1, cache.MaxEntries);
        cache.Set("a", 1);
        cache.Set("b", 2);
        Assert.Equal(1, cache.Count);
        Assert.False(cache.TryGet("a", out _));
        Assert.True(cache.TryGet("b", out int val));
        Assert.Equal(2, val);
    }

    [Fact]
    public void BoundedResourceCache_compacts_order_queue_on_repeated_updates_and_removes()
    {
        var cache = new BoundedResourceCache<string, string?>(maxEntries: 3, StringComparer.OrdinalIgnoreCase);
        cache.Set("keep", "v0");
        for (int i = 0; i < 40; i++)
        {
            cache.Set("hot", $"v{i}");
            cache.Set("temp", $"t{i}");
            cache.Remove("temp");
        }

        Assert.Equal(2, cache.Count);
        Assert.True(cache.OrderCount <= cache.MaxEntries * 2);
        Assert.Equal(0, cache.EvictionCount);

        cache.Set("third", "v3");
        cache.Set("fourth", "v4");
        Assert.Equal(3, cache.Count);
        Assert.False(cache.TryGet("keep", out _));
        Assert.True(cache.TryGet("hot", out var hot));
        Assert.Equal("v39", hot);
    }

    [Fact]
    public void BoundedResourceCache_drain_and_clear_returns_live_values_and_resets_state()
    {
        var cache = new BoundedResourceCache<string, string?>(maxEntries: 3, StringComparer.OrdinalIgnoreCase);
        cache.Set("a", "img_a");
        cache.Set("b", "img_b");
        cache.Set("c", "img_c");
        cache.Set("d", "img_d");

        var drained = cache.DrainAndClear();
        Assert.Equal(3, drained.Count);
        Assert.Contains("img_b", drained);
        Assert.Contains("img_c", drained);
        Assert.Contains("img_d", drained);
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.OrderCount);
        Assert.Equal(1, cache.EvictionCount);
        Assert.False(cache.TryGet("b", out _));

        Assert.Empty(cache.DrainAndClear());

        cache.Set("e", "img_e");
        Assert.Equal(1, cache.Count);
        Assert.True(cache.TryGet("E", out var e));
        Assert.Equal("img_e", e);
    }

    [Fact]
    public void CellResourceCacheLimits_are_positive_and_bounded()
    {
        Assert.True(CellResourceCacheLimits.MaxNifSkinTextures > 0);
        Assert.True(CellResourceCacheLimits.MaxNifSkinTextureStamps >= CellResourceCacheLimits.MaxNifSkinTextures);
        Assert.True(CellResourceCacheLimits.MaxGroundTextures > 0);
        Assert.True(CellResourceCacheLimits.MaxRawAppearanceImages > 0);
    }
}

public sealed class PlayerActionStateRulesTests
{
    [Fact]
    public void IsDirty_and_ResolveRestored_clamp_ap_and_recovery_delay_exactly()
    {
        Assert.False(OpenCommonwealth.Services.Combat.PlayerActionStateRules.IsDirty(100f, 100f, 0f, false));
        Assert.True(OpenCommonwealth.Services.Combat.PlayerActionStateRules.IsDirty(99f, 100f, 0f, false));
        Assert.True(OpenCommonwealth.Services.Combat.PlayerActionStateRules.IsDirty(100f, 100f, 0.2f, false));
        Assert.True(OpenCommonwealth.Services.Combat.PlayerActionStateRules.IsDirty(100f, 100f, 0f, true));

        var fresh = OpenCommonwealth.Services.Combat.PlayerActionStateRules.ResolveRestored(null, 85f, 1.5f);
        Assert.Equal(85f, fresh.ActionPoints);
        Assert.Equal(0f, fresh.RecoveryDelay);
        Assert.False(fresh.Exhausted);

        var clamped = OpenCommonwealth.Services.Combat.PlayerActionStateRules.ResolveRestored(
            new OpenCommonwealth.Services.Combat.ControllerActionSnapshot(150f, 5.0f, true),
            85f,
            1.5f);
        Assert.Equal(85f, clamped.ActionPoints);
        Assert.Equal(1.5f, clamped.RecoveryDelay);
        Assert.True(clamped.Exhausted);
    }

    [Fact]
    public void PlayerActionPendingState_stages_consumes_and_clears_pending_snapshots()
    {
        var pending = new OpenCommonwealth.Services.Combat.PlayerActionPendingState();
        Assert.False(pending.TryConsumePending(out _));
        Assert.False(pending.PendingDirty);

        var snap = new OpenCommonwealth.Services.Combat.ControllerActionSnapshot(40f, 0.5f, false);
        pending.StageFromRemovedOwner(snap, dirty: false);
        Assert.False(pending.PendingDirty);
        Assert.Null(pending.PendingSnapshot);
        Assert.True(pending.TryConsumePending(out var consumedNull));
        Assert.Null(consumedNull);

        pending.StageFromRemovedOwner(snap, dirty: true);
        Assert.True(pending.PendingDirty);
        Assert.Equal(snap, pending.PendingSnapshot);
        Assert.True(pending.TryConsumePending(out var consumedRemovedDirty));
        Assert.Equal(snap, consumedRemovedDirty);
        Assert.False(pending.PendingDirty);
        Assert.Null(pending.PendingSnapshot);

        pending.StagePending(snap);
        Assert.True(pending.PendingDirty);
        Assert.Equal(snap, pending.PendingSnapshot);
        Assert.True(pending.TryConsumePending(out var consumed));
        Assert.Equal(snap, consumed);
        Assert.False(pending.TryConsumePending(out _));
    }
}
