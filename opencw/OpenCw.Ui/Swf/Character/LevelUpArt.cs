namespace OpenCommonwealth.Services.Ui.Swf
{
using System.Globalization;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;

public readonly record struct LevelUpCell(int Row, int Col);

public sealed record LevelUpState(
    IReadOnlyList<PerkChartEntry> Entries,
    string? SelectedId,
    int Level,
    int Points,
    double XpFraction,
    bool ShowXp,
    bool Confirming,
    int Viewed,
    bool ErrorShown);

public static class LevelUpArt
{
    public const string Movie = "Interface/LevelUpMenu.swf";
    public const string Root = "Menu_mc/";
    public const string Grid = Root + "GridView_mc";
    public const string Header = Grid + "/Header_mc";
    public const string Holder = Grid + "/PerksHolder_mc";
    public const string Selection = Grid + "/SelectionRect_mc";
    public const string Info = Root + "PerkInfo_mc";
    public const string InfoName = Info + "/PerkName_tf";
    public const string InfoDescription = Info + "/DescriptionText_tf";
    public const string InfoReqs = Info + "/Reqs_tf";
    public const string InfoConfirm = Info + "/Confirm_tf";
    public const string InfoStars = Info + "/StarHolder_mc";
    public const string Xp = Root + "XPMeterHolder_mc";
    public const string XpText = Xp + "/textField";
    public const string XpFill = Xp + "/Meter_mc/Fill_mc";
    public const string HintBar = Root + "ButtonHintBar_mc";

    public const int Rows = 11;
    public const int Columns = PerkChartController.AttributeColumns;
    public const int MaxStars = 10;

    public const double DesignScale = 0.6623382568359375;
    public const double GridScale = 0.625;
    public const double TopHeight = 1321.5;
    public const double BottomHeight = 1726;
    public const double PosterHeight = TopHeight + BottomHeight;
    public const double ViewWidth = 1280;
    public const double ViewHeight = 720;
    public const double BandTopY = 62;
    public const double BandBottomY = 400;
    public const double HeaderStarPitch = 17.5;
    public const double HeaderStarWidth = 15;
    public const double CellStarPitch = 40;
    public const double InfoStarPitch = 22.5;
    public const double InfoStarScale = 0.5;
    public const double InfoStarWidth = 20;
    public const double InfoStarsCenterX = 126.05;
    public const double InfoYBound = 460;
    public const double InfoUpperY = 35;
    public const double InfoLowerY = 617.75;
    public const double InfoBaseY = 511.05;
    public const double InfoBaseHeight = 132.8;
    public const double EntryYOffset = 46.75;
    public const double LockedCellAlpha = 0.4;

    public const string StarEmpty = "levelup_star_empty";
    public const string StarFull = "levelup_star_full";
    public const string StarAvailable = "levelup_star_available";
    public const string SpecialStar = "levelup_special_star";
    public const string CellPrefix = "levelup_cell_";

    public const string AcceptKey = "$ACCEPT";
    public const string CloseKey = "$CLOSE";
    public const string PrevKey = "$PREV PERK";
    public const string NextKey = "$NEXT PERK";
    public const string LevelKey = "$LEVEL";
    public const string PointAvailableKey = "$POINT AVAILABLE";
    public const string PointsAvailableKey = "$POINTS AVAILABLE";
    public const string ChooseKey = "$Choose";
    public const string ConfirmKey = "$ConfirmPerkSelect";
    public const string LowReqsKey = "$PerksLowReqs";

    public static readonly string[] Attributes = ["STR", "PER", "END", "CHA", "INT", "AGI", "LCK"];

    public static readonly string[] AttributeKeys =
        ["$STRENGTH", "$PERCEPTION", "$ENDURANCE", "$CHARISMA", "$INTELLIGENCE", "$AGILITY", "$LUCK"];

    public static readonly string[] Required = [Grid, Header, Holder, Info, Xp, HintBar];

    public static double MinY => -(TopHeight + BottomHeight) * GridScale + ViewHeight;

    public static double MaxY => 0;

    public static double GridWidth => ViewWidth / GridScale;

    public static double ZoomedOutScale => ViewHeight / PosterHeight;

    public static SwfPlace GridPlace(double panY, bool zoomedOut) => zoomedOut
        ? new(ZoomedOutScale / DesignScale, ViewWidth * (1.0 - ZoomedOutScale / GridScale) * 0.5, 0)
        : new(GridScale / DesignScale, 0, panY);

    public static LevelUpCell? CellAtStage(double stageX, double stageY, double panY, bool zoomedOut)
    {
        if (!double.IsFinite(stageX) || !double.IsFinite(stageY))
            return null;
        var place = GridPlace(panY, zoomedOut);
        var scale = zoomedOut ? ZoomedOutScale : GridScale;
        var gridX = (stageX - place.Tx) / scale;
        var gridY = (stageY - place.Ty) / scale;
        if (gridX < 0 || gridX >= GridWidth || gridY < 0 || gridY >= PosterHeight)
            return null;
        var col = Math.Clamp((int)Math.Floor(gridX / (GridWidth / Columns)), 0, Columns - 1);
        var row = Math.Clamp((int)Math.Floor(gridY / (PosterHeight / Rows)), 0, Rows - 1);
        return new LevelUpCell(row, col);
    }

    public static PerkChartEntry? EntryAtCell(IReadOnlyList<PerkChartEntry> entries, LevelUpCell cell) =>
        entries.FirstOrDefault(e => CellOf(e) == cell);

    public static string CellPath(int row, int col) => Holder + "/PerkAnim_" + row + "_" + col;

    public static string StarPath(int row, int col) => Holder + "/StarHolder_" + row + "_" + col;

    public static string CellTemplate(int row, int col) => CellPrefix + row + "_" + col;

    public static IEnumerable<SwfTemplate> Templates()
    {
        yield return new SwfTemplate(StarEmpty, "PerkRankStar", null, 0);
        yield return new SwfTemplate(StarFull, "PerkRankStar", null, 1);
        yield return new SwfTemplate(StarAvailable, "PerkRankStar", null, 2);
        yield return new SwfTemplate(SpecialStar, "SPECIALStar", null, 0);
        for (var row = 0; row < Rows; row++)
            for (var col = 0; col < Columns; col++)
                yield return new SwfTemplate(CellTemplate(row, col), null, CellPath(row, col), 1, Omit: ["border"], SelfFrames: true);
    }

    public static LevelUpCell? CellOf(PerkChartEntry entry)
    {
        if (entry.Column is not { } col || col < 0 || col >= Columns)
            return null;
        if (entry.Kind == PerkChartKind.Attribute)
            return new LevelUpCell(0, col);
        var row = entry.Ranks.Count > 0 ? entry.Ranks[0].RequiredAttribute?.Amount : null;
        return row is >= 1 and < Rows ? new LevelUpCell(row.Value, col) : null;
    }

    public static bool CanPlace(IReadOnlyList<PerkChartEntry> entries)
    {
        var seen = new HashSet<LevelUpCell>();
        foreach (var entry in entries)
            if (CellOf(entry) is not { } cell || !seen.Add(cell))
                return false;
        return true;
    }

    public static IReadOnlyList<PerkChartEntry> Placed(IEnumerable<PerkChartEntry> entries) =>
        entries.Where(e => CellOf(e) is not null).GroupBy(e => CellOf(e)).Select(g => g.First()).ToList();

    public static LevelUpState From(LevelUpSession session)
    {
        var chart = session.Chart;
        return new LevelUpState(
            Placed(chart.Columns.SelectMany(c => c.Rows)),
            chart.SelectedId,
            chart.Level,
            chart.PerkPoints,
            session.XpFraction,
            session.ShowXpBar,
            chart.IsConfirming,
            chart.ViewedRank,
            chart.ErrorLine.Length > 0 && chart.Selected is { Available: false } && chart.PerkPoints > 0);
    }

    public static string? Neighbour(IReadOnlyList<PerkChartEntry> entries, string? selectedId, MenuInputAction action)
    {
        var (dx, dy) = action switch
        {
            MenuInputAction.Up => (0, -1),
            MenuInputAction.Down => (0, 1),
            MenuInputAction.Left => (-1, 0),
            MenuInputAction.Right => (1, 0),
            _ => (0, 0),
        };
        if (dx == 0 && dy == 0 || entries.FirstOrDefault(e => e.Id == selectedId) is not { } current || CellOf(current) is not { } from)
            return null;
        for (int row = from.Row + dy, col = from.Col + dx; row >= 0 && row < Rows && col >= 0 && col < Columns; row += dy, col += dx)
        {
            var target = new LevelUpCell(row, col);
            if (entries.FirstOrDefault(e => CellOf(e) == target) is { } found)
                return found.Id;
        }
        return null;
    }

    public static PerkChartEntry? Find(LevelUpState state) =>
        state.SelectedId is null ? null : state.Entries.FirstOrDefault(e => e.Id == state.SelectedId);

    public static string StarTemplate(int index, PerkChartEntry entry, int points)
    {
        if (index < entry.CurrentRank)
            return StarFull;
        return index == entry.CurrentRank && entry.Available && points > 0 ? StarAvailable : StarEmpty;
    }

    public static string ViewedStarTemplate(int index, PerkChartEntry entry, int points, int viewed) =>
        viewed == entry.CurrentRank + 1 ? StarTemplate(index, entry, points) : index < viewed ? StarFull : StarEmpty;

    public static bool CellStarsShown(PerkChartEntry entry) => entry.MaxRank > 1 || entry.CurrentRank == 1;

    public static double HeaderStarsLeft(int count) => -(Math.Max(count - 1, 0) * HeaderStarPitch + HeaderStarWidth) / 2;

    public static double InfoStarsLeft(int count) => InfoStarsCenterX - (Math.Max(count - 1, 0) * InfoStarPitch + InfoStarWidth) / 2;

    public static SwfPlace InfoPlace(double panY, double entryLocalY)
    {
        var screenY = panY + (entryLocalY + EntryYOffset) * GridScale;
        var targetY = screenY > InfoYBound ? InfoUpperY : InfoLowerY - InfoBaseHeight;
        return new SwfPlace(1, 0, targetY - InfoBaseY);
    }

    public static string LevelText(int level, SwfTranslations words) =>
        words.Resolve(LevelKey) + " " + level.ToString(CultureInfo.InvariantCulture);

    public static string LevelText(int level, int points, SwfTranslations words) =>
        points > 0
            ? LevelText(level, words) + "  " + points.ToString(CultureInfo.InvariantCulture) + " "
              + words.Resolve(points == 1 ? PointAvailableKey : PointsAvailableKey)
            : LevelText(level, words);

    public static bool IsSpecialLocked(PerkChartEntry entry, int attributeRank) =>
        entry.Kind == PerkChartKind.Perk && entry.CurrentRank == 0 && !entry.Available
        && CellOf(entry) is { Row: > 0 } cell && attributeRank < cell.Row;

    public static IReadOnlyList<MenuHint> Hints(LevelUpState state, SwfTranslations words)
    {
        var hints = new List<MenuHint>();
        var entry = Find(state);
        var chosen = entry is not null && entry.CurrentRank < entry.MaxRank && entry.Available && state.Points > 0
            && state.Viewed == entry.CurrentRank + 1;
        if (state.Confirming)
            hints.Add(new MenuHint(MenuInputAction.Accept, words.Resolve(AcceptKey)));
        else if (chosen)
            hints.Add(new MenuHint(MenuInputAction.Accept, words.Resolve(ChooseKey) + " (" + state.Points.ToString(CultureInfo.InvariantCulture) + ")"));
        hints.Add(new MenuHint(MenuInputAction.Back, words.Resolve(CloseKey)));
        if (!state.Confirming && entry is { MaxRank: > 1 })
        {
            if (state.Viewed > 1)
                hints.Add(new MenuHint(MenuInputAction.TabPrev, words.Resolve(PrevKey)));
            if (state.Viewed < entry.MaxRank)
                hints.Add(new MenuHint(MenuInputAction.TabNext, words.Resolve(NextKey)));
        }
        return hints;
    }

    public static double Pan(double y, double centerY, int row)
    {
        if (row <= 0)
            return MaxY;
        if (row >= Rows - 1)
            return MinY;
        var top = (BandTopY - y) / GridScale;
        var bottom = (BandBottomY - y) / GridScale;
        var shift = centerY < top ? top - centerY : centerY > bottom ? bottom - centerY : 0;
        return Math.Clamp(y + shift, MinY, MaxY);
    }

    public static SwfPlace SelectionPlace(double borderX, double borderY, double rectX, double rectY) =>
        new(1, (borderX - rectX) * DesignScale, (borderY - rectY) * DesignScale);

    public static SwfBindings Build(LevelUpState state, double panY, SwfTranslations words, bool controller, bool zoomedOut = false)
    {
        var b = new SwfBindings();
        BuildExperience(b, state, words);
        BuildHeader(b, state, words);
        BuildInfo(b, state, words);
        BuildGrid(b, state, panY, zoomedOut);
        SwfHintBars.Add(b, HintBar, Hints(state, words), controller);
        return b;
    }

    private static void BuildExperience(SwfBindings b, LevelUpState state, SwfTranslations words)
    {
        b.Text[XpText] = LevelText(state.Level, state.Points, words);
        if (state.ShowXp && state.XpFraction > 0)
            b.FillX[XpFill] = state.XpFraction;
        else
            b.Hide.Add(XpFill);
    }

    private static void BuildHeader(SwfBindings b, LevelUpState state, SwfTranslations words)
    {
        for (var col = 0; col < Columns; col++)
        {
            var name = words.Resolve(AttributeKeys[col]);
            b.Text[Header + "/" + Attributes[col] + "_tf"] = name;
            b.Text[Header + "/" + Attributes[col] + "Shadow_tf"] = name;
            var rank = state.Entries.FirstOrDefault(e => e.Kind == PerkChartKind.Attribute && e.Column == col)?.CurrentRank ?? 0;
            var count = Math.Clamp(rank, 0, MaxStars);
            var left = HeaderStarsLeft(count);
            for (var i = 0; i < count; i++)
                b.Sprites.Add(new SwfSprite(SpecialStar, Header + "/" + Attributes[col] + "Stars_mc", left + i * HeaderStarPitch, 0, 1));
        }
    }

    private static void BuildInfo(SwfBindings b, LevelUpState state, SwfTranslations words)
    {
        var entry = Find(state);
        b.Text[InfoName] = entry?.Name.ToUpperInvariant() ?? string.Empty;
        var viewed = entry is not null && state.Viewed >= 1 && state.Viewed <= entry.Ranks.Count ? entry.Ranks[state.Viewed - 1] : null;
        b.Text[InfoDescription] = viewed?.Description ?? string.Empty;
        b.Text[InfoReqs] = viewed is not null && state.Viewed > entry!.CurrentRank
            ? string.Join(", ", viewed.UnmetOrEmpty.Select(PerkChartProjection.Describe))
            : string.Empty;
        var showConfirm = state.Confirming || state.ErrorShown;
        b.Text[InfoConfirm] = state.Confirming ? words.Resolve(ConfirmKey) : state.ErrorShown ? words.Resolve(LowReqsKey) : string.Empty;
        if (showConfirm)
        {
            b.Show.Add(InfoConfirm);
            b.Hide.Add(InfoReqs);
        }
        else
        {
            b.Hide.Add(InfoConfirm);
            b.Show.Add(InfoReqs);
        }
        if (entry is not { MaxRank: > 1 })
            return;
        var left = InfoStarsLeft(entry.MaxRank);
        for (var i = 0; i < entry.MaxRank; i++)
            b.Sprites.Add(new SwfSprite(ViewedStarTemplate(i, entry, state.Points, state.Viewed), InfoStars, left + i * InfoStarPitch, 0, 1, Scale: InfoStarScale));
    }

    private static void BuildGrid(SwfBindings b, LevelUpState state, double panY, bool zoomedOut)
    {
        b.Place[Grid] = GridPlace(panY, zoomedOut);
        var selected = Find(state);
        if (selected is not null && CellOf(selected) is not null)
            b.Show.Add(Selection);
        else
            b.Hide.Add(Selection);
        var attributeRanks = new int[Columns];
        foreach (var entry in state.Entries)
            if (entry.Kind == PerkChartKind.Attribute && entry.Column is >= 0 and < Columns)
                attributeRanks[entry.Column.Value] = entry.CurrentRank;
        foreach (var entry in state.Entries)
        {
            if (CellOf(entry) is not { } cell)
                continue;
            var path = CellPath(cell.Row, cell.Col);
            var unlocked = entry.CurrentRank > 0 || entry.Available && state.Points > 0;
            var isSelected = selected is not null && entry.Id == selected.Id;
            if (unlocked)
            {
                b.Hollow.Add(path);
                b.Sprites.Add(new SwfSprite(CellTemplate(cell.Row, cell.Col), path, 0, 0, 1));
            }
            else if (IsSpecialLocked(entry, attributeRanks[cell.Col]))
                b.Alpha[path] = LockedCellAlpha;
            b.Frames[path] = new SwfFrameDirective(unlocked ? 1 : 0, isSelected && unlocked);
            if (cell.Row == 0 || !CellStarsShown(entry))
                continue;
            for (var i = 0; i < entry.MaxRank; i++)
            {
                var star = StarTemplate(i, entry, state.Points);
                if (star == StarAvailable && entry.CurrentRank == 0)
                    continue;
                if (star != StarEmpty)
                    b.Sprites.Add(new SwfSprite(star, StarPath(cell.Row, cell.Col), i * CellStarPitch, 0, 1));
            }
        }
    }
}
}
