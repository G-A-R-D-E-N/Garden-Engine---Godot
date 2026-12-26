namespace OpenCommonwealth.Services.Ui.Swf
{
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;

public static class PipboyArt
{
    public const string ShellMovie = "Interface/PipboyMenu.swf";
    public const string StatsMovie = "Interface/Pipboy_StatsPage.swf";

    public const string ConditionHost = "StatusTab_mc/ConditionBoy_mc";
    public const string ConditionHead = "Interface/Components/ConditionClips/Condition_Head.swf";
    public const string ConditionHeadAnchor = "Head_mc";
    public const double ConditionScale = 1.2;
    public const uint ConditionBodyFlags = 0;

    private const string Info = "Menu_mc/BottomBar_mc/Info_mc/";
    private const string Header = "Menu_mc/Header_mc/";
    private const string StatusTab = "StatusTab_mc";
    private const string SpecialTab = "SPECIALTab_mc";
    public const string PerksTab = "PerksTab_mc";
    public const string SpecialFigureHost = SpecialTab + "/VBHolder_mc";
    public const string SpecialFigureDir = "Interface/Components/VaultBoys/SPECIAL/";

    public static readonly string[] SpecialFigures = ["Strength", "Perception", "Endurance", "Charisma", "Intelligence", "Agility", "Luck"];

    public static string ListPath(StatusSubTab sub) => (sub == StatusSubTab.Perks ? PerksTab : SpecialTab) + "/List_mc";

    public static string SpecialFigure(string name) => SpecialFigureDir + name + ".swf";

    public static string? SpecialFigureFor(StatusSubTab sub, string? key) =>
        sub == StatusSubTab.Special && key is not null && key.StartsWith(PlayerStatusModel.SpecialPrefix, StringComparison.Ordinal)
            ? SpecialFigures.FirstOrDefault(name => string.Equals(name, key[PlayerStatusModel.SpecialPrefix.Length..], StringComparison.OrdinalIgnoreCase))
            : null;

    private static readonly (string Meter, string Key)[] Meters =
    {
        ("Head_Meter", PlayerStatusModel.LimbKey(LimbKind.Head)),
        ("LArm_Meter", PlayerStatusModel.LimbKey(LimbKind.LeftArm)),
        ("RArm_Meter", PlayerStatusModel.LimbKey(LimbKind.RightArm)),
        ("LLeg_Meter", PlayerStatusModel.LimbKey(LimbKind.LeftLeg)),
        ("RLeg_Meter", PlayerStatusModel.LimbKey(LimbKind.RightLeg)),
        ("Torso_Meter", PlayerStatusModel.TorsoKey),
    };

    public static string ConditionBody(uint flags) => "Interface/Components/ConditionClips/Condition_Body_" + flags + ".swf";

    public static bool IsDrawnRow(StatusSubTab tab, string? key) =>
        tab != StatusSubTab.Status || key is not null
        && (key == PlayerStatusModel.TorsoKey || key == "effects" || Meters.Any(meter => meter.Key == key));

    public static bool Step(StatusListView view, MenuInputAction action)
    {
        var status = view.Status;
        var start = status.CurrentKey;
        var last = start;
        for (var i = 0; i < status.View.Visible.Count; i++)
        {
            view.Handle(action);
            var key = status.CurrentKey;
            if (IsDrawnRow(status.SubTab, key))
                return true;
            if (key == last)
                break;
            last = key;
        }
        if (start is not null)
            status.Select(start);
        return false;
    }

    public static void SelectFirstDrawn(StatusListView view)
    {
        var status = view.Status;
        if (IsDrawnRow(status.SubTab, status.CurrentKey))
            return;
        var index = status.View.Visible.ToList().FindIndex(row => IsDrawnRow(status.SubTab, row.Key));
        if (index >= 0)
            status.View.SelectVisible(index);
    }

    public static SwfBindings Shell(StatusListView view, IPipBoyStatusSource? source)
    {
        var b = new SwfBindings();
        var segments = PipBoyFooter.Segments(PipBoyTab.Stats, source);
        b.Text[Info + "HP_tf"] = Segment(segments, 0);
        var meter = source?.Level is not null && source.LevelProgress is { } fill && double.IsFinite(fill);
        b.Text[Info + "LVL_tf"] = Segment(segments, 1);
        b.Text[Info + "AP_tf"] = Segment(segments, 2);
        if (meter)
            b.FillX[Info + "XPMeter_mc/Fill_mc"] = source!.LevelProgress!.Value;
        else
            b.Hide.Add(Info + "XPMeter_mc");
        PipboyComponentArt.BindHealthRadsBar(b, source);
        b.Text[Header + "TabHeader_mc/AlphaHolder/Selected/textField_tf"] = view.Tabs[view.TabIndex];
        foreach (var slot in new[] { "RightOne", "LeftOne", "RightTwo", "LeftTwo" })
            b.Hide.Add(Header + "TabHeader_mc/AlphaHolder/" + slot);
        b.Hide.Add(Header + "LeftTriggerButton_mc");
        b.Hide.Add(Header + "RightTriggerButton_mc");
        return b;
    }

    public static SwfBindings StatsPage(StatusListView view)
    {
        var b = new SwfBindings();
        if (view.Status.SubTab == StatusSubTab.Status)
            BindStatus(b, view.Status);
        else
            BindList(b, view);
        return b;
    }

    private const double StatusSideX = 38.25;
    private const double StatusSideY = 147.0;
    private const double StatusSideWidth = 220.0;
    private const double StatusSideRowHeight = 24.0;
    private const double StatusSidePitch = 26.0;
    private const double WidgetTextX = 72.0;
    private const double WidgetTextY = 24.0;
    private const double WidgetTextWidth = 96.0;
    private const double WidgetTextHeight = 28.0;

    private static void BindStatus(SwfBindings b, PlayerStatusModel status)
    {
        b.Show.Add(StatusTab);
        b.Hide.Add(SpecialTab);
        b.Hide.Add(PerksTab);
        BindWidget(b, StatusTab + "/DMGWidget_mc", status.DamageLine);
        BindWidget(b, StatusTab + "/DRWidget_mc", status.ResistLine);
        b.Text[StatusTab + "/Name_tf"] = status.Heading;
        var rows = status.Condition.ToDictionary(row => row.Key);
        foreach (var (meter, key) in Meters)
        {
            var path = StatusTab + "/" + meter;
            if (!rows.TryGetValue(key, out var row))
            {
                b.Hide.Add(path);
                continue;
            }
            b.FillX[path + "/Fill_mc"] = row.Fraction;
            b.FillX[path + "/GhostFill_mc"] = row.PendingFraction;
        }
        if (status.EffectsShown)
        {
            b.Lists[StatusTab + "/ActiveEffects_mc"] = status.ActiveEffectLines
                .Skip(status.EffectScroll).Take(status.EffectViewRows).Select(line => new SwfListRow(line, false)).ToList();
            return;
        }
        var y = StatusSideY;
        foreach (var row in status.View.Visible)
        {
            if (row.Key is "damage" or "resist" || row.Key == PlayerStatusModel.TorsoKey || Meters.Any(meter => meter.Key == row.Key))
                continue;
            var text = row.Value.Length > 0 ? row.Label + "  " + row.Value : row.Label;
            var selected = row.Key == status.CurrentKey;
            b.Sprites.Add(new SwfSprite(
                "",
                StatusTab,
                StatusSideX,
                y,
                1,
                new SwfSpriteText(text, 4, 2, StatusSideWidth - 8, StatusSideRowHeight, 16, false, selected ? 0x000000u : 0xFFFFFFu, SwfAlign.Left, true),
                Bar: selected ? new SwfSpriteBar(0, 0, StatusSideWidth, StatusSideRowHeight, 1, 0) : null));
            y += StatusSidePitch;
        }
    }

    private static void BindWidget(SwfBindings b, string path, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            b.Hide.Add(path);
            return;
        }
        b.Show.Add(path);
        b.Sprites.Add(new SwfSprite("", path, WidgetTextX, WidgetTextY, 1,
            new SwfSpriteText(value, 0, 0, WidgetTextWidth, WidgetTextHeight, 16, false, 0xFFFFFFu, SwfAlign.Left, true)));
    }

    private static void BindList(SwfBindings b, StatusListView view)
    {
        var perks = view.Status.SubTab == StatusSubTab.Perks;
        b.Hide.Add(StatusTab);
        b.Hide.Add(perks ? SpecialTab : PerksTab);
        var tab = perks ? PerksTab : SpecialTab;
        b.Show.Add(tab);
        b.Show.Add(tab + "/Description_tf");
        var rows = new List<SwfListRow>();
        for (var i = view.ScrollTop; i < view.RowCount && i < view.ScrollTop + view.ViewRows; i++)
        {
            var detail = view.RowDetail(i);
            rows.Add(new SwfListRow(detail.Length > 0 ? view.RowText(i) + "  " + detail : view.RowText(i), i == view.SelectedIndex));
        }
        b.Lists[ListPath(view.Status.SubTab)] = rows;
        b.Text[tab + "/Description_tf"] = Description(view.Status);
    }

    private static string Description(PlayerStatusModel status)
    {
        if (status.EmptyMessage.Length > 0)
            return status.EmptyMessage;
        return status.RankLine.Length > 0 ? status.RankLine + "\n" + status.SelectedDescription : status.SelectedDescription;
    }

    private static string Segment(IReadOnlyList<string> segments, int index) =>
        index < segments.Count ? segments[index] : PipBoyFooter.Unknown;
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
using System.Globalization;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;

public static class PipboyDataArt
{
    public const string WorkshopAlertTemplate = "workshop_alert";
    public const string WorkshopIncreasingTemplate = "workshop_increasing";
    public const string WorkshopAlertSymbol = "Pipboy_DataPage_fla.Workshop_IC_AlertHolder_17";

    private const string QuestsTab = "QuestsTab_mc";
    private const string StatisticsTab = "StatsTab_mc";
    private const string WorkshopsTab = "WorkshopsTab_mc";
    private const string WorkshopItemCard = WorkshopsTab + "/ItemCard_mc";
    private const double NowPlayingY = 276;
    private const double NowPlayingWidth = 300;
    private const double NowPlayingHeight = 120;

    private static readonly (string Clip, string Metric, string Key)[] WorkshopEntries =
    [
        ("PeopleEntry_mc", "People", "$WS_People"), ("FoodEntry_mc", "Food", "$WS_Food"),
        ("WaterEntry_mc", "Water", "$WS_Water"), ("PowerEntry_mc", "Power", "$WS_Power"),
        ("SafetyEntry_mc", "Defense", "$WS_Safety"), ("BedsEntry_mc", "Beds", "$WS_Beds"),
        ("HappyEntry_mc", "Happiness", "$WS_Happy"),
    ];

    public static IEnumerable<SwfTemplate> Templates()
    {
        yield return new SwfTemplate(WorkshopAlertTemplate, WorkshopAlertSymbol, null, 1);
        yield return new SwfTemplate(WorkshopIncreasingTemplate, WorkshopAlertSymbol, null, 2);
    }

    public static SwfBindings Stats(StatusListView view, SwfScroll? scroll = null)
    {
        var b = PipboyArt.StatsPage(view);
        if (view.Status.SubTab == StatusSubTab.Status)
            return b;
        var list = PipboyArt.ListPath(view.Status.SubTab);
        var window = SwfScroll.Window(scroll, list, Rows(view));
        b.Lists[list] = window.Rows;
        b.Show.Add(list);
        return b;
    }

    public static SwfBindings Quests(QuestListView view, SwfScroll? scroll = null)
    {
        var b = new SwfBindings();
        b.Hide.Add(StatisticsTab);
        b.Hide.Add(WorkshopsTab);
        b.Hide.Add(QuestsTab + "/VaultBoyHolder_mc");
        List(b, QuestsTab + "/QuestsList_mc", view, scroll, includeDetail: false);
        var quest = view.Selected;
        b.Text[QuestsTab + "/Description_tf"] = quest?.Description ?? "";
        var objectives = (quest?.Objectives ?? []).Select(o => new SwfListRow(o.Text + (o.Optional ? " (optional)" : ""), false, o.Completed)).ToList();
        if (objectives.Count == 0)
        {
            b.Hide.Add(QuestsTab + "/ObjectivesList_mc");
            return b;
        }
        var window = SwfBindings.Window(objectives);
        b.Lists[QuestsTab + "/ObjectivesList_mc"] = window.Rows;
        Frame(b, QuestsTab + "/ObjectivesList_mc", window);
        return b;
    }

    public static SwfBindings Statistics(StatisticsListView view, SwfScroll? scroll = null)
    {
        var b = new SwfBindings();
        b.Hide.Add(QuestsTab);
        b.Hide.Add(WorkshopsTab);
        b.Show.Add(StatisticsTab);
        List(b, StatisticsTab + "/CategoryList_mc", view, scroll, includeDetail: false);
        var entries = (view.Selected?.Entries ?? []).Select(e => new SwfListRow(e.Label + "  " + e.Value, false)).ToList();
        var window = SwfBindings.Window(entries);
        b.Lists[StatisticsTab + "/ValueList_mc"] = window.Rows;
        Frame(b, StatisticsTab + "/ValueList_mc", window);
        return b;
    }

    public static SwfBindings Workshops(WorkshopListView view, SwfScroll? scroll = null, SwfTranslations? words = null)
    {
        var b = new SwfBindings();
        b.Hide.Add(QuestsTab);
        b.Hide.Add(StatisticsTab);
        b.Show.Add(WorkshopsTab);
        List(b, WorkshopsTab + "/List_mc", view, scroll);
        if (view.Selected is { } workshop)
            BindWorkshopCard(b, workshop, words);
        else
            b.Hide.Add(WorkshopItemCard);
        return b;
    }

    public static SwfBindings Notes(NoteListView view, SwfScroll? scroll = null)
    {
        var b = new SwfBindings();
        b.Hide.Add(StatisticsTab);
        b.Hide.Add(WorkshopsTab);
        b.Hide.Add(QuestsTab + "/VaultBoyHolder_mc");
        b.Hide.Add(QuestsTab + "/ObjectivesList_mc");
        List(b, QuestsTab + "/QuestsList_mc", view, scroll, includeDetail: false);
        b.Text[QuestsTab + "/Description_tf"] = view.Selected is { } note ? note.Title + "\n" + note.Text : "No notes";
        return b;
    }

    private static void BindWorkshopCard(SwfBindings b, Workshop workshop, SwfTranslations? words)
    {
        b.Show.Add(WorkshopItemCard);
        foreach (var (clip, name, key) in WorkshopEntries)
        {
            var entry = WorkshopItemCard + "/" + clip;
            var metric = workshop.Metrics?.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
            b.Text[entry + "/Label_tf"] = words is not null && words.TryResolve(key, out var translated) ? translated : name;
            b.Text[entry + "/Value_tf"] = WorkshopMetricValue(metric);
            if (metric?.Rating < 0)
                b.Sprites.Add(new SwfSprite(WorkshopAlertTemplate, entry + "/Alert_mc", 0, 0, 1));
            else if (metric?.Rating > 0)
                b.Sprites.Add(new SwfSprite(WorkshopIncreasingTemplate, entry + "/Alert_mc", 0, 0, 1));
        }
    }

    private static string WorkshopMetricValue(WorkshopMetric? metric) =>
        metric?.Value is { } number && double.IsFinite(number)
            ? number.ToString("0.##", CultureInfo.InvariantCulture)
            : WorkshopLog.Unknown;

    public static SwfBindings Radio(RadioListView view, SwfScroll? scroll = null)
    {
        var b = new SwfBindings();
        var stations = view.Radio.View.Visible;
        var rows = new List<SwfListRow>(stations.Count);
        for (var i = 0; i < stations.Count; i++)
            rows.Add(new SwfListRow(stations[i].Name, i == view.SelectedIndex, !stations[i].Enabled));
        var window = SwfScroll.Window(scroll, "List_mc", rows);
        b.Lists["List_mc"] = window.Rows;
        Frame(b, "List_mc", window);
        PipboyRadioWave.Apply(b, view.Radio);
        var text = string.Join("\n", view.Radio.NowPlayingLines.Append(view.Radio.Error ?? "").Where(line => line.Length > 0));
        if (text.Length > 0)
            b.Sprites.Add(new SwfSprite("", "List_mc", 0, NowPlayingY, 1, new SwfSpriteText(text, 0, 0, NowPlayingWidth, NowPlayingHeight, 16, false, 0xFFFFFF, SwfAlign.Left, false, true)));
        return b;
    }

    public static IReadOnlyList<SwfListRow> Rows(IListMenuView view) => Rows(view, true);

    public static IReadOnlyList<SwfListRow> Rows(IListMenuView view, bool includeDetail)
    {
        var rows = new List<SwfListRow>(view.RowCount);
        for (var i = 0; i < view.RowCount; i++)
        {
            var detail = includeDetail ? view.RowDetail(i) : string.Empty;
            rows.Add(new SwfListRow(detail.Length > 0 ? view.RowText(i) + "  " + detail : view.RowText(i), i == view.SelectedIndex));
        }
        return rows;
    }

    private static void List(SwfBindings b, string path, IListMenuView view, SwfScroll? scroll, bool includeDetail = true)
    {
        var window = SwfScroll.Window(scroll, path, Rows(view, includeDetail));
        b.Lists[path] = window.Rows;
        Frame(b, path, window);
    }

    private static void Frame(SwfBindings b, string path, SwfListWindow window)
    {
        b.Show.Add(path);
        b.Hide.Add(path + "/border");
        (window.MoreAbove ? b.Show : b.Hide).Add(path + "/ScrollUp");
        (window.MoreBelow ? b.Show : b.Hide).Add(path + "/ScrollDown");
    }
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;

public static class PipboyInvArt
{
    public const string Movie = "Interface/Pipboy_InvPage.swf";

    private const string Info = "Menu_mc/BottomBar_mc/Info_mc/";
    private const string Header = "Menu_mc/Header_mc/";
    private const string Carousel = Header + "TabHeader_mc/AlphaHolder/";
    private const string ListPath = "List_mc";
    private const string CardPath = "ItemCard_mc";
    private const double CardScale = 1.0;
    private const string WeightKey = ItemCardArt.WeightKey;
    private const string ValueKey = ItemCardArt.ValueKey;

    public static readonly string[] FooterFields = { "HP_tf", "LVL_tf", "AP_tf" };

    private static readonly (string Slot, int Offset)[] TabSlots =
    {
        ("Selected", 0), ("RightOne", 1), ("LeftOne", -1), ("RightTwo", 2), ("LeftTwo", -2),
    };

    private static readonly string[] Templates = { "ComponentList_mc", "ComponentOwnersList_mc" };

    public static SwfBindings Shell(InventoryListView view, IPipBoyStatusSource? source)
    {
        var b = new SwfBindings();
        var segments = PipBoyFooter.Segments(PipBoyTab.Inventory, source);
        for (var i = 0; i < FooterFields.Length; i++)
        {
            if (i < segments.Count)
                b.Text[Info + FooterFields[i]] = segments[i];
            else
                b.Hide.Add(Info + FooterFields[i]);
        }
        b.Hide.Add(Info + "XPMeter_mc");
        b.Hide.Add(Header + "LeftTriggerButton_mc");
        b.Hide.Add(Header + "RightTriggerButton_mc");
        BindTabs(b, view);
        return b;
    }

    public static SwfBindings Page(InventoryListView view, SwfScroll? scroll = null, SwfTranslations? words = null, ComparisonThresholds? thresholds = null)
    {
        if (view.ComponentView)
            return PipboyComponentArt.Page(view, scroll);
        var b = new SwfBindings();
        foreach (var template in Templates)
            b.Hide.Add(template);
        var rows = new List<SwfListRow>(view.RowCount);
        for (var i = 0; i < view.RowCount; i++)
            rows.Add(new SwfListRow(view.ArtRowText(i), i == view.SelectedIndex));
        var window = SwfScroll.Window(scroll, ListPath, rows);
        b.Lists[ListPath] = window.Rows;
        b.Hide.Add(ListPath + "/border");
        if (!window.MoreAbove)
            b.Hide.Add(ListPath + "/ScrollUp");
        if (!window.MoreBelow)
            b.Hide.Add(ListPath + "/ScrollDown");
        ItemCardArt.Add(b, CardEntries(view, thresholds), CardPath, CardScale, words);
        return b;
    }

    private static IReadOnlyList<CardEntry> CardEntries(InventoryListView view, ComparisonThresholds? thresholds)
    {
        if (view.Selected is not { } item)
            return Array.Empty<CardEntry>();
        var rows = view.CompareRows;
        var stats = item.StatList;
        var entries = new List<CardEntry>();
        foreach (var stat in stats)
        {
            if (stats.Any(other => other.Name + ItemStat.DurationSuffix == stat.Name))
                continue;
            var duration = stats.FirstOrDefault(other => other.Name == stat.Name + ItemStat.DurationSuffix)?.Value ?? 0;
            entries.Add(Entry(stat.Name, stat.Name, stat.DisplayValue ?? stat.Text ?? NumberText.Format(stat.Value), rows, thresholds, duration));
        }
        entries.Add(Entry(WeightKey, InventoryModel.WeightStat, NumberText.Format(item.Weight), rows, thresholds));
        entries.Add(Entry(ValueKey, InventoryModel.ValueStat, NumberText.Format(item.Value), rows, thresholds));
        entries.Reverse();
        return entries;
    }

    private static CardEntry Entry(string label, string row, string value, IReadOnlyList<StatComparison> rows, ComparisonThresholds? thresholds, double duration = 0)
    {
        if (rows.FirstOrDefault(r => r.Name == row) is not { } compared)
            return new CardEntry(label, value, Precision: NumberText.Decimals, Duration: duration);
        return new CardEntry(label, value, compared.Delta, ItemCardArt.DifferenceRating(compared, thresholds), NumberText.Decimals, duration);
    }

    private static void BindTabs(SwfBindings b, InventoryListView view)
    {
        var tabs = view.Tabs;
        if (tabs.Count == 0)
            return;
        var shown = new HashSet<int>();
        foreach (var (slot, offset) in TabSlots)
        {
            var index = ((view.TabIndex + offset) % tabs.Count + tabs.Count) % tabs.Count;
            if (shown.Add(index))
                b.Text[Carousel + slot + "/textField_tf"] = tabs[index].ToUpperInvariant();
            else
                b.Hide.Add(Carousel + slot);
        }
    }
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Hud;

public static class PipboyPrefs
{
    public const string Section = "Pipboy";
    public const string KeyR = "fPipboyEffectColorR";
    public const string KeyG = "fPipboyEffectColorG";
    public const string KeyB = "fPipboyEffectColorB";

    public static readonly HudColor Default = new(0.08, 1.0, 0.09);

    public static HudColor? UserColor { get; private set; }

    public static void ApplyUserSetting(double r, double g, double b) =>
        UserColor = double.IsFinite(r) && double.IsFinite(g) && double.IsFinite(b)
            && (Math.Abs(r - Default.R) > 1e-6 || Math.Abs(g - Default.G) > 1e-6 || Math.Abs(b - Default.B) > 1e-6)
            ? new HudColor(Math.Clamp(r, HudColor.Min, HudColor.Max), Math.Clamp(g, HudColor.Min, HudColor.Max), Math.Clamp(b, HudColor.Min, HudColor.Max))
            : null;

    public static HudColor Parse(string? iniText) => FromDocument(Fo4IniDocument.Parse(iniText));

    public static HudColor FromDocument(Fo4IniDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return new HudColor(
            Channel(document, KeyR, Default.R),
            Channel(document, KeyG, Default.G),
            Channel(document, KeyB, Default.B));
    }

    public static HudColor Load(string? path = null)
    {
        if (path is not null)
            return FromDocument(Fo4IniService.Instance.Load(path));
        if (UserColor is { } user)
            return user;
        var directory = HudPrefs.IniDirectory();
        return directory is null ? Default : FromDocument(Fo4IniService.Instance.LoadLayered(directory));
    }

    private static double Channel(Fo4IniDocument document, string key, double fallback) =>
        document.TryGetDouble(Section, key, out var value) ? Math.Clamp(value, HudColor.Min, HudColor.Max) : fallback;
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;

public interface ISwfMetrics
{
    bool Origin(string path, out double x, out double y);

    bool TextSpan(string path, string text, out double left, out double right);
}

public readonly record struct InfoField(double X, double Y, double Width, SwfAlign Align);

public static class PipboyShell
{
    public const double SelectorGap = 12.5;
    public const double TabSpacing = 12.5;
    public const double LineThickness = 3;
    public const string HintBar = "Menu_mc/ButtonHintBar_mc";

    public const string BottomBar = "Menu_mc/BottomBar_mc";
    public const string InfoClip = BottomBar + "/Info_mc";
    public const int WeaponsInfoFrame = 1;
    public const int ApparelInfoFrame = 2;
    public const int AidInfoFrame = 3;
    public const int MiscInfoFrame = 4;
    public const int DataInfoFrame = 5;
    public const int NoneInfoFrame = 6;
    public const string DamageWidget = "DMGDRWidget_mc";
    public const string HpFill = "HPMeter/Fill_mc";
    public const string HpGhost = "HPMeter/GhostFill_mc";
    public const double InfoTextHeight = 33.6;
    public const int InfoTextSize = 28;

    public static readonly InfoField Weight = new(54.0, 5.9, 136.0, SwfAlign.Left);
    public static readonly InfoField Caps = new(251.5, 5.65, 127.6, SwfAlign.Left);
    public static readonly InfoField Date = new(8.0, 6.9, 146.0, SwfAlign.Left);
    public static readonly InfoField Time = new(207.0, 6.9, 127.6, SwfAlign.Left);
    public static readonly InfoField Location = new(409.0, 6.9, 381.0, SwfAlign.Right);

    private const string Info = InfoClip + "/";
    private const string Header = "Menu_mc/Header_mc/";
    private const string PageHeader = Header + "PageHeader_mc";
    private const string TabHeader = Header + "TabHeader_mc";
    private const string Carousel = TabHeader + "/AlphaHolder/";

    public static readonly string[] FooterFields = { "HP_tf", "LVL_tf", "AP_tf" };

    public static readonly string[] Required =
    {
        Info + "HP_tf", Info + "LVL_tf", Info + "AP_tf", Info + "XPMeter_mc", Info + "XPMeter_mc/Fill_mc",
        PageHeader + "/STAT_tf", PageHeader + "/INV_tf", PageHeader + "/DATA_tf", PageHeader + "/MAP_tf", PageHeader + "/RADIO_tf",
        PageHeader + "/Selector_Left", PageHeader + "/Selector_Right", PageHeader + "/LeftBorder", PageHeader + "/RightBorder",
        Carousel + "Selected/textField_tf", Carousel + "LeftOne", Carousel + "RightOne", Carousel + "LeftTwo", Carousel + "RightTwo",
        HintBar,
    };

    private static readonly (PipBoyTab Tab, string Field, string Label)[] Pages =
    {
        (PipBoyTab.Stats, "STAT_tf", "STAT"),
        (PipBoyTab.Inventory, "INV_tf", "INV"),
        (PipBoyTab.Data, "DATA_tf", "DATA"),
        (PipBoyTab.Map, "MAP_tf", "MAP"),
        (PipBoyTab.Radio, "RADIO_tf", "RADIO"),
    };

    public static readonly (string Slot, int Offset)[] Slots =
    {
        ("Selected", 0), ("LeftOne", -1), ("RightOne", 1), ("LeftTwo", -2), ("RightTwo", 2),
    };

    public static SwfBindings Bind(PipBoyTab tab, IReadOnlyCollection<PipBoyTab> pages, IListMenuView? list, IPipBoyStatusSource? source, ISwfMetrics? metrics, IReadOnlyList<MenuHint>? hints = null, bool controller = false)
    {
        var b = new SwfBindings();
        BindFooter(b, tab, source, list is InventoryListView inventory ? inventory.Inventory.Category : null);
        b.Hide.Add(Header + "LeftTriggerButton_mc");
        b.Hide.Add(Header + "RightTriggerButton_mc");
        if (hints is null)
            b.Hide.Add(HintBar);
        else
            SwfHintBars.Add(b, HintBar, hints, controller);
        var span = BindPages(b, tab, pages, metrics);
        BindTabs(b, list, span, metrics);
        return b;
    }

    public static string InfoTemplate(int frame) => "pipboy_info_" + frame;

    public static int InventoryFrame(string? category) => category switch
    {
        "Weapons" => WeaponsInfoFrame,
        "Apparel" => ApparelInfoFrame,
        "Aid" => AidInfoFrame,
        _ => MiscInfoFrame,
    };

    public static IEnumerable<SwfTemplate> Templates()
    {
        yield return new SwfTemplate(InfoTemplate(WeaponsInfoFrame), null, InfoClip, WeaponsInfoFrame, 0, [DamageWidget]);
        yield return new SwfTemplate(InfoTemplate(ApparelInfoFrame), null, InfoClip, ApparelInfoFrame, 0, [DamageWidget]);
        yield return new SwfTemplate(InfoTemplate(AidInfoFrame), null, InfoClip, AidInfoFrame);
        yield return new SwfTemplate(InfoTemplate(MiscInfoFrame), null, InfoClip, MiscInfoFrame);
        yield return new SwfTemplate(InfoTemplate(DataInfoFrame), null, InfoClip, DataInfoFrame);
        yield return new SwfTemplate(InfoTemplate(NoneInfoFrame), null, InfoClip, NoneInfoFrame);
    }

    private static void BindFooter(SwfBindings b, PipBoyTab tab, IPipBoyStatusSource? source, string? category)
    {
        var segments = PipBoyFooter.Segments(tab, source).ToList();
        if (tab == PipBoyTab.Inventory)
        {
            var frame = InventoryFrame(category);
            DrawInfoFrame(b, InfoTemplate(frame), (At(segments, 0), Weight), (At(segments, 1), Caps));
            if (frame == AidInfoFrame)
                BindHealthMeter(b, source);
            return;
        }
        if (tab is PipBoyTab.Data or PipBoyTab.Map)
        {
            var place = tab == PipBoyTab.Map && segments.Count > 2 ? segments[2] : " ";
            DrawInfoFrame(b, InfoTemplate(DataInfoFrame), (At(segments, 0), Date), (At(segments, 1), Time), (place, Location));
            return;
        }
        if (tab == PipBoyTab.Radio)
        {
            DrawInfoFrame(b, InfoTemplate(NoneInfoFrame));
            return;
        }
        var meter = tab == PipBoyTab.Stats && source?.Level is not null && source.LevelProgress is { } fill && double.IsFinite(fill);
        for (var i = 0; i < FooterFields.Length; i++)
        {
            if (i < segments.Count)
                b.Text[Info + FooterFields[i]] = segments[i];
            else
                b.Hide.Add(Info + FooterFields[i]);
        }
        if (meter)
            b.FillX[Info + "XPMeter_mc/Fill_mc"] = source!.LevelProgress!.Value;
        else
            b.Hide.Add(Info + "XPMeter_mc");
        if (tab == PipBoyTab.Stats)
            PipboyComponentArt.BindHealthRadsBar(b, source);
    }

    public static string TemplatePath(int frame, string relative) => SwfStage.TemplatePrefix + InfoTemplate(frame) + "/" + relative;

    public static double HealthFraction(IPipBoyStatusSource? source) =>
        source is { Health: { } health, MaxHealth: { } max } && double.IsFinite(health) && double.IsFinite(max) && max > 0 ? Math.Clamp(health / max, 0, 1) : 0;

    public static double? GhostFraction(IPipBoyStatusSource? source) =>
        source is { Health: { } health, MaxHealth: { } max, PendingHealthGain: { } gain }
            && double.IsFinite(health) && double.IsFinite(max) && double.IsFinite(gain) && max > 0 && gain > 0
            ? Math.Clamp((health + gain) / max, 0, 1)
            : null;

    private static void BindHealthMeter(SwfBindings b, IPipBoyStatusSource? source)
    {
        b.FillX[TemplatePath(AidInfoFrame, HpFill)] = HealthFraction(source);
        if (GhostFraction(source) is { } ghost)
            b.FillX[TemplatePath(AidInfoFrame, HpGhost)] = ghost;
        else
            b.Hide.Add(TemplatePath(AidInfoFrame, HpGhost));
    }

    private static string At(IReadOnlyList<string> segments, int index) =>
        index < segments.Count ? segments[index] : PipBoyFooter.Unknown;

    private static void DrawInfoFrame(SwfBindings b, string template, params (string Text, InfoField Field)[] fields)
    {
        b.Hide.Add(InfoClip);
        b.Sprites.Add(new SwfSprite(template, BottomBar, 0, 0, 1));
        foreach (var (text, field) in fields)
            b.Sprites.Add(new SwfSprite("", BottomBar, field.X, field.Y, 1,
                new SwfSpriteText(text, 0, 0, field.Width, InfoTextHeight, InfoTextSize, true, 0xFFFFFF, field.Align, true)));
    }

    public static string PagePath(PipBoyTab tab) => PageHeader + "/" + Pages.First(p => p.Tab == tab).Field;

    public static string SlotPath(string slot) => Carousel + slot + "/textField_tf";

    private static (double Left, double Right)? BindPages(SwfBindings b, PipBoyTab current, IReadOnlyCollection<PipBoyTab> pages, ISwfMetrics? metrics)
    {
        (double, double)? span = null;
        foreach (var (tab, field, label) in Pages)
        {
            var path = PageHeader + "/" + field;
            if (!pages.Contains(tab))
            {
                b.Hide.Add(path);
                continue;
            }
            b.Text[path] = label;
            if (tab == current && metrics is not null && metrics.TextSpan(path, label, out var left, out var right))
                span = (left, right);
        }
        if (span is not { } found || metrics is null)
            return null;
        PlaceSelector(b, metrics, PageHeader + "/Selector_Left", PageHeader + "/LeftBorder", found.Item1 - SelectorGap);
        PlaceSelector(b, metrics, PageHeader + "/Selector_Right", PageHeader + "/RightBorder", found.Item2 + SelectorGap);
        return found;
    }

    private static void PlaceSelector(SwfBindings b, ISwfMetrics metrics, string selector, string border, double x)
    {
        if (!metrics.Origin(selector, out var sx, out _) || !metrics.Origin(border, out var bx, out var by))
            return;
        b.Place[selector] = new SwfPlace(1, x - sx, 0);
        b.Sprites.Add(new SwfSprite("", PageHeader, Math.Min(bx, x), by - LineThickness / 2, 1, Bar: new SwfSpriteBar(0, 0, Math.Abs(x - bx), LineThickness, 1)));
    }

    private static void BindTabs(SwfBindings b, IListMenuView? list, (double Left, double Right)? pageSpan, ISwfMetrics? metrics)
    {
        var tabs = list?.Tabs ?? [];
        if (list is null || tabs.Count <= 1)
        {
            b.Hide.Add(TabHeader);
            return;
        }
        var widths = new Dictionary<string, double>();
        foreach (var (slot, offset) in Slots)
        {
            var index = list.TabIndex + offset;
            var path = Carousel + slot;
            if (index < 0 || index >= tabs.Count)
            {
                b.Hide.Add(path);
                continue;
            }
            var text = tabs[index].ToUpperInvariant();
            b.Text[path + "/textField_tf"] = text;
            if (metrics is not null && metrics.TextSpan(path + "/textField_tf", text, out var left, out var right))
                widths[slot] = right - left;
        }
        if (metrics is null || pageSpan is not { } page)
            return;
        if (metrics.Origin(TabHeader, out var headerX, out _))
            b.Place[TabHeader] = new SwfPlace(1, (page.Left + page.Right) / 2 - headerX, 0);
        PlaceSlot(b, metrics, widths, "LeftOne", "Selected", -1);
        PlaceSlot(b, metrics, widths, "LeftTwo", "LeftOne", -1);
        PlaceSlot(b, metrics, widths, "RightOne", "Selected", 1);
        PlaceSlot(b, metrics, widths, "RightTwo", "RightOne", 1);
    }

    private static void PlaceSlot(SwfBindings b, ISwfMetrics metrics, Dictionary<string, double> widths, string slot, string next, int side)
    {
        if (!widths.TryGetValue(slot, out var width) || !widths.TryGetValue(next, out var nextWidth)
            || !metrics.Origin(Carousel + slot, out var ox, out _) || !metrics.Origin(Carousel + next, out var nx, out _))
            return;
        var anchor = nx + (b.Place.TryGetValue(Carousel + next, out var moved) ? moved.Tx : 0);
        b.Place[Carousel + slot] = new SwfPlace(1, anchor + side * (nextWidth / 2 + width / 2 + TabSpacing) - ox, 0);
    }
}
}
