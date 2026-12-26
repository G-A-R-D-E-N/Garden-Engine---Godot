using System.Globalization;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth.Services.Ui.Swf;

public sealed record WorkshopSlot(MenuInputAction Key, MenuInputAction Does, string Label);

public static class WorkshopArt
{
    public const string Movie = "Interface/Workshop.swf";
    public const string Root = "WorkshopBase_mc/";
    public const string HintBar = Root + "ButtonBackground_mc";
    public const string ItemName = Root + "ItemNameBase_mc/ItemName_tf";
    public const string DisplayPath = Root + "DisplayPathBase_mc/DisplayPath_tf";
    public const string ItemCount = Root + "BuiltItemCountText_mc/ItemCount_tf";
    public const string Description = Root + "DescriptionBase_mc";
    public const string DescriptionText = Description + "/Description_tf";
    public const string Requirements = Root + "RequirementsBase_mc";
    public const string RequirementsHeader = Requirements + "/TopListText_tf";
    public const string RequirementsList = Requirements + "/RequirementsList_mc";
    public const string LowerBracket = Requirements + "/RequirementsListBackground_mc/LowerRequirementsBracket_mc";
    public const string Bracket = Root + "SelectionBracket_mc/";
    public const string HeaderSetting = "sWorkshopMenuBuildText";
    public const string EntryTemplate = "workshop_requirement";
    public const string EntrySymbol = "RequirementsListEntry";
    public const string EntryText = "textField";
    public const string EntryCount = "count";
    public const string EntryTagged = "TaggedIcon_mc";

    public const double RequirementsStageY = 224.6;
    public const double RequirementsTop = 160;
    public const double ListY = 31.5;
    public const double ListBackgroundY = 4.4;
    public const double BlockGap = 10;
    public const double BracketStageY = 27;
    public const double EntryHeight = 28.3;
    public const double EntrySpacing = -5;
    public const int MaxRows = 8;
    public const int MaxEntryText = 18;
    public const double StatusPitch = 20;
    public const double StatusWidth = 600;
    public const int StatusFont = 15;
    public const string PathSeparator = " >  ";

    private static readonly string[] HiddenNames =
    [
        "NewRecipeIcon_mc", "RequirementsBase_mc/RequirementsList_mc/border", "RequirementsBase_mc/RequirementsList_mc/ScrollUp",
        "RequirementsBase_mc/RequirementsList_mc/ScrollDown", "SelectionBracket_mc/Up_mc", "SelectionBracket_mc/Down_mc",
    ];

    public static readonly string[] Hidden = HiddenNames.Select(name => Root + name).ToArray();

    public static readonly string[] Required =
    [
        HintBar, ItemName, DisplayPath, ItemCount, Description, DescriptionText, Requirements, RequirementsHeader, RequirementsList,
        LowerBracket, Bracket + "Left_mc", Bracket + "Right_mc", Bracket + "Up_mc", Bracket + "Down_mc",
    ];

    public static readonly IReadOnlyList<KeyBinding> KeyOverrides =
    [
        new(MenuKey.Enter, MenuModifiers.None, MenuInputAction.Accept, "Enter"),
        new(MenuKey.Tab, MenuModifiers.None, MenuInputAction.Back, "TAB"),
        new(MenuKey.R, MenuModifiers.None, MenuInputAction.Favourite, "R"),
        new(MenuKey.Space, MenuModifiers.None, MenuInputAction.Compare, "Space"),
        new(MenuKey.Q, MenuModifiers.None, MenuInputAction.TabNext, "Q"),
        new(MenuKey.Escape, MenuModifiers.None, MenuInputAction.Search, "Esc"),
    ];

    public static IEnumerable<SwfTemplate> Templates()
    {
        yield return new SwfTemplate(EntryTemplate, EntrySymbol, null, 0, WithText: true);
        yield return WorkshopSettlementArt.ArrowDown;
        foreach (var template in WorkshopCardArt.Templates())
            yield return template;
    }

    public static string Upper(string text) => text.StartsWith('$') ? text : text.ToUpperInvariant();

    public static string JoinPath(IEnumerable<string> names) => string.Join(PathSeparator, names);

