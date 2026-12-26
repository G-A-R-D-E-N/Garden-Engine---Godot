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
            const string playerKey = "000007:Test.esm";
            const string maleKey = "00AB12:Test.esm";
            const string femaleKey = "00AB34:Test.esm";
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

        [Fact]
        public void IsUnmodifiedInitialRecognizesResolvedFirstPresetAndDefaultFaceRegions()
        {
            var catalog = CharGenCatalog.Empty with
            {
                MalePresets =
                [
                    new CharGenPreset("000100:Fallout4.esm", "Preset 1", "Default"),
                    new CharGenPreset("000200:Fallout4.esm", "Preset 2", "Alt"),
                ],
            };
            var store = new CharacterCreatorStateStore(catalog, CharGenAppearanceState.Default(CharGenDefaults.Male, "Nate"));
            var captured = store.CaptureState("Nate");

            Assert.Equal("000100:Fallout4.esm", captured.PresetId);
            Assert.NotEmpty(captured.FaceMorphs);
            Assert.True(captured.IsUnmodifiedInitial("000100:Fallout4.esm"));
            Assert.True(CharGenAppearanceState.Default(CharGenDefaults.Male, "Nate").IsUnmodifiedInitial("000100:Fallout4.esm"));

            Assert.False((captured with { PresetId = "000200:Fallout4.esm" }).IsUnmodifiedInitial("000100:Fallout4.esm"));
            Assert.False((captured with { HairFormKey = "000300:Fallout4.esm" }).IsUnmodifiedInitial("000100:Fallout4.esm"));
            Assert.False((captured with { SkinToneFormKey = "000400:Fallout4.esm" }).IsUnmodifiedInitial("000100:Fallout4.esm"));
            Assert.False((captured with { BodyWeights = new BodyWeights(0.5f, 0.25f, 0.25f) }).IsUnmodifiedInitial("000100:Fallout4.esm"));

            var editedMorphs = new System.Collections.Generic.Dictionary<FaceMorphRegion, FaceMorphRegionState>(captured.FaceMorphs)
            {
                [FaceMorphRegion.Nose] = new FaceMorphRegionState(FaceMorphRegion.Nose, 1, 0.2f, 0f, 0f),
            };
            Assert.False((captured with { FaceMorphs = editedMorphs }).IsUnmodifiedInitial("000100:Fallout4.esm"));
        }

        [Fact]
        public void CanSkipUnchangedRebakeRejectsNullAppliedStateWhenRigOrStateIsNotDefault()
        {
            var catalog = CharGenCatalog.Empty with
            {
                MalePresets =
                [
                    new CharGenPreset("000100:Fallout4.esm", "Preset 1", "Default"),
                    new CharGenPreset("000200:Fallout4.esm", "Preset 2", "Alt"),
                ],
            };
            var store = new CharacterCreatorStateStore(catalog, CharGenAppearanceState.Default(CharGenDefaults.Male, "Nate"));
            var initial = store.CaptureState("Nate");
            const string initialPresetId = "000100:Fallout4.esm";

            Assert.True(CharGenAppearanceEquality.CanSkipUnchangedRebake(
                appliedState: null,
                appliedModelId: 0,
                currentModelId: 42,
                candidate: initial,
                resolvedInitialPresetId: initialPresetId,
                initialRigMatchesDefaultPreset: true));

            Assert.False(CharGenAppearanceEquality.CanSkipUnchangedRebake(
                appliedState: null,
                appliedModelId: 0,
                currentModelId: 42,
                candidate: initial,
                resolvedInitialPresetId: initialPresetId,
                initialRigMatchesDefaultPreset: false));

            Assert.False(CharGenAppearanceEquality.CanSkipUnchangedRebake(
                appliedState: null,
                appliedModelId: 42,
                currentModelId: 42,
                candidate: initial,
                resolvedInitialPresetId: initialPresetId,
                initialRigMatchesDefaultPreset: true));

            Assert.False(CharGenAppearanceEquality.CanSkipUnchangedRebake(
                appliedState: null,
                appliedModelId: 0,
                currentModelId: 0,
                candidate: initial,
                resolvedInitialPresetId: initialPresetId,
                initialRigMatchesDefaultPreset: true));

            var customized = initial with { HairFormKey = "000300:Fallout4.esm" };
            Assert.False(CharGenAppearanceEquality.CanSkipUnchangedRebake(
                appliedState: null,
                appliedModelId: 0,
                currentModelId: 42,
                candidate: customized,
                resolvedInitialPresetId: initialPresetId,
                initialRigMatchesDefaultPreset: true));

            Assert.True(CharGenAppearanceEquality.CanSkipUnchangedRebake(
                appliedState: customized,
                appliedModelId: 42,
                currentModelId: 42,
                candidate: customized with { PlayerName = "Renamed" },
                resolvedInitialPresetId: initialPresetId,
                initialRigMatchesDefaultPreset: false));

            Assert.False(CharGenAppearanceEquality.CanSkipUnchangedRebake(
                appliedState: customized,
                appliedModelId: 42,
                currentModelId: 99,
                candidate: customized,
                resolvedInitialPresetId: initialPresetId,
                initialRigMatchesDefaultPreset: true));
        }
    }
}
