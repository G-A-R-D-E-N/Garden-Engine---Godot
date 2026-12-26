using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

public class QuickLootTests
{
    private sealed class Rules : IContainerRules
    {
        public ContainerMode Mode => ContainerMode.Loot;

        public string Title => "Footlocker";

        public string PlayerListHeader => "";

        public double CarryLimit => 0;

        public int Revision { get; private set; }

        public List<ContainerStack> Container { get; } =
        [
            new("ammo", "10mm Round", 24),
            new("stim", "Stimpak", 1),
            new("none", "Ghost", 0),
        ];

        public List<ContainerStack> Player { get; } = [];

        public string Refuse { get; set; } = "";

        public IReadOnlyList<ContainerStack> ContainerStacks => Container;

        public IReadOnlyList<ContainerStack> PlayerStacks => Player;

        public bool Throws { get; set; }

        public string Refusal(ContainerSide from, string itemId, int count) =>
            Throws ? throw new InvalidOperationException("rules broke") : Refuse;

        public int Chance(ContainerSide from, string itemId) => 0;

        public ContainerTransferResult Transfer(ContainerSide from, string itemId, int count)
        {
            var stack = Container.Single(s => s.Id == itemId);
            Container.Remove(stack);
            Player.Add(stack with { Count = count });
            Revision++;
            return new ContainerTransferResult(TransferStatus.Done);
        }
    }

    [Fact]
    public void Fill_lists_the_nonempty_stacks_with_counts_and_only_refreshes_on_a_new_revision()
    {
        var rules = new Rules();
        var quick = new QuickLoot(rules, "crate");
        var model = new QuickContainerModel();
        Assert.True(quick.Fill(model));
        Assert.Equal("Footlocker", model.Name);
        Assert.Equal(["10mm Round x 24", "Stimpak"], model.Items);
        Assert.False(quick.Fill(model));
        Assert.True(quick.Fill(model, force: true));
    }

    [Fact]
    public void Take_moves_the_whole_selected_stack_to_the_player_and_keeps_the_selection_in_range()
    {
        var rules = new Rules();
        var quick = new QuickLoot(rules, "crate");
        var model = new QuickContainerModel();
        quick.Fill(model);
        model.Move(1);
        var result = quick.Take(model.Selected, out var id);
        Assert.Equal(TransferStatus.Done, result.Status);
        Assert.Equal("stim", id);
        Assert.Equal(new ContainerStack("stim", "Stimpak", 1), Assert.Single(rules.Player));
        Assert.True(quick.Fill(model));
        Assert.Equal(["10mm Round x 24"], model.Items);
        Assert.Equal(0, model.Selected);
        quick.Take(model.Selected, out _);
        Assert.True(quick.IsEmpty);
        Assert.Equal(TransferStatus.Refused, quick.Take(0, out _).Status);
    }

    [Fact]
    public void A_reopened_container_finds_the_shown_item_and_not_the_shown_row()
    {
        var quick = new QuickLoot(new Rules(), "crate");
        quick.Fill(new QuickContainerModel());
        var changed = new Rules();
        changed.Container.RemoveAt(0);
        var reopened = new QuickLoot(changed, "crate");

        Assert.Equal("ammo", quick.ShownId(0));
        Assert.Equal(-1, reopened.RowOf(quick.ShownId(0), 0));
        Assert.Equal(0, reopened.RowOf(quick.ShownId(1), 1));
        Assert.Null(quick.ShownId(2));
    }

    [Fact]
    public void Take_reports_the_rules_refusal_without_moving_anything()
    {
        var rules = new Rules { Refuse = "Too heavy" };
        var result = new QuickLoot(rules, "crate").Take(0, out var id);
        Assert.Equal(new ContainerTransferResult(TransferStatus.Refused, "Too heavy"), result);
        Assert.Equal("ammo", id);
        Assert.Empty(rules.Player);
    }

    [Fact]
    public void The_hint_bar_adds_transfer_when_allowed_and_keeps_it_for_an_empty_container()
    {
        var model = new QuickContainerModel { CanTransfer = true };
        model.Set("Footlocker", ["Stimpak"], 0);
        var hints = HudArt.Build(new HudState { QuickContainer = model }).HintBars.Single().Hints;
        Assert.Equal([new SwfBarHint("E", SwfHintBars.NoGlyph, "TAKE"), new SwfBarHint("R", SwfHintBars.NoGlyph, "TRANSFER")], hints);
        model.Set("Footlocker", [], 0);
        var b = HudArt.Build(new HudState { QuickContainer = model });
        Assert.Equal(new SwfBarHint("R", SwfHintBars.NoGlyph, "TRANSFER"), Assert.Single(b.HintBars.Single().Hints));
        Assert.Contains(QuickContainerArt.HintBar, b.Show);
        model.Set("Footlocker", ["Stimpak"], 0);
        model.Controller = true;
        Assert.Equal([new SwfBarHint("", SwfHintBars.PadGlyph(MenuPadButton.X), "TAKE"), new SwfBarHint("", SwfHintBars.PadGlyph(MenuPadButton.Y), "TRANSFER")],
            HudArt.Build(new HudState { QuickContainer = model }).HintBars.Single().Hints);
    }

    [Fact]
    public void A_failing_take_is_reported_and_refused_as_unavailable()
    {
        var reported = new List<Exception>();
        var rules = new Rules { Throws = true };
        var result = new QuickLoot(rules, "crate", reported.Add).Take(0, out _);
        Assert.Equal(new ContainerTransferResult(TransferStatus.Refused, ContainerController.UnavailableText), result);
        Assert.Equal("rules broke", Assert.Single(reported).Message);
        Assert.Empty(rules.Player);
    }

    [Fact]
    public void A_preview_ledger_never_seeds_or_changes_the_real_container()
    {
        var ledger = new ContainerLedger();
        ledger.MarkUnlocked("crate", announce: false);
        var fresh = ledger.PreviewOf("crate");
        fresh.Freeze("crate", [new InventoryStack("ammo", 24)]);
        Assert.Null(ledger.Find("crate"));
        Assert.True(fresh.IsUnlocked("crate"));

        var held = ledger.Freeze("crate", [new InventoryStack("ammo", 24)]);
        var preview = ledger.PreviewOf("crate");
        preview.Find("crate")!.Add("stim", 1);
        Assert.Equal(24, preview.Find("crate")!.CountOf("ammo"));
        Assert.Equal(0, held.CountOf("stim"));
    }
}