    public static string Truncate(string text) =>
        text.Length > MaxEntryText ? text[..(MaxEntryText - 3)] + "..." : text;
}

public sealed class WorkshopArtView
{
    private readonly WorkshopBuildController _controller;
    private readonly IWorkshopWorld _world;
    private readonly IWorkshopCatalog _catalog;
    private readonly string? _header;
    private string? _shortId;
    private bool _short;
    private bool _stale = true;

    public WorkshopArtView(WorkshopBuildController controller, IWorkshopWorld world, IWorkshopCatalog catalog, string? header)
    {
        _controller = controller;
        _world = world;
        _catalog = catalog;
        _header = header;
    }

    public int Cut { get; private set; }

    public void Invalidate() => _stale = true;

    public IReadOnlyList<WorkshopSlot> Slots()
    {
        var slots = new List<WorkshopSlot>();
        AddAimSlots(slots);
        slots.Add(new(MenuInputAction.Search, MenuInputAction.Sort, "$EXIT"));
        return slots;
    }

    private void AddAimSlots(List<WorkshopSlot> slots)
    {
        var aim = _world.Aim;
        if (aim is WorkshopAim.Browsing or WorkshopAim.Ghost)
            AddBrowseOrGhostSlots(slots, aim);
        else if (aim is WorkshopAim.Holding or WorkshopAim.WireHeld)
            AddHeldSlots(slots, aim);
        else if (aim == WorkshopAim.TargetObject && _world.Target is { } target)
            AddTargetObjectSlots(slots, target);
        else if (aim == WorkshopAim.TargetSettler && _world.Settler is { } settler)
            AddTargetSettlerSlots(slots, settler);
        else
            slots.Add(new(MenuInputAction.Back, MenuInputAction.Back, "$CANCEL"));
    }

    private void AddBrowseOrGhostSlots(List<WorkshopSlot> slots, WorkshopAim aim)
    {
        var item = _controller.Rows.Selected?.Item;
        if (aim == WorkshopAim.Browsing)
        {
            if (item is not null)
                slots.Add(new(MenuInputAction.Accept, MenuInputAction.Accept, "$BUILD"));
            slots.Add(new(MenuInputAction.Back, MenuInputAction.Back, "$CANCEL"));
            return;
        }
        slots.Add(new(MenuInputAction.Accept, MenuInputAction.Accept, "$PLACE"));
        slots.Add(new(MenuInputAction.Back, MenuInputAction.Back, "$CANCEL"));
        if (item is not null && IsShort(item))
            slots.Add(new(MenuInputAction.TabNext, MenuInputAction.TabPrev, "$TAG FOR SEARCH"));
    }

    private void AddHeldSlots(List<WorkshopSlot> slots, WorkshopAim aim)
    {
        if (aim == WorkshopAim.WireHeld)
        {
            slots.Add(new(MenuInputAction.Back, MenuInputAction.Back, "$CANCEL"));
            slots.Add(new(MenuInputAction.Compare, MenuInputAction.Accept, "$ATTACH WIRE"));
            return;
        }
        slots.Add(new(MenuInputAction.Accept, MenuInputAction.Accept, "$PLACE"));
        slots.Add(new(MenuInputAction.Back, MenuInputAction.Back, "$CANCEL"));
        if (_world.Target is { Scrappable: true })
            slots.Add(new(MenuInputAction.Favourite, MenuInputAction.Compare, "$SCRAP"));
    }

    private static void AddTargetObjectSlots(List<WorkshopSlot> slots, WorkshopTarget target)
    {
        if (target.Repairable)
            slots.Add(new(MenuInputAction.Accept, MenuInputAction.Search, "$REPAIR"));
        else if (target.Selectable)
            slots.Add(new(MenuInputAction.Accept, MenuInputAction.Accept, "$Select"));
        if (target.Storable)
            slots.Add(new(MenuInputAction.Back, MenuInputAction.Favourite, "$STORE"));
        if (target.Scrappable && !target.ScrapBlocked)
            slots.Add(new(MenuInputAction.Favourite, MenuInputAction.Compare, "$SCRAP"));
        if (target.PowerConnectable)
            slots.Add(new(MenuInputAction.Compare, MenuInputAction.TabNext, "$ATTACH WIRE"));
    }

