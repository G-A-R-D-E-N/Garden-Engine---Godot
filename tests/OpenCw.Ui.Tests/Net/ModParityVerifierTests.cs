using System.Linq;
using OpenCommonwealth.Net.Handshake;
using OpenCommonwealth.Net.Protocol;
using Xunit;

namespace OpenCommonwealth.Net.Tests;

public sealed class ModParityVerifierTests
{
    private static readonly PluginManifestEntry[] BaselinePlugins =
    {
        new("Fallout4.esm", 385_000_000L, 638_100_000_000_000_000L),
        new("DLCRobot.esm", 42_000_000L, 638_100_000_000_000_100L),
        new("UnofficialPatch.esp", 12_500_000L, 638_100_000_000_000_200L),
    };

    private static ServerModManifest CreateBaseline() =>
        ServerModManifest.Create(NetProtocol.ProtocolVersion, "radicle-9a8b7c6d", BaselinePlugins);

    [Fact]
    public void ExactMatchPassesCaseInsensitively()
    {
        var remote = CreateBaseline();
        var localPlugins = new[]
        {
            new PluginManifestEntry("fallout4.esm", 385_000_000L, 638_100_000_000_000_000L),
            new PluginManifestEntry("DLCRobot.ESM", 42_000_000L, 638_100_000_000_000_100L),
            new PluginManifestEntry("unofficialpatch.esp", 12_500_000L, 638_100_000_000_000_200L),
        };
        var local = ServerModManifest.Create(NetProtocol.ProtocolVersion, "RADICLE-9A8B7C6D", localPlugins);

        var result = ModParityVerifier.Verify(local, remote);

        Assert.True(result.IsMatch);
        Assert.Empty(result.Mismatches);
        Assert.Equal("Mod parity verified.", result.FormatSummary());
    }

    [Fact]
    public void ProtocolMismatchIsReported()
    {
        var remote = CreateBaseline();
        var local = ServerModManifest.Create((ushort)(NetProtocol.ProtocolVersion + 1), remote.RadicleCommit, BaselinePlugins);

        var result = ModParityVerifier.Verify(local, remote);

        Assert.False(result.IsMatch);
        Assert.Contains(result.Mismatches, static m => m.Kind == ModParityMismatchKind.ProtocolVersionMismatch);
        Assert.Contains("ProtocolVersionMismatch", result.FormatSummary());
    }

    [Fact]
    public void RadiclePinMismatchIsReported()
    {
        var remote = CreateBaseline();
        var local = ServerModManifest.Create(NetProtocol.ProtocolVersion, "radicle-deadbeef", BaselinePlugins);

        var result = ModParityVerifier.Verify(local, remote);

        Assert.False(result.IsMatch);
        Assert.Contains(result.Mismatches, static m => m.Kind == ModParityMismatchKind.RadicleCommitMismatch);
    }

    [Fact]
    public void MissingPluginIsReported()
    {
        var remote = CreateBaseline();
        var local = ServerModManifest.Create(NetProtocol.ProtocolVersion, remote.RadicleCommit, BaselinePlugins.Take(2).ToArray());

        var result = ModParityVerifier.Verify(local, remote);

        Assert.False(result.IsMatch);
        Assert.Contains(result.Mismatches, static m => m.Kind == ModParityMismatchKind.MissingPlugin && m.PluginName == "UnofficialPatch.esp");
        Assert.Contains(result.Mismatches, static m => m.Kind == ModParityMismatchKind.PluginsHashMismatch);
    }

    [Fact]
    public void ExtraPluginIsReported()
    {
        var remote = CreateBaseline();
        var localPlugins = BaselinePlugins
            .Append(new PluginManifestEntry("ExtraMod.esp", 4096L, 638_100_000_000_000_300L))
            .ToArray();
        var local = ServerModManifest.Create(NetProtocol.ProtocolVersion, remote.RadicleCommit, localPlugins);

        var result = ModParityVerifier.Verify(local, remote);

        Assert.False(result.IsMatch);
        Assert.Contains(result.Mismatches, static m => m.Kind == ModParityMismatchKind.ExtraPlugin && m.PluginName == "ExtraMod.esp");
    }

    [Fact]
    public void ReorderedPluginsAreReported()
    {
        var remote = CreateBaseline();
        var reordered = new[] { BaselinePlugins[0], BaselinePlugins[2], BaselinePlugins[1] };
        var local = ServerModManifest.Create(NetProtocol.ProtocolVersion, remote.RadicleCommit, reordered);

        var result = ModParityVerifier.Verify(local, remote);

        Assert.False(result.IsMatch);
        Assert.Equal(2, result.Mismatches.Count(static m => m.Kind == ModParityMismatchKind.PluginOrderMismatch));
        Assert.Contains(result.Mismatches, static m => m.Kind == ModParityMismatchKind.PluginsHashMismatch);
    }

    [Fact]
    public void SizeAndTimestampMismatchesAreReported()
    {
        var remote = CreateBaseline();
        var modified = new[]
        {
            BaselinePlugins[0],
            BaselinePlugins[1] with { Size = 99_999_999L },
            BaselinePlugins[2] with { LastWriteUtcTicks = 638_200_000_000_000_999L },
        };
        var local = ServerModManifest.Create(NetProtocol.ProtocolVersion, remote.RadicleCommit, modified);

        var strictResult = ModParityVerifier.Verify(local, remote, checkTimestamps: true);
        Assert.False(strictResult.IsMatch);
        Assert.Contains(strictResult.Mismatches, static m => m.Kind == ModParityMismatchKind.PluginSizeMismatch && m.PluginName == "DLCRobot.esm");
        Assert.Contains(strictResult.Mismatches, static m => m.Kind == ModParityMismatchKind.PluginTimestampMismatch && m.PluginName == "UnofficialPatch.esp");

        var timestampOnly = new[]
        {
            BaselinePlugins[0],
            BaselinePlugins[1],
            BaselinePlugins[2] with { LastWriteUtcTicks = 638_200_000_000_000_999L },
        };
        var localIgnoreTs = ServerModManifest.Create(NetProtocol.ProtocolVersion, remote.RadicleCommit, timestampOnly);
        var relaxedResult = ModParityVerifier.Verify(localIgnoreTs, remote, checkTimestamps: false);
        Assert.True(relaxedResult.IsMatch);
    }
}
