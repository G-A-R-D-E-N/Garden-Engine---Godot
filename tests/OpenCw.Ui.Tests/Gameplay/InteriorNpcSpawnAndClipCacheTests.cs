using OpenCommonwealth.Core;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class InteriorNpcSpawnAndClipCacheTests
{
    [Theory]
    [InlineData(0, true, false)]
    [InlineData(1, true, false)]
    [InlineData(4, true, false)]
    [InlineData(5, true, true)]
    [InlineData(27, true, true)]
    [InlineData(27, false, false)]
    public void ShouldTimeSliceCell_only_slices_dense_cells_in_live_tree(int markers, bool liveTree, bool expected)
    {
        Assert.Equal(expected, InteriorNpcSpawnPolicy.ShouldTimeSliceCell(markers, liveTree));
    }

    [Fact]
    public void ShouldDeferInitialMarker_keeps_small_cells_synchronous()
    {
        Assert.False(InteriorNpcSpawnPolicy.ShouldDeferInitialMarker(4, true, false, 0, 0.0));
        Assert.False(InteriorNpcSpawnPolicy.ShouldDeferInitialMarker(4, true, false, 3, 25.0));
    }

    [Fact]
    public void ShouldDeferInitialMarker_defers_uncached_rigs_in_dense_interiors()
    {
        Assert.True(InteriorNpcSpawnPolicy.ShouldDeferInitialMarker(27, true, false, 0, 0.0));
        Assert.False(InteriorNpcSpawnPolicy.ShouldDeferInitialMarker(27, true, true, 0, 0.0));
        Assert.False(InteriorNpcSpawnPolicy.ShouldDeferInitialMarker(27, true, true, 1, 1.5));
        Assert.True(InteriorNpcSpawnPolicy.ShouldDeferInitialMarker(27, true, true, 2, 1.5));
        Assert.True(InteriorNpcSpawnPolicy.ShouldDeferInitialMarker(27, true, true, 1, 4.5));
    }

    [Fact]
    public void CanContinuePumpFrame_always_allows_first_spawn_and_caps_subsequent_spawns()
    {
        Assert.True(InteriorNpcSpawnPolicy.CanContinuePumpFrame(0, 99.0));
        Assert.True(InteriorNpcSpawnPolicy.CanContinuePumpFrame(1, 2.0));
        Assert.False(InteriorNpcSpawnPolicy.CanContinuePumpFrame(1, 4.0));
        Assert.False(InteriorNpcSpawnPolicy.CanContinuePumpFrame(2, 0.5));
    }

    [Fact]
    public void ShouldWaitForPreload_respects_in_progress_and_wait_cap()
    {
        Assert.True(InteriorNpcSpawnPolicy.ShouldWaitForPreload(true, 0));
        Assert.True(InteriorNpcSpawnPolicy.ShouldWaitForPreload(true, 179));
        Assert.False(InteriorNpcSpawnPolicy.ShouldWaitForPreload(true, 180));
        Assert.False(InteriorNpcSpawnPolicy.ShouldWaitForPreload(false, 0));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("meshes\\actors\\character\\idle.hkx", "meshes/actors/character/idle.hkx")]
    [InlineData("  meshes/actors/radroach/idle.hkx ", "meshes/actors/radroach/idle.hkx")]
    public void NpcClipCachePolicy_normalizes_clip_keys(string? input, string? expected)
    {
        Assert.Equal(expected, NpcClipCachePolicy.NormalizeKey(input));
    }

    [Theory]
    [InlineData("meshes/actors/character/animations/wpnreload.hkx", "meshes/actors/character/characterassets/skeleton.hkx", null)]
    [InlineData("meshes/actors/dlc03/character/animations/harpoongun/wpnreload.hkx", "Meshes\\Actors\\Character\\CharacterAssets\\Skeleton.hkx", null)]
    [InlineData("meshes/actors/character/animations/wpnreload.hkx", "meshes/actors/dlc05/mannequin/characterassets/skeleton.hkx", "meshes_actors_dlc05_mannequin_characterassets_skeleton")]
    public void NpcClipCachePolicy_tags_only_a_foreign_skeleton(string entry, string skeleton, string? expected)
    {
        Assert.Equal(expected, NpcClipCachePolicy.SkeletonTag(entry, skeleton));
    }

    [Fact]
    public void NpcClipCachePolicy_evicts_at_cap()
    {
        Assert.False(NpcClipCachePolicy.ShouldClearOnOverflow(0));
        Assert.False(NpcClipCachePolicy.ShouldClearOnOverflow(NpcClipCachePolicy.MaxCachedEntries - 1));
        Assert.True(NpcClipCachePolicy.ShouldClearOnOverflow(NpcClipCachePolicy.MaxCachedEntries));
    }

    [Fact]
    public void ColliderCachePolicy_reuses_only_when_cached_and_stamp_matches()
    {
        Assert.False(ColliderCachePolicy.CanReuse(false, 42L, 42L));
        Assert.True(ColliderCachePolicy.CanReuse(true, 42L, 42L));
        Assert.True(ColliderCachePolicy.CanReuse(true, -99L, -99L));
        Assert.False(ColliderCachePolicy.CanReuse(true, 42L, 43L));
    }

    [Fact]
    public void PlayerWeaponClipResolverNormalisesBackslashDirsAndResolvesAlternateAttackClips()
    {
        Assert.Equal(
            "user://cache/animations/2hr/",
            OpenCommonwealth.PlayerWeaponClipResolver.ResolveClipDir("user://cache\\animations\\h2h", "2hr"));

        string? resolved = OpenCommonwealth.PlayerWeaponClipResolver.ResolveFirstExisting(
            "user://cache/animations/h2h",
            OpenCommonwealth.PlayerWeaponClipResolver.WeaponFolders(8),
            OpenCommonwealth.PlayerWeaponClipResolver.ActionClipNames(OpenCommonwealth.PlayerWeaponAnimEvent.Fire, firstPerson: true, alternateAttack: true),
            p => p == "user://cache/animations/rifle/attackb.res");
        Assert.Equal("user://cache/animations/rifle/attackb.res", resolved);
    }

    [Fact]
    public void FirstPersonPistolPipBoyAndStimpakResolveVanillaFo4ClipNames()
    {
        const string fpBase = "res://cache/meshes/actors/character/_1stperson/animations/h2h/";
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "res://cache/meshes/actors/character/_1stperson/animations/pistol/wpnidleready.res",
            "res://cache/meshes/actors/character/_1stperson/animations/pistol/wpnidlesighted.res",
            "res://cache/meshes/actors/character/_1stperson/animations/pistol/wpnfiresingleready.res",
            "res://cache/meshes/actors/character/_1stperson/animations/pistol/wpnrunforwardready.res",
            "res://cache/meshes/actors/character/_1stperson/animations/pistol/wpnsprint.res",
            "res://cache/meshes/actors/character/_1stperson/animations/pistol/wpnjumpstartadd.res",
            "res://cache/meshes/actors/character/_1stperson/animations/pistol/wpnjumpfalladd.res",
            "res://cache/meshes/actors/character/_1stperson/animations/pistol/wpnjumplandadd.res",
            "res://cache/meshes/actors/character/_1stperson/animations/pipboy/pipboyup.res",
            "res://cache/meshes/actors/character/_1stperson/animations/pipboy/pipboydown.res",
            "res://cache/meshes/actors/character/_1stperson/animations/common/usestimpakonself.res",
            "res://cache/meshes/actors/character/_1stperson/animations/h2h/idle.res",
        };
        var pistol = OpenCommonwealth.PlayerWeaponClipResolver.WeaponFolders(7);
        Assert.Equal("res://cache/meshes/actors/character/_1stperson/animations/pistol/wpnidleready.res",
            OpenCommonwealth.PlayerWeaponClipResolver.ResolveFirstExisting(fpBase, pistol, OpenCommonwealth.PlayerWeaponClipResolver.LocomotionClipNames(OpenCommonwealth.PlayerLocomotionRole.Idle), existing.Contains));
        Assert.Equal("res://cache/meshes/actors/character/_1stperson/animations/pistol/wpnidlesighted.res",
            OpenCommonwealth.PlayerWeaponClipResolver.ResolveFirstExisting(fpBase, pistol, OpenCommonwealth.PlayerWeaponClipResolver.AimIdleClipNames(true), existing.Contains));
        Assert.Equal("res://cache/meshes/actors/character/_1stperson/animations/pistol/wpnfiresingleready.res",
            OpenCommonwealth.PlayerWeaponClipResolver.ResolveFirstExisting(fpBase, pistol, OpenCommonwealth.PlayerWeaponClipResolver.ActionClipNames(OpenCommonwealth.PlayerWeaponAnimEvent.Fire, firstPerson: true), existing.Contains));
        Assert.Equal("res://cache/meshes/actors/character/_1stperson/animations/pistol/wpnrunforwardready.res",
            OpenCommonwealth.PlayerWeaponClipResolver.ResolveFirstExisting(fpBase, pistol, OpenCommonwealth.PlayerWeaponClipResolver.LocomotionClipNames(OpenCommonwealth.PlayerLocomotionRole.Run), existing.Contains));
        Assert.Equal("res://cache/meshes/actors/character/_1stperson/animations/pistol/wpnsprint.res",
            OpenCommonwealth.PlayerWeaponClipResolver.ResolveFirstExisting(fpBase, pistol, OpenCommonwealth.PlayerWeaponClipResolver.LocomotionClipNames(OpenCommonwealth.PlayerLocomotionRole.Sprint), existing.Contains));
        Assert.Equal("res://cache/meshes/actors/character/_1stperson/animations/pipboy/pipboyup.res",
            OpenCommonwealth.PlayerWeaponClipResolver.ResolveFirstExisting(fpBase, OpenCommonwealth.PlayerWeaponClipResolver.PipBoyFolderCandidates(), OpenCommonwealth.PlayerWeaponClipResolver.ActionClipNames(OpenCommonwealth.PlayerWeaponAnimEvent.PipBoyRaise, firstPerson: true), existing.Contains));
        Assert.Equal("res://cache/meshes/actors/character/_1stperson/animations/pipboy/pipboydown.res",
            OpenCommonwealth.PlayerWeaponClipResolver.ResolveFirstExisting(fpBase, OpenCommonwealth.PlayerWeaponClipResolver.PipBoyFolderCandidates(), OpenCommonwealth.PlayerWeaponClipResolver.ActionClipNames(OpenCommonwealth.PlayerWeaponAnimEvent.PipBoyLower, firstPerson: true), existing.Contains));
        Assert.Equal("res://cache/meshes/actors/character/_1stperson/animations/common/usestimpakonself.res",
            OpenCommonwealth.PlayerWeaponClipResolver.ResolveFirstExisting(fpBase, OpenCommonwealth.PlayerWeaponClipResolver.CommonFolderCandidates(), OpenCommonwealth.PlayerWeaponClipResolver.ActionClipNames(OpenCommonwealth.PlayerWeaponAnimEvent.UseStimpak, firstPerson: true), existing.Contains));
    }

    [Fact]
    public void AnimObjectBoneResolverAndVisibilityStateTrackStimpakProp()
    {
        static Func<string, int> Bones(params string[] names) => name => Array.IndexOf(names, name);
        Assert.Equal("AnimObjectL1", OpenCommonwealth.AnimObjectBoneResolver.Resolve(Bones("AnimObjectA", "LArm_Hand", "AnimObjectL1"), 3, i => new[] { "AnimObjectA", "LArm_Hand", "AnimObjectL1" }[i]));
        Assert.Equal("animobjectl1", OpenCommonwealth.AnimObjectBoneResolver.Resolve(_ => -1, 2, i => new[] { "Root", "animobjectl1" }[i]));
        Assert.Null(OpenCommonwealth.AnimObjectBoneResolver.Resolve(Bones("Root", "Camera"), 2, i => new[] { "Root", "Camera" }[i]));

        var state = new OpenCommonwealth.AnimObjectVisibilityState();
        Assert.Equal((true, true), state.Show(OpenCommonwealth.AnimObjectBoneResolver.StimpakSkinnedModel));
        Assert.True(state.Visible);
        Assert.Equal((false, true), state.Show(OpenCommonwealth.AnimObjectBoneResolver.StimpakSkinnedModel));
        Assert.True(state.Hide());
        Assert.False(state.Visible);
        Assert.False(state.Hide());
        Assert.Equal((false, true), state.Show(OpenCommonwealth.AnimObjectBoneResolver.StimpakSkinnedModel));
        state.Reset();
        Assert.Null(state.ActiveModel);
        Assert.False(state.Visible);
    }

    [Fact]
    public void UpperBodyBoneMaskRulesDistinguishesUpperAndLowerBodyBones()
    {
        string[] bones = ["Root", "Pelvis", "LLeg_Thigh", "RLeg_Thigh", "Spine1", "Chest", "RArm_Hand", "LArm_Hand"];
        int[] parents = [-1, 0, 1, 1, 1, 4, 5, 5];
        var upper = OpenCommonwealth.UpperBodyBoneMaskRules.ResolveUpperBodyBones(bones, parents);
        Assert.Contains("Spine1", upper);
        Assert.Contains("Chest", upper);
        Assert.Contains("RArm_Hand", upper);
        Assert.Contains("LArm_Hand", upper);
        Assert.DoesNotContain("Root", upper);
        Assert.DoesNotContain("Pelvis", upper);
        Assert.DoesNotContain("LLeg_Thigh", upper);
    }

    [Fact]
    public void PlayerUpperBodyStateClampsRecoilAndResetClearsEveryBlend()
    {
        var state = new OpenCommonwealth.PlayerUpperBodyState();
        state.TriggerRecoil(2f);
        Assert.Equal(1f, state.RecoilAdd);
        state.Step(0.1f, 10f, new OpenCommonwealth.PlayerUpperBodyTargets(1f, 1f));
        Assert.True(state.AimBlend > 0f);
        Assert.True(state.PipBoyBlend > 0f);

        state.Reset();
        Assert.Equal(0f, state.AimBlend);
        Assert.Equal(0f, state.PipBoyBlend);
        Assert.Equal(0f, state.RecoilAdd);
    }
}