    private static void AddTargetSettlerSlots(List<WorkshopSlot> slots, WorkshopSettlerCard settler)
    {
        slots.Add(new(MenuInputAction.Accept, MenuInputAction.Accept, "$WNPC_Command"));
        slots.Add(new(MenuInputAction.Favourite, MenuInputAction.Compare, "$WNPC_Move"));
        if (settler.CanCaravan)
            slots.Add(new(MenuInputAction.TabNext, MenuInputAction.Favourite, "$WNPC_Caravan"));
    }

    public IReadOnlyList<MenuHint> Hints() => Slots().Select(slot => new MenuHint(slot.Key, slot.Label)).ToList();

    public MenuInputAction? Translate(MenuInputAction action) =>
        action switch
        {
            MenuInputAction.Left => MenuInputAction.Up,
            MenuInputAction.Right => MenuInputAction.Down,
            MenuInputAction.Up or MenuInputAction.Down or MenuInputAction.PageUp or MenuInputAction.PageDown => action,
            MenuInputAction.Accept when _world.Aim == WorkshopAim.Browsing && _controller.Rows.Selected is { IsCategory: true } => action,
            _ => Slots().FirstOrDefault(slot => slot.Key == action)?.Does,
        };

    public List<MenuTextLine> Status()
    {
        var lines = new List<MenuTextLine>();
        if (_controller.Message.Length > 0)
            lines.Add(new MenuTextLine(_controller.Message));
        var placing = _world.Aim is WorkshopAim.Ghost or WorkshopAim.Holding or WorkshopAim.WireHeld;
        if (placing && _world.Placement != PlacementStatus.Valid && WorkshopBuildController.PlacementText(_world.Placement) is { Length: > 0 } text)
            lines.Add(new MenuTextLine(text, LineTone.Bad));
        if (_world.Options?.FormatStatus(_world.GhostTransform) is { Length: > 0 } modes)
            lines.Add(new MenuTextLine(modes, LineTone.Muted));
        return lines;
    }

    public SwfBindings Build(SwfTranslations? words = null)
    {
        words ??= SwfTranslations.Empty;
        var b = new SwfBindings();
        foreach (var path in WorkshopArt.Hidden)
            b.Hide.Add(path);
        var browsing = _world.Aim is WorkshopAim.Browsing or WorkshopAim.Ghost;
        var shownItem = browsing ? _controller.Rows.Selected?.Item : null;
        BindHeader(b, shownItem);
        BindDescription(b, shownItem);
        var below = AddRequirements(b, shownItem);
        WorkshopCardArt.Bind(b, shownItem, below, words);
        WorkshopPerkArt.Bind(b, shownItem, words);
        WorkshopSettlementArt.Bind(b, _world.Settlement, words, _world.Options?.UnlimitedBuildLimit == true);
        BindBrackets(b, browsing);
        AddStatusLines(b);
        return b;
    }

    private void BindHeader(SwfBindings b, WorkshopItem? shownItem)
    {
        b.Text[WorkshopArt.ItemName] = WorkshopArt.Upper(Subject());
        b.Text[WorkshopArt.DisplayPath] = WorkshopArt.Upper(WorkshopArt.JoinPath(_controller.Path.Select(step => step.Name)));
        var stored = shownItem is not null ? _catalog.StoredCount(shownItem.Id) : 0;
        b.Text[WorkshopArt.ItemCount] = stored > 0 ? stored.ToString(CultureInfo.InvariantCulture) : "";
    }

    private static void BindDescription(SwfBindings b, WorkshopItem? shownItem)
    {
        var description = shownItem?.Description ?? "";
        if (description.Length > 0)
        {
            b.Show.Add(WorkshopArt.Description);
            b.Text[WorkshopArt.DescriptionText] = description;
            return;
        }
        b.Hide.Add(WorkshopArt.Description);
    }

