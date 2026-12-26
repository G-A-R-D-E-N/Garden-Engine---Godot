using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class ExplosionArtLookupTests
{
    [Fact]
    public void ArtComesFromTheExplosionRecordsModel()
    {
        const string nuke = "121A68:Fallout4.esm";
        const string silent = "000001:Fallout4.esm";
        const string rock = "000002:Fallout4.esm";
        var reader = new FakeRecordReader();
        reader.Add(nuke, "EXPL").Scalars["EXPL\\Model"] = @"Effects\CG_Nuke.nif";
        reader.Add(silent, "EXPL").Scalars["EXPL\\Model"] = "";
        reader.Add(rock, "STAT").Scalars["EXPL\\Model"] = @"Rocks\Rock.nif";

        Assert.Equal(@"Effects\CG_Nuke.nif", ExplosionRecords.Model(reader, nuke));
        Assert.Null(ExplosionRecords.Model(reader, silent));
        Assert.Null(ExplosionRecords.Model(reader, rock));
        Assert.Null(ExplosionRecords.Model(reader, "000003:Fallout4.esm"));
    }

    [Fact]
    public void AnUnloadedSpotCountsOnlyInThePlayersOwnSpace()
    {
        const string prewar = "000A7FF4:Fallout4.esm";
        const string vault = "00012345:Fallout4.esm";
        var outdoors = new PlacementLocation(0, 0, 0, 0, "000ADF78:Fallout4.esm", false, "A7FF4:fallout4.esm");
        var indoors = new PlacementLocation(0, 0, 0, 0, vault, true, null);

        Assert.True(PlayTravelRouter.SharesPlayerSpace(null, prewar, outdoors));
        Assert.False(PlayTravelRouter.SharesPlayerSpace(null, "0000003C:Fallout4.esm", outdoors));
        Assert.False(PlayTravelRouter.SharesPlayerSpace(null, null, outdoors));
        Assert.False(PlayTravelRouter.SharesPlayerSpace(vault, prewar, outdoors));
        Assert.True(PlayTravelRouter.SharesPlayerSpace(vault, null, indoors));
        Assert.False(PlayTravelRouter.SharesPlayerSpace(null, prewar, indoors));
        Assert.False(PlayTravelRouter.SharesPlayerSpace(null, prewar, outdoors with { IsInterior = null }));
    }
}

public sealed class ExplosionArtRulesTests
{
    [Fact]
    public void TryResolveArchive_normalizes_slashes_prefers_meshes_prefix_and_falls_back_to_direct()
    {
        var files = new System.Collections.Generic.Dictionary<string, byte[]>(System.StringComparer.OrdinalIgnoreCase)
        {
            [@"meshes\Effects\CG_Nuke.nif"] = [1, 2],
            [@"Effects\DirectOnly.nif"] = [3, 4],
        };

        Assert.True(OpenCommonwealth.Services.Hkx.ExplosionArtRules.TryResolveArchive(
            "/Effects/CG_Nuke.nif",
            files.ContainsKey,
            path => files.TryGetValue(path, out var data) ? data : null,
            out string prefixedPath,
            out byte[] prefixedData));
        Assert.Equal(@"meshes\Effects\CG_Nuke.nif", prefixedPath);
        Assert.Equal(new byte[] { 1, 2 }, prefixedData);

        Assert.True(OpenCommonwealth.Services.Hkx.ExplosionArtRules.TryResolveArchive(
            "Effects/DirectOnly.nif",
            files.ContainsKey,
            path => files.TryGetValue(path, out var data) ? data : null,
            out string directPath,
            out byte[] directData));
        Assert.Equal(@"Effects\DirectOnly.nif", directPath);
        Assert.Equal(new byte[] { 3, 4 }, directData);

        Assert.False(OpenCommonwealth.Services.Hkx.ExplosionArtRules.TryResolveArchive<byte[]>(
            "",
            files.ContainsKey,
            path => files.TryGetValue(path, out var data) ? data : null,
            out _,
            out _));
        Assert.False(OpenCommonwealth.Services.Hkx.ExplosionArtRules.TryResolveArchive<byte[]>(
            null,
            files.ContainsKey,
            path => files.TryGetValue(path, out var data) ? data : null,
            out _,
            out _));
    }

    [Fact]
    public void Playback_tracks_pose_cadence_duration_expiry_and_null_or_changed_cell_transitions()
    {
        var playback = new OpenCommonwealth.Services.Hkx.ExplosionArtPlayback();
        playback.Configure(0.5f, 2.5f);
        playback.StartCell = null;

        Assert.Equal(OpenCommonwealth.Services.Hkx.ExplosionArtTickAction.None, playback.Step(0.03, null));
        Assert.Equal(OpenCommonwealth.Services.Hkx.ExplosionArtTickAction.UpdatePose, playback.Step(0.05, null));
        Assert.Equal(OpenCommonwealth.Services.Hkx.ExplosionArtTickAction.None, playback.Step(0.02, null));
        Assert.Equal(OpenCommonwealth.Services.Hkx.ExplosionArtTickAction.Expire, playback.Step(0.01, "interiorCell"));

        var interior = new OpenCommonwealth.Services.Hkx.ExplosionArtPlayback();
        interior.Configure(0f, 1.0f);
        interior.StartCell = "cellA";
        Assert.Equal(OpenCommonwealth.Services.Hkx.ExplosionArtTickAction.Expire, interior.Step(0.01, null));

        var timedOut = new OpenCommonwealth.Services.Hkx.ExplosionArtPlayback();
        timedOut.Configure(0f, 1.0f);
        timedOut.StartCell = "cellA";
        Assert.Equal(OpenCommonwealth.Services.Hkx.ExplosionArtTickAction.Expire, timedOut.Step(1.0, "cellA"));
    }
}
