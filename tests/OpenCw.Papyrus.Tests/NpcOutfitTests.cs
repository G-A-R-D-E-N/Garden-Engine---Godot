using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public class NpcOutfitTests
{
    private static NpcVisualPart Part(string mesh, uint slots, NpcVisualSource source) => new(mesh, slots, source);

    private static ArmorAddons Armor(params NpcVisualPart[] parts) => new(parts, parts.Aggregate(0u, (mask, part) => mask | part.BipedSlots), []);

    [Fact]
    public void ANewOutfitReplacesTheOldClothesAndBringsBackUncoveredSkin()
    {
        var visual = new NpcVisual(default, null, null, true, null, null,
        [
            Part("face", 0, NpcVisualSource.FaceGen),
            Part("hands", 0x10, NpcVisualSource.Skin),
            Part("old-dress", 0x8, NpcVisualSource.Outfit),
        ], null, []);
        var skin = Armor(Part("body", 0x8, NpcVisualSource.Outfit), Part("hands", 0x10, NpcVisualSource.Outfit), Part("scalp", 0x1, NpcVisualSource.Outfit));

        var gloved = NpcOutfitSwap.Apply(visual, skin, [Armor(Part("gloves", 0x10, NpcVisualSource.Outfit), Part("hat", 0x1, NpcVisualSource.Outfit))]);

        Assert.Equal(["face", "body", "gloves"], gloved.Parts.Select(part => part.MeshEntry));
        Assert.Equal(["face", "body", "hands"], NpcOutfitSwap.Apply(visual, skin, []).Parts.Select(part => part.MeshEntry));
    }

    [Theory]
    [InlineData(true, "", "A", true)]
    [InlineData(true, "A", "B", true)]
    [InlineData(true, "A", null, true)]
    [InlineData(true, "A", "A", false)]
    [InlineData(true, "", null, false)]
    [InlineData(false, "", "A", false)]
    public void ALoadedActorIsRedressedOnlyWhenWhatItWearsIsOutOfDate(bool enabled, string worn, string? wanted, bool redress) =>
        Assert.Equal(redress, NpcOutfitSwap.NeedsRedress(enabled, worn, wanted));

    [Fact]
    public void AScriptedOutfitSurvivesSaveAndLoadAndOldSavesStillRead()
    {
        var source = new ActorRuntimeOverlay();
        source.SetOutfit("00000014:Example.esm", "00000099:Example.esm");
        var restored = new ActorRuntimeOverlay();
        restored.SetOutfit("stale", "00000001:Example.esm");

        restored.RestoreOutfits(ActorRuntimeSave.ReadOutfits(ActorRuntimeSave.Sections(source)));

        Assert.Equal("00000099:Example.esm", restored.OutfitOf("00000014:Example.esm"));
        Assert.Null(restored.OutfitOf("stale"));
        var old = new Dictionary<string, byte[]> { [ActorRuntimeSave.SectionName] = Encoding.UTF8.GetBytes("""{"version":1,"aiOff":[]}""") };
        Assert.Empty(ActorRuntimeSave.ReadOutfits(old));
        restored.SetOutfit("00000014:Example.esm", null);
        Assert.Empty(ActorRuntimeSave.Sections(restored));
    }

    [Fact]
    public void AScriptedGhostSurvivesSaveAndLoadAndOldSavesStillRead()
    {
        var source = new ActorRuntimeOverlay();
        source.SetGhost("00000014:Example.esm", true);
        source.SetGhost("00000015:Example.esm", false);
        var restored = new ActorRuntimeOverlay();
        restored.SetGhost("stale", true);

        restored.RestoreGhosts(ActorRuntimeSave.ReadGhosts(ActorRuntimeSave.Sections(source)));

        Assert.True(restored.IsGhost("00000014:Example.esm"));
        Assert.False(restored.IsGhost("00000015:Example.esm"));
        Assert.False(restored.IsGhost("stale"));
        var old = new Dictionary<string, byte[]> { [ActorRuntimeSave.SectionName] = Encoding.UTF8.GetBytes("""{"version":1,"aiOff":[]}""") };
        Assert.Empty(ActorRuntimeSave.ReadGhosts(old));
    }

    [Fact]
    public void AScriptedMovementStyleSurvivesSaveAndLoadAndOldSavesStillRead()
    {
        var source = new ActorRuntimeOverlay();
        source.SetAnimStyle("00000014:Example.esm", new ActorAnimStyle("00000099:Example.esm", null));
        var restored = new ActorRuntimeOverlay();
        restored.SetAnimStyle("stale", new ActorAnimStyle(null, "00000001:Example.esm"));

        restored.RestoreAnimStyles(ActorRuntimeSave.ReadAnimStyles(ActorRuntimeSave.Sections(source)));

        Assert.Equal(new ActorAnimStyle("00000099:Example.esm", null), restored.AnimStyleOf("00000014:Example.esm"));
        Assert.Equal(default, restored.AnimStyleOf("stale"));
        var old = new Dictionary<string, byte[]> { [ActorRuntimeSave.SectionName] = Encoding.UTF8.GetBytes("""{"version":1,"aiOff":[]}""") };
        Assert.Empty(ActorRuntimeSave.ReadAnimStyles(old));
        restored.SetAnimStyle("00000014:Example.esm", default);
        Assert.Empty(ActorRuntimeSave.Sections(restored));
    }
}
