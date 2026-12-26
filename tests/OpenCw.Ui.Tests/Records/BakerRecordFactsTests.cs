using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests
{
    public sealed class BakerRecordFactsTests
    {
        [Fact]
        public void DetectsNpcArmorAndOutfitSignatures()
        {
            var reader = new FakeRecordReader();
            reader.Add("000100:Test.esm", "NPC_", "TestNpc");
            reader.Add("000101:Test.esm", "ARMO", "TestArmor");
            reader.Add("000102:Test.esm", "OTFT", "TestOutfit");
            Assert.True(BakerRecordFacts.IsNpc(reader, "000100:Test.esm"));
            Assert.False(BakerRecordFacts.IsNpc(reader, "000101:Test.esm"));
            Assert.True(BakerRecordFacts.IsArmor(reader, "000101:Test.esm"));
            Assert.False(BakerRecordFacts.IsArmor(reader, "000100:Test.esm"));
            Assert.True(BakerRecordFacts.IsOutfit(reader, "000102:Test.esm"));
            Assert.False(BakerRecordFacts.IsOutfit(reader, "000100:Test.esm"));
        }

        [Fact]
        public void UnknownAndSignaturelessRecordsAreNotKnown()
        {
            var reader = new FakeRecordReader();
            reader.Add("000100:Test.esm", "NPC_", "TestNpc");
            Assert.True(BakerRecordFacts.IsKnown(reader, "000100:Test.esm"));
            Assert.False(BakerRecordFacts.IsKnown(reader, "000999:Test.esm"));
            Assert.False(BakerRecordFacts.IsNpc(reader, "000999:Test.esm"));
        }

        [Fact]
        public void RaceLinkPrefersFormLinkThenScalar()
        {
            var reader = new FakeRecordReader();
            var npc = reader.Add("000100:Test.esm", "NPC_", "TestNpc");
            npc.Links["RNAM"] = ["000200:Test.esm"];
            npc.Scalars[BakerRecordFacts.RacePath] = "000201:Test.esm";
            Assert.Equal("000200:Test.esm", BakerRecordFacts.RaceLink(reader, "000100:Test.esm"));
            var scalarOnly = new FakeRecordReader();
            var other = scalarOnly.Add("000100:Test.esm", "NPC_", "TestNpc");
            other.Scalars[BakerRecordFacts.RacePath] = "000201:Test.esm";
            Assert.Equal("000201:Test.esm", BakerRecordFacts.RaceLink(scalarOnly, "000100:Test.esm"));
            Assert.Null(BakerRecordFacts.RaceLink(reader, "000999:Test.esm"));
        }

        [Fact]
        public void RaceLinkIgnoresZeroLocalLink()
        {
            var reader = new FakeRecordReader();
            var npc = reader.Add("000100:Test.esm", "NPC_", "TestNpc");
            npc.Links["RNAM"] = ["000000:Test.esm"];
            npc.Scalars[BakerRecordFacts.RacePath] = "000201:Test.esm";
            Assert.Equal("000201:Test.esm", BakerRecordFacts.RaceLink(reader, "000100:Test.esm"));
        }

        [Fact]
        public void ResolveWorldspaceAcceptsFormKeysAndEditorIds()
        {
            var reader = new FakeRecordReader();
            reader.Add("000300:Test.esm", "WRLD", "TestWorld");
            Assert.Equal("000300:Test.esm", BakerRecordFacts.ResolveWorldspace(reader, "000300:Test.esm"));
            Assert.Equal("000300:Test.esm", BakerRecordFacts.ResolveWorldspace(reader, "TestWorld"));
            Assert.Equal("000300:Test.esm", BakerRecordFacts.ResolveWorldspace(reader, " TestWorld "));
            Assert.Null(BakerRecordFacts.ResolveWorldspace(reader, "MissingWorld"));
            Assert.Null(BakerRecordFacts.ResolveWorldspace(reader, " "));
            Assert.Null(BakerRecordFacts.ResolveWorldspace(reader, null!));
        }

        [Fact]
        public void ResolveWorldspaceDoesNotMatchNonWorldspaceEditorId()
        {
            var reader = new FakeRecordReader();
            reader.Add("000100:Test.esm", "NPC_", "TestWorld");
            Assert.Null(BakerRecordFacts.ResolveWorldspace(reader, "TestWorld"));
        }

        [Fact]
        public void ArmorIdsFiltersToArmorOnly()
        {
            var reader = new FakeRecordReader();
            reader.Add("000100:Test.esm", "NPC_", "TestNpc");
            reader.Add("000101:Test.esm", "ARMO", "TestArmor");
            reader.Add("000102:Test.esm", "WEAP", "TestWeapon");
            var ids = BakerRecordFacts.ArmorIds(reader, ["000100:Test.esm", "000101:Test.esm", "000102:Test.esm", "000999:Test.esm"]);
            Assert.Equal(["000101:Test.esm"], ids);
        }
    }
}
