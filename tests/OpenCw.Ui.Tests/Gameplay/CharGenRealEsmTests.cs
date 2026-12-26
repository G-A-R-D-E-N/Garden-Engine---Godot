using System;
using System.IO;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Tests;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests
{
    public sealed class CharGenRealEsmTests
    {
        [Fact]
        public void Synthetic_plugin_reads_hdpt_hair_brows_beards_and_clfm_colors_via_radicle_schema()
        {
            using var file = PluginFile.Create("CharGenHeadPartSchema.esp");

            file.SetNextFormId(0x801);
            var hair = file.CreateRawRecord("HDPT", 131);
            file.SetSubrecordBytes(hair, "EDID", Z("TestHairMale"));
            file.SetSubrecordBytes(hair, "FULL", Z("Pompadour"));
            file.SetSubrecordBytes(hair, "MODL", Z(@"Actors\Character\CharacterAssets\Hair\Male\TestHair.nif"));
            file.SetSubrecordBytes(hair, "DATA", new byte[] { 0x03 });
            file.SetSubrecordBytes(hair, "PNAM", BitConverter.GetBytes(3u));

            file.SetNextFormId(0x802);
            var brows = file.CreateRawRecord("HDPT", 131);
            file.SetSubrecordBytes(brows, "EDID", Z("TestBrowsUnisex"));
            file.SetSubrecordBytes(brows, "FULL", Z("Arched Brows"));
            file.SetSubrecordBytes(brows, "MODL", Z(@"Actors\Character\CharacterAssets\Brows\TestBrows.nif"));
            file.SetSubrecordBytes(brows, "DATA", new byte[] { 0x07 });
            file.SetSubrecordBytes(brows, "PNAM", BitConverter.GetBytes(6u));

            file.SetNextFormId(0x803);
            var beard = file.CreateRawRecord("HDPT", 131);
            file.SetSubrecordBytes(beard, "EDID", Z("TestBeard"));
            file.SetSubrecordBytes(beard, "FULL", Z("Full Beard"));
            file.SetSubrecordBytes(beard, "MODL", Z(@"Actors\Character\CharacterAssets\Beard\TestBeard.nif"));
            file.SetSubrecordBytes(beard, "DATA", new byte[] { 0x03 });
            file.SetSubrecordBytes(beard, "PNAM", BitConverter.GetBytes(4u));

            file.SetNextFormId(0x804);
            var extraPart = file.CreateRawRecord("HDPT", 131);
            file.SetSubrecordBytes(extraPart, "EDID", Z("TestHairlineExtra"));
            file.SetSubrecordBytes(extraPart, "MODL", Z(@"Actors\Character\CharacterAssets\Hair\Male\Extra.nif"));
            file.SetSubrecordBytes(extraPart, "DATA", new byte[] { 0x0B });
            file.SetSubrecordBytes(extraPart, "PNAM", BitConverter.GetBytes(3u));

            file.SetNextFormId(0x810);
            var hairColor = file.CreateRawRecord("CLFM", 131);
            file.SetSubrecordBytes(hairColor, "EDID", Z("HairColorBrown"));
            file.SetSubrecordBytes(hairColor, "FULL", Z("Chestnut"));
            file.SetSubrecordBytes(hairColor, "CNAM", BitConverter.GetBytes(0x00224488u));
            file.SetSubrecordBytes(hairColor, "FNAM", BitConverter.GetBytes(1u));

            var directory = Directory.CreateTempSubdirectory("garden-chargen-hdpt-");
            try
            {
                var path = Path.Combine(directory.FullName, "CharGenHeadPartSchema.esp");
                file.Write(path);
                using var env = RadicleEnvironment.Load(new[] { path });
                var catalog = CharGenCatalog.FromTypedFaceGen(OpenCommonwealth.Services.Ui.Records.RadicleCharGenRecordDoorway.Create(env, null));

                var h = Assert.Single(catalog.Hairstyles);
                Assert.Equal("Pompadour", h.Name);
                Assert.Equal(@"Actors\Character\CharacterAssets\Hair\Male\TestHair.nif", h.MeshEntry);
                Assert.True(h.Male);
                Assert.False(h.Female);

                var b = Assert.Single(catalog.Eyebrows);
                Assert.Equal("Arched Brows", b.Name);
                Assert.True(b.Male && b.Female);

                var f = Assert.Single(catalog.FacialHair);
                Assert.Equal("Full Beard", f.Name);

                var c = Assert.Single(catalog.HairColors);
                Assert.Equal("Chestnut", c.Name);
            }
            finally { directory.Delete(true); }
        }

        [Fact]
        public void Real_Fallout4_loads_the_full_CharGen_catalog_without_exceptions()
        {
            if (Fo4Data.Master is not { } master || Fo4Data.Assets() is not { } archives) return;
            using var env = RadicleEnvironment.Load(new[] { master });
            using (archives)
            {
                var strings = StringTables.Load(env, archives, "en");
                var catalog = CharGenCatalog.FromTypedFaceGen(OpenCommonwealth.Services.Ui.Records.RadicleCharGenRecordDoorway.Create(env, strings));

                Assert.NotEmpty(catalog.MalePresets);
                Assert.NotEmpty(catalog.FemalePresets);
                Assert.NotEmpty(catalog.Hairstyles);
                Assert.NotEmpty(catalog.Eyes);
                Assert.NotEmpty(catalog.FacialHair);
                Assert.NotEmpty(catalog.HairColors);
                Assert.NotEmpty(catalog.TintColors);
                Assert.NotEmpty(catalog.SkinTones);
                Assert.NotEmpty(catalog.Extras);
                Assert.Contains(catalog.Extras, extra => !string.IsNullOrWhiteSpace(extra.MaskTexture));
                Assert.Contains(catalog.MalePresets.Concat(catalog.FemalePresets), preset => preset.Appearance is not null);
                Assert.NotEmpty(catalog.HairstylesFor(CharGenDefaults.Male));
                Assert.NotEmpty(catalog.HairstylesFor(CharGenDefaults.Female));
                Assert.NotEmpty(catalog.EyesFor(CharGenDefaults.Male));
                Assert.NotEmpty(catalog.EyesFor(CharGenDefaults.Female));
                Assert.NotEmpty(catalog.FacialHairFor(CharGenDefaults.Male));
                Assert.All(catalog.Hairstyles.Concat(catalog.FacialHair).Concat(catalog.Eyes), part =>
                {
                    Assert.False(string.IsNullOrWhiteSpace(part.Name));
                    Assert.False(string.IsNullOrWhiteSpace(part.MeshEntry));
                });
                Assert.Contains(catalog.FaceRegionTypes, pair => pair.Value.Count > 0);
                Assert.Contains(catalog.MaleFaceRegionTypes, pair => pair.Value.Count > 0);
                Assert.Contains(catalog.FemaleFaceRegionTypes, pair => pair.Value.Count > 0);
            }
        }

        [Fact]
        public void Real_Fallout4_actor_values_carry_every_stat_description()
        {
            if (Fo4Data.Master is not { } master || Fo4Data.Assets() is not { } archives) return;
            using var env = RadicleEnvironment.Load(new[] { master });
            using (archives)
            {
                var records = new RadicleRecordReader(env, StringTables.Load(env, archives, "en"));
                Assert.All(SpecialAllocationFactory.Stats, stat =>
                    Assert.False(string.IsNullOrWhiteSpace(records.Description(SpecialAllocationFactory.FormKeyFor(records, stat.Id)))));
            }
        }

        private static readonly (int Index, int Value, CharGenExtraCategory Category)[] PresetMale1Details =
        {
            (1182, 29, CharGenExtraCategory.Scars), (1183, 24, CharGenExtraCategory.Scars), (1179, 41, CharGenExtraCategory.Blemishes),
            (1256, 52, CharGenExtraCategory.Makeup), (1558, 52, CharGenExtraCategory.Makeup), (1259, 45, CharGenExtraCategory.Blemishes),
            (1377, 33, CharGenExtraCategory.Blemishes), (1260, 55, CharGenExtraCategory.Blemishes), (1257, 11, CharGenExtraCategory.Blemishes),
            (1562, 24, CharGenExtraCategory.Blemishes), (1232, 9, CharGenExtraCategory.Blemishes), (1233, 4, CharGenExtraCategory.Blemishes),
            (1236, 6, CharGenExtraCategory.Blemishes),
        };

        private static List<CharGenExtraLayer> PresetMale1Layers()
        {
            var raw = new List<NpcTintLayer>
            {
                new(1, 1195, 100, null, null, true, CharGenRadicleCodec.SlotBrows, 0, 0, "Brows", 0, "brow.dds"),
                new(1, 1156, 100, null, null, true, CharGenRadicleCodec.SlotSkinTone, 0, 3, "Skin Tone", 0, "skintone.dds"),
            };
            raw.AddRange(PresetMale1Details.Select(d => new NpcTintLayer(1, (ushort)d.Index, (byte)d.Value, null, null, true, 22, 0, 3, "Detail", 0, $"detail{d.Index}.dds")));
            var options = PresetMale1Details.Select(d => new CharGenExtraOption($"tint_{d.Index}", $"Detail {d.Index}", d.Category, d.Index, $"detail{d.Index}.dds", 3, 22)).ToList();
            return CharGenRadicleReader.PresetExtraLayers(raw, false, options, []);
        }

        [Fact]
        public void PresetMale1ResolvesEveryFaceDetailLayerNotOnePerCategory()
        {
            var layers = PresetMale1Layers();
            Assert.Equal(PresetMale1Details.Length, layers.Count);
            Assert.Equal(PresetMale1Details.Select(d => $"tint_{d.Index}"), layers.Select(l => l.Id));
            Assert.Equal(0.52f, layers.Single(l => l.Id == "tint_1558").Opacity, 3);
        }

        [Fact]
        public void EditingOneExtraCategoryDropsOnlyThatCategorysPresetLayers()
        {
            var catalog = new CharGenCatalog([], [], [], [], [], [], [], [], new Dictionary<FaceMorphRegion, IReadOnlyList<string>>());
            var store = new CharacterCreatorStateStore(catalog, CharGenAppearanceState.Default("male", "Nate", "m1"));
            store.ApplyPresetAppearance(new CharGenPresetAppearance(Extras: PresetMale1Layers()), catalog);
            var presetOrder = PresetMale1Details.Select(d => $"tint_{d.Index}").ToArray();
            Assert.Equal(presetOrder, store.CaptureState("Nate").Extras.Select(l => l.Id));

            var head = store.GetExtra(CharGenExtraCategory.Blemishes)!;
            store.SetExtra(catalog, CharGenExtraCategory.Blemishes, "tint_other", null, 0.5f);
            store.SetExtra(catalog, CharGenExtraCategory.Blemishes, head.Id, head.ColorFormKey, head.Opacity);
            Assert.Equal(presetOrder, store.CaptureState("Nate").Extras.Select(l => l.Id));

            store.SetExtra(catalog, CharGenExtraCategory.Scars, "tint_other", null, 0.5f);
            var extras = store.CaptureState("Nate").Extras;
            Assert.Equal(PresetMale1Details.Length - 1, extras.Count);
            Assert.Single(extras, l => l.Category == CharGenExtraCategory.Scars);
            Assert.Equal(PresetMale1Details.Count(d => d.Category == CharGenExtraCategory.Blemishes), extras.Count(l => l.Category == CharGenExtraCategory.Blemishes));
            Assert.Equal(2, extras.Count(l => l.Category == CharGenExtraCategory.Makeup));
            var edited = PresetMale1Details.Where(d => d.Index != 1183).Select(d => d.Index == 1182 ? "tint_other" : $"tint_{d.Index}").ToArray();
            Assert.Equal(edited, extras.Select(l => l.Id));
            Assert.Equal(edited, new CharacterCreatorStateStore(catalog, store.CaptureState("Nate")).CaptureState("Nate").Extras.Select(l => l.Id));

            store.ClearAllExtras();
            Assert.Empty(store.CaptureState("Nate").Extras);
        }

        [Fact]
        public void RestoringAPresetLayerNeedsItsOwnColourToKeepTheDetails()
        {
            var catalog = new CharGenCatalog([], [], [], [], [], [], [], [], new Dictionary<FaceMorphRegion, IReadOnlyList<string>>());
            var layers = PresetMale1Layers();
            var blemish = layers.FindIndex(l => l.Category == CharGenExtraCategory.Blemishes);
            layers[blemish] = layers[blemish] with { ColorFormKey = "tint_red" };
            var store = new CharacterCreatorStateStore(catalog, CharGenAppearanceState.Default("male", "Nate", "m1"));
            store.ApplyPresetAppearance(new CharGenPresetAppearance(Extras: layers), catalog);
            var head = store.GetExtra(CharGenExtraCategory.Blemishes)!;
            var blemishes = PresetMale1Details.Count(d => d.Category == CharGenExtraCategory.Blemishes);

            store.SetExtra(catalog, CharGenExtraCategory.Blemishes, head.Id, "tint_blue", head.Opacity);
            Assert.Equal(1, store.CaptureState("Nate").Extras.Count(l => l.Category == CharGenExtraCategory.Blemishes));

            store.SetExtra(catalog, CharGenExtraCategory.Blemishes, head.Id, "TINT_RED", head.Opacity);
            Assert.Equal(blemishes, store.CaptureState("Nate").Extras.Count(l => l.Category == CharGenExtraCategory.Blemishes));
        }

        [Fact]
        public void RestoringATextureColouredPresetLayerKeepsItsTextureColour()
        {
            var swatches = new[] { new CharGenColorSwatch("tint_swatch", "Swatch", 1f, 0f, 0f) };
            var options = new[] { new CharGenExtraOption("tint_other", "Other", CharGenExtraCategory.Scars, 1, DefaultColorFormKey: "tint_swatch") };
            var catalog = new CharGenCatalog([], [], [], [], [], [], swatches, options, new Dictionary<FaceMorphRegion, IReadOnlyList<string>>());
            var store = new CharacterCreatorStateStore(catalog, CharGenAppearanceState.Default("male", "Nate", "m1"));
            store.ApplyPresetAppearance(new CharGenPresetAppearance(Extras: PresetMale1Layers()), catalog);
            var head = store.GetExtra(CharGenExtraCategory.Scars)!;
            Assert.Equal(string.Empty, head.ColorFormKey);

            store.SetExtra(catalog, CharGenExtraCategory.Scars, "tint_unlisted", null, 0.5f);
            Assert.Equal(string.Empty, store.GetExtra(CharGenExtraCategory.Scars)!.ColorFormKey);
            store.SetExtra(catalog, CharGenExtraCategory.Scars, "tint_other", null, 0.5f);
            Assert.Equal("tint_swatch", store.GetExtra(CharGenExtraCategory.Scars)!.ColorFormKey);
            store.SetExtra(catalog, CharGenExtraCategory.Scars, head.Id, head.ColorFormKey, head.Opacity);
            Assert.Equal(string.Empty, store.GetExtra(CharGenExtraCategory.Scars)!.ColorFormKey);
            Assert.Equal(PresetMale1Details.Length, store.CaptureState("Nate").Extras.Count);

            store.SetExtra(catalog, CharGenExtraCategory.Scars, head.Id, "tint_swatch", head.Opacity);
            Assert.Equal(PresetMale1Details.Length - 1, store.CaptureState("Nate").Extras.Count);
        }

        [Fact]
        public void Synthetic_plugin_filters_hdpt_by_valid_races_and_loads_eyes()
        {
            using var file = PluginFile.Create("CharGenEyesRaceFilter.esp");

            file.SetNextFormId(0x801);
            var humanRace = file.CreateRawRecord("RACE", 131);
            file.SetSubrecordBytes(humanRace, "EDID", Z("HumanRace"));
            file.SetSubrecordBytes(humanRace, "DATA", new byte[160]);
            file.SetSubrecordBytes(humanRace, "RPRM", BitConverter.GetBytes(0x801u));

            file.SetNextFormId(0x802);
            var ghoulRace = file.CreateRawRecord("RACE", 131);
            file.SetSubrecordBytes(ghoulRace, "EDID", Z("GhoulRace"));

            file.SetNextFormId(0x810);
            var humanList = file.CreateRawRecord("FLST", 131);
            file.SetSubrecordBytes(humanList, "EDID", Z("HumanOnlyList"));
            file.SetSubrecordBytes(humanList, "LNAM", BitConverter.GetBytes(0x801u));

            file.SetNextFormId(0x811);
            var ghoulList = file.CreateRawRecord("FLST", 131);
            file.SetSubrecordBytes(ghoulList, "EDID", Z("GhoulOnlyList"));
            file.SetSubrecordBytes(ghoulList, "LNAM", BitConverter.GetBytes(0x802u));

            file.SetNextFormId(0x820);
            var humanEyes = file.CreateRawRecord("HDPT", 131);
            file.SetSubrecordBytes(humanEyes, "EDID", Z("HumanEyesBlue"));
            file.SetSubrecordBytes(humanEyes, "FULL", Z("Blue Eyes"));
            file.SetSubrecordBytes(humanEyes, "MODL", Z(@"Actors\Character\CharacterAssets\FaceParts\MaleEyes.nif"));
            file.SetSubrecordBytes(humanEyes, "DATA", new byte[] { 0x07 });
            file.SetSubrecordBytes(humanEyes, "PNAM", BitConverter.GetBytes(2u));
            file.SetSubrecordBytes(humanEyes, "RNAM", BitConverter.GetBytes(0x810u));

            file.SetNextFormId(0x821);
            var ghoulHair = file.CreateRawRecord("HDPT", 131);
            file.SetSubrecordBytes(ghoulHair, "EDID", Z("GhoulHair"));
            file.SetSubrecordBytes(ghoulHair, "FULL", Z("Ghoul Hair"));
            file.SetSubrecordBytes(ghoulHair, "MODL", Z(@"Actors\Character\CharacterAssets\Hair\Ghoul.nif"));
            file.SetSubrecordBytes(ghoulHair, "DATA", new byte[] { 0x03 });
            file.SetSubrecordBytes(ghoulHair, "PNAM", BitConverter.GetBytes(3u));
            file.SetSubrecordBytes(ghoulHair, "RNAM", BitConverter.GetBytes(0x811u));

            var directory = Directory.CreateTempSubdirectory("garden-chargen-eyes-");
            try
            {
                var path = Path.Combine(directory.FullName, "CharGenEyesRaceFilter.esp");
                file.Write(path);
                using var env = RadicleEnvironment.Load(new[] { path });
                var catalog = CharGenCatalog.FromTypedFaceGen(OpenCommonwealth.Services.Ui.Records.RadicleCharGenRecordDoorway.Create(env, null));

                var eye = Assert.Single(catalog.Eyes);
                Assert.Equal("Blue Eyes", eye.Name);
                Assert.Empty(catalog.Hairstyles);
            }
            finally { directory.Delete(true); }
        }

        private static byte[] Z(string text) => Encoding.UTF8.GetBytes(text + "\0");
    }
}
