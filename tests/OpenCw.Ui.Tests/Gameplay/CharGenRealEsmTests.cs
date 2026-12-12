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
                Assert.NotEmpty(catalog.FacialHair);
                Assert.NotEmpty(catalog.HairColors);
                Assert.NotEmpty(catalog.TintColors);
                Assert.NotEmpty(catalog.SkinTones);
                Assert.NotEmpty(catalog.Extras);
                Assert.Contains(catalog.Extras, extra => !string.IsNullOrWhiteSpace(extra.MaskTexture));
                Assert.Contains(catalog.MalePresets.Concat(catalog.FemalePresets), preset => preset.Appearance is not null);
                Assert.NotEmpty(catalog.HairstylesFor(CharGenDefaults.Male));
                Assert.NotEmpty(catalog.HairstylesFor(CharGenDefaults.Female));
                Assert.NotEmpty(catalog.FacialHairFor(CharGenDefaults.Male));
                Assert.All(catalog.Hairstyles.Concat(catalog.FacialHair), part =>
                {
                    Assert.False(string.IsNullOrWhiteSpace(part.Name));
                    Assert.False(string.IsNullOrWhiteSpace(part.MeshEntry));
                });
                Assert.Contains(catalog.FaceRegionTypes, pair => pair.Value.Count > 0);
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
                    Assert.False(string.IsNullOrWhiteSpace(records.Description(SpecialAllocationFactory.FormKeyFor(stat.Id)))));
            }
        }

        private static byte[] Z(string text) => Encoding.UTF8.GetBytes(text + "\0");
    }
}
