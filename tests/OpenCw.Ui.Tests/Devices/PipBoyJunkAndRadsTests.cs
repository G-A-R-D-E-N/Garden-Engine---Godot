using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Gallery;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;

namespace OpenCw.Ui.Tests;

public class PipBoyJunkAndRadsTests
{
    [Fact]
    public void Component_owners_past_the_first_page_scroll_into_view()
    {
        var items = Enumerable.Range(0, SwfBindings.ListRows + 2)
            .Select(i => new InventoryItem($"can{i:00}", $"Can {i:00}", InventoryCategories.Junk, 0.1, 1, Count: 1)
            {
                Components = [new JunkComponent("cmpo_steel", "Steel", 1)],
            })
            .ToArray();
        var view = new InventoryListView(new InventoryModel(items));
        view.SelectTab(Array.IndexOf(view.Tabs.ToArray(), InventoryCategories.Junk));
        view.Handle(MenuInputAction.Compare);
        var scroll = new SwfScroll();

        scroll.Wheel(PipboyComponentArt.OwnersScrollKey(view), view.SelectedComponentOwners.Count, 2);
        var rows = PipboyInvArt.Page(view, scroll).Lists[PipboyComponentArt.ComponentOwnersPath];

        Assert.Equal("Can 02", rows[0].Text);
        Assert.Equal($"Can {SwfBindings.ListRows + 1:00}", rows[^1].Text);
    }

    private static InventoryListView JunkView(IComponentSearchTags? tags = null)
    {
        var items = new[]
        {
            new InventoryItem("fan", "Desk Fan", InventoryCategories.Junk, 3, 4, Count: 2)
            {
                Components = [new JunkComponent("cmpo_screw", "Screw", 2), new JunkComponent("cmpo_steel", "Steel", 2)],
            },
            new InventoryItem("glue", "Wonderglue", InventoryCategories.Junk, 0.1, 20, Count: 1)
            {
                Components = [new JunkComponent("cmpo_adhesive", "Adhesive", 2)],
            },
            new InventoryItem("can", "Tin Can", InventoryCategories.Junk, 0.1, 1, Count: 3)
            {
                Components = [new JunkComponent("cmpo_steel", "Steel", 1)],
            },
            new InventoryItem("gun", "10mm Pistol", "Weapons", 3.5, 50, Count: 1),
        };
        var model = new InventoryModel(items);
        if (tags is not null)
            model.SearchTags = tags;
        var view = new InventoryListView(model);
        view.SelectTab(Array.IndexOf(view.Tabs.ToArray(), InventoryCategories.Junk));
        return view;
    }

    [Fact]
    public void Junk_component_view_aggregates_components_lists_owners_and_exits_on_tab_switch()
    {
        var view = JunkView();
        Assert.False(view.ComponentView);
        Assert.Contains(view.Hints, h => h.Action == MenuInputAction.Compare && h.Label == InventoryListView.ComponentViewHint);

        Assert.True(view.Handle(MenuInputAction.Compare));
        Assert.True(view.ComponentView);
        Assert.Equal(["Adhesive (2)", "Screw (4)", "Steel (7)"], Enumerable.Range(0, view.RowCount).Select(view.RowText).ToArray());
        Assert.Contains(view.Hints, h => h.Action == MenuInputAction.Compare && h.Label == InventoryListView.ItemViewHint);
        Assert.Contains(view.Hints, h => h.Action == MenuInputAction.Accept && h.Label == InventoryListView.TagForSearchHint);

        Assert.True(view.Select(2));
        Assert.Equal(["Desk Fan", "Tin Can"], view.SelectedComponentOwners.Select(o => o.Name).ToArray());

        var page = PipboyInvArt.Page(view);
        Assert.Contains("List_mc", page.Hide);
        Assert.Contains("ItemCard_mc", page.Hide);
        Assert.Contains(PipboyComponentArt.ComponentListPath, page.Show);
        Assert.Contains(PipboyComponentArt.ComponentOwnersPath, page.Show);
        Assert.Equal(["Desk Fan (2)", "Tin Can (3)"], page.Lists[PipboyComponentArt.ComponentOwnersPath].Select(r => r.Text).ToArray());
        Assert.Equal(PipboyComponentArt.ComponentListPath, PipboyPages.Plan(PipBoyTab.Inventory, StatusSubTab.Status, DataPage.Quests, true)!.ListAnchor);

        view.SelectTab(0);
        Assert.False(view.ComponentView);
    }

