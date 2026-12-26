namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

public sealed class PlayerIdentityEditorIdTests
{
    [Fact]
    public void ResolveReturnsTheFixedReferenceAndTheEditorIdBase()
    {
        var reader = new FakeRecordReader();
        reader.Add("000007:Other.esm", "NPC_", PlayerIdentity.BaseEditorId);
        var resolved = PlayerIdentity.Resolve(reader);
        Assert.NotNull(resolved);
        Assert.Equal(PlayerIdentity.PlayerRefKey, resolved!.Value.Ref);
        Assert.Equal("000007:Other.esm", resolved.Value.Base);
    }

    [Fact]
    public void ResolveBaseKeyHonoursARedefinedPlayerBase()
    {
        var reader = new FakeRecordReader();
        reader.Add("000123:MyPlugin.esm", "NPC_", "Player");
        Assert.Equal("000123:MyPlugin.esm", PlayerIdentity.ResolveBaseKey(reader));
    }

    [Fact]
    public void ResolveReturnsNullWhenThePlayerEditorIdIsMissing()
    {
        var reader = new FakeRecordReader();
        reader.Add("000007:Fallout4.esm", "NPC_", "SomeoneElse");
        Assert.Null(PlayerIdentity.Resolve(reader));
        Assert.Null(PlayerIdentity.ResolveBaseKey(reader));
    }

    [Fact]
    public void ResolveRequiresTheNpcSignature()
    {
        var reader = new FakeRecordReader();
        reader.Add("000007:Fallout4.esm", "ACHR", "Player");
        Assert.Null(PlayerIdentity.Resolve(reader));
    }

    [Fact]
    public void ResolveHandlesANullReader()
    {
        IRecordReader? reader = null;
        Assert.Null(PlayerIdentity.Resolve(reader!));
        Assert.Null(PlayerIdentity.ResolveBaseKey(reader!));
    }

    [Fact]
    public void BaseKeyOrFallbackUsesTheCanonicalKeyOnlyWhenUnresolved()
    {
        var withPlayer = new FakeRecordReader();
        withPlayer.Add("000042:Plugin.esm", "NPC_", "Player");
        var withoutPlayer = new FakeRecordReader();
        Assert.Equal("000042:Plugin.esm", PlayerIdentity.BaseKeyOrFallback(withPlayer));
        Assert.Equal(PlayerIdentity.PlayerBaseKey, PlayerIdentity.BaseKeyOrFallback(withoutPlayer));
        Assert.Equal(PlayerIdentity.PlayerBaseKey, PlayerIdentity.BaseKeyOrFallback(null));
    }

    [Fact]
    public void FallbackKeysMatchTheCanonicalFormIds()
    {
        Assert.Equal("000014:Fallout4.esm", PlayerIdentity.PlayerRefKey);
        Assert.Equal("000007:Fallout4.esm", PlayerIdentity.PlayerBaseKey);
        Assert.Equal(0x7u, PlayerIdentity.PlayerBaseId);
        Assert.Equal("Player", PlayerIdentity.BaseEditorId);
        Assert.Equal("NPC_", PlayerIdentity.BaseSignature);
    }

    [Fact]
    public void ResolveViaDelegateAsksForPlayerNpcOnly()
    {
        var asked = new System.Collections.Generic.List<(string, string)>();
        var resolved = PlayerIdentity.Resolve((id, signature) =>
        {
            asked.Add((id, signature));
            return "000007:Fallout4.esm";
        });
        Assert.Equal([(PlayerIdentity.BaseEditorId, PlayerIdentity.BaseSignature)], asked);
        Assert.NotNull(resolved);
        Assert.Equal(PlayerIdentity.PlayerBaseKey, resolved!.Value.Base);
    }
}
}