    private void BindBrackets(SwfBindings b, bool browsing)
    {
        var rows = _controller.Rows;
        if (!browsing || rows.SelectedIndex <= 0)
            b.Hide.Add(WorkshopArt.Bracket + "Left_mc");
        if (!browsing || rows.SelectedIndex < 0 || rows.SelectedIndex >= rows.RowCount - 1)
            b.Hide.Add(WorkshopArt.Bracket + "Right_mc");
    }

    private void AddStatusLines(SwfBindings b)
    {
        var status = Status();
        for (var i = 0; i < status.Count; i++)
            b.Sprites.Add(new SwfSprite("", WorkshopArt.HintBar, 0, (i - status.Count) * WorkshopArt.StatusPitch, 1,
                new SwfSpriteText(status[i].Text, 0, 0, WorkshopArt.StatusWidth, WorkshopArt.StatusPitch, WorkshopArt.StatusFont, false, Align: SwfAlign.Left)));
    }

    private string Subject()
    {
        if (_world.Aim == WorkshopAim.TargetSettler && _world.Settler is { } settler)
            return settler.Name;
        if (_world.Aim is WorkshopAim.TargetObject or WorkshopAim.Holding && _world.Target is { } held)
            return held.Name;
        return _controller.Rows.Selected?.Name ?? "";
    }

    private bool IsShort(WorkshopItem item)
    {
        if (_stale || _shortId != item.Id)
        {
            _short = !_catalog.FreeBuild && item.Materials.Any(m => _catalog.AvailableCount(m.Id) < m.Needed);
            _shortId = item.Id;
            _stale = false;
        }
        return _short;
    }

    private double AddRequirements(SwfBindings b, WorkshopItem? item)
    {
        Cut = 0;
        if (item is null || item.Materials.Count == 0)
        {
            b.Hide.Add(WorkshopArt.Requirements);
            return WorkshopArt.RequirementsTop;
        }
        b.Show.Add(WorkshopArt.Requirements);
        b.Place[WorkshopArt.Requirements] = new SwfPlace(1, 0, WorkshopArt.RequirementsTop - WorkshopArt.RequirementsStageY);
        b.Text[WorkshopArt.RequirementsHeader] = _header ?? "";
        var shown = Math.Min(item.Materials.Count, WorkshopArt.MaxRows);
        Cut = item.Materials.Count - shown;
        for (var i = 0; i < shown; i++)
        {
            var material = item.Materials[i];
            var missing = !_catalog.FreeBuild && _catalog.AvailableCount(material.Id) < material.Needed;
            var sets = new Dictionary<string, SwfCloneSet>
            {
                [WorkshopArt.EntryText] = new(Text: WorkshopArt.Truncate(material.Name)),
                [WorkshopArt.EntryCount] = new(Text: material.Needed.ToString(CultureInfo.InvariantCulture)),
                [WorkshopArt.EntryTagged] = new(Alpha: _controller.IsTagged(material.Id) ? 1 : 0),
            };
            b.Sprites.Add(new SwfSprite(WorkshopArt.EntryTemplate, WorkshopArt.RequirementsList, 0, i * (WorkshopArt.EntryHeight + WorkshopArt.EntrySpacing), missing ? 0.45 : 1, Overrides: sets));
        }
        var bracket = WorkshopArt.ListY + shown * (WorkshopArt.EntryHeight + WorkshopArt.EntrySpacing);
        b.Place[WorkshopArt.LowerBracket] = new SwfPlace(1, 0, bracket - WorkshopArt.BracketStageY);
        return Math.Floor(WorkshopArt.RequirementsTop + WorkshopArt.ListBackgroundY + bracket + WorkshopArt.BlockGap);
    }
}

public sealed record WorkshopIcon(int Frame, string Count);

