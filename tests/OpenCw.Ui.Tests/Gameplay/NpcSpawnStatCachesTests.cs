using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class NpcSpawnStatCachesTests
{
    [Fact]
    public void ResolveResistance_caches_valid_sanitizes_invalid_and_deduplicates_failure_logs()
    {
        var caches = new NpcSpawnStatCaches();
        var logs = new List<string>();
        int reads = 0;

        Assert.Equal(25f, caches.ResolveResistance("npc_a", () => { reads++; return 25f; }, logs.Add));
        Assert.Equal(25f, caches.ResolveResistance("NPC_A", () => { reads++; return 99f; }, logs.Add));
        Assert.Equal(1, reads);
        Assert.Empty(logs);

        Assert.Null(caches.ResolveResistance("npc_err", () => throw new InvalidOperationException("bad"), logs.Add));
        Assert.Null(caches.ResolveResistance("npc_err", () => throw new InvalidOperationException("bad"), logs.Add));
        Assert.Single(logs);
        Assert.Contains("resistance unread for npc_err", logs[0], StringComparison.Ordinal);

        Assert.Null(caches.ResolveResistance("npc_null", () => null, logs.Add));
        Assert.Null(caches.ResolveResistance("npc_null", () => null, logs.Add));
        Assert.Equal(2, logs.Count);
        Assert.Contains("resistance unproven for npc_null", logs[1], StringComparison.Ordinal);

        Assert.Equal(0f, caches.ResolveResistance("npc_neg", () => -5f, logs.Add));
        Assert.Equal(0f, caches.ResolveResistance("npc_neg", () => 50f, logs.Add));
        Assert.Equal(3, logs.Count);
        Assert.Contains("resistance invalid for npc_neg", logs[2], StringComparison.Ordinal);

        Assert.Equal(0f, caches.ResolveResistance("npc_nan", () => float.NaN, logs.Add));
        Assert.Equal(4, logs.Count);

        caches.Reset();
        Assert.Equal(12f, caches.ResolveResistance("npc_neg", () => 12f, logs.Add));
    }

    [Fact]
    public void DisplayName_session_invalidation_and_health_caching_work_deterministically()
    {
        var caches = new NpcSpawnStatCaches();
        int nameReads = 0;
        Assert.Null(caches.ResolveDisplayName("npc_1", sessionId: 1, () => { nameReads++; return null; }));
        Assert.Equal("Piper", caches.ResolveDisplayName("npc_1", sessionId: 1, () => { nameReads++; return "Piper"; }));
        Assert.Equal("Piper", caches.ResolveDisplayName("NPC_1", sessionId: 1, () => { nameReads++; return "Other"; }));
        Assert.Equal(2, nameReads);

        Assert.Equal("Nick", caches.ResolveDisplayName("npc_1", sessionId: 2, () => { nameReads++; return "Nick"; }));
        Assert.Equal(3, nameReads);

        int healthReads = 0;
        Assert.Null(caches.ResolveHealth("npc_1", () => { healthReads++; return null; }));
        Assert.Equal(120f, caches.ResolveHealth("npc_1", () => { healthReads++; return 120f; }));
        Assert.Equal(120f, caches.ResolveHealth("NPC_1", () => { healthReads++; return 200f; }));
        Assert.Equal(2, healthReads);

        caches.Reset();
        Assert.Equal(200f, caches.ResolveHealth("npc_1", () => 200f));
    }
}
