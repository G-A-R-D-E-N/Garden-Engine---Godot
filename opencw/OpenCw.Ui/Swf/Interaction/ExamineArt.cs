using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Workbench;

namespace OpenCommonwealth.Services.Ui.Swf;

public static class ExamineArt
{
    public const string Movie = "Interface/ExamineMenu.swf";
    public const string ConfirmMovie = "Interface/ExamineConfirmMenu.swf";
    private const string B = "BaseInstance/";
    public const string HintBar = B + "ButtonHintBar_mc";
    public const string ItemName = B + "ItemName_tf";
    public const string LegendaryText = B + "LegendaryItemDescription_tf";
    public const string PerkPanel0 = B + "PerkPanel0_mc";
    public const string PerkPanel1 = B + "PerkPanel1_mc";
    public const string InventoryBase = B + "InventoryBase_mc";
    public const string LeftList = InventoryBase + "/InventoryList_mc";
    public const string SlotBase = B + "ModSlotBase_mc";
    public const string RightList = SlotBase + "/ModSlotList_mc";
    public const string RightLabel = SlotBase + "/SlotsLabel_tf";
    public const string InventoryBracket = B + "InventoryBracketBase_mc";
    public const string SlotBracket = B + "ModSlotBracketBase_mc";
    public const string ModBracket = B + "ModBracketBase_mc";
    public const string BracketLabel = "/Label_tf";

    public const string ConfirmPanel = "Menu_mc/Confirm_mc";
    public const string ConfirmQuestion = ConfirmPanel + "/ConfirmQuestion_tf";
    public const string ConfirmBack = ConfirmPanel + "/BGRect_mc";
    public const string ConfirmBar = ConfirmPanel + "/ButtonHintBar_mc";
    public const string ConfirmScrollUp = ConfirmPanel + "/ScrollUp_mc";
    public const string ConfirmScrollDown = ConfirmPanel + "/ScrollDown_mc";

    public const string InventoryKey = "$INVENTORY";
    public const string CurrentModsKey = "$CURRENT MODS:";
    public const string AvailableModsKey = "$AVAILABLE MODS:";
    public const string RequiresKey = "$REQUIRES:";
    public const string SlotsKey = "$MOD SLOTS";
    public const string ModifyKey = "$MODIFY";
    public const string BackKey = "$BACK";
    public const string BuildKey = "$BUILD";
    public const string ConfirmKey = "$CONFIRM";
    public const string ScrapKey = "$SCRAP";
    public const string CancelKey = "$CANCEL";

    public const int LeftRows = 6;
    public const int RightRows = 5;
    public const double LeftPitch = 1424.0 / 20 * 0.3906707763671875;
    public const double LeftBarX = 0.2;
    public const double LeftBarWidth = 1691.0 / 20 * 4.1408538818359375;
    public const double LeftTextX = 16.85;
    public const double LeftTextY = 2.25;
    public const double LeftTextWidth = 316.25;
    public const double LeftTextHeight = 22.8;
    public const int LeftFont = 19;
    public const double RightPitch = 20.2;
    public const double RightBarX = 7;
    public const double RightBarWidth = 1691.0 / 20 * 2.7644500732421875;
    public const double RightBarHeight = 1424.0 / 20 * 0.217498779296875;
    public const double RightBarAlpha = 0.25;
    public const double RightTextX = 33.5;
    public const double RightTextY = 1;
    public const double RightTextWidth = 247.5;
    public const double RightTextHeight = 19.2;
    public const int RightFont = 16;
    public const double DimmedRow = 0.3;
    public const double DimmedLeft = 0.5;
    public const double DimmedComponent = 0.65;
    public const uint Ink = 0xFFFFFF;
    public const uint SelectedInk = 0x000000;

    public const double SlotBaseShiftX = -1;
    public const double SlotBaseScaleY = 1.0933685302734375;
    public const double SlotsBracketStep = 27.35;
    public const double ModsBracketStep = 55.4;
    public const double SlotsAbove = 0.80078125;
    public const double ModsAbove = 0.6015625;
    public const double InventoryBracketX = 0.05;

