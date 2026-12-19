using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class ActorFootstepSetsTests
{
    const string Npc = "000001:Test.esm";
    const string Race = "000002:Test.esm";
    const string ArmorRace = "000003:Test.esm";
    const string Skin = "000010:Test.esm";
    const string SkinAddon = "000011:Test.esm";
    const string Boots = "000012:Test.esm";
    const string BootsAddon = "000013:Test.esm";
    const string Hat = "000014:Test.esm";
    const string HatAddon = "000015:Test.esm";
    const string SkinSet = "000020:Test.esm";
    const string BootsSet = "000021:Test.esm";

    static FakeRecordReader Feed()
    {
        var reader = new FakeRecordReader();
        reader.Add(Npc, "NPC_");
        var race = reader.Add(Race, "RACE");
        race.Links["WNAM"] = [Skin];
        race.Links["RNAM"] = [ArmorRace];
        reader.Add(Skin, "ARMO").Links["MODL"] = [SkinAddon];
        var skinAddon = reader.Add(SkinAddon, "ARMA");
        skinAddon.Links["RNAM"] = [Race];
        skinAddon.Links["SNDD"] = [SkinSet];
        reader.Add(Boots, "ARMO").Links["MODL"] = [BootsAddon];
        var bootsAddon = reader.Add(BootsAddon, "ARMA");
        bootsAddon.Links["RNAM"] = [ArmorRace];
        bootsAddon.Links["SNDD"] = [BootsSet];
        reader.Add(Hat, "ARMO").Links["MODL"] = [HatAddon];
        reader.Add(HatAddon, "ARMA").Links["RNAM"] = [Race];
        return reader;
    }

    [Fact]
    public void Worn_armor_set_wins_over_the_skin_set() =>
        Assert.Equal(BootsSet, ActorFootstepSets.Of(Feed(), Npc, Race, [Hat, Boots]));

    [Fact]
    public void Skin_set_applies_when_no_worn_piece_has_one() =>
        Assert.Equal(SkinSet, ActorFootstepSets.Of(Feed(), Npc, Race, [Hat]));

    [Fact]
    public void Addon_for_another_race_is_ignored()
    {
        var reader = Feed();
        reader.Records[BootsAddon].Links["RNAM"] = ["000099:Test.esm"];
        Assert.Equal(SkinSet, ActorFootstepSets.Of(reader, Npc, Race, [Boots]));
    }
}

}
