using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.PipBoy;

namespace OpenCommonwealth.Services.Ui.Swf;

public static class PipboyComponentArt
{
    public const string ComponentListPath = "ComponentList_mc";
    public const string ComponentOwnersPath = "ComponentOwnersList_mc";
    public const string TaggedMarker = "\u2315";
    public const uint RadsBarRgb = SpeechTintPalette.RedRgb;
    public const double HpBarX = 6.7;
    public const double HpBarY = 38.0;
    public const double HpBarWidth = 186.0;
    public const double HpBarHeight = 5.0;
    public const double HpBarTrack = 0.3;

    public static SwfBindings Page(InventoryListView view, SwfScroll? scroll = null)
    {
        var b = new SwfBindings();
        b.Hide.Add("List_mc");
        b.Hide.Add("ItemCard_mc");
        BindComponentList(b, view, scroll);
        BindOwnersList(b, view, scroll);
        return b;
    }

    public static void BindHealthRadsBar(SwfBindings b, IPipBoyStatusSource? source)
    {
        var split = HealthRadsSplit.From(source?.Health, source?.MaxHealth, source?.Radiation);
        if (!split.Valid)
            return;
        b.Sprites.Add(new SwfSprite(
            "",
            PipboyShell.InfoClip,
            HpBarX,
            HpBarY,
            1,
            Bar: new SwfSpriteBar(0, 0, HpBarWidth, HpBarHeight, split.HealthFraction, HpBarTrack, 0xFFFFFFu)));
        if (split.RadsFraction <= 0)
            return;
        var radsWidth = HpBarWidth * split.RadsFraction;
        b.Sprites.Add(new SwfSprite(
            "",
            PipboyShell.InfoClip,
            HpBarX + HpBarWidth - radsWidth,
            HpBarY,
            1,
            Bar: new SwfSpriteBar(0, 0, radsWidth, HpBarHeight, 1, 0, RadsBarRgb),
            Rgb: 0xFFFFFFu));
    }

    private static void BindComponentList(SwfBindings b, InventoryListView view, SwfScroll? scroll)
    {
        var components = view.Components;
        var rows = new List<SwfListRow>(components.Count);
        for (var i = 0; i < components.Count; i++)
        {
            var entry = components[i];
            var text = string.Create(CultureInfo.InvariantCulture, $"{entry.Name} ({entry.Count})");
            if (entry.Tagged)
                text += "  " + TaggedMarker;
            rows.Add(new SwfListRow(text, i == view.SelectedIndex));
        }
        var window = SwfScroll.Window(scroll, ComponentListPath, rows);
        b.Show.Add(ComponentListPath);
        b.Lists[ComponentListPath] = window.Rows;
        b.Hide.Add(ComponentListPath + "/border");
        (window.MoreAbove ? b.Show : b.Hide).Add(ComponentListPath + "/ScrollUp");
        (window.MoreBelow ? b.Show : b.Hide).Add(ComponentListPath + "/ScrollDown");
    }

    public static string OwnersScrollKey(InventoryListView view) => ComponentOwnersPath + "|" + view.SelectedComponent?.Id;

    private static void BindOwnersList(SwfBindings b, InventoryListView view, SwfScroll? scroll)
    {
        var owners = view.SelectedComponentOwners;
        var rows = new List<SwfListRow>(owners.Count);
        for (var i = 0; i < owners.Count; i++)
        {
            var owner = owners[i];
            var text = owner.ItemCount > 1
                ? string.Create(CultureInfo.InvariantCulture, $"{owner.Name} ({owner.ItemCount})")
                : owner.Name;
            rows.Add(new SwfListRow(text, false));
        }
        var window = SwfScroll.Window(scroll, OwnersScrollKey(view), rows);
        b.Show.Add(ComponentOwnersPath);
        b.Lists[ComponentOwnersPath] = window.Rows;
        b.Hide.Add(ComponentOwnersPath + "/border");
        (window.MoreAbove ? b.Show : b.Hide).Add(ComponentOwnersPath + "/ScrollUp");
        (window.MoreBelow ? b.Show : b.Hide).Add(ComponentOwnersPath + "/ScrollDown");
    }
}