    public const double ConfirmQuestionBottom = 18 + 51.55;
    public const double ConfirmDesignHeight = 4400.0 / 20 * 1.0454559326171875;
    public const double ConfirmBarHeight = 27;
    public const double ConfirmBarY = 184;
    public const double ConfirmBeforeButtons = 20;
    public const double ConfirmAfterButtons = 19;
    public const double ConfirmMaxHeight = 400;
    public const double ConfirmBetween = 5;
    // Constraint: ExamineConfirmMenu XFL Symbols 2 and 8; see CodeNotes.
    public const double ConfirmEntryX = 65 + 4.5 + 166 + 1;
    public const double ConfirmEntryHeight = 0.2099761962890625 * 100;
    public const double ConfirmEntryWidth = 166;
    public const double ConfirmEntryTextX = 11.5;
    public const double ConfirmEntryTextY = 3;
    public const double ConfirmEntryTextHeight = 19.2;
    public const double ConfirmEntryBackX = 7;
    public const double ConfirmEntryBackY = 2;
    public const double ConfirmEntryBackWidth = 1.79998779296875 * 100;
    public const double ConfirmEntryBackAlpha = 0.2;
    public const int ConfirmFont = 16;

    public static readonly string[] Required = [LeftList, RightList];

    public static readonly string[] ConfirmRequired = [ConfirmPanel, ConfirmBack, ConfirmBar];

    public static readonly SwfReadOptions Read = new(false, [HintBar, InventoryBase, SlotBase, SlotBracket, ModBracket]);

    public static readonly IReadOnlyList<KeyBinding> KeyOverrides =
    [
        new(MenuKey.E, MenuModifiers.None, MenuInputAction.Accept, "E"),
        new(MenuKey.Enter, MenuModifiers.None, MenuInputAction.Accept, "Enter"),
        new(MenuKey.Space, MenuModifiers.None, MenuInputAction.Accept, "Space"),
        new(MenuKey.Tab, MenuModifiers.None, MenuInputAction.Back, "TAB"),
        new(MenuKey.Escape, MenuModifiers.None, MenuInputAction.Back, "Esc"),
        new(MenuKey.Backspace, MenuModifiers.None, MenuInputAction.Back, "Backspace"),
    ];

    public static readonly IReadOnlyList<KeyBinding> ConfirmKeys =
    [
        new(MenuKey.Enter, MenuModifiers.None, MenuInputAction.Accept, "Enter"),
        new(MenuKey.Tab, MenuModifiers.None, MenuInputAction.Back, "Tab"),
        new(MenuKey.Escape, MenuModifiers.None, MenuInputAction.Back, "Esc"),
        new(MenuKey.Backspace, MenuModifiers.None, MenuInputAction.Back, "Backspace"),
    ];

    public static IReadOnlyList<KeyBinding> Keys(WorkbenchView view) => view == WorkbenchView.Confirm ? ConfirmKeys : KeyOverrides;

    public static IReadOnlyList<MenuHint> Hints(WorkbenchView view, bool scrap = false) => view switch
    {
        WorkbenchView.Confirm => [new MenuHint(MenuInputAction.Accept, ConfirmKey), new MenuHint(MenuInputAction.Back, CancelKey)],
        WorkbenchView.Options => [new MenuHint(MenuInputAction.Accept, BuildKey), new MenuHint(MenuInputAction.Back, BackKey)],
        _ when scrap => [new MenuHint(MenuInputAction.Accept, ModifyKey), new MenuHint(MenuInputAction.Compare, ScrapKey), new MenuHint(MenuInputAction.Back, BackKey)],
        _ => [new MenuHint(MenuInputAction.Accept, ModifyKey), new MenuHint(MenuInputAction.Back, BackKey)],
    };

    public static double ConfirmHeight(int components) =>
        Math.Min(ConfirmQuestionBottom + (components > 0 ? components * ConfirmEntryHeight + ConfirmBetween : 0), ConfirmMaxHeight)
        + ConfirmBeforeButtons + ConfirmBarHeight + ConfirmAfterButtons;

