using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Ui.Looks;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class CharGenSculptTests
{
    private const float Far = 1f;

    [Theory]
    [InlineData(0f)]
    [InlineData(0.37f)]
    [InlineData(-3f)]
    [InlineData(3f)]
    public void Every_total_vanilla_can_reach_is_left_exactly_alone(float total)
    {
        Assert.Equal((total, 0f), FaceMorphAsymmetry.Split(total, 0f));
        Assert.Equal(total, FaceMorphAsymmetry.VertexWeight(total, 0f, 0.04f, Far));
    }

    [Fact]
    public void Extended_totals_rise_smoothly_and_never_pass_the_hard_limit()
    {
        float previous = FaceMorphLimits.SoftLimit(0f);
        for (float total = 0.01f; total <= 8f; total += 0.01f)
        {
            float limited = FaceMorphLimits.SoftLimit(total);
            Assert.InRange(limited, previous, FaceMorphLimits.HardReach);
            Assert.InRange(limited - previous, 0f, 0.0101f);
            Assert.Equal(-limited, FaceMorphLimits.SoftLimit(-total));
            previous = limited;
        }
    }

    [Theory]
    [InlineData(2.5f, 1f, 0f, 3.5f, 0f)]
    [InlineData(2.5f, 2f, 0f, 4f, 0f)]
    [InlineData(-2.5f, -2f, 0f, -4f, 0f)]
    [InlineData(2f, 1.5f, 1f, 3.25f, 0.75f)]
    public void The_hard_limit_covers_the_preset_and_the_sculpt_together(float preset, float position, float asymmetry, float weight, float skew)
    {
        var look = new CharGenPresetAppearance(MorphWeights: [new FaceMorphWeight("NoseFeature1", preset)]);
        var catalog = Catalog() with { MalePresets = [new CharGenPreset("m0", "Zero", "") { Appearance = look }] };
        var state = WithNose(new FaceMorphRegionState(FaceMorphRegion.Nose, 1, position, 0.4f, -0.3f) { Shape = "NoseFeature1", Asymmetry = asymmetry }) with { PresetId = "m0" };
        var total = Assert.Single(FaceMorphWeights.Resolve(state, catalog));
        Assert.Equal(weight, total.Weight, 4);
        Assert.Equal(skew, total.Skew, 4);
        Assert.Equal(0.4f, total.Scale, 4);
        Assert.Equal(-0.3f, total.Angle, 4);
    }

    [Fact]
    public void Asymmetry_moves_the_two_sides_apart_and_leaves_the_midline_still()
    {
        var (weight, skew) = FaceMorphAsymmetry.Split(0.5f, 0.4f);
        Assert.Equal(0.1f, FaceMorphAsymmetry.VertexWeight(weight, skew, -0.05f, Far), 5);
        Assert.Equal(0.5f, FaceMorphAsymmetry.VertexWeight(weight, skew, 0f, Far), 5);
        Assert.Equal(0.9f, FaceMorphAsymmetry.VertexWeight(weight, skew, 0.05f, Far), 5);
        for (float x = 0f; x < 0.03f; x += 0.001f)
        {
            Assert.Equal(-FaceMorphAsymmetry.Side(x), FaceMorphAsymmetry.Side(-x), 5);
            Assert.True(FaceMorphAsymmetry.Side(x + 0.001f) >= FaceMorphAsymmetry.Side(x));
        }
    }

    [Fact]
    public void The_neck_ring_never_moves_and_the_mouth_ring_is_free()
    {
        var (positions, triangles, neck, mouth) = OpenTube();
        var seam = FaceMorphAsymmetry.SeamDistances(positions, triangles);
        foreach (int v in neck)
            Assert.Equal(0f, FaceMorphAsymmetry.VertexWeight(4f, -4f, positions[v * 3], seam[v]));
        foreach (int v in mouth)
            Assert.Equal(1.5f, FaceMorphAsymmetry.VertexWeight(1.5f, 0f, positions[v * 3], seam[v]));
    }

    [Fact]
    public void A_mesh_without_an_open_border_has_nothing_to_lock()
    {
        float[] corners = [0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f];
        int[] tetrahedron = [0, 2, 1, 0, 1, 3, 1, 2, 3, 2, 0, 3];
        Assert.All(FaceMorphAsymmetry.SeamDistances(corners, tetrahedron), distance => Assert.Equal(float.PositiveInfinity, distance));
    }

    [Fact]
    public void Undo_and_redo_replay_a_long_random_session_exactly()
    {
        var catalog = Catalog();
        var creator = new CharacterCreatorController(catalog);
        creator.SetVanillaSafe(false);
        var looks = new List<CharGenAppearanceState> { creator.State };
        var rng = new Random(7);
        Action[] edits =
        [
            () => creator.Randomize(rng),
            () => creator.SetSex(creator.IsFemale ? CharGenDefaults.Male : CharGenDefaults.Female),
            () => creator.PickFaceShape(FaceMorphBrowser.Shapes(catalog, creator.SelectedSex)[rng.Next(3)]),
            () => creator.EditFaceMorph(FaceMorphRegion.Nose, m => m with { Asymmetry = rng.NextSingle() * 4f - 2f, Scale = rng.NextSingle() * 4f - 2f }),
            () => creator.SetExtra(CharGenExtraCategory.Scars, "scar" + rng.Next(3), "color" + rng.Next(3), rng.NextSingle()),
            () => creator.ClearAllExtras(),
            () => creator.SelectPreset("m" + rng.Next(2)),
            () => creator.SetPlayerName("Name" + (char)('A' + rng.Next(26))),
            () => creator.ResetToOpening(),
        ];
        while (looks.Count < 90)
        {
            edits[rng.Next(edits.Length)]();
            creator.EndGesture();
            if (!Same(creator.State, looks[^1])) looks.Add(creator.State);
        }

        for (int i = looks.Count - 2; i >= 0; i--)
        {
            Assert.True(creator.Undo());
            Assert.True(Same(looks[i], creator.State), $"undo step {i}");
        }
        Assert.False(creator.Undo());
        for (int i = 1; i < looks.Count; i++)
        {
            Assert.True(creator.Redo());
            Assert.True(Same(looks[i], creator.State), $"redo step {i}");
        }
        Assert.False(creator.Redo());
    }

    [Fact]
    public void Undo_keeps_the_preset_details_that_the_look_itself_does_not_show()
    {
        var creator = new CharacterCreatorController(Catalog());
        Assert.True(creator.SelectPreset("m1"));
        creator.SetExtra(CharGenExtraCategory.Scars, "scar2", "color2", 0.3f);
        creator.SelectHair("hair");
        Assert.True(creator.Undo());
        Assert.Equal("scar0", creator.GetPresetExtra(CharGenExtraCategory.Scars)?.Id);
        Assert.Equal("scar2", creator.GetExtra(CharGenExtraCategory.Scars)?.Id);
    }

    [Fact]
    public void One_slider_drag_is_one_undo_step_and_a_new_edit_drops_the_redo_steps()
    {
        var creator = new CharacterCreatorController(Catalog());
        Drag(creator, 0.1f, 0.2f, 0.3f);
        Drag(creator, 0.6f, 0.9f);
        Assert.True(creator.Undo());
        Assert.Equal(0.3f, creator.GetFaceMorph(FaceMorphRegion.Nose).Position);
        Assert.True(creator.CanRedo);
        creator.EditFaceMorph(FaceMorphRegion.Nose, m => m with { Angle = 0.5f });
        Assert.False(creator.CanRedo);
        Assert.True(creator.Undo());
        Assert.True(creator.Undo());
        Assert.Equal(0f, creator.GetFaceMorph(FaceMorphRegion.Nose).Position);
        Assert.False(creator.CanUndo);
    }

    [Fact]
    public void The_undo_stack_keeps_only_its_newest_steps()
    {
        var stack = new CharGenUndoStack<string>();
        for (int i = 0; i < CharGenUndoStack<string>.Capacity + 5; i++) stack.Push(i.ToString());
        string current = "now";
        int steps = 0;
        while (stack.TryUndo(current, out var restored))
        {
            current = restored;
            steps++;
        }
        Assert.Equal(CharGenUndoStack<string>.Capacity, steps);
        Assert.Equal("5", current);
    }

    [Fact]
    public void Compare_shows_the_opening_look_without_touching_the_edits()
    {
        CharGenAppearanceState? shown = null;
        var creator = new CharacterCreatorController(Catalog(), onPreview: look => shown = look);
        var opening = creator.State;
        creator.PickFaceShape(FaceMorphBrowser.Shapes(creator.Catalog, creator.SelectedSex)[0]);
        var edited = creator.State;
        creator.SetComparing(true);
        Assert.True(opening.VisualEquals(shown));
        Assert.True(edited.VisualEquals(creator.State));
        creator.SetComparing(false);
        Assert.True(edited.VisualEquals(shown));
        creator.SetComparing(true);
        creator.SelectHair("hair");
        Assert.False(creator.IsComparing);
        creator.SetComparing(true);
        Assert.True(creator.TryConfirm());
        Assert.True(creator.State.VisualEquals(shown));
    }

    [Fact]
    public void Vanilla_safe_clamps_an_extended_face_and_undo_brings_it_back()
    {
        var creator = new CharacterCreatorController(Catalog());
        Assert.True(creator.VanillaSafe);
        creator.EditFaceMorph(FaceMorphRegion.Nose, m => m with { Position = 1.8f });
        Assert.Equal(1f, creator.GetFaceMorph(FaceMorphRegion.Nose).Position);
        creator.SetVanillaSafe(false);
        creator.EditFaceMorph(FaceMorphRegion.Nose, m => m with { Position = 5f, Asymmetry = -1.5f });
        Assert.Equal(2f, creator.GetFaceMorph(FaceMorphRegion.Nose).Position);
        Assert.False(new CharacterCreatorController(Catalog(), creator.State).VanillaSafe);
        creator.SetVanillaSafe(true);
        Assert.Equal((1f, -1f), (creator.GetFaceMorph(FaceMorphRegion.Nose).Position, creator.GetFaceMorph(FaceMorphRegion.Nose).Asymmetry));
        Assert.True(creator.Undo());
        Assert.Equal(2f, creator.GetFaceMorph(FaceMorphRegion.Nose).Position);
        Assert.False(creator.VanillaSafe);
    }

    [Fact]
    public void A_morph_edit_that_also_turns_vanilla_safe_on_is_one_undo_step()
    {
        var creator = new CharacterCreatorController(Catalog());
        creator.SetVanillaSafe(false);
        creator.EditFaceMorph(FaceMorphRegion.Nose, m => m with { Position = 2f });
        creator.EditFaceMorph(FaceMorphRegion.Nose, m => m with { Scale = 0.5f }, vanillaSafe: true);
        Assert.Equal((1f, 0.5f), (creator.GetFaceMorph(FaceMorphRegion.Nose).Position, creator.GetFaceMorph(FaceMorphRegion.Nose).Scale));
        Assert.True(creator.Undo());
        Assert.Equal((2f, 0f), (creator.GetFaceMorph(FaceMorphRegion.Nose).Position, creator.GetFaceMorph(FaceMorphRegion.Nose).Scale));
    }

    [Fact]
    public void Saves_carry_the_new_fields_and_a_vanilla_face_still_writes_the_old_format()
    {
        var plain = new FaceMorphRegionState(FaceMorphRegion.Nose, 1, 0.5f, -0.25f, 0f);
        string saved = Encoding.UTF8.GetString(PlayerBodySave.AppearanceSections(WithNose(plain))[PlayerBodySave.AppearanceSectionName]);
        Assert.Contains("\"Nose\":{\"type\":1,\"position\":0.5,\"scale\":-0.25,\"angle\":0}", saved);

        var sculpted = plain with { Position = 1.75f, Asymmetry = -1.25f, Shape = "NoseFeature2" };
        var restored = PlayerBodySave.ReadAppearance(PlayerBodySave.AppearanceSections(WithNose(sculpted)));
        Assert.Equal(sculpted, restored!.FaceMorphs[FaceMorphRegion.Nose]);

        string hostile = saved.Replace("\"position\":0.5", "\"position\":1e9,\"asymmetry\":-1e9");
        var section = new Dictionary<string, byte[]> { [PlayerBodySave.AppearanceSectionName] = Encoding.UTF8.GetBytes(hostile) };
        var clamped = PlayerBodySave.ReadAppearance(section)!.FaceMorphs[FaceMorphRegion.Nose];
        Assert.Equal((2f, -2f), (clamped.Position, clamped.Asymmetry));
    }

    [Fact]
    public void An_old_save_keeps_the_morph_it_was_drawn_with_when_the_creator_opens_it()
    {
        var catalog = Catalog();
        var old = WithNose(new FaceMorphRegionState(FaceMorphRegion.Nose, 2, 0.5f, 0f, 0f));
        var before = Assert.Single(FaceMorphWeights.Resolve(old, catalog));
        var creator = new CharacterCreatorController(catalog, old);
        Assert.Equal(before, Assert.Single(FaceMorphWeights.Resolve(creator.State, catalog)));
        Assert.Equal("NoseFeature2", creator.GetFaceMorph(FaceMorphRegion.Nose).Shape);
        Assert.Equal("Pug 1", catalog.TypesFor(FaceMorphRegion.Nose)[creator.GetFaceMorph(FaceMorphRegion.Nose).TypeIndex]);
    }

    [Fact]
    public void Choosing_a_shape_label_sculpts_the_morph_with_that_label()
    {
        var catalog = Catalog();
        var creator = new CharacterCreatorController(catalog);
        int roman = catalog.TypesFor(FaceMorphRegion.Nose).ToList().IndexOf("Roman 2");
        creator.SetFaceMorph(FaceMorphRegion.Nose, roman, 0.5f, 0f, 0f);
        Assert.Equal("NoseFeature1", Assert.Single(FaceMorphWeights.Resolve(creator.State, catalog)).Name);
    }

    [Fact]
    public void The_browser_lists_each_real_shape_once_for_the_chosen_sex()
    {
        var male = FaceMorphBrowser.Search(Catalog(), CharGenDefaults.Male, "");
        Assert.Equal(["Eyes: Tired", "Nose: Roman, Pug"], male.Select(c => c.Title + ": " + string.Join(", ", c.Entries.Select(e => e.Title))));
        Assert.Equal("Pug", Assert.Single(Assert.Single(FaceMorphBrowser.Search(Catalog(), CharGenDefaults.Male, " nose PU ")).Entries).Title);
        Assert.Equal("Pretty", FaceMorphBrowser.Search(Catalog(), CharGenDefaults.Female, "pret")[0].Entries[0].Title);
        Assert.Empty(FaceMorphBrowser.Search(Catalog(), CharGenDefaults.Male, "pretty"));
        Assert.Empty(FaceMorphBrowser.Search(Catalog(), CharGenDefaults.Male, "rested"));
    }

    [Fact]
    public void Each_sex_keeps_its_own_opening_skin_layers_through_edits_and_sex_swaps()
    {
        CharGenPreset Preset(string id, string scar) => new(id, "Zero", "") { Appearance = new CharGenPresetAppearance(Extras: [Scar(scar), Scar(scar + "-small")]) };
        CharGenExtraOption Option(string scar, bool female) => new(scar, scar, CharGenExtraCategory.Scars, 0, Female: female);
        var catalog = Catalog() with
        {
            MalePresets = [Preset("m0", "his")],
            FemalePresets = [Preset("f0", "hers")],
            Extras = [Option("his", false), Option("his-small", false), Option("hers", true), Option("hers-small", true), Option("cut", true)],
        };
        var creator = new CharacterCreatorController(catalog, catalog.OpeningLook(CharGenDefaults.Male));
        void Wears(params string[] scars) => Assert.Equal(scars, creator.State.Extras.Select(layer => layer.Id));
        void Shows(bool opening, params string[] scars)
        {
            Wears(scars);
            Assert.Equal(opening, catalog.IsOpeningLook(creator.State));
        }
        Shows(true, "his", "his-small");
        Assert.True(creator.SetSex(CharGenDefaults.Female));
        Shows(true, "hers", "hers-small");
        Assert.True(creator.SetSex(CharGenDefaults.Male));
        Shows(true, "his", "his-small");
        creator.EditFaceMorph(FaceMorphRegion.Nose, m => m with { TypeIndex = 1, Position = 1f });
        Shows(false, "his", "his-small");
        Assert.True(creator.SetSex(CharGenDefaults.Female));
        // FO4 4.6 spouse-appearance parity: each spouse keeps their own independent face morphs on sex swap,
        // so editing the male nose leaves the unedited female spouse on her opening look until she is edited.
        Shows(true, "hers", "hers-small");
        creator.SetExtra(CharGenExtraCategory.Scars, "cut", "color0", 1f);
        Shows(false, "cut");
        Assert.True(creator.SetSex(CharGenDefaults.Male));
        Shows(false, "his", "his-small");
        Assert.True(creator.SetSex(CharGenDefaults.Female));
        Shows(false, "cut");
        while (creator.Undo()) { }
        Shows(true, "his", "his-small");
        creator.SetExtra(CharGenExtraCategory.Scars, "his-small", "color0", 1f);
        Assert.True(creator.SetSex(CharGenDefaults.Female));
        Assert.True(creator.SelectPreset("f0"));
        Wears("hers", "hers-small");
        Assert.True(creator.SetSex(CharGenDefaults.Male));
        Wears("his-small");
        creator.SetExtra(CharGenExtraCategory.Scars, "his", Scar("his").ColorFormKey, Scar("his").Opacity);
        Wears("his", "his-small");
        creator.ClearAllExtras();
        Assert.True(creator.SetSex(CharGenDefaults.Female));
        Wears("hers", "hers-small");
        Assert.True(creator.SetSex(CharGenDefaults.Male));
        Wears();
        Assert.Equal("m0", catalog.PresetOf(catalog.OpeningLook(CharGenDefaults.Male))?.Id);
        Assert.False(catalog.IsOpeningLook(creator.State with { Extras = [] }));
    }

    private static void Drag(CharacterCreatorController creator, params float[] positions)
    {
        foreach (float position in positions)
            creator.EditFaceMorph(FaceMorphRegion.Nose, m => m with { Position = position });
        creator.EndGesture();
    }

    private static bool Same(CharGenAppearanceState a, CharGenAppearanceState b) => a.VisualEquals(b) && a.PlayerName == b.PlayerName;

    private static CharGenAppearanceState WithNose(FaceMorphRegionState nose) => CharGenAppearanceState.Default() with
    {
        FaceMorphs = new Dictionary<FaceMorphRegion, FaceMorphRegionState> { [FaceMorphRegion.Nose] = nose },
    };

    private static (float[] Positions, int[] Triangles, List<int> Neck, List<int> Mouth) OpenTube()
    {
        const int sides = 12, rings = 6;
        var positions = new List<float>();
        for (int ring = 0; ring < rings; ring++)
        {
            for (int side = 0; side <= sides; side++)
            {
                double angle = Math.PI * 2 * (side % sides) / sides;
                positions.AddRange([0.08f * (float)Math.Cos(angle), 0.05f * ring, 0.08f * (float)Math.Sin(angle) - 0.03f * ring]);
            }
        }
        var triangles = new List<int>();
        for (int ring = 0; ring < rings - 1; ring++)
        {
            for (int side = 0; side < sides; side++)
            {
                int a = ring * (sides + 1) + side, b = a + sides + 1;
                triangles.AddRange([a, a + 1, b, a + 1, b + 1, b]);
            }
        }
        var rim = Enumerable.Range(0, sides + 1).ToList();
        return (positions.ToArray(), triangles.ToArray(), rim, rim.Select(v => v + (rings - 1) * (sides + 1)).ToList());
    }

    private static CharGenCatalog Catalog()
    {
        FaceShapeOption[] male =
        [
            new(FaceMorphRegion.Eyes, "Rested 1", "BaseM"), new(FaceMorphRegion.Eyes, "Tired 1", "EyesFeature1"),
            new(FaceMorphRegion.Nose, "Handsome 1", "BaseM"), new(FaceMorphRegion.Nose, "Roman 1", "NoseFeature1"),
            new(FaceMorphRegion.Nose, "Roman 2", "NoseFeature1"), new(FaceMorphRegion.Nose, "Pug 1", "NoseFeature2"),
        ];
        FaceShapeOption[] female =
        [
            new(FaceMorphRegion.Eyes, "Rested 1", "BaseF"), new(FaceMorphRegion.Eyes, "Tired 1", "EyesFeature1"),
            new(FaceMorphRegion.Nose, "Prominent 1", "BaseF"), new(FaceMorphRegion.Nose, "Pretty 1", "NoseFeature1"),
            new(FaceMorphRegion.Nose, "Large 1", "NoseFeature2"),
        ];
        Dictionary<FaceMorphRegion, IReadOnlyList<string>> Column(Func<FaceShapeOption, string> pick) =>
            male.Concat(female).GroupBy(shape => shape.Region).ToDictionary(
                group => group.Key, group => (IReadOnlyList<string>)group.Select(pick).Distinct().ToList());
        var preset = new CharGenPresetAppearance(Extras: [Scar("scar0"), Scar("scar1")]);
        return new CharGenCatalog(
            [new("m0", "Zero", ""), new("m1", "One", "") { Appearance = preset }], [new("f0", "Zero", "")], [], [], [], [], [], [], Column(shape => shape.Name))
        {
            FaceRegionMorphs = Column(shape => shape.Morph),
            MaleFaceShapes = male,
            FemaleFaceShapes = female,
        };
    }

    private static CharGenExtraLayer Scar(string id) => new(id, CharGenExtraCategory.Scars, "color0", 1f);
}