    [Fact]
    public void A_jump_to_an_item_leaves_the_component_view_and_the_next_toggle_enters_it_again()
    {
        var view = JunkView();
        Assert.True(view.Handle(MenuInputAction.Compare));

        Assert.True(view.Inventory.Select("glue"));
        view.Refresh();
        Assert.True(view.ComponentView);

        Assert.True(view.Inventory.Jump("glue"));
        view.Refresh();
        Assert.False(view.ComponentView);
        Assert.Equal("glue", view.Selected?.Id);

        Assert.True(view.Handle(MenuInputAction.Compare));
        Assert.True(view.ComponentView);
    }

    [Fact]
    public void Component_view_follows_the_row_count_and_inventory_changes()
    {
        var view = JunkView();
        Assert.True(view.Handle(MenuInputAction.Compare));
        Assert.True(view.Select(2));

        view.SetViewRows(1);
        Assert.Equal(2, view.ScrollTop);

        view.Inventory.Upsert(new InventoryItem("fan", "Desk Fan", InventoryCategories.Junk, 3, 4, Count: 0));
        view.Refresh();
        Assert.Equal(["Adhesive (2)", "Steel (3)"], Enumerable.Range(0, view.RowCount).Select(view.RowText).ToArray());
        Assert.Equal(1, view.ScrollTop);
    }

    [Fact]
    public void Tag_for_search_toggles_persists_raises_event_and_marks_component_row()
    {
        var tags = new ComponentSearchTags();
        var view = JunkView(tags);
        var events = new List<ComponentFavoriteEvent>();
        view.ComponentFavouriteChanged += events.Add;

        Assert.True(view.Handle(MenuInputAction.Compare));
        Assert.True(view.Select(1));
        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.True(tags.IsTagged("cmpo_screw"));
        Assert.True(view.RowIsFavourite(1));
        Assert.Single(events);
        Assert.Equal(new ComponentFavoriteEvent("cmpo_screw", "Screw", true), events[0]);

        var page = PipboyInvArt.Page(view);
        Assert.Contains(PipboyComponentArt.TaggedMarker, page.Lists[PipboyComponentArt.ComponentListPath][1].Text);

        Assert.True(view.Handle(MenuInputAction.Favourite));
        Assert.False(tags.IsTagged("cmpo_screw"));
        Assert.False(view.RowIsFavourite(1));
        Assert.Equal(2, events.Count);
        Assert.False(events[1].IsTagged);

        var words = SwfTranslations.Parse(System.Text.Encoding.UTF8.GetBytes(
            "$COMPONENT VIEW\tCOMPONENT VIEW\n$ITEM VIEW\tITEM VIEW\n$TAG FOR SEARCH\tTAG FOR SEARCH\n"));
        var mapped = PipboyHints.Real(PipBoyTab.Inventory, view.Hints, words);
        Assert.Contains(mapped, h => h.Label == "ITEM VIEW");
        Assert.Contains(mapped, h => h.Label == "TAG FOR SEARCH");
    }