    public static int ConfirmFits => (int)((ConfirmMaxHeight - ConfirmQuestionBottom - ConfirmBetween) / ConfirmEntryHeight);

    public static string ComponentText(BenchNeed need) => need.Name + " (" + Math.Min(need.Have, need.Needed) + "/" + need.Needed + ")";

    public static string NeedText(BenchNeed need) => need.Name + " " + Math.Min(need.Have, need.Needed) + "/" + need.Needed;

    public static string YieldText(BenchNeed need) => need.Name + " (" + need.Needed + ")";

    public static SwfBindings Shell(BenchArtState state, SwfTranslations words)
    {
        var b = new SwfBindings();
        var needs = state.View >= WorkbenchView.Options;
        var scrap = state.Question.Length > 0;
        var right = needs ? state.Needs.Select(n => new BenchArtRow(scrap ? YieldText(n) : NeedText(n), n.Have < n.Needed)).ToList() : state.Right;
        b.Hide.Add(LegendaryText);
        b.Hide.Add(PerkPanel0);
        b.Hide.Add(PerkPanel1);
        b.Hide.Add(LeftList + "/border");
        b.Hide.Add(RightList + "/border");
        foreach (var path in new[] { InventoryBase, LeftList, SlotBase, RightList, RightLabel })
            b.Show.Add(path);
        b.Text[ItemName] = state.Item;
        b.Text[InventoryBracket + BracketLabel] = words.Resolve(InventoryKey);
        b.Text[SlotBracket + BracketLabel] = words.Resolve(SlotsKey);
        b.Text[RightLabel] = words.Resolve(state.View switch { WorkbenchView.Targets => CurrentModsKey, WorkbenchView.Slots => AvailableModsKey, _ => scrap ? ScrapKey : RequiresKey });
        b.Place[SlotBase] = new SwfPlace(1, SlotBaseShiftX, 0);
        b.ScaleY[SlotBase] = SlotBaseScaleY;
        Brackets(b, state.View);
        var leftWindow = SwfBindings.Window(Rows(state.Left, state.LeftSelected), LeftRows, state.LeftScroll);
        var rightWindow = SwfBindings.Window(Rows(right, -1), RightRows, state.RightScroll);
        Arrows(b, LeftList, leftWindow, true);
        Arrows(b, RightList, rightWindow, needs);
        for (var i = 0; i < leftWindow.Rows.Count; i++)
            LeftRow(b, state.Left[leftWindow.First + i], i, leftWindow.Rows[i].Selected);
        for (var i = 0; i < rightWindow.Rows.Count; i++)
            RightRow(b, right[rightWindow.First + i], i);
        return b;
    }

    public static SwfBindings Confirm(BenchArtState state, SwfTranslations words, bool controller)
    {
        var b = new SwfBindings();
        var shown = state.Needs.Take(ConfirmFits).ToList();
        var height = ConfirmHeight(shown.Count);
        b.Text[ConfirmQuestion] = state.Question;
        b.Hide.Add(ConfirmScrollUp);
        b.Hide.Add(ConfirmScrollDown);
        b.ScaleY[ConfirmBack] = height / ConfirmDesignHeight;
        b.Place[ConfirmPanel] = new SwfPlace(1, 0, -(height - ConfirmDesignHeight) / 2);
        b.Place[ConfirmBar] = new SwfPlace(1, 0, height - ConfirmBarHeight - ConfirmAfterButtons - ConfirmBarY);
        for (var i = 0; i < shown.Count; i++)
        {
            var y = ConfirmQuestionBottom + i * ConfirmEntryHeight;
            var text = new SwfSpriteText(state.Question.Length > 0 ? YieldText(shown[i]) : ComponentText(shown[i]), ConfirmEntryTextX, ConfirmEntryTextY, ConfirmEntryWidth, ConfirmEntryTextHeight, ConfirmFont, false, Ink, SwfAlign.Left);
            b.Sprites.Add(new SwfSprite("", ConfirmPanel, ConfirmEntryX, y, ConfirmEntryBackAlpha, null, new SwfSpriteBar(ConfirmEntryBackX, ConfirmEntryBackY, ConfirmEntryBackWidth, ConfirmEntryHeight, 1, 0)));
            b.Sprites.Add(new SwfSprite("", ConfirmPanel, ConfirmEntryX, y, shown[i].Have < shown[i].Needed ? DimmedComponent : 1, text));
        }
        SwfHintBars.Add(b, ConfirmBar, TradeMenuArt.Resolve(Hints(WorkbenchView.Confirm), words), controller, ConfirmKeys);
        b.Hide.Add(ConfirmBar + "/" + SwfHintBars.LeftBracket);
        b.Hide.Add(ConfirmBar + "/" + SwfHintBars.RightBracket);
        return b;
    }