public static class WorkshopCardArt
{
    public const string Card = WorkshopArt.Root + "IconCardBase_mc";
    public const string Background = Card + "/IconBackgroundClip_mc";
    public const string RequiresText = Background + "/RequiresText_tf";
    public const string ProducesText = Background + "/ProducesText_tf";
    public const string AssignedText = Background + "/AssignedText_tf";
    public const string UpperBracket = Background + "/IconCardUpperBracket_mc";
    public const string LowerBracket = Background + "/LowerRequirementsBracket_mc";
    public const string Assignment = Card + "/AssignmentIcon_mc";
    public const string RequireIcons = Card + "/RequirementIcons_mc";
    public const string ProduceIcons = Card + "/ProducesIcons_mc";
    public const string IconSource = RequireIcons + "/RequiresIcon1_mc";
    public const string IconTemplate = "workshop_icon";
    public const string IconCount = "ResourceCount_tf";
    public const string RequiresKey = "$REQUIRES";
    public const string ProducesKey = "$PRODUCES";

    public const int WaterFrame = 0;
    public const int PowerFrame = 1;
    public const int PeopleFrame = 2;
    public const int FoodFrame = 3;
    public const int SafetyFrame = 4;
    public const int HappyFrame = 5;
    public const int IconFrames = 6;
    public const int MaxProduced = 2;

    public const double CardStageY = 229.0;
    public const double UpperStageY = 0.1;
    public const double ProducesTextStageY = 71.7;
    public const double LowerStageY = 32.75;
    public const double UpperWithoutRequires = 65;
    public const double ProducesTextY = 70;
    public const double LowerRequiresOnly = 70;
    public const double LowerWithProduces = 130;
    public const double RequireIconsX = 43.0;
    public const double RequireIconsY = 26.35;
    public const double ProduceIconsX = 29.5;
    public const double ProduceIconsY = 92.6;
    public const double IconY = 1.25;
    public const double RequireLeft = 41.05;
    public const double RequireRight = 133.05;
    public const double RequireCentered = 87.05;
    public const double ProduceLeft = 54.55;
    public const double ProduceRight = 146.55;
    public const double ProduceCentered = 97.8;

    public static IEnumerable<SwfTemplate> Templates() =>
        Enumerable.Range(0, IconFrames).Select(frame => new SwfTemplate(IconTemplate + frame.ToString(CultureInfo.InvariantCulture), null, IconSource, frame, 0, null, true));

    public static IReadOnlyList<WorkshopIcon> Requires(WorkshopItem item)
    {
        var icons = new List<WorkshopIcon>();
        if (item.PowerRequired > 0)
            icons.Add(new WorkshopIcon(PowerFrame, item.PowerRequired.ToString(CultureInfo.InvariantCulture)));
        if (item.RequiresWorker)
            icons.Add(new WorkshopIcon(PeopleFrame, ""));
        return icons;
    }

    public static IReadOnlyList<WorkshopIcon> Produces(WorkshopOutput output)
    {
        (int Value, int Frame)[] order =
        [
            (output.Safety, SafetyFrame), (output.Power, PowerFrame), (output.Water, WaterFrame), (output.Food, FoodFrame), (output.Happiness, HappyFrame),
        ];
        return order.Where(entry => entry.Value > 0).Take(MaxProduced)
            .Select(entry => new WorkshopIcon(entry.Frame, entry.Frame == HappyFrame ? "" : entry.Value.ToString(CultureInfo.InvariantCulture))).ToList();
    }

    public static void Bind(SwfBindings b, WorkshopItem? item, double top, SwfTranslations words)
    {
        IReadOnlyList<WorkshopIcon> requires = item is null ? [] : Requires(item);
        IReadOnlyList<WorkshopIcon> produces = item is null ? [] : Produces(item.Produces);
        if (requires.Count == 0 && produces.Count == 0)
        {
            b.Hide.Add(Card);
            return;
        }
        b.Show.Add(Card);
        b.Show.Add(Background);
        b.Hide.Add(AssignedText);
        b.Hide.Add(Assignment);
        b.Hide.Add(RequireIcons);
        b.Hide.Add(ProduceIcons);
        var upper = requires.Count > 0 ? 0 : UpperWithoutRequires;
        b.Place[Card] = new SwfPlace(1, 0, top - upper - CardStageY);
        b.Place[UpperBracket] = new SwfPlace(1, 0, upper - UpperStageY);
        b.Place[LowerBracket] = new SwfPlace(1, 0, (produces.Count > 0 ? LowerWithProduces : LowerRequiresOnly) - LowerStageY);
        if (requires.Count > 0)
            b.Text[RequiresText] = words.Resolve(RequiresKey);
        else
            b.Hide.Add(RequiresText);
        if (produces.Count > 0)
        {
            b.Text[ProducesText] = words.Resolve(ProducesKey);
            b.Place[ProducesText] = new SwfPlace(1, 0, ProducesTextY - ProducesTextStageY);
        }
        else
            b.Hide.Add(ProducesText);
        for (var i = 0; i < requires.Count; i++)
            b.Sprites.Add(Icon(requires[i], RequireIconsX + (requires.Count == 1 ? RequireCentered : i == 0 ? RequireLeft : RequireRight), RequireIconsY));
        for (var i = 0; i < produces.Count; i++)
            b.Sprites.Add(Icon(produces[i], ProduceIconsX + (produces.Count == 1 ? ProduceCentered : i == 0 ? ProduceLeft : ProduceRight), ProduceIconsY));
    }

