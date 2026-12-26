namespace OpenCommonwealth.Services.Ui.Swf
{
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Trade;

public static class TradeMenuArt
{
    public const string ToContainerSound = "UIBarterHorizontalRight";
    public const string ToPlayerSound = "UIBarterHorizontalLeft";
    public const string QuantitySound = "UIMenuQuantity";
    public const string QuantityWord = "$QUANTITY";
    public const string CapsWord = "$CAPS";
    public const string TotalCostWord = "$TOTAL COST";
    public const uint OverEncumberedRgb = OpenCommonwealth.Services.Ui.Dialogs.SpeechTintPalette.RedRgb;

    public static string CategoryHeader(TradeCategory category, string defaultHeader, SwfTranslations words)
    {
        if (category == TradeCategory.All)
            return defaultHeader;
        var key = TradeCategories.TranslationKey(category);
        return words.Has(key) ? words.Resolve(key).ToUpperInvariant() : TradeCategories.FallbackLabel(category);
    }

    public static string PlayerHeader(string? rulesHeader, SwfTranslations words) =>
        string.IsNullOrWhiteSpace(rulesHeader) || string.Equals(rulesHeader, "Your items", StringComparison.OrdinalIgnoreCase)
            ? (words.Has("$INVENTORY") ? words.Resolve("$INVENTORY").ToUpperInvariant() : "INVENTORY")
            : rulesHeader;

    public static IReadOnlyList<MenuHint> Resolve(IReadOnlyList<MenuHint> hints, SwfTranslations words) =>
        hints.Select(h => new MenuHint(h.Action, words.Resolve(h.Label))).ToList();

    public static IReadOnlyList<string> Sounds(bool sideChanged, bool toContainer, bool quantityChanged)
    {
        var sounds = new List<string>(2);
        if (sideChanged)
            sounds.Add(toContainer ? ToContainerSound : ToPlayerSound);
        if (quantityChanged)
            sounds.Add(QuantitySound);
        return sounds;
    }
}

public static class BarterArt
{
    public const string Movie = "Interface/BarterMenu.swf";
    private const string M = "FilterHolder_mc/Menu_mc/";
    public const double StageWidth = 1280;
    public const double CapsTransferX = 544;
    public const double CapsTransferScale = 0.97;
    public const double CapsBackgroundDesignX = 26;
    public const double CapsBackgroundLeftX = 566;
    public const double CapsBackgroundRightX = 572;
    public const double TransferCapsIconDesignX = 59.3;
    public const double TransferCapsTextDesignX = 68.65;
    public const double TransferCapsTextScale = 0.741;
    public const double PlayerRight = 319.77;
    public const double VendorRight = 321.14;
    public const double Bottom = 353.26;
    public const double HintTop = 688;
    public const string HintBar = M + "ButtonHintBar_mc";
    public const string PlayerAnchor = M + "PlayerInventory_mc/PlayerListHeader";
    public const string VendorAnchor = M + "ContainerInventory_mc/ContainerListHeader";

    public static readonly SwfReadOptions Read = new(true, Array.Empty<string>());

    public static readonly IReadOnlyList<KeyBinding> KeyOverrides =
    [
        new(MenuKey.R, MenuModifiers.None, MenuInputAction.Favourite, "R"),
        new(MenuKey.T, MenuModifiers.None, MenuInputAction.Compare, "T"),
        new(MenuKey.Q, MenuModifiers.None, MenuInputAction.TabNext, "Q"),
        new(MenuKey.S, MenuModifiers.None, MenuInputAction.SwitchView, "S"),
        new(MenuKey.Tab, MenuModifiers.None, MenuInputAction.Back, "TAB"),
        new(MenuKey.Escape, MenuModifiers.None, MenuInputAction.Back, "Esc"),
        new(MenuKey.Backspace, MenuModifiers.None, MenuInputAction.Back, "Backspace"),
    ];

    public static SwfBindings Build(BarterController controller, IBarterRules rules, SwfScroll? scroll = null, bool cardArt = true, SwfTranslations? translations = null, ISwfMetrics? metrics = null)
    {
        var words = translations ?? SwfTranslations.Empty;
        var b = new SwfBindings();
        b.Hide.Add(M + "QuantityMenu_mc");
        foreach (var field in StrayFields)
            b.Hide.Add(M + field);
        BindCaps(b, controller, rules, words, metrics);
        b.Text[M + "PlayerInventory_mc/PlayerListHeader/textField"] = TradeMenuArt.CategoryHeader(controller.CategoryOf(BarterSide.Player), TradeMenuArt.PlayerHeader(rules.PlayerListHeader, words), words);
        b.Text[M + "PlayerInventory_mc/PlayerWeight_tf"] = ContainerArt.WeightText(rules.PlayerWeight, rules.CarryLimit);
        if (controller.IsOverEncumbered)
            b.SpeechTint[M + "PlayerInventory_mc/PlayerWeight_tf"] = TradeMenuArt.OverEncumberedRgb;
        b.Text[M + "ContainerInventory_mc/ContainerListHeader/textField"] = TradeMenuArt.CategoryHeader(controller.CategoryOf(BarterSide.Vendor), rules.VendorName.ToUpperInvariant(), words);
        var selected = controller.Rows.Selected;
        if (cardArt)
            ItemCardArt.Add(b, controller.CardEntries, words: words);
        BindList(b, PlayerAnchor, "PlayerInventory_mc/PlayerList_mc/", Rows(controller.FilteredStacks(BarterSide.Player), BarterSide.Player, selected), scroll, controller.Side == BarterSide.Player, PlayerRight);
        BindList(b, VendorAnchor, "ContainerList_mc/", Rows(controller.FilteredStacks(BarterSide.Vendor), BarterSide.Vendor, selected), scroll, controller.Side == BarterSide.Vendor, VendorRight);
        return b;
    }

    private const string Caps = M + "CapsTransferInfo_mc/";
    private const double GreyOut = 0.5;
    private static readonly string[] CapsParts = ["TransferCaps_tf", "TransferCapsIcon_mc", "TotalCost_tf", "Background_mc"];

    public static string CapsText(int caps, long delta) =>
        SwfBindings.Number(caps) + (delta == 0 ? string.Empty : " (" + (delta > 0 ? "+" : string.Empty) + delta.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")");

    private static void BindCaps(SwfBindings b, BarterController controller, IBarterRules rules, SwfTranslations words, ISwfMetrics? metrics)
    {
        var quote = controller.Quote;
        var net = quote?.PlayerNet ?? 0;
        b.Text[M + "PlayerInventory_mc/PlayerCaps_tf"] = CapsText(rules.PlayerCaps, net);
        b.Text[M + "ContainerInventory_mc/VendorCaps_tf"] = CapsText(rules.VendorCaps, -(long)net);
        if (quote is null)
        {
            foreach (var part in CapsParts.Append("CapsArrowLeft_mc").Append("CapsArrowRight_mc"))
                b.Hide.Add(Caps + part);
            return;
        }
        var arrow = net > 0 ? "CapsArrowLeft_mc" : "CapsArrowRight_mc";
        foreach (var part in CapsParts.Append(arrow))
            b.Show.Add(Caps + part);
        b.Hide.Add(Caps + (net > 0 ? "CapsArrowRight_mc" : "CapsArrowLeft_mc"));
        var amount = Math.Abs((long)net).ToString(System.Globalization.CultureInfo.InvariantCulture);
        b.Text[Caps + "TotalCost_tf"] = words.Resolve(TradeMenuArt.TotalCostWord);
        b.Text[Caps + "TransferCaps_tf"] = amount;
        var bgTarget = (net > 0 ? CapsBackgroundLeftX : CapsBackgroundRightX) - CapsTransferX;
        b.Place[Caps + "Background_mc"] = new SwfPlace(1, (bgTarget - CapsBackgroundDesignX) * CapsTransferScale, 0);
        if (metrics is not null && metrics.TextSpan(Caps + "TransferCaps_tf", amount, out var tl, out var tr))
        {
            var gap = TransferCapsTextDesignX - TransferCapsIconDesignX;
            var totalWidth = gap + (tr - tl) * TransferCapsTextScale;
            var targetIconX = (StageWidth - totalWidth) / 2 - CapsTransferX;
            var shift = (targetIconX - TransferCapsIconDesignX) * CapsTransferScale;
            b.Place[Caps + "TransferCapsIcon_mc"] = new SwfPlace(1, shift, 0);
            b.Place[Caps + "TransferCaps_tf"] = new SwfPlace(1, shift, 0);
        }
        if (quote.CanCommit)
            return;
        foreach (var part in new[] { "TotalCost_tf", "TransferCaps_tf", "TransferCapsIcon_mc", arrow })
            b.Alpha[Caps + part] = GreyOut;
    }

    private static readonly string[] StrayFields =
    {
        "PlayerInventory_mc/PlayerSwitchButton_tf", "PlayerInventory_mc/LeftHitBox_tf", "PlayerInventory_mc/RightHitBox_tf",
        "ContainerInventory_mc/ContainerSwitchButton_tf", "ContainerInventory_mc/LeftHitBox_tf", "ContainerInventory_mc/RightHitBox_tf",
    };

    private static void BindList(SwfBindings b, string header, string list, List<SwfListRow> rows, SwfScroll? scroll, bool active, double right)
    {
        var window = SwfScroll.Window(scroll, header, rows);
        b.Lists[header] = window.Rows;
        b.Headers.Add(header);
        if (!active)
        {
            b.Hide.Add(header + "/LeftArrow");
            b.Hide.Add(header + "/RightArrow");
        }
        b.Brackets.Add(new SwfBracket(header[..header.LastIndexOf('/')], header, right, Bottom, active));
        b.Hide.Add(M + list + "border");
        if (!window.MoreAbove)
            b.Hide.Add(M + list + "ScrollUp");
        if (!window.MoreBelow)
            b.Hide.Add(M + list + "ScrollDown");
    }

    private static List<SwfListRow> Rows(IReadOnlyList<BarterStack> stacks, BarterSide side, BarterRow? selected) =>
        stacks.Where(s => !string.IsNullOrWhiteSpace(s.Id) && s.Count > 0).Select(s => new SwfListRow(s.Name + (s.Count > 1 ? " (" + s.Count + ")" : ""),
            selected is not null && selected.Side == side && selected.Id == s.Id)).ToList();
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Trade;

public static class ContainerArt
{
    public const string Movie = "Interface/ContainerMenu.swf";
    public const string M = "FilterHolder_mc/Menu_mc/";
    public const string PlayerAnchor = M + "PlayerInventory_mc/PlayerListHeader";
    public const string ContainerAnchor = M + "ContainerInventory_mc/ContainerListHeader";
    public const double ScrollbarScale = 1.958;
    public const double TrackX = 1;
    public const double TrackWidth = 62;
    public const double ThumbWidth = 3.03;
    public const double ThumbDesignX = 51;

    public static readonly SwfReadOptions Read = new(true, new[] { M + "QuantityMenu_mc" });

    public static readonly IReadOnlyList<KeyBinding> KeyOverrides =
    [
        new(MenuKey.R, MenuModifiers.None, MenuInputAction.Favourite, "R"),
        new(MenuKey.Q, MenuModifiers.None, MenuInputAction.TabPrev, "Q"),
        new(MenuKey.T, MenuModifiers.None, MenuInputAction.TabNext, "T"),
        new(MenuKey.Tab, MenuModifiers.None, MenuInputAction.Back, "TAB"),
        new(MenuKey.Escape, MenuModifiers.None, MenuInputAction.Back, "Esc"),
        new(MenuKey.Backspace, MenuModifiers.None, MenuInputAction.Back, "Backspace"),
        new(MenuKey.Enter, MenuModifiers.None, MenuInputAction.Accept, "Enter"),
        new(MenuKey.Space, MenuModifiers.None, MenuInputAction.Accept, "Space"),
        new(MenuKey.E, MenuModifiers.None, MenuInputAction.Accept, "E"),
    ];

    public static readonly IReadOnlyList<KeyBinding> QuantityHintKeys =
        KeyOverrides.Where(b => b.Key == MenuKey.E).Concat(KeyOverrides.Where(b => b.Key != MenuKey.E)).ToList();

    private const string Quantity = M + "QuantityMenu_mc";
    private const string Pickpocket = M + "PickpocketInfo_mc";
    public const double StageWidth = 1280;
    public const double PickpocketDesignX = 496;
    public const double PickpocketCaptionDesignX = 145.05;
    public const double PlayerRight = 321.105;
    public const double ContainerRight = 321.11;
    public const double Bottom = 353.25;
    public const double HintTop = 655;
    public const string HintBar = M + "ButtonHintBar_mc";

    private static readonly string[] Strays =
    {
        "PlayerInventory_mc/PlayerSwitchButton_tf", "PlayerInventory_mc/LeftHitBox_tf", "PlayerInventory_mc/RightHitBox_tf",
        "ContainerInventory_mc/ContainerSwitchButton_tf", "ContainerInventory_mc/LeftHitBox_tf", "ContainerInventory_mc/RightHitBox_tf",
        "PlayerInventory_mc/PlayerCaps_tf", "PlayerInventory_mc/#109", "PlayerInventory_mc/#20",
        "ButtonHintBar_mc",
    };

    public static string AnchorOf(ContainerSide side) => side == ContainerSide.Player ? PlayerAnchor : ContainerAnchor;

    public static SwfBindings Build(ContainerController c, SwfScroll? scroll = null, bool cardArt = true, SwfTranslations? translations = null, ISwfMetrics? metrics = null)
    {
        var words = translations ?? SwfTranslations.Empty;
        var b = new SwfBindings();
        foreach (var path in Strays)
            b.Hide.Add(M + path);
        b.Text[M + "PlayerInventory_mc/PlayerListHeader/textField"] = TradeMenuArt.CategoryHeader(c.CategoryOf(ContainerSide.Player), TradeMenuArt.PlayerHeader(c.PlayerListHeader, words), words);
        b.Text[M + "ContainerInventory_mc/ContainerListHeader/textField"] = TradeMenuArt.CategoryHeader(c.CategoryOf(ContainerSide.Container), c.Title.ToUpperInvariant(), words);
        b.Text[M + "PlayerInventory_mc/PlayerWeight_tf"] = Weight(c);
        if (c.IsOverEncumbered)
            b.SpeechTint[M + "PlayerInventory_mc/PlayerWeight_tf"] = TradeMenuArt.OverEncumberedRgb;
        if (cardArt && c.Pick is null)
            ItemCardArt.Add(b, c.CardEntries, words: words);
        BindList(b, c, ContainerSide.Container, "ContainerList_mc/", scroll, translations);
        BindList(b, c, ContainerSide.Player, "PlayerInventory_mc/PlayerList_mc/", scroll, translations);
        BindPickpocket(b, c, words, metrics);
        if (c.Pick is { } pick)
        {
            b.Text[Quantity + "/Label_tf"] = words.Resolve(TradeMenuArt.QuantityWord);
            b.Text[Quantity + "/CapsLabel_tf"] = words.Resolve(TradeMenuArt.CapsWord);
            b.Text[Quantity + "/TotalValue_tf"] = (pick.Quantity * (long)c.PickValue).ToString(System.Globalization.CultureInfo.InvariantCulture);
            b.Text[Quantity + "/Value_tf"] = SwfBindings.Number(pick.Quantity);
            b.Place[Quantity + "/QuantityScrollbar_mc/Thumb_mc"] = new SwfPlace(1, ThumbDelta(pick.Quantity, pick.Max), 0);
        }
        else
            b.Hide.Add(Quantity);
        return b;
    }

    private static void BindPickpocket(SwfBindings b, ContainerController c, SwfTranslations words, ISwfMetrics? metrics)
    {
        if (c.PickpocketInfo is not { } info)
        {
            b.Hide.Add(Pickpocket + "/Caption_tf");
            b.Hide.Add(Pickpocket + "/Percent_tf");
            return;
        }
        var percent = SwfBindings.Number(info.Percent) + "% ";
        var caption = words.Resolve(info.Steal ? "$TO STEAL" : "$TO PLACE");
        b.Show.Add(Pickpocket + "/Caption_tf");
        b.Show.Add(Pickpocket + "/Percent_tf");
        b.Text[Pickpocket + "/Percent_tf"] = percent;
        b.Text[Pickpocket + "/Caption_tf"] = caption;
        if (metrics is null
            || !metrics.TextSpan(Pickpocket + "/Percent_tf", percent, out var pl, out var pr)
            || !metrics.TextSpan(Pickpocket + "/Caption_tf", caption, out var cl, out var cr))
            return;
        var percentWidth = pr - pl;
        var totalWidth = percentWidth + (cr - cl);
        b.Place[Pickpocket + "/Caption_tf"] = new SwfPlace(1, percentWidth - PickpocketCaptionDesignX, 0);
        b.Place[Pickpocket] = new SwfPlace(1, (StageWidth - totalWidth) / 2 - PickpocketDesignX, 0);
    }

    public static double ThumbDelta(int quantity, int max)
    {
        var value = max > 0 ? Math.Clamp(quantity, 0, max) / (double)max : 0;
        return (TrackX + value * (TrackWidth - ThumbWidth) - ThumbDesignX) * ScrollbarScale;
    }

    public static SwfListWindow WindowOf(ContainerController c, ContainerSide side, SwfScroll? scroll = null, SwfTranslations? words = null) =>
        SwfScroll.Window(scroll, AnchorOf(side), Rows(c, side, words));

    public static string EntryText(ContainerRow row, SwfTranslations? words = null)
    {
        var name = row.Count == 1 ? row.Name : row.Name + " (" + row.Count + ")";
        return ContainerText.Marked(row, name);
    }

    private static string Weight(ContainerController c) => WeightText(c.PlayerWeight, c.CarryLimit);

    public static string WeightText(double weight, double limit) =>
        double.IsFinite(limit) ? NumberText.Format(weight) + "/" + NumberText.Format(limit) : NumberText.Format(weight);

    private static List<SwfListRow> Rows(ContainerController c, ContainerSide side, SwfTranslations? words)
    {
        var selected = c.Rows.Selected;
        return c.RowsOf(side).Select(r => new SwfListRow(EntryText(r, words),
            selected is not null && selected.Side == side && selected.Id == r.Id)).ToList();
    }

    private static void BindList(SwfBindings b, ContainerController c, ContainerSide side, string list, SwfScroll? scroll, SwfTranslations? words)
    {
        var window = WindowOf(c, side, scroll, words);
        var anchor = AnchorOf(side);
        b.Lists[anchor] = window.Rows;
        b.Headers.Add(anchor);
        var active = c.Side == side;
        if (!active)
        {
            b.Hide.Add(anchor + "/LeftArrow");
            b.Hide.Add(anchor + "/RightArrow");
        }
        b.Brackets.Add(side == ContainerSide.Player ? new SwfBracket(M + "PlayerInventory_mc", anchor, PlayerRight, Bottom, active) : new SwfBracket(M + "ContainerInventory_mc", anchor, ContainerRight, Bottom, active));
        b.Hide.Add(M + list + "border");
        if (!window.MoreAbove)
            b.Hide.Add(M + list + "ScrollUp");
        if (!window.MoreBelow)
            b.Hide.Add(M + list + "ScrollDown");
    }
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Ui.Dialogs;

public static class DialogueArt
{
    public const string Movie = "Interface/DialogueMenu.swf";
    public const string Root = "Menu_mc/FadeHolder_mc/";
    public const string ButtonTail = "/Holder/Button_mc";

    private static readonly string[] Names = ["Positive", "Negative", "Neutral", "Question"];
    private static readonly char[] KeyGlyphs = ['V', 'U', 'T', 'W'];
    private static readonly char[] PadGlyphs = ['A', 'B', 'C', 'D'];

    public static IEnumerable<char> AllGlyphs => KeyGlyphs.Concat(PadGlyphs);
    private static readonly string[] KeyWords = ["Down", "Right", "Left", "Up"];
    private static readonly string[] PadWords = ["A", "B", "X", "Y"];

    public static string SlotKey(int slot, bool controller) => (controller ? PadWords : KeyWords)[slot];

    public const string Subtitle = "BottomCenterGroup_mc/SubtitleText_mc";
    public const string SubtitleTextPath = Subtitle + "/SubtitleText_tf";
    public static readonly string[] SubtitleFields = [Subtitle, Subtitle + "/SpeakerName_tf", SubtitleTextPath];
    public const string Success = "speech_ok";
    public const string SuccessSymbol = "DialogueMenu_fla.SpeechChallenge_Anim_8";
    public const int SuccessFrame = 35;
    public const string Failure = "speech_fail";
    public const string FailureSymbol = "DialogueMenu_fla.SpeechChallenge_Anim_9";
    public const int FailureFrame = 35;
    public const string Challenge = Root + "SpeechChallengeAnim_mc";

    private static readonly string[] HudHidden =
    {
        "SafeRect_mc", "RightMeters_mc", "LeftMeters_mc", "CenterGroup_mc", "TopRightGroup_mc", "TopCenterGroup_mc", "HUDNotificationsGroup_mc",
        "FloatingQuestMarkerBase", "BottomCenterGroup_mc/CompassWidget_mc", "BottomCenterGroup_mc/CritMeter_mc", "BottomCenterGroup_mc/PerkVaultBoy_mc",
    };

    public const uint YellowRgb = SpeechTintPalette.YellowRgb;
    public const uint OrangeRgb = SpeechTintPalette.OrangeRgb;
    public const uint RedRgb = SpeechTintPalette.RedRgb;

    public static uint? SpeechRgb(SpeechTint tint) => SpeechTintPalette.RgbFor(tint);

    public static uint HintRgb(DialogueChoice choice) =>
        SpeechRgb(choice.SpeechTint) is not null ? SpeechBandColours.Rgb(SpeechBand.None) : SpeechBandColours.Rgb(choice.Band);

    public static (double R, double G, double B) CompensateSpeechRgb(uint rgb, double tintR, double tintG, double tintB)
    {
        var floor = OpenCommonwealth.Services.Ui.Hud.HudColor.Min;
        var r = ((rgb >> 16) & 0xFF) / 255.0;
        var g = ((rgb >> 8) & 0xFF) / 255.0;
        var b = (rgb & 0xFF) / 255.0;
        return (r / Math.Max(floor, tintR), g / Math.Max(floor, tintG), b / Math.Max(floor, tintB));
    }

    public static IEnumerable<SwfTemplate> Templates()
    {
        yield return new SwfTemplate(Success, SuccessSymbol, null, SuccessFrame);
        yield return new SwfTemplate(Failure, FailureSymbol, null, FailureFrame);
    }

    public static SwfBindings Subtitles(bool visible, string speaker, string line)
    {
        var b = new SwfBindings();
        foreach (var path in HudHidden)
            b.Hide.Add(path);
        if (!visible)
        {
            b.Hide.Add(Subtitle);
            return b;
        }
        foreach (var path in SubtitleFields)
            b.Show.Add(path);
        b.Text[Subtitle + "/SpeakerName_tf"] = speaker;
        b.Text[Subtitle + "/SubtitleText_tf"] = line;
        return b;
    }

    public static bool Echoing(DialogueSession session) =>
        session.State is DialogueState.Resolving or DialogueState.Waiting && session.EchoText.Length > 0;

    public static SwfBindings Subtitles(DialogueSession session, SwfTranslations? words = null) =>
        Echoing(session)
            ? Subtitles(true, "", (words ?? SwfTranslations.Empty).Resolve(session.EchoText))
            : Subtitles(session.LineVisible, session.Node.SpeakerName, session.Node.Line);

    public static string SlotPath(int slot) => Root + Names[slot];

    public static string ButtonPath(int slot) => SlotPath(slot) + ButtonTail;

    public static string IconTextPath(int slot) => ButtonPath(slot) + "/IconHolderInstance/IconAnimInstance/Icon_tf";

    public static bool RightJustified(int slot) => slot >= 2;

    public static SwfBindings Build(DialogueSession session, bool controller, bool bannerArt = true, SwfTranslations? words = null, bool wheel = true)
    {
        words ??= SwfTranslations.Empty;
        var b = new SwfBindings();
        if (bannerArt && session.State == DialogueState.ChallengeResult)
        {
            b.Show.Add(Challenge);
            b.Sprites.Add(new SwfSprite(session.ChallengeSucceeded ? Success : Failure, Challenge, 0, 0, Math.Clamp(session.BannerAlpha, 0, 1)));
        }
        else
            b.Hide.Add(Challenge);
        for (var i = 0; i < DialogueSession.SlotCount; i++)
        {
            var view = session.Slot(i);
            if (!wheel || !view.Visible || view.Choice is not { } choice)
            {
                b.Hide.Add(SlotPath(i));
                continue;
            }
            b.Hide.Add(ButtonPath(i) + "/SecondaryIconHolderInstance");
            b.Hide.Add(IconTextPath(i));
            b.Alpha[SlotPath(i)] = Math.Clamp(view.Alpha, 0, 1);
            if (SpeechRgb(choice.SpeechTint) is { } rgb)
            {
                b.SpeechTint[ButtonPath(i) + "/textField_tf"] = rgb;
                b.SpeechTint[ButtonPath(i) + "/IconHolderInstance"] = rgb;
            }
            var label = words.Resolve(choice.Text);
            var text = (choice.Tag.Length > 0 ? choice.Tag + " " + label : label).ToUpperInvariant();
            b.Text[ButtonPath(i) + "/textField_tf"] = text;
            b.Hints.Add(new SwfHint(ButtonPath(i), RightJustified(i), text, (controller ? PadGlyphs : KeyGlyphs)[i], view.Focused, (controller ? PadWords : KeyWords)[i], HintRgb(choice)));
        }
        return b;
    }
}
}