    private static List<SwfListRow> Rows(IReadOnlyList<BenchArtRow> rows, int selected) =>
        rows.Select((row, i) => new SwfListRow(row.Text, i == selected)).ToList();

    private static void Arrows(SwfBindings b, string list, SwfListWindow window, bool show)
    {
        if (!show || !window.MoreAbove)
            b.Hide.Add(list + "/ScrollUp");
        if (!show || !window.MoreBelow)
            b.Hide.Add(list + "/ScrollDown");
    }

    private static void Brackets(SwfBindings b, WorkbenchView view)
    {
        b.Show.Add(SlotBracket);
        b.Show.Add(ModBracket);
        if (view == WorkbenchView.Targets)
        {
            b.Hide.Add(SlotBracket);
            b.Hide.Add(ModBracket);
            return;
        }
        var mods = view >= WorkbenchView.Options;
        b.Place[InventoryBracket] = new SwfPlace(1, InventoryBracketX, -(mods ? ModsBracketStep : SlotsBracketStep));
        b.Alpha[InventoryBracket] = mods ? ModsAbove : SlotsAbove;
        if (!mods)
        {
            b.Hide.Add(ModBracket);
            return;
        }
        b.Place[SlotBracket] = new SwfPlace(1, 0, -SlotsBracketStep);
        b.Alpha[SlotBracket] = SlotsAbove;
    }

    private static void LeftRow(SwfBindings b, BenchArtRow row, int index, bool selected)
    {
        var y = index * LeftPitch;
        if (selected)
            b.Sprites.Add(new SwfSprite("", LeftList, LeftBarX, y, 1, null, new SwfSpriteBar(0, 0, LeftBarWidth, LeftPitch, 1, 0)));
        b.Sprites.Add(new SwfSprite("", LeftList, 0, y, row.Dim ? DimmedLeft : 1, new SwfSpriteText(row.Text, LeftTextX, LeftTextY, LeftTextWidth, LeftTextHeight, LeftFont, false, selected ? SelectedInk : Ink, SwfAlign.Left, true)));
    }

    private static void RightRow(SwfBindings b, BenchArtRow row, int index)
    {
        var y = index * RightPitch;
        b.Sprites.Add(new SwfSprite("", RightList, RightBarX, y, RightBarAlpha, null, new SwfSpriteBar(0, 0, RightBarWidth, RightBarHeight, 1, 0)));
        b.Sprites.Add(new SwfSprite("", RightList, 0, y, row.Dim ? DimmedRow : 1, new SwfSpriteText(row.Text, RightTextX, RightTextY, RightTextWidth, RightTextHeight, RightFont, false, Ink, SwfAlign.Left, true)));
    }
}

public static class SwfMovieReadOptions
{
    public static SwfReadOptions For(string entry) =>
        entry == ContainerArt.Movie ? ContainerArt.Read : entry == BarterArt.Movie ? BarterArt.Read : entry == ExamineArt.Movie ? ExamineArt.Read : entry == SpecialMenuArt.Movie ? SpecialMenuArt.Read : SwfReadOptions.None;
}