public class NpcPickBodyRulesTests
{
    [Fact]
    public void ComputeStandingCapsule_validates_height_bounds_and_clamps_radius()
    {
        var fallback = OpenCommonwealth.Services.Physics.NpcPickBodyRules.DefaultStandingCapsule();
        Assert.Equal(1.8f, fallback.Height, 4);
        Assert.Equal(0.35f, fallback.Radius, 4);
        Assert.Equal(0.9f, fallback.CenterY, 4);

        Assert.Equal(fallback, OpenCommonwealth.Services.Physics.NpcPickBodyRules.ComputeStandingCapsule(0.6f, 0.4f, 0.6f, 0f, 0.2f, 0f));
        Assert.Equal(fallback, OpenCommonwealth.Services.Physics.NpcPickBodyRules.ComputeStandingCapsule(0.6f, 4.5f, 0.6f, 0f, 2.25f, 0f));

        var narrow = OpenCommonwealth.Services.Physics.NpcPickBodyRules.ComputeStandingCapsule(0.2f, 1.7f, 0.1f, 0.1f, 0.85f, -0.1f);
        Assert.Equal(1.7f, narrow.Height, 4);
        Assert.Equal(0.2f, narrow.Radius, 4);

        var wide = OpenCommonwealth.Services.Physics.NpcPickBodyRules.ComputeStandingCapsule(1.5f, 2.0f, 0.8f, 0f, 1.0f, 0f);
        Assert.Equal(2.0f, wide.Height, 4);
        Assert.Equal(0.4f, wide.Radius, 4);
    }

    [Fact]
    public void ComputeCorpseBoxSize_and_SeedFor_produce_padded_extents_and_deterministic_stagger()
    {
        var tiny = OpenCommonwealth.Services.Physics.NpcPickBodyRules.ComputeCorpseBoxSize(-0.2f, 0f, 0.05f);
        Assert.Equal(0.3f, tiny.X, 4);
        Assert.Equal(0.3f, tiny.Y, 4);
        Assert.Equal(0.35f, tiny.Z, 4);

        ulong s1 = OpenCommonwealth.Services.Physics.NpcPickBodyRules.SeedFor("0001A4D7:Fallout4.esm");
        ulong s2 = OpenCommonwealth.Services.Physics.NpcPickBodyRules.SeedFor("0001A4D8:Fallout4.esm");
        Assert.Equal(s1, OpenCommonwealth.Services.Physics.NpcPickBodyRules.SeedFor("0001A4D7:Fallout4.esm"));
        Assert.NotEqual(s1, s2);
        Assert.Equal(s1 % 1000UL, OpenCommonwealth.Services.Physics.NpcPickBodyRules.StaggerMillis("0001A4D7:Fallout4.esm"));
    }
}
