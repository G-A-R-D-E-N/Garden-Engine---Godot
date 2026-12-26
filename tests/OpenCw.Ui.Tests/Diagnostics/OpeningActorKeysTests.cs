using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests.Diagnostics;

public sealed class OpeningActorKeysTests
{
    [Fact]
    public void PlayerBaseResolvesByEditorId()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Test.esm", "NPC_", PlayerIdentity.BaseEditorId);
        Assert.Equal("000001:Test.esm", OpeningActorKeys.PlayerBase(reader));
    }

    [Fact]
    public void PlayerBaseFailsClosedWithoutRecords()
    {
        Assert.Null(OpeningActorKeys.PlayerBase(null));
        Assert.Null(OpeningActorKeys.PlayerBase(new FakeRecordReader()));
    }

    [Fact]
    public void PlayerBaseRejectsWrongSignature()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Test.esm", "ACHR", "Player");
        Assert.Null(OpeningActorKeys.PlayerBase(reader));
    }

    [Fact]
    public void PlayableRaceResolvesPlayerRnamPresetsOrSingleRaceFallback()
    {
        var withPlayer = new FakeRecordReader();
        withPlayer.Add("000007:Test.esm", "NPC_", PlayerIdentity.BaseEditorId).Links["RNAM"] = ["00013746:Test.esm"];
        withPlayer.Add("00013746:Test.esm", "RACE", "PlayableRace");
        Assert.Equal("00013746:Test.esm", OpeningActorKeys.PlayableRace(withPlayer));

        var withPresets = new FakeRecordReader();
        withPresets.Add("000001:Test.esm", "RACE", "CritterRace");
        withPresets.Add("000002:Test.esm", "RACE", "PresetRace").Links["RPRF"] = ["000010:Test.esm"];
        Assert.Equal("000002:Test.esm", OpeningActorKeys.PlayableRace(withPresets));

        var synthetic = new FakeRecordReader();
        synthetic.Add("00000A20:Test.esm", "RACE", "SyntheticFaceGenRace");
        Assert.Equal("00000A20:Test.esm", OpeningActorKeys.PlayableRace(synthetic));
    }

    [Fact]
    public void PlayableRaceScalarReadsThePlayersRaceNotAnotherRace()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Test.esm", "RACE", "CritterRace");
        reader.Add("000007:Test.esm", "NPC_", PlayerIdentity.BaseEditorId).Links["RNAM"] = ["00013746:Test.esm"];
        reader.Add("00013746:Test.esm", "RACE", "PlayerRace").Scalars["RACE\\HairColorLookupTexture"] = "ramp.dds";

        Assert.Equal("ramp.dds", OpeningActorKeys.PlayableRaceScalar(reader, "RACE\\HairColorLookupTexture"));
        Assert.Null(OpeningActorKeys.PlayableRaceScalar(new FakeRecordReader(), "RACE\\HairColorLookupTexture"));
    }

    [Fact]
    public void PrewarBaseResolvesBaseNpcFromPlacedSpouseAlias()
    {
        var reader = new FakeRecordReader();
        reader.Add("000020:Test.esm", "QUST", "TestOpeningQuest");
        reader.Add("000A7D34:Test.esm", "NPC_", "SpouseBaseMale");
        reader.Add("000A7D35:Test.esm", "NPC_", "SpouseBaseFemale");
        reader.Add("000A7D36:Test.esm", "ACHR", "PlacedSpouseMale").PlacedBase = "000A7D34:Test.esm";
        reader.Add("000A7D37:Test.esm", "ACHR", "PlacedSpouseFemale").PlacedBase = "000A7D35:Test.esm";
        reader.Records["000020:Test.esm"].Aliases.Add(new AliasDisplay("000A7D36:Test.esm", "OpeningPlayerSpouseMale"));
        reader.Records["000020:Test.esm"].Aliases.Add(new AliasDisplay("000A7D37:Test.esm", "OpeningPlayerSpouseFemale"));

        Assert.Equal("000A7D34:Test.esm", OpeningActorKeys.PrewarBase(reader, female: false));
        Assert.Equal("000A7D35:Test.esm", OpeningActorKeys.PrewarBase(reader, female: true));
    }

    [Fact]
    public void PrewarBaseKeepsTheAliasScoreOfThePlacedSpouse()
    {
        var reader = new FakeRecordReader();
        reader.Add("000020:Test.esm", "QUST", "TestOpeningQuest");
        reader.Add("000100:Test.esm", "OTFT", "LaterOutfit");
        reader.Add("000A7D35:Test.esm", "NPC_", "OpeningWife").Scalars["NPC_\\ConfigurationFlags"] = "1";
        reader.Add("000A7D37:Test.esm", "ACHR", "PlacedWife").PlacedBase = "000A7D35:Test.esm";
        var later = reader.Add("000B0001:Test.esm", "NPC_", "LaterSpouseFemale");
        later.Scalars["NPC_\\ConfigurationFlags"] = "1";
        later.Links["DOFT"] = ["000100:Test.esm"];
        reader.Records["000020:Test.esm"].Aliases.Add(new AliasDisplay("000A7D37:Test.esm", OpeningActorKeys.FemaleSpouseAliasName));

        Assert.Equal("000A7D35:Test.esm", OpeningActorKeys.PrewarBase(reader, female: true));
    }

    [Fact]
    public void PrewarBaseResolvesFemaleSpouseNpcRecordDynamically()
    {
        var reader = new FakeRecordReader();
        reader.Add("000010:Test.esm", "NPC_", "IntroSpouseFemale");
        Assert.Equal("000010:Test.esm", OpeningActorKeys.PrewarBase(reader, female: true));
        Assert.Null(OpeningActorKeys.PrewarBase(reader, female: false));
    }

    [Fact]
    public void PrewarBaseResolvesMaleSpouseNpcRecordDynamically()
    {
        var reader = new FakeRecordReader();
        reader.Add("000011:Test.esm", "NPC_", "IntroSpouseMale");
        Assert.Equal("000011:Test.esm", OpeningActorKeys.PrewarBase(reader, female: false));
        Assert.Null(OpeningActorKeys.PrewarBase(reader, female: true));
    }

    [Fact]
    public void PrewarBaseResolvesThroughSpouseAlias()
    {
        var reader = new FakeRecordReader();
        reader.Add("000020:Test.esm", "QUST", "TestOpeningQuest");
        reader.Add("000021:Test.esm", "NPC_", "PartnerRecord");
        reader.Records["000020:Test.esm"].Aliases.Add(new AliasDisplay("000021:Test.esm", "OpeningPlayerSpouseFemale"));
        Assert.Equal("000021:Test.esm", OpeningActorKeys.PrewarBase(reader, female: true));
    }

    [Fact]
    public void PrewarBaseFailsClosedWhenAbsent()
    {
        Assert.Null(OpeningActorKeys.PrewarBase(null, female: true));
        Assert.Null(OpeningActorKeys.PrewarBase(new FakeRecordReader(), female: false));
    }

    [Fact]
    public void SpouseRefResolvesAliasForcedReference()
    {
        var reader = new FakeRecordReader();
        reader.Add("000020:Test.esm", "QUST", "TestOpeningQuest");
        reader.Add("000030:Test.esm", "ACHR", "SomePlacedRef");
        reader.Records["000020:Test.esm"].Aliases.Add(new AliasDisplay("000030:Test.esm", "OpeningPlayerSpouseFemale"));
        Assert.Equal("000030:Test.esm", OpeningActorKeys.SpouseRef(reader, female: true));
        Assert.Null(OpeningActorKeys.SpouseRef(reader, female: false));
    }

    [Fact]
    public void SpouseRefMatchesAliasDisplayByNameRecord()
    {
        var reader = new FakeRecordReader();
        reader.Add("000020:Test.esm", "QUST", "TestOpeningQuest");
        reader.Add("000031:Test.esm", "ACHR", "PlacedRef");
        reader.Add("000032:Test.esm", "GLOB", name: "OpeningPlayerSpouseMale");
        reader.Records["000020:Test.esm"].Aliases.Add(new AliasDisplay("000031:Test.esm", "000032:Test.esm"));
        Assert.Equal("000031:Test.esm", OpeningActorKeys.SpouseRef(reader, female: false));
    }

    [Fact]
    public void SpouseRefRejectsNonPlacedAliasTarget()
    {
        var reader = new FakeRecordReader();
        reader.Add("000020:Test.esm", "QUST", "TestOpeningQuest");
        reader.Add("000033:Test.esm", "NPC_", "IntroSpouseFemale");
        reader.Records["000020:Test.esm"].Aliases.Add(new AliasDisplay("000033:Test.esm", "OpeningPlayerSpouseFemale"));
        Assert.Null(OpeningActorKeys.SpouseRef(reader, female: true));
    }

    [Fact]
    public void SpouseRefFailsClosedWithoutRecords()
    {
        Assert.Null(OpeningActorKeys.SpouseRef(null, female: true));
        Assert.Null(OpeningActorKeys.SpouseRef(new FakeRecordReader(), female: false));
    }

    [Fact]
    public void PrewarBaseAndSpouseRefResolveCustomQuestSpouseAliasesDynamically()
    {
        var reader = new FakeRecordReader();
        reader.Add("000040:Mod.esm", "QUST", "CustomIntroQuest");
        reader.Add("000041:Mod.esm", "NPC_", "IntroPartnerA").Scalars["NPC_\\ConfigurationFlags"] = "0";
        reader.Add("000042:Mod.esm", "NPC_", "IntroPartnerB").Scalars["NPC_\\ConfigurationFlags"] = "1";
        reader.Add("000043:Mod.esm", "ACHR", "PlacedPartnerA").PlacedBase = "000041:Mod.esm";
        reader.Add("000044:Mod.esm", "ACHR", "PlacedPartnerB").PlacedBase = "000042:Mod.esm";
        reader.Records["000040:Mod.esm"].Aliases.Add(new AliasDisplay("000043:Mod.esm", "IntroSpouse"));
        reader.Records["000040:Mod.esm"].Aliases.Add(new AliasDisplay("000044:Mod.esm", "IntroSpouse"));

        Assert.Equal("000043:Mod.esm", OpeningActorKeys.SpouseRef(reader, female: false));
        Assert.Equal("000044:Mod.esm", OpeningActorKeys.SpouseRef(reader, female: true));
        Assert.Equal("000041:Mod.esm", OpeningActorKeys.PrewarBase(reader, female: false));
        Assert.Equal("000042:Mod.esm", OpeningActorKeys.PrewarBase(reader, female: true));
    }

    [Fact]
    public void PrewarBasePrefersLivingPrewarSpouseOverEarlierCorpseOrGhostSpouse()
    {
        var reader = new FakeRecordReader();
        reader.Add("000100:Test.esm", "OTFT", "CryoVaultSuitOutfit");
        reader.Add("000101:Test.esm", "OTFT", "IntroPrewarOutfitMale");
        reader.Add("000102:Test.esm", "OTFT", "IntroPrewarOutfitFemale");

        var corpseMale = reader.Add("00026F0A:Test.esm", "NPC_", "LaterQuestSpouseCorpseMale");
        corpseMale.Scalars["NPC_\\ConfigurationFlags"] = "2684354608";
        corpseMale.Links["DOFT"] = ["000100:Test.esm"];

        var corpseFemale = reader.Add("00026F36:Test.esm", "NPC_", "LaterQuestSpouseCorpseFemale");
        corpseFemale.Scalars["NPC_\\ConfigurationFlags"] = "2684354609";
        corpseFemale.Links["DOFT"] = ["000100:Test.esm"];

        var livingMale = reader.Add("000A7D34:Test.esm", "NPC_", "OpeningPlayerSpouseMale");
        livingMale.Scalars["NPC_\\ConfigurationFlags"] = "48";
        livingMale.Links["DOFT"] = ["000101:Test.esm"];

        var livingFemale = reader.Add("000A7D35:Test.esm", "NPC_", "OpeningPlayerSpouseFemale");
        livingFemale.Scalars["NPC_\\ConfigurationFlags"] = "53";
        livingFemale.Links["DOFT"] = ["000102:Test.esm"];

        reader.QuestAliasBulkResult =
        [
            new QuestAliasBulkFact("0001CC2A:Test.esm",
            [
                new QuestAliasFact("Reference", 70, "LaterSpouseMale", true, "00026F0A:Test.esm", "UniqueActor"),
                new QuestAliasFact("Reference", 71, "LaterSpouseFemale", true, "00026F36:Test.esm", "UniqueActor"),
            ]),
            new QuestAliasBulkFact("0001ED86:Test.esm",
            [
                new QuestAliasFact("Reference", 0, OpeningActorKeys.MaleSpouseAliasName, true, "000A7D34:Test.esm", "UniqueActor"),
                new QuestAliasFact("Reference", 1, OpeningActorKeys.FemaleSpouseAliasName, true, "000A7D35:Test.esm", "UniqueActor"),
            ]),
        ];

        Assert.Equal("000A7D34:Test.esm", OpeningActorKeys.PrewarBase(reader, female: false));
        Assert.Equal("000A7D35:Test.esm", OpeningActorKeys.PrewarBase(reader, female: true));

        reader.QuestAliasBulkResult = null;
        Assert.Equal("000A7D34:Test.esm", OpeningActorKeys.PrewarBase(reader, female: false));
        Assert.Equal("000A7D35:Test.esm", OpeningActorKeys.PrewarBase(reader, female: true));
    }

    [Fact]
    public void SpouseRefTakesTheBestLoadedSpouseAndPlacedBaseSkipsUnresolvedRefs()
    {
        var reader = new FakeRecordReader();
        reader.Add("000020:Test.esm", "QUST", "TestOpeningQuest");
        reader.Add("000A7D35:Test.esm", "NPC_", "OpeningWife").Scalars["NPC_\\ConfigurationFlags"] = "1";
        reader.Add("000A7D37:Test.esm", "ACHR", "PlacedWife").PlacedBase = "000A7D35:Test.esm";
        reader.Add("000B0002:Test.esm", "ACHR", "UnplacedWife");
        reader.Records["000020:Test.esm"].Aliases.Add(new AliasDisplay("000A7D37:Test.esm", "OpeningPlayerSpouseFemale"));
        reader.QuestAliasBulkResult =
        [
            new QuestAliasBulkFact("000021:Test.esm",
            [
                new QuestAliasFact("Reference", 0, OpeningActorKeys.FemaleSpouseAliasName, true, "000B0002:Test.esm", "ForcedReference"),
            ]),
        ];

        Assert.Equal("000B0002:Test.esm", OpeningActorKeys.SpouseRef(reader, female: true));
        Assert.Equal("000A7D37:Test.esm", OpeningActorKeys.SpouseRef(reader, female: true, key => key == "000A7D37:Test.esm"));
        Assert.Null(OpeningActorKeys.SpouseRef(reader, female: true, _ => false));
        Assert.Equal("000A7D35:Test.esm", OpeningActorKeys.PrewarBase(reader, female: true));
    }

    [Fact]
    public void PrewarBaseTakesThePrewarRoleFromTheQuestAliasNotFromEditorIds()
    {
        var reader = new FakeRecordReader();
        reader.Add("000100:Test.esm", "OTFT", "PrewarOutfit");
        foreach (var (key, editorId) in new[]
        {
            ("000C0001:Test.esm", "IntroSpouseFemale"),
            ("000C0002:Test.esm", "PrewarSpouseFemale"),
            ("000C0003:Test.esm", OpeningActorKeys.FemaleSpouseEditorId),
        })
        {
            var npc = reader.Add(key, "NPC_", editorId);
            npc.Scalars["NPC_\\ConfigurationFlags"] = "1";
            npc.Links["DOFT"] = ["000100:Test.esm"];
        }

        Assert.Equal("000C0001:Test.esm", OpeningActorKeys.PrewarBase(reader, female: true));

        reader.QuestAliasBulkResult =
        [
            new QuestAliasBulkFact("000021:Test.esm",
            [
                new QuestAliasFact("Reference", 1, OpeningActorKeys.FemaleSpouseAliasName, true, "000C0002:Test.esm", "UniqueActor"),
            ]),
        ];
        Assert.Equal("000C0002:Test.esm", OpeningActorKeys.PrewarBase(reader, female: true));
    }

    [Fact]
    public void PrewarBaseTakesTheLivingSpouseOverAnEqualGhostOnlyThroughTheGhostPenalty()
    {
        var reader = new FakeRecordReader();
        reader.Add("000100:Test.esm", "OTFT", "SharedOutfit");
        var ghost = reader.Add("000D0001:Test.esm", "NPC_", "PartnerA");
        ghost.Scalars["NPC_\\ConfigurationFlags"] = "536870913";
        ghost.Links["DOFT"] = ["000100:Test.esm"];
        var living = reader.Add("000D0002:Test.esm", "NPC_", "PartnerB");
        living.Scalars["NPC_\\ConfigurationFlags"] = "1";
        living.Links["DOFT"] = ["000100:Test.esm"];
        reader.QuestAliasBulkResult =
        [
            new QuestAliasBulkFact("000022:Test.esm",
            [
                new QuestAliasFact("Reference", 0, OpeningActorKeys.FemaleSpouseAliasName, true, "000D0001:Test.esm", "UniqueActor"),
                new QuestAliasFact("Reference", 1, OpeningActorKeys.FemaleSpouseAliasName, true, "000D0002:Test.esm", "UniqueActor"),
            ]),
        ];

        Assert.Equal("000D0002:Test.esm", OpeningActorKeys.PrewarBase(reader, female: true));
    }

    [Fact]
    public void PrewarBaseReadsConfigurationFlagsForUnlabeledSpouseAliases()
    {
        var reader = new FakeRecordReader();
        reader.Add("000050:Mod.esm", "QUST", "IntroQuest");
        reader.Add("000051:Mod.esm", "NPC_", "PartnerA").Scalars["NPC_\\ConfigurationFlags"] = "48";
        reader.Add("000052:Mod.esm", "NPC_", "PartnerB").Scalars["NPC_\\ConfigurationFlags"] = "53";
        reader.Records["000050:Mod.esm"].Aliases.Add(new AliasDisplay("000051:Mod.esm", "ActiveSpouse"));
        reader.Records["000050:Mod.esm"].Aliases.Add(new AliasDisplay("000052:Mod.esm", "ActiveSpouse"));

        Assert.Equal("000051:Mod.esm", OpeningActorKeys.PrewarBase(reader, female: false));
        Assert.Equal("000052:Mod.esm", OpeningActorKeys.PrewarBase(reader, female: true));
    }
}
