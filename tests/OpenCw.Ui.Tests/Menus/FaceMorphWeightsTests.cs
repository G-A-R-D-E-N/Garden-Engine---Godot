using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Looks;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class FaceMorphWeightsTests
{
    [Fact]
    public void Resolve_combines_preset_tri_weights_with_sculpt_deltas()
    {
        var catalog = CatalogWithPresetWeights();
        var state = StateWithSculpt();
        var weights = FaceMorphWeights.Resolve(state, catalog);
        Assert.Equal(2, weights.Count);
        Assert.Contains(weights, w => w.Name == "NoseBridgeHigh" && Math.Abs(w.Weight - 0.9f) < 0.0001f);
        Assert.Contains(weights, w => w.Name == "ChinForward" && Math.Abs(w.Weight - (-0.2f)) < 0.0001f);
    }

    [Fact]
    public void Resolve_skips_zero_sculpt_and_unknown_regions()
    {
        var catalog = CatalogWithPresetWeights();
        var state = CharGenAppearanceState.Default() with
        {
            FaceMorphs = new Dictionary<FaceMorphRegion, FaceMorphRegionState>
            {
                [FaceMorphRegion.Nose] = new FaceMorphRegionState(FaceMorphRegion.Nose, 0, 0f, 0f, 0f),
                [FaceMorphRegion.Ears] = new FaceMorphRegionState(FaceMorphRegion.Ears, 0, 0.5f, 0f, 0f),
            },
        };
        var weights = FaceMorphWeights.Resolve(state, catalog);
        Assert.DoesNotContain(weights, w => w.Name == "NoseBridgeHigh");
        Assert.DoesNotContain(weights, w => w.Name == "EarOut");
    }

    [Fact]
    public void Resolve_uses_selected_preset_only()
    {
        var catalog = CatalogWithPresetWeights();
        var state = CharGenAppearanceState.Default() with { PresetId = "preset_other" };
        var weights = FaceMorphWeights.Resolve(state, catalog);
        Assert.Empty(weights);
    }

    [Fact]
    public void Resolve_from_region_maps_reads_sculpt_only()
    {
        var morphs = new Dictionary<FaceMorphRegion, FaceMorphRegionState>
        {
            [FaceMorphRegion.Nose] = new FaceMorphRegionState(FaceMorphRegion.Nose, 1, 0.3f, -0.1f, 0f),
        };
        var regions = new Dictionary<FaceMorphRegion, IReadOnlyList<string>>
        {
            [FaceMorphRegion.Nose] = new[] { "NoseBridgeHigh", "NoseWide" },
        };
        var weights = FaceMorphWeights.Resolve(morphs, regions);
        var only = Assert.Single(weights);
        Assert.Equal("NoseWide", only.Name);
        Assert.Equal(0.3f, only.Weight, 4);
        Assert.Equal(-0.1f, only.Scale, 4);
        Assert.Equal(0f, only.Angle, 4);
    }

    [Fact]
    public void Resolve_keeps_position_scale_and_angle_separate_without_canceling()
    {
        var morphs = new Dictionary<FaceMorphRegion, FaceMorphRegionState>
        {
            [FaceMorphRegion.Nose] = new FaceMorphRegionState(FaceMorphRegion.Nose, 0, 0.6f, -0.6f, 0.4f),
        };
        var regions = new Dictionary<FaceMorphRegion, IReadOnlyList<string>>
        {
            [FaceMorphRegion.Nose] = new[] { "NoseBridgeHigh" },
        };
        var only = Assert.Single(FaceMorphWeights.Resolve(morphs, regions));
        Assert.Equal(0.6f, only.Weight, 4);
        Assert.Equal(-0.6f, only.Scale, 4);
        Assert.Equal(0.4f, only.Angle, 4);
    }

    [Fact]
    public void TransformRegionVertex_applies_orthogonal_scale_and_angle_locked_at_seam()
    {
        var offset = (X: 0f, Y: 0.1f, Z: 0f);
        var lateral = (X: 1f, Y: 0f, Z: 0f);
        var scaled = FaceMorphWeights.TransformRegionVertex(offset, 1f, 0f, 1f, 1f, lateral);
        Assert.Equal(0.1f * (1f + FaceMorphWeights.MaxSculptScaleRatio), scaled.Y, 5);
        Assert.Equal(0f, scaled.Z, 5);

        var rotated = FaceMorphWeights.TransformRegionVertex(offset, 0f, 1f, 1f, 1f, lateral);
        float rotatedLen = MathF.Sqrt(rotated.X * rotated.X + rotated.Y * rotated.Y + rotated.Z * rotated.Z);
        Assert.Equal(0.1f, rotatedLen, 5);
        Assert.True(MathF.Abs(rotated.Z) > 0.01f);

        var locked = FaceMorphWeights.TransformRegionVertex(offset, 1f, 1f, 1f, 0f, lateral);
        Assert.Equal(offset, locked);

        var scaleOnly = FaceMorphWeights.Resolve(
            new Dictionary<FaceMorphRegion, FaceMorphRegionState> { [FaceMorphRegion.Chin] = new(FaceMorphRegion.Chin, 0, 0f, 0.5f, 0f) },
            new Dictionary<FaceMorphRegion, IReadOnlyList<string>> { [FaceMorphRegion.Chin] = new[] { "ChinForward" } });
        Assert.Equal(0f, Assert.Single(scaleOnly).Weight, 4);
        Assert.Equal(0.5f, Assert.Single(scaleOnly).Scale, 4);
        Assert.True(Assert.Single(scaleOnly).IsActive);
    }

    [Fact]
    public void FromPresetWeights_derives_sculpt_from_tri_weights()
    {
        var regions = new Dictionary<FaceMorphRegion, IReadOnlyList<string>>
        {
            [FaceMorphRegion.Nose] = new[] { "NoseBridgeHigh", "NoseWide" },
            [FaceMorphRegion.Chin] = new[] { "ChinForward" },
        };
        var types = new Dictionary<FaceMorphRegion, IReadOnlyList<string>>
        {
            [FaceMorphRegion.Nose] = new[] { "High Bridge", "Wide" },
            [FaceMorphRegion.Chin] = new[] { "Forward" },
        };
        var morphs = FaceMorphWeights.FromPresetWeights(
            new[] { new FaceMorphWeight("NoseWide", 0.6f), new FaceMorphWeight("ChinForward", -0.2f), new FaceMorphWeight("Unknown", 1f) },
            regions,
            types);
        Assert.Equal(2, morphs.Count);
        Assert.Equal(1, morphs[FaceMorphRegion.Nose].TypeIndex);
        Assert.Equal(0.6f, morphs[FaceMorphRegion.Nose].Position, 4);
        Assert.Equal(-0.2f, morphs[FaceMorphRegion.Chin].Position, 4);
    }

    [Fact]
    public void Preset_with_derived_face_morphs_does_not_double_count_tri_weights()
    {
        var catalog = CatalogWithPresetWeights() with
        {
            MalePresets = new[]
            {
                new CharGenPreset("preset_m1", "Preset 1", "Test preset")
                {
                    Appearance = new CharGenPresetAppearance(
                        MorphWeights: new[] { new FaceMorphWeight("NoseBridgeHigh", 0.5f) },
                        FaceMorphs: new Dictionary<FaceMorphRegion, FaceMorphRegionState>
                        {
                            [FaceMorphRegion.Nose] = new FaceMorphRegionState(FaceMorphRegion.Nose, 0, 0.5f, 0f, 0f),
                        }),
                },
            },
        };
        var state = CharGenAppearanceState.Default() with
        {
            PresetId = "preset_m1",
            FaceMorphs = new Dictionary<FaceMorphRegion, FaceMorphRegionState>
            {
                [FaceMorphRegion.Nose] = new FaceMorphRegionState(FaceMorphRegion.Nose, 0, 0.5f, 0f, 0f),
            },
        };
        var weights = FaceMorphWeights.Resolve(state, catalog);
        var only = Assert.Single(weights);
        Assert.Equal(0.5f, only.Weight, 4);
    }

    [Fact]
    public void Preset_selection_applies_face_morphs_from_preset_appearance()
    {
        CharGenAppearanceState? preview = null;
        var catalog = CatalogWithPresetWeights() with
        {
            MalePresets = new[]
            {
                new CharGenPreset("preset_m1", "Preset 1", "Test preset")
                {
                    Appearance = new CharGenPresetAppearance(
                        FaceMorphs: new Dictionary<FaceMorphRegion, FaceMorphRegionState>
                        {
                            [FaceMorphRegion.Nose] = new FaceMorphRegionState(FaceMorphRegion.Nose, 1, 0.4f, 0f, 0f),
                        }),
                },
            },
        };
        var creator = new CharacterCreatorController(catalog, onPreview: s => preview = s);
        Assert.True(creator.SelectPreset("preset_m1"));
        Assert.NotNull(preview);
        Assert.Equal(1, preview!.FaceMorphs[FaceMorphRegion.Nose].TypeIndex);
        Assert.Equal(0.4f, preview.FaceMorphs[FaceMorphRegion.Nose].Position);
    }

    [Fact]
    public void Save_roundtrip_preserves_tri_morph_weights_through_face_morphs()
    {
        var catalog = CatalogWithPresetWeights();
        var state = StateWithSculpt();
        var sections = PlayerBodySave.AppearanceSections(state);
        var restored = PlayerBodySave.ReadAppearance(sections);
        Assert.NotNull(restored);
        var before = FaceMorphWeights.Resolve(state, catalog);
        var after = FaceMorphWeights.Resolve(restored!, catalog);
        Assert.Equal(before.Count, after.Count);
        Assert.All(before, expected =>
        {
            var actual = Assert.Single(after, w => w.Name == expected.Name);
            Assert.Equal(expected.Weight, actual.Weight, 4);
        });
    }

    [Fact]
    public void Resolve_names_the_morph_file_of_the_chosen_sex()
    {
        var catalog = CatalogWithPresetWeights() with { MaleFaceMorphTri = "male.tri", FemaleFaceMorphTri = "female.tri" };
        Assert.All(FaceMorphWeights.Resolve(StateWithSculpt(), catalog), w => Assert.Equal("male.tri", w.TriPath));
        var female = StateWithSculpt() with { Sex = "female" };
        Assert.All(FaceMorphWeights.Resolve(female, catalog), w => Assert.Equal("female.tri", w.TriPath));
    }

    [Fact]
    public void Chargen_tri_comes_from_the_face_head_part()
    {
        var parts = new[]
        {
            Part(partType: 2, new HeadPartTri(2, "meshes/eyes.tri")),
            Part(partType: 1, new HeadPartTri(1, "meshes/head.tri"), new HeadPartTri(2, "meshes/headchargen.tri")),
        };
        Assert.Equal("meshes/headchargen.tri", CharGenRadicleReader.ChargenTriFor(parts));
        Assert.Null(CharGenRadicleReader.ChargenTriFor(new[] { Part(partType: 1, new HeadPartTri(1, "meshes/head.tri")) }));
    }

    private static HeadPart Part(uint partType, params HeadPartTri[] tris) => new(
        default, "part", string.Empty, 0, partType, null, null, null, null, Array.Empty<FormKey>(), tris);

    private static CharGenCatalog CatalogWithPresetWeights() => new(
        MalePresets: new[]
        {
            new CharGenPreset("preset_m1", "Preset 1", "Test preset")
            {
                Appearance = new CharGenPresetAppearance(
                    MorphWeights: new[]
                    {
                        new FaceMorphWeight("NoseBridgeHigh", 0.5f),
                        new FaceMorphWeight("ChinForward", -0.2f),
                    }),
            },
            new CharGenPreset("preset_other", "Other", "Other preset"),
        },
        FemalePresets: Array.Empty<CharGenPreset>(),
        Hairstyles: Array.Empty<CharGenHeadPartOption>(),
        Eyebrows: Array.Empty<CharGenHeadPartOption>(),
        FacialHair: Array.Empty<CharGenHeadPartOption>(),
        HairColors: Array.Empty<CharGenColorSwatch>(),
        TintColors: Array.Empty<CharGenColorSwatch>(),
        Extras: Array.Empty<CharGenExtraOption>(),
        FaceRegionTypes: new Dictionary<FaceMorphRegion, IReadOnlyList<string>>())
    {
        FaceRegionMorphs = new Dictionary<FaceMorphRegion, IReadOnlyList<string>>
        {
            [FaceMorphRegion.Nose] = new[] { "NoseBridgeHigh", "NoseWide" },
            [FaceMorphRegion.Chin] = new[] { "ChinForward" },
        },
    };

    [Fact]
    public void Preset_selection_clamps_face_morphs_to_catalog_types()
    {
        var catalog = CatalogWithPresetWeights() with
        {
            MalePresets = new[]
            {
                new CharGenPreset("preset_m1", "Preset 1", "Test preset")
                {
                    Appearance = new CharGenPresetAppearance(
                        FaceMorphs: new Dictionary<FaceMorphRegion, FaceMorphRegionState>
                        {
                            [FaceMorphRegion.Nose] = new FaceMorphRegionState(FaceMorphRegion.Nose, 1, 0.4f, 0f, 0f),
                        }),
                },
            },
        };
        var creator = new CharacterCreatorController(catalog);
        creator.SetFaceMorph(FaceMorphRegion.Nose, 0, 0f, 0f, 0f);
        Assert.True(creator.SelectPreset("preset_m1"));
        var nose = creator.GetFaceMorph(FaceMorphRegion.Nose);
        Assert.Equal(1, nose.TypeIndex);
        Assert.Equal(0.4f, nose.Position, 4);
    }

    private static CharGenAppearanceState StateWithSculpt() => CharGenAppearanceState.Default() with
    {
        PresetId = "preset_m1",
        FaceMorphs = new Dictionary<FaceMorphRegion, FaceMorphRegionState>
        {
            [FaceMorphRegion.Nose] = new FaceMorphRegionState(FaceMorphRegion.Nose, 0, 0.4f, 0f, 0f),
            [FaceMorphRegion.Chin] = new FaceMorphRegionState(FaceMorphRegion.Chin, 0, 0f, 0f, 0f),
        },
    };
}