    [Fact]
    public void Workshop_tags_preserve_independent_pipboy_tags()
    {
        var tags = new ComponentSearchTags();
        var events = new List<ComponentFavoriteEvent>();
        tags.Changed += events.Add;

        tags.SetTagged("cmpo_wood", true, "Wood");
        Assert.True(tags.IsTagged("cmpo_wood"));
        Assert.Single(events);

        tags.SetWorkshopTagged("cmpo_wood", true, "Wood");
        tags.SetWorkshopTagged("cmpo_steel", true, "Steel");
        Assert.True(tags.IsTagged("cmpo_wood"));
        Assert.True(tags.IsTagged("cmpo_steel"));
        Assert.Equal(2, tags.TaggedIds.Count);
        Assert.Equal(2, events.Count);

        tags.SetWorkshopTagged("cmpo_wood", false, "Wood");
        Assert.True(tags.IsTagged("cmpo_wood"));
        Assert.Equal(2, events.Count);

        tags.SetWorkshopTagged("cmpo_steel", false, "Steel");
        Assert.False(tags.IsTagged("cmpo_steel"));
        Assert.Equal(3, events.Count);
        Assert.Equal(new ComponentFavoriteEvent("cmpo_steel", "Steel", false), events[2]);

        tags.SetWorkshopTagged("cmpo_steel", true, "Steel");
        tags.SetTagged("cmpo_steel", false, "Steel");
        Assert.True(tags.IsTagged("cmpo_steel"));
        Assert.False(tags.Toggle("cmpo_steel", "Steel"));
        Assert.False(tags.IsTagged("cmpo_steel"));

        tags.SetWorkshopTagged("cmpo_screw", true, "Screw");
        tags.Clear();
        Assert.Empty(tags.TaggedIds);
        Assert.False(tags.IsTagged("cmpo_wood"));
        Assert.False(tags.IsTagged("cmpo_screw"));
    }

    [Fact]
    public void Stat_bottom_bar_binds_split_hp_and_rads_capping_effective_max_hp()
    {
        var capped = HealthRadsSplit.From(90, 100, 0.30);
        Assert.True(capped.Valid);
        Assert.Equal(0.70, capped.HealthFraction, 6);
        Assert.Equal(0.30, capped.RadsFraction, 6);
        Assert.Equal(0.70, capped.EffectiveMaxFraction, 6);

        var sample = new SamplePlayerStatus();
        var view = new StatusListView(new PlayerStatusModel(sample));
        Assert.Equal(0.62, view.Status.HealthRads.HealthFraction, 6);
        Assert.Equal(0.25, view.Status.HealthRads.RadsFraction, 6);

        var shell = PipboyArt.Shell(view, sample);
        var bars = shell.Sprites.Where(s => s.Parent == PipboyShell.InfoClip && s.Bar is not null).ToList();
        Assert.Equal(2, bars.Count);
        Assert.Equal(0.62, bars[0].Bar!.Fraction, 6);
        Assert.Equal(0xFFFFFFu, bars[0].Bar!.Rgb);
        Assert.Equal(PipboyComponentArt.RadsBarRgb, bars[1].Bar!.Rgb);
        Assert.Equal(0xFFFFFFu, bars[1].Rgb);
        Assert.Equal(PipboyComponentArt.HpBarX + PipboyComponentArt.HpBarWidth * 0.75, bars[1].X, 6);
        Assert.Equal(PipboyComponentArt.HpBarWidth * 0.25, bars[1].Bar!.Width, 6);

        var clean = PipboyArt.Shell(view, new CleanHealthStatus(80, 100, 0));
        var cleanBar = Assert.Single(clean.Sprites, s => s.Parent == PipboyShell.InfoClip && s.Bar is not null);
        Assert.Equal(0.80, cleanBar.Bar!.Fraction, 6);
    }

    private sealed class CleanHealthStatus(double? hp, double? max, double? rads) : IPipBoyStatusSource
    {
        public double? Health => hp;
        public double? MaxHealth => max;
        public double? Radiation => rads;
        public int? Level => 5;
        public double? LevelProgress => 0.4;
        public double? ActionPoints => 50;
        public double? MaxActionPoints => 80;
        public double? CarryWeight => null;
        public double? CarryCapacity => null;
        public long? Caps => null;
        public DateTime? WorldTime => null;
        public string? Location => null;
    }
}
