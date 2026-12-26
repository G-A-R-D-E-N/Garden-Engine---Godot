using System;
using OpenCommonwealth;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;
using Xunit;

namespace OpenCw.Ui.Tests.Menus;

public sealed class WorkbenchHudAnimCacheAndBooksTests
{
    [Fact]
    public void HudState_guards_infinite_tick_delta()
    {
        var hud = new HudState();
        hud.FlashDamage(0.5);
        hud.Tick(double.PositiveInfinity);
        Assert.True(hud.DamageFlashAlpha > 0);
    }

    [Fact]
    public void PlayerClipSessionCache_bounds_order_queue_and_BookReadLedger_rejects_blank_key()
    {
        var cache = new PlayerClipSessionCache<string>(maxClips: 4, maxResolvedPaths: 4);
        for (int i = 0; i < 100; i++)
        {
            cache.StoreClip("walk.hkx", $"clip_{i}");
            cache.StoreResolvedPath("walk", $"meshes/walk_{i}.hkx");
        }
        Assert.True(cache.TryGetClip("walk.hkx", out var latest));
        Assert.Equal("clip_99", latest);
        Assert.Equal(1, cache.ClipOrderCount);
        Assert.Equal(1, cache.ResolvedOrderCount);
        cache.InvalidatePath("walk", "walk.hkx");
        Assert.Equal(0, cache.ClipOrderCount);
        Assert.Equal(0, cache.ResolvedOrderCount);

        var ledger = new BookReadLedger();
        var blank = new BookRecord("   ", "Blank", "Text", 0, BookTeachKind.Perk, "perk1");
        Assert.False(ledger.TryGrant(blank, out _));
        Assert.Empty(ledger.Sections());
    }
}
