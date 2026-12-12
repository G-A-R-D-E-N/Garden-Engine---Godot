using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class RadicleBarterPerksTests
{
    private const string PerkId = "000811:Generic.esm";
    private const string SecondPerkId = "000812:Generic.esm";
    private const string VendorId = "000801:Generic.esm";

    private static FormKey Key(string id) => FakeRecordReader.Key(id);

    private static RadicleBarterPerks Perks(FakeRecordReader reader, PlayerPerks player, string vendor) =>
        new(reader, player, vendor, null);

    [Fact]
    public void EntryPointsComeFromTheReaderAndAreCached()
    {
        var reader = new FakeRecordReader();
        var record = new PerkEntryPointsRecord(Key(PerkId), [new PerkEntryPointEffect(0, 0, 3, 3, 1, 0.5f, [])]);
        reader.Add(PerkId, "PERK").PerkEntries = record;
        var perks = Perks(reader, new PlayerPerks(), VendorId);

        Assert.Same(record, perks.EntryPoints(Key(PerkId)));
        Assert.Same(record, perks.EntryPoints(Key(PerkId)));
        Assert.Equal(1, reader.PerkEntryPointCalls);
    }

    [Fact]
    public void MissingAndFailingPerksReadAsNullAndAreCached()
    {
        var reader = new FakeRecordReader();
        reader.Add(PerkId, "PERK");
        reader.Failing.Add(SecondPerkId);
        var perks = Perks(reader, new PlayerPerks(), VendorId);

        Assert.Null(perks.EntryPoints(Key(PerkId)));
        Assert.Null(perks.EntryPoints(Key(PerkId)));
        Assert.Equal(1, reader.PerkEntryPointCalls);
        Assert.Null(perks.EntryPoints(Key(SecondPerkId)));
        Assert.Null(perks.EntryPoints(Key(SecondPerkId)));
        Assert.Equal(2, reader.PerkEntryPointCalls);
    }

    [Fact]
    public void PlayerPerksResolveThroughTheStoreAndVendorFactsStayNull()
    {
        var reader = new FakeRecordReader();
        var player = new PlayerPerks();
        player.Add(PerkId);
        var perks = Perks(reader, player, VendorId);

        Assert.Equal(new HeldPerk(Key(PerkId), 1), Assert.Single(perks.Held(BarterActor.Player)));
        Assert.Null(perks.Facts(BarterActor.Player));
        Assert.Null(perks.Facts(BarterActor.Vendor));
    }

    [Fact]
    public void VendorPerksComeFromTheReaderAndStayCachedAcrossCalls()
    {
        var reader = new FakeRecordReader();
        var vendor = reader.Add(VendorId, "NPC_");
        vendor.HasPerks = true;
        vendor.Perks.Add(new HeldPerk(Key(PerkId), 2));
        vendor.Perks.Add(new HeldPerk(Key(SecondPerkId), 1));
        var perks = Perks(reader, new PlayerPerks(), VendorId);

        Assert.Equal(vendor.Perks, perks.Held(BarterActor.Vendor));
        vendor.Perks.Clear();
        Assert.Equal(2, perks.Held(BarterActor.Vendor).Count);
    }

    [Fact]
    public void UnknownMalformedAndFailingVendorsHoldNoPerks()
    {
        var reader = new FakeRecordReader();
        reader.Add(VendorId, "NPC_");
        var failingVendor = "000802:Generic.esm";
        reader.Add(failingVendor, "NPC_").HasPerks = true;
        reader.Failing.Add(failingVendor);
        var unknown = Perks(reader, new PlayerPerks(), "0008FF:Generic.esm");
        var malformed = Perks(reader, new PlayerPerks(), "not-a-key");
        var missing = Perks(reader, new PlayerPerks(), VendorId);
        var failing = Perks(reader, new PlayerPerks(), failingVendor);

        Assert.Empty(unknown.Held(BarterActor.Vendor));
        Assert.Empty(malformed.Held(BarterActor.Vendor));
        Assert.Empty(missing.Held(BarterActor.Vendor));
        Assert.Empty(failing.Held(BarterActor.Vendor));
    }
}
