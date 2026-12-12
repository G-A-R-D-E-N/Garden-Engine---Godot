using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests
{
    public class CharGenDefaultNameTests
    {
        [Fact]
        public void DefaultNamesResolveThroughPlayerBaseDataTemplates()
        {
            var reader = new FakeRecordReader();
            const string playerKey = "000007:Fallout4.esm";
            const string maleKey = "00AB12:Fallout4.esm";
            const string femaleKey = "00AB34:Fallout4.esm";
            reader.Add(playerKey, "NPC_", "Player", "Player");
            reader.Add(maleKey, "NPC_", "StandInMale", "Nate\0");
            reader.Add(femaleKey, "NPC_", "StandInFemale", "Nora");

            string? OwnerOf(string key) => key == playerKey ? playerKey : playerKey;
            bool? FemaleOf(string key) => key == femaleKey ? true : key == maleKey ? false : null;

            Assert.Equal("Nate", CharGenCatalog.ReadDefaultName(reader, CharGenDefaults.Male, OwnerOf, FemaleOf));
            Assert.Equal("Nora", CharGenCatalog.ReadDefaultName(reader, CharGenDefaults.Female, OwnerOf, FemaleOf));

            var pair = CharGenCatalog.ReadDefaultNames(reader, OwnerOf, FemaleOf);
            var catalog = CharGenCatalog.Empty with { MaleName = pair.Male!, FemaleName = pair.Female! };
            Assert.Equal("Nate", catalog.DefaultNameFor(CharGenDefaults.Male));
            Assert.Equal("Nora", catalog.DefaultNameFor(CharGenDefaults.Female));
            Assert.True(catalog.IsDefaultName("Nate"));
        }

        [Fact]
        public void MissingPlayerBaseFallsBackToThePlainDefault()
        {
            var reader = new FakeRecordReader();
            Assert.Equal(CharGenDefaults.FallbackName,
                CharGenCatalog.ReadDefaultName(reader, CharGenDefaults.Male, _ => null, _ => null));
            Assert.Equal(CharGenDefaults.FallbackName,
                CharGenCatalog.ReadDefaultName(reader, CharGenDefaults.Female, _ => null, _ => null));
        }
    }
}