    private static SwfSprite Icon(WorkshopIcon icon, double x, double y) =>
        new(IconTemplate + icon.Frame.ToString(CultureInfo.InvariantCulture), Card, x, y + IconY, 1,
            Overrides: new Dictionary<string, SwfCloneSet> { [IconCount] = new(Text: icon.Count) });
}

public static class WorkshopPerkArt
{
    public const string Panel = WorkshopArt.Root + "PerkPanel";
    public const string RequiresField = "/Requires_tf";
    public const string LockClip = "/PerkLock_mc";
    public const string NameField = "/PerkName_tf";
    public const string LoaderClip = "/PerkLoaderClip_mc";
    public const string RequiresKey = "$Req:";
    public const int MaxPanels = 2;
    public const double Column = 1050;
    public const double Top = 165;
    public const double Wrap = 373;
    public const double WrapTop = 160;
    public const double Gap = 2;
    public const double NameBottom = 127.85;
    public const double PanelScale = 1.4556;

    public static readonly (double X, double Y)[] StagePositions = [(821.15, 270), (821.35, 373.25)];

    public static double PanelHeight => NameBottom * PanelScale;

    public static string PanelPath(int index) => Panel + index.ToString(CultureInfo.InvariantCulture) + "_mc";

    public static string RequiresText(WorkshopPerk perk, SwfTranslations words) =>
        perk.Rank > 0 ? words.Resolve(RequiresKey) + " " + perk.Rank.ToString(CultureInfo.InvariantCulture) : "";

    public static double PanelTop(int index)
    {
        if (index == 0)
            return Top;
        var next = Math.Floor(Top + PanelHeight);
        return (next > Wrap ? WrapTop : next) + Gap;
    }

    public static void BindPanel(SwfBindings b, string path, WorkshopPerk perk, SwfTranslations words)
    {
        b.Show.Add(path);
        b.Hide.Add(path + LoaderClip);
        b.Text[path + RequiresField] = RequiresText(perk, words);
        b.Text[path + NameField] = perk.Name;
        if (perk.Met)
            b.Hide.Add(path + LockClip);
        else
            b.Show.Add(path + LockClip);
    }

    public static void Bind(SwfBindings b, WorkshopItem? item, SwfTranslations words)
    {
        var perks = item?.Perks ?? Array.Empty<WorkshopPerk>();
        for (var i = 0; i < MaxPanels; i++)
        {
            var path = PanelPath(i);
            if (i >= perks.Count)
            {
                b.Hide.Add(path);
                continue;
            }
            BindPanel(b, path, perks[i], words);
            b.Place[path] = new SwfPlace(1, Column - StagePositions[i].X, PanelTop(i) - StagePositions[i].Y);
        }
    }
}

public sealed record WorkshopMeter(SettlementStat Stat, string Base, string Label, string Value, string Key, string Back);

