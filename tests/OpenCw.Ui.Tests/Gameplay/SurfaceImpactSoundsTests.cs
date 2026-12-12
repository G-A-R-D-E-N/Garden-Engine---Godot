using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class SurfaceImpactSoundsTests
{
    const string Mat = "000001:Test.esm";
    const string Parent = "000002:Test.esm";
    const string Set = "000010:Test.esm";
    const string ImpactA = "000011:Test.esm";
    const string ImpactB = "000012:Test.esm";
    const string SoundA = "000020:Test.esm";
    const string SoundB = "000021:Test.esm";
    const string SoundAlt = "000022:Test.esm";
    const string Fsts = "000100:Test.esm";
    const string FstpWalk = "000101:Test.esm";
    const string FstpLand = "000102:Test.esm";
    const string Ltex = "000200:Test.esm";
    const string Mato = "000201:Test.esm";

    static FakeRecordReader Feed()
    {
        var reader = new FakeRecordReader();
        reader.Add(Mat, "MATT");
        reader.Records[Mat].Scalars["MATT\\MaterialParent"] = Parent;
        reader.Add(Parent, "MATT");
        var impactA = reader.Add(ImpactA, "IPCT");
        impactA.Scalars["IPCT\\MaterialType"] = Mat;
        impactA.Scalars["IPCT\\Sound1"] = SoundA;
        impactA.Scalars["IPCT\\Sound2"] = SoundAlt;
        impactA.Scalars["IPCT\\SoundLevel"] = "2.5";
        var impactB = reader.Add(ImpactB, "IPCT");
        impactB.Scalars["IPCT\\MaterialType"] = Parent;
        impactB.Scalars["IPCT\\Sound1"] = SoundB;
        impactB.Scalars["IPCT\\SoundLevel"] = "1";
        var set = reader.Add(Set, "IPDS");
        set.Lists["IPDS\\Material"] = [Parent, Mat];
        set.Lists["IPDS\\Impact"] = [ImpactB, ImpactA];
        var fsts = reader.Add(Fsts, "FSTS", "DefaultFootstepSet");
        fsts.Lists["FSTS\\Walking"] = [FstpWalk];
        fsts.Lists["FSTS\\Landing"] = [FstpLand];
        var walk = reader.Add(FstpWalk, "FSTP");
        walk.Scalars["FSTP\\ImpactDataSet"] = Set;
        walk.Scalars["FSTP\\Tag"] = "walk";
        var land = reader.Add(FstpLand, "FSTP");
        land.Scalars["FSTP\\ImpactDataSet"] = Set;
        land.Scalars["FSTP\\Tag"] = "land";
        var ltex = reader.Add(Ltex, "LTEX");
        ltex.Scalars["LTEX\\MaterialType"] = Mat;
        var mato = reader.Add(Mato, "MATO");
        mato.Scalars["MATO\\MaterialType"] = Mat;
        return reader;
    }

    [Fact]
    public void Exact_material_wins_over_parent_entry()
    {
        var facts = new SurfaceImpactSounds(Feed()).ImpactSetOf(Set, Mat);
        Assert.NotNull(facts);
        Assert.Equal(SoundA, facts!.Sound);
        Assert.Equal(SoundAlt, facts.Sound2);
        Assert.Equal(2.5, facts.SoundLevel);
    }

    [Fact]
    public void Child_material_walks_parent_chain()
    {
        var reader = Feed();
        var child = "000003:Test.esm";
        reader.Add(child, "MATT");
        reader.Records[child].Scalars["MATT\\MaterialParent"] = Parent;
        Assert.Equal(SoundB, new SurfaceImpactSounds(reader).ImpactSetOf(Set, child)!.Sound);
    }

    [Fact]
    public void Unknown_material_has_no_impact_without_explicit_default()
    {
        Assert.Null(new SurfaceImpactSounds(Feed()).ImpactSetOf(Set, "000999:Test.esm"));
    }

    [Fact]
    public void Empty_material_entry_is_the_explicit_default_for_missing_material()
    {
        var reader = Feed();
        var defaultSet = "000013:Test.esm";
        var set = reader.Add(defaultSet, "IPDS");
        set.Lists["IPDS\\Material"] = ["", Parent];
        set.Lists["IPDS\\Impact"] = [ImpactA, ImpactB];
        var sounds = new SurfaceImpactSounds(reader);
        Assert.Equal(SoundA, sounds.ImpactSetOf(defaultSet, null)!.Sound);
        Assert.Equal(SoundA, sounds.ImpactSetOf(defaultSet, "")!.Sound);
        Assert.Equal(SoundB, sounds.ImpactSetOf(defaultSet, Parent)!.Sound);
        Assert.Null(sounds.ImpactSetOf(defaultSet, "000999:Test.esm"));
    }

    [Fact]
    public void Empty_material_row_preserves_impact_pair_alignment()
    {
        var reader = Feed();
        var gappedSet = "000014:Test.esm";
        var set = reader.Add(gappedSet, "IPDS");
        set.Lists["IPDS\\Material"] = ["", Mat];
        set.Lists["IPDS\\Impact"] = [ImpactB, ImpactA];
        var sounds = new SurfaceImpactSounds(reader);
        Assert.Equal(SoundA, sounds.ImpactSetOf(gappedSet, Mat)!.Sound);
        Assert.Equal(SoundB, sounds.ImpactSetOf(gappedSet, null)!.Sound);
    }

    [Fact]
    public void Zero_local_material_row_preserves_impact_pair_alignment()
    {
        var reader = Feed();
        var gappedSet = "000015:Test.esm";
        var set = reader.Add(gappedSet, "IPDS");
        set.Lists["IPDS\\Material"] = ["000000:Test.esm", Mat];
        set.Lists["IPDS\\Impact"] = [ImpactB, ImpactA];
        var sounds = new SurfaceImpactSounds(reader);
        Assert.Equal(SoundA, sounds.ImpactSetOf(gappedSet, Mat)!.Sound);
        Assert.Equal(SoundB, sounds.ImpactSetOf(gappedSet, null)!.Sound);
    }

    [Fact]
    public void Unmatched_combat_material_without_default_has_no_impact()
    {
        var combatSet = "000016:Test.esm";
        var reader = Feed();
        var set = reader.Add(combatSet, "IPDS");
        set.Lists["IPDS\\Material"] = [Mat];
        set.Lists["IPDS\\Impact"] = [ImpactA];
        var sounds = new SurfaceImpactSounds(reader);
        Assert.Null(sounds.ImpactSetOf(combatSet, Parent));
        Assert.Null(sounds.ImpactSetOf(combatSet, null));
        Assert.Equal(SoundA, sounds.ImpactSetOf(combatSet, Mat)!.Sound);
    }

    [Fact]
    public void Walking_step_resolves_through_fstp_and_ipds()
    {
        var rows = new SurfaceImpactSounds(Feed()).StepsFor(Mat, FootstepCategory.Walking);
        Assert.Single(rows);
        Assert.Equal("walk", rows[0].Tag);
        Assert.Equal(SoundA, rows[0].Sound);
        Assert.Equal(2.5, rows[0].SoundLevel);
    }

    [Fact]
    public void Landing_step_uses_landing_gait()
    {
        var rows = new SurfaceImpactSounds(Feed()).StepsFor(Mat, FootstepCategory.Landing);
        Assert.Single(rows);
        Assert.Equal("land", rows[0].Tag);
    }

    [Fact]
    public void Sprint_falls_back_to_walking_when_gait_empty()
    {
        var rows = new SurfaceImpactSounds(Feed()).StepsFor(Mat, FootstepCategory.Sprinting);
        Assert.Single(rows);
        Assert.Equal(FstpWalk, rows[0].Step);
    }

    [Fact]
    public void Material_of_resolves_ltex_and_mato()
    {
        var sounds = new SurfaceImpactSounds(Feed());
        Assert.Equal(Mat, sounds.MaterialOf(Ltex));
        Assert.Equal(Mat, sounds.MaterialOf(Mato));
        Assert.Equal(Mat, sounds.MaterialOf(Mat));
    }

    [Fact]
    public void Jump_and_land_categories_and_fallbacks()
    {
        Assert.Equal(FootstepCategory.Landing, FootstepRules.CategoryOf(false, false, false, true, true));
        Assert.Equal(FootstepCategory.Jumping, FootstepRules.CategoryOf(false, false, false, true, false));
        Assert.Equal(FootstepCategory.Walking, FootstepRules.FallbackCategory(FootstepCategory.Jumping));
        Assert.Equal(FootstepCategory.Running, FootstepRules.FallbackCategory(FootstepCategory.Landing));
        Assert.Equal(0.0, FootstepRules.IntervalSeconds(FootstepCategory.Landing));
    }

    [Fact]
    public void Sound_level_scales_loudness_and_clamps()
    {
        Assert.Equal(20f, FootstepRules.ScaledLoudness(8f, 2.5));
        Assert.Equal(8f, FootstepRules.ScaledLoudness(8f, null));
        Assert.Equal(8f, FootstepRules.ScaledLoudness(8f, 0));
        Assert.Equal(64f, FootstepRules.ScaledLoudness(8f, 100));
        Assert.Equal(0f, FootstepRules.ScaledLoudness(0f, 2));
    }
}

}
