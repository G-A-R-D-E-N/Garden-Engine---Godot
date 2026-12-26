using OpenCommonwealth.Editor.Forms;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Editor.Tests.Forms;

public sealed class ObjectWindowIndexTests
{
    private static ObjectWindowIndex CreateSampleIndex()
    {
        var index = new ObjectWindowIndex();
        index.AddRange([
            new ObjectWindowRecord(new FormKey("Fallout4.esm", 0x00001A), "NPC_", "PrestonGarvey", "Preston Garvey", "Fallout4.esm"),
            new ObjectWindowRecord(new FormKey("Fallout4.esm", 0x00002B), "WEAP", "LaserMusket", "Laser Musket", "Fallout4.esm"),
            new ObjectWindowRecord(new FormKey("MyMod.esp", 0x000800), "WEAP", "CustomPlasmaRifle", "Plasma Prototype", "MyMod.esp", IsModified: true),
            new ObjectWindowRecord(new FormKey("MyMod.esp", 0x000801), "STAT", "SanctuarySignPost", "Sign Post", "MyMod.esp", IsModified: true, IsOverride: true),
            new ObjectWindowRecord(new FormKey("Fallout4.esm", 0x000100), "CELL", "SanctuaryHillsExt", "Sanctuary Hills", "Fallout4.esm"),
            new ObjectWindowRecord(new FormKey("Fallout4.esm", 0x000200), "QUST", "Min01", "Out of the Fire", "Fallout4.esm"),
        ]);
        return index;
    }

    [Fact]
    public void Categorize_MapsStandardSignatures()
    {
        Assert.Equal(ObjectWindowIndex.CategoryActors, ObjectWindowIndex.Categorize("NPC_"));
        Assert.Equal(ObjectWindowIndex.CategoryItems, ObjectWindowIndex.Categorize("WEAP"));
        Assert.Equal(ObjectWindowIndex.CategoryItems, ObjectWindowIndex.Categorize("ARMO"));
        Assert.Equal(ObjectWindowIndex.CategoryWorldObjects, ObjectWindowIndex.Categorize("STAT"));
        Assert.Equal(ObjectWindowIndex.CategoryWorldObjects, ObjectWindowIndex.Categorize("FURN"));
        Assert.Equal(ObjectWindowIndex.CategoryWorldData, ObjectWindowIndex.Categorize("CELL"));
        Assert.Equal(ObjectWindowIndex.CategoryWorldData, ObjectWindowIndex.Categorize("WRLD"));
        Assert.Equal(ObjectWindowIndex.CategoryCharacter, ObjectWindowIndex.Categorize("QUST"));
        Assert.Equal(ObjectWindowIndex.CategoryMagic, ObjectWindowIndex.Categorize("PERK"));
        Assert.Equal(ObjectWindowIndex.CategoryAudio, ObjectWindowIndex.Categorize("SNDR"));
        Assert.Equal(ObjectWindowIndex.CategoryMiscellaneous, ObjectWindowIndex.Categorize("UNKN"));
    }

    [Fact]
    public void BuildTree_AggregatesCountsAndFiltersModifiedOnly()
    {
        var index = CreateSampleIndex();
        var fullTree = index.BuildTree();
        var itemsNode = fullTree.Single(n => n.Category == ObjectWindowIndex.CategoryItems);
        Assert.Equal(2, itemsNode.TotalCount);
        Assert.Contains(itemsNode.Signatures, s => s.Signature == "WEAP" && s.Count == 2);

        var modifiedTree = index.BuildTree(modifiedOnly: true);
        var modItems = modifiedTree.Single(n => n.Category == ObjectWindowIndex.CategoryItems);
        Assert.Equal(1, modItems.TotalCount);
        var modActors = modifiedTree.Single(n => n.Category == ObjectWindowIndex.CategoryActors);
        Assert.Equal(0, modActors.TotalCount);
    }

    [Fact]
    public void Search_SupportsFuzzyEditorIdNameAndFormKey()
    {
        var index = CreateSampleIndex();

        var fuzzy = index.Search(new ObjectWindowFilter(Query: "prstgrvy"));
        Assert.NotEmpty(fuzzy);
        Assert.Equal("PrestonGarvey", fuzzy[0].EditorId);

        var byFormId = index.Search(new ObjectWindowFilter(Query: "000800"));
        Assert.Single(byFormId);
        Assert.Equal("CustomPlasmaRifle", byFormId[0].EditorId);

        var byName = index.Search(new ObjectWindowFilter(Query: "Plasma Prototype"));
        Assert.Single(byName);
        Assert.Equal("MyMod.esp", byName[0].PluginName);
    }

    [Fact]
    public void Search_AppliesPluginCategorySignatureAndModifiedFilters()
    {
        var index = CreateSampleIndex();

        var pluginFiltered = index.Search(new ObjectWindowFilter(PluginName: "MyMod.esp"));
        Assert.Equal(2, pluginFiltered.Count);

        var sigFiltered = index.Search(new ObjectWindowFilter(Signature: "WEAP", ModifiedOnly: true));
        Assert.Single(sigFiltered);
        Assert.Equal("CustomPlasmaRifle", sigFiltered[0].EditorId);

        var catFiltered = index.Search(new ObjectWindowFilter(Category: ObjectWindowIndex.CategoryWorldData));
        Assert.Single(catFiltered);
        Assert.Equal("SanctuaryHillsExt", catFiltered[0].EditorId);
    }
}