public static class WorkshopSettlementArt
{
    public const string Root = WorkshopArt.Root;
    public const string Brackets = Root + "HappinessBarBrackets_mc";
    public const string SizeBase = Root + "HappinessSizeBase_mc";
    public const string SizeBack = Root + "HappyBarBackground8_mc";
    public const string SizeLabel = SizeBase + "/textField";
    public const string SizeFill = SizeBase + "/SizeMeter_mc/Fill_mc";
    public const string SizeGhost = SizeBase + "/SizeMeter_mc/GhostFill_mc";
    public const string SizeKey = "$SIZE";
    public const string HappyBase = Root + "HappinessHappyBase_mc";
    public const string Arrow = HappyBase + "/HappyArrow_mc";
    public const string ArrowTemplate = "workshop_happy_down";
    public const int ArrowDownFrame = 1;
    public const double ArrowX = 137.4;
    public const double ArrowY = 5.8;
    public const double SizeMax = 1.005;
    public const int MaxValue = 999;

    public static readonly SwfTemplate ArrowDown = new(ArrowTemplate, null, Arrow, ArrowDownFrame);

    public static readonly WorkshopMeter[] Meters =
    [
        Meter(SettlementStat.People, "HappinessPeopleBase_mc", "People", "$PEOPLE", 1),
        Meter(SettlementStat.Food, "HappinessFoodBase_mc", "Food", "$FOOD", 2),
        Meter(SettlementStat.Water, "HappinessWaterBase_mc", "Water", "$WATER", 3),
        Meter(SettlementStat.Power, "HappinessPowerBase_mc", "Power", "$POWER", 4),
        Meter(SettlementStat.Defense, "HappinessSafetyBase_mc", "Safety", "$SAFETY", 5),
        Meter(SettlementStat.Beds, "HappinessBedsBase_mc", "Beds", "$BEDS", 6),
        Meter(SettlementStat.Happiness, "HappinessHappyBase_mc", "Happy", "$HAPPINESS", 7),
    ];

    private static WorkshopMeter Meter(SettlementStat stat, string node, string field, string key, int back) =>
        new(stat, Root + node, field + "Label_tf", field + "Value_tf", key, Root + "HappyBarBackground" + back.ToString(CultureInfo.InvariantCulture) + "_mc");

    public static double SizeFraction(double size) =>
        double.IsFinite(size) ? Math.Clamp(size, 0, SizeMax) / SizeMax : 0;

    public static void Bind(SwfBindings b, WorkshopSettlement? settlement, SwfTranslations words, bool unlimitedSize = false)
    {
        if (settlement is not { ReadoutVisible: true })
        {
            foreach (var meter in Meters)
                Hide(b, meter);
            b.Hide.Add(SizeBase);
            b.Hide.Add(SizeBack);
            b.Hide.Add(Brackets);
            return;
        }
        b.Show.Add(Brackets);
        foreach (var meter in Meters)
        {
            if (!settlement.Values.TryGetValue(meter.Stat, out var value))
            {
                Hide(b, meter);
                continue;
            }
            b.Show.Add(meter.Base);
            b.Show.Add(meter.Back);
            b.Text[meter.Base + "/" + meter.Label] = words.Resolve(meter.Key);
            b.Text[meter.Base + "/" + meter.Value] = Math.Clamp(value, 0, MaxValue).ToString(CultureInfo.InvariantCulture);
        }
        var trend = settlement.Values.ContainsKey(SettlementStat.Happiness) ? Math.Sign(settlement.HappinessTrend) : 0;
        if (trend <= 0)
            b.Hide.Add(Arrow);
        if (trend < 0)
            b.Sprites.Add(new SwfSprite(ArrowTemplate, HappyBase, ArrowX, ArrowY, 1));
        var fraction = unlimitedSize ? 0.0 : SizeFraction(settlement.BuildSize);
        b.Show.Add(SizeBase);
        b.Show.Add(SizeBack);
        b.Text[SizeLabel] = unlimitedSize ? "SIZE: INF" : words.Resolve(SizeKey);
        b.FillX[SizeFill] = fraction;
        b.Hide.Add(SizeGhost);
        if (fraction <= 0)
            b.Hide.Add(SizeFill);
    }

    private static void Hide(SwfBindings b, WorkshopMeter meter)
    {
        b.Hide.Add(meter.Base);
        b.Hide.Add(meter.Back);
    }
}
