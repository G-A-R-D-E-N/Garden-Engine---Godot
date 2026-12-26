using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Simulation.Services;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class CombatRecordCacheTests
{
    [Fact]
    public void Session_value_cache_reuses_within_session_and_invalidates_on_session_change()
    {
        var cache = new SessionValueCache<double>();
        int reads = 0;

        Assert.True(cache.TryGetOrLoad(1, () => { reads++; return (true, 141.0); }, out var v1));
        Assert.Equal(141.0, v1);
        Assert.Equal(1, reads);

        Assert.True(cache.TryGetOrLoad(1, () => { reads++; return (true, 999.0); }, out var v2));
        Assert.Equal(141.0, v2);
        Assert.Equal(1, reads);

        Assert.True(cache.TryGetOrLoad(2, () => { reads++; return (true, 160.0); }, out var v3));
        Assert.Equal(160.0, v3);
        Assert.Equal(2, reads);
    }

    [Fact]
    public void Session_value_cache_does_not_poison_on_failed_read()
    {
        var cache = new SessionValueCache<double>();
        int reads = 0;

        Assert.False(cache.TryGetOrLoad(1, () => { reads++; return (false, 0.0); }, out _));
        Assert.Equal(1, reads);

        Assert.True(cache.TryGetOrLoad(1, () => { reads++; return (true, 141.0); }, out var value));
        Assert.Equal(141.0, value);
        Assert.Equal(2, reads);
    }

    [Fact]
    public void Session_keyed_cache_hits_case_insensitively_and_invalidates_on_session_change()
    {
        var cache = new SessionKeyedCache<float?>(maxEntries: 2);
        int reads = 0;

        Assert.True(cache.TryGetOrLoad(1, "0001F669:Fallout4.esm", () => { reads++; return (true, 0.4f); }, out var v1));
        Assert.Equal(0.4f, v1);
        Assert.True(cache.TryGetOrLoad(1, "0001f669:fallout4.esm", () => { reads++; return (true, 0.9f); }, out var v2));
        Assert.Equal(0.4f, v2);
        Assert.Equal(1, reads);

        Assert.False(cache.TryGetOrLoad(1, "00022222:Fallout4.esm", () => { reads++; return (false, null); }, out _));
        Assert.Equal(2, reads);
        Assert.True(cache.TryGetOrLoad(1, "00022222:Fallout4.esm", () => { reads++; return (true, null); }, out var vNull));
        Assert.Null(vNull);
        Assert.Equal(3, reads);

        Assert.True(cache.TryGetOrLoad(2, "0001F669:Fallout4.esm", () => { reads++; return (true, 0.8f); }, out var v3));
        Assert.Equal(0.8f, v3);
        Assert.Equal(4, reads);
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void Container_prompt_cache_hits_and_invalidates_on_lock_level_or_session()
    {
        var cache = new ContainerPromptCache();
        int reads = 0;
        var baseKey = new ContainerPromptKey(1, "000100:Fallout4.esm", "000200:Fallout4.esm", false, false, 5);

        Assert.True(cache.TryGetOrLoad(baseKey, () => { reads++; return (true, false); }, out var e1));
        Assert.False(e1);
        Assert.True(cache.TryGetOrLoad(baseKey with { RefKey = "000100:FALLOUT4.ESM", BaseKey = "000200:fallout4.esm" }, () => { reads++; return (true, true); }, out var e2));
        Assert.False(e2);
        Assert.Equal(1, reads);

        Assert.True(cache.TryGetOrLoad(baseKey with { Unlocked = true }, () => { reads++; return (true, false); }, out _));
        Assert.True(cache.TryGetOrLoad(baseKey with { Locked = true }, () => { reads++; return (true, true); }, out _));
        Assert.True(cache.TryGetOrLoad(baseKey with { PlayerLevel = 6 }, () => { reads++; return (true, false); }, out _));
        Assert.Equal(4, reads);

        Assert.True(cache.TryGetOrLoad(baseKey with { SessionId = 2 }, () => { reads++; return (true, true); }, out var e5));
        Assert.True(e5);
        Assert.Equal(5, reads);
        Assert.Equal(1, cache.Count);

        cache.Clear();
        Assert.Equal(0, cache.Count);
    }

    [Theory]
    [InlineData(5.0, 2.0, 7.0)]
    [InlineData(1.0, -4.0, 0.0)]
    [InlineData(double.NaN, 1.0, 0.0)]
    [InlineData(3.0, double.PositiveInfinity, 0.0)]
    public void Effective_luck_composes_live_base_with_buff_and_clamps(double baseLuck, double buff, double expected) =>
        Assert.Equal(expected, CriticalHitService.EffectiveLuck(baseLuck, buff));
}
