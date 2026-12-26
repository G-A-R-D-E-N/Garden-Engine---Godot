using OpenCommonwealth.Services.Interaction;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public class CellCacheAndEnableRegisterTests
{
    [Theory]
    [InlineData(10, 10, 3, 3, true, true)]
    [InlineData(10, 11, 3, 3, true, false)]
    [InlineData(10, 10, 3, 4, true, false)]
    [InlineData(10, 10, 3, 3, false, false)]
    public void CanReuseRegistration_requires_matching_children_version_and_links(
        int prevChildren, int curChildren, int prevVersion, int curVersion, bool linksSame, bool expected)
    {
        Assert.Equal(
            expected,
            CellRegistrationCachePolicy.CanReuseRegistration(prevChildren, curChildren, prevVersion, curVersion, linksSame));
    }

    [Theory]
    [InlineData(null, "C:/cache/npc12", true)]
    [InlineData("", "C:/cache/npc12", true)]
    [InlineData("C:/cache/npc12", "c:/CACHE/npc12", false)]
    [InlineData("C:/cache/npc12", "D:/other/npc12", true)]
    [InlineData("C:/cache/npc12", "", false)]
    public void ShouldScanLegacyDirectory_scans_once_per_directory_case_insensitively(
        string? cleanedDir, string currentDir, bool expected)
    {
        Assert.Equal(expected, CellRegistrationCachePolicy.ShouldScanLegacyDirectory(cleanedDir, currentDir));
    }

    [Theory]
    [InlineData(0, true, false)]
    [InlineData(1, true, true)]
    [InlineData(1, false, false)]
    [InlineData(16, false, false)]
    [InlineData(17, false, true)]
    public void DeferredSceneSave_writes_one_scene_while_paused_or_past_the_bound(int unsaved, bool paused, bool expected) =>
        Assert.Equal(expected, DeferredSceneSavePolicy.ShouldSaveOne(unsaved, paused));

    [Fact]
    public void DeferredSceneSave_skips_invalidated_scenes_and_drops_failed_saves()
    {
        var saved = new List<string>();
        var dropped = new List<string>();
        Func<string, bool> fails = p => { saved.Add(p); return false; };
        Func<string, bool> works = p => { saved.Add(p); return true; };

        Assert.False(DeferredSceneSavePolicy.SaveOne("stale", _ => false, works, dropped.Add));
        Assert.Empty(saved);
        Assert.Empty(dropped);

        Assert.False(DeferredSceneSavePolicy.SaveOne("full-disk", _ => true, fails, dropped.Add));
        Assert.Equal(new[] { "full-disk" }, saved);
        Assert.Equal(new[] { "full-disk" }, dropped);

        Assert.True(DeferredSceneSavePolicy.SaveOne("ok", _ => true, works, dropped.Add));
        Assert.Equal(new[] { "full-disk", "ok" }, saved);
        Assert.Equal(new[] { "full-disk" }, dropped);
    }

    [Fact]
    public void VerifiedScenePathCache_tracks_invalidates_by_path_or_filename_and_clears()
    {
        var cache = new VerifiedScenePathCache();
        const string shared = "user://garden/cache/npc12/000001F4_fallout4.esm_shared.tscn";
        const string seeded = "user://garden/cache/npc12/000001F4_fallout4.esm_0123456789ABCDEF.tscn";

        Assert.False(cache.Contains(shared));
        cache.MarkVerified(shared);
        cache.MarkVerified(seeded);
        Assert.Equal(2, cache.Count);
        Assert.True(cache.Contains(shared.ToUpperInvariant()));

        cache.InvalidateByFileName("000001F4_fallout4.esm_shared.tscn");
        Assert.False(cache.Contains(shared));
        Assert.True(cache.Contains(seeded));

        cache.Invalidate(seeded);
        Assert.False(cache.Contains(seeded));
        Assert.Equal(0, cache.Count);

        cache.MarkVerified(shared);
        cache.Clear();
        Assert.Equal(0, cache.Count);
        Assert.False(cache.Contains(shared));
    }
}

public class ActorEnableOverrideStoreTests
{
    [Fact]
    public void Set_Clear_and_Version_track_changes_without_spurious_bumps()
    {
        var store = new ActorEnableOverrideStore();
        Assert.False(store.Any);
        int v0 = store.Version;

        store.Set("000001F4:Fallout4.esm", false);
        Assert.True(store.Any);
        Assert.Equal(v0 + 1, store.Version);
        Assert.Equal(false, store.StateOf("000001F4:Fallout4.esm", "1f4:Fallout4.esm"));

        store.Set("000001F4:Fallout4.esm", false);
        Assert.Equal(v0 + 1, store.Version);

        store.Set("000001F4:Fallout4.esm", true);
        Assert.Equal(v0 + 2, store.Version);

        Assert.True(store.Clear("000001F4:Fallout4.esm", "1f4:Fallout4.esm"));
        Assert.False(store.Any);
        Assert.Equal(v0 + 3, store.Version);
        Assert.False(store.Clear("000001F4:Fallout4.esm", "1f4:Fallout4.esm"));
        Assert.Equal(v0 + 3, store.Version);
    }

    [Fact]
    public void StateOf_and_Clear_support_raw_key_fallback_and_clear_both_keys()
    {
        var store = new ActorEnableOverrideStore();
        int v0 = store.Version;

        store.Set("1f4:Fallout4.esm", false);
        Assert.Equal(v0 + 1, store.Version);
        Assert.Equal(false, store.StateOf("000001F4:Fallout4.esm", "1f4:Fallout4.esm"));

        Assert.True(store.Clear("000001F4:Fallout4.esm", "1f4:Fallout4.esm"));
        Assert.False(store.Any);
        Assert.Null(store.StateOf("000001F4:Fallout4.esm", "1f4:Fallout4.esm"));
        Assert.Equal(v0 + 2, store.Version);

        store.Set("000001F4:Fallout4.esm", true);
        store.Set("1f4:Fallout4.esm", false);
        Assert.Equal(2, store.Count);
        Assert.Equal(true, store.StateOf("000001F4:Fallout4.esm", "1f4:Fallout4.esm"));

        Assert.True(store.Clear("000001F4:Fallout4.esm", "1f4:Fallout4.esm"));
        Assert.False(store.Any);
        Assert.Equal(0, store.Count);
        Assert.Null(store.StateOf("000001F4:Fallout4.esm", "1f4:Fallout4.esm"));
    }

    [Fact]
    public void Serialize_Parse_and_Apply_roundtrip_sorted_and_reject_malformed_payloads()
    {
        var store = new ActorEnableOverrideStore();
        Assert.Empty(store.SerializeSections());

        store.Set("00000200:Fallout4.esm", true);
        store.Set("00000100:Fallout4.esm", false);
        var sections = store.SerializeSections();
        Assert.True(sections.ContainsKey(ActorEnableOverrideStore.SectionName));

        var target = new ActorEnableOverrideStore();
        target.ApplySections(sections);
        Assert.Equal(2, target.Count);
        Assert.Equal(false, target.StateOf("00000100:Fallout4.esm", "00000100:Fallout4.esm"));
        Assert.Equal(true, target.StateOf("00000200:Fallout4.esm", "00000200:Fallout4.esm"));

        var bad = new System.Collections.Generic.Dictionary<string, byte[]>
        {
            [ActorEnableOverrideStore.SectionName] = System.Text.Encoding.UTF8.GetBytes("{\"not\":\"a list\"}"),
        };
        Assert.Throws<System.FormatException>(() => target.ApplySections(bad));
        Assert.Equal(2, target.Count);
    }
}
