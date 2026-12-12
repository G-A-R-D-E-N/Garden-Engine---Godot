using OpenCommonwealth.Services.Ui.Hud;
using Xunit;

namespace OpenCw.Ui.Tests.Items;

public sealed class QuickLootBufferTests
{
    [Fact]
    public void Open_parses_trims_skips_blank_entries_and_moves_clamped_selection()
    {
        var buffer = new QuickLootBuffer();
        buffer.Open("Toolbox", "  Wrench |  | Stimpak |   | Caps ");

        Assert.Equal("Toolbox", buffer.Title);
        Assert.Equal(3, buffer.Count);
        Assert.Equal(new[] { "Wrench", "Stimpak", "Caps" }, buffer.Entries);
        Assert.Equal(0, buffer.Selected);

        buffer.MoveSelection(-1);
        Assert.Equal(0, buffer.Selected);
        buffer.MoveSelection(2);
        Assert.Equal(2, buffer.Selected);
        buffer.MoveSelection(5);
        Assert.Equal(2, buffer.Selected);

        Assert.True(buffer.TryTakeSelected(out string taken));
        Assert.Equal("Caps", taken);
        Assert.Equal(2, buffer.Count);
        Assert.Equal("Wrench|Stimpak", buffer.SerializeContents());
    }

    [Fact]
    public void TakeAll_clear_empty_open_and_resolve_label_match_expected_behavior()
    {
        var buffer = new QuickLootBuffer();
        Assert.False(buffer.TryTakeSelected(out _));
        Assert.Empty(buffer.TakeAll());

        buffer.Open("Crate", "Ammo|Med-X");
        string[] all = buffer.TakeAll();
        Assert.Equal(new[] { "Ammo", "Med-X" }, all);
        Assert.Equal(0, buffer.Count);
        Assert.Equal(string.Empty, buffer.SerializeContents());

        buffer.Open("Desk", "Note");
        buffer.Clear();
        Assert.Equal(0, buffer.Count);

        buffer.Open("Empty", null);
        Assert.Equal(0, buffer.Count);

        Assert.Equal("Safe", QuickLootBuffer.ResolveLabel("Safe", "EditorId", "Node"));
        Assert.Equal("", QuickLootBuffer.ResolveLabel("", "EditorId", "Node"));
        Assert.Equal("EditorId", QuickLootBuffer.ResolveLabel(null, "EditorId", "Node"));
        Assert.Equal("Node", QuickLootBuffer.ResolveLabel(null, null, "Node"));
    }
}
