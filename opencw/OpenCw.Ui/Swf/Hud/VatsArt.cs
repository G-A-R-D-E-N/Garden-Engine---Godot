namespace OpenCommonwealth.Services.Ui.Swf;

using OpenCommonwealth.Services.Ui.Vats;

public sealed record VatsPartView(string Id, double X, double Y, string Chance, string Name, bool NameShown, bool HealthShown, double Health, int Brackets, bool Selected, bool Down, int Queued);

public static class VatsArt
{
    public const string Movie = "Interface/VATSMenu.swf";
    public const string Root = "MenuInstance/";
    public const string HintBar = Root + "ButtonHintInstance";
    public const string ApplyCritical = Root + "ApplyCriticalInstance";
    public const string FourLeaf = Root + "FourLeafInstance";
    public const string Resistances = Root + "ResistancesInstance";
    public const string ResistanceBrackets = Root + "ResistanceBracketsInstance";
    public const string PartTemplate = "vats_part";
    public const string PartSymbol = "PartInfo";
    public const string PartParent = "MenuInstance";
    public const string PartInner = "GraphicInstance/TintedContainer/AnimationInstance/";
    public const string ChanceField = PartInner + "HitChance";
    public const string NameField = PartInner + "Name";
    public const string HealthBar = PartInner + "PartHealth";
    public const string HealthFill = HealthBar + "/BarInstance";
    public const string InfoBracket = PartInner + "InfoBracketInstance";
    public const string TargetBrackets = "GraphicInstance/TargetBracketsInstance";
    public const double HealthFillWidth = 613 / 20.0;
    public const double MinHealthFill = 0.01;
    public const string BracketTemplate = "vats_brackets_";
    public const ushort BracketCharacter = 15;
    public const int BracketFrames = 4;
    public const double BracketOffsetX = -0.4;
    public const double GraphicY = -16;
    public const double AnimationY = 19.85;
    public const double NameY = -49.75;
    public const double HealthY = -28.25;
    public const double HealthTopInset = 6;
    public const double ChanceY = -16.25;
    public const double ChanceHeight = 26.4;

    public static readonly string[] BracketTemplates = Enumerable.Range(1, BracketFrames).Select(n => BracketTemplate + n).ToArray();

    public const double StageWidth = 1280;
    public const double StageHeight = 720;
    public const double MinPartDistance = 80;
    public const double MaxPartAdjustment = 50;
    public const int SpreadPasses = 2;

    public static readonly string[] Required = [HintBar];

    public static IEnumerable<SwfTemplate> Templates()
    {
        yield return new SwfTemplate(PartTemplate, PartSymbol, null, 0, WithText: true);
        for (var frame = 0; frame < BracketFrames; frame++)
            yield return new SwfTemplate(BracketTemplates[frame], null, null, frame, BracketCharacter);
    }

    public static readonly string[] Hidden = [FourLeaf, Resistances, ResistanceBrackets];

    private sealed record Row(string Label, string Key, string Pad, char Glyph);

    private static readonly Row Select = new("$Select", "Q", "R2", 'N');
    private static readonly Row Accept = new("$ACCEPT", "E", "A", 'A');
    private static readonly Row Return = new("$RETURN", "Tab", "B", 'B');
    private static readonly Row BodyPart = new("$BODY PART", "W,S", "LS", 'F');
    private static readonly Row CycleTargets = new("$Cycle Targets", "A,D", "RS", 'K');
    private static readonly Row ExecuteCritical = new("$Execute Critical", "Space", "X", 'C');
    private static readonly Row Abort = new("$ABORT", "Tab", "B", 'B');

    public static double BracketOffsetY(bool nameShown, bool healthShown)
    {
        var top = nameShown ? NameY : healthShown ? HealthY - HealthTopInset : ChanceY;
        var height = ChanceY + ChanceHeight - top;
        return GraphicY + AnimationY + top + height / 2;
    }

    public static IReadOnlyList<SwfBarHint> Hints(VatsMenuModel model, SwfTranslations words, bool controller)
    {
        if (model.Phase == VatsPhase.Playback)
        {
            return
            [
                Hint(ExecuteCritical, words, controller, model.CriticalEnabled),
                Hint(Abort, words, controller, model.AbortEnabled),
            ];
        }
        var hints = new List<SwfBarHint>
        {
            Hint(Select, words, controller, true),
            Hint(Accept, words, controller, model.Queue.Count > 0),
            Hint(Return, words, controller, true),
        };
        if ((model.Focus?.Parts.Count ?? 0) > 1)
            hints.Add(Hint(BodyPart, words, controller, true));
        hints.Add(Hint(CycleTargets, words, controller, true));
        return hints;
    }

    private static SwfBarHint Hint(Row r, SwfTranslations words, bool controller, bool enabled) =>
        new(controller ? r.Pad : r.Key, controller ? r.Glyph : SwfHintBars.NoGlyph, words.Resolve(r.Label), Enabled: enabled);

    public static SwfBindings Build(VatsMenuModel model, SwfTranslations words, bool controller)
    {
        var b = new SwfBindings();
        var showResistances = model.Phase == VatsPhase.Targeting && model.Focus is { Resistances.Count: > 0 };
        foreach (var path in Hidden)
        {
            if (showResistances && (path == Resistances || path == ResistanceBrackets))
                continue;
            b.Hide.Add(path);
        }
        if (showResistances)
        {
            b.Show.Add(Resistances);
            b.Show.Add(ResistanceBrackets);
        }
        if (model.Snapshot.CriticalReady)
            b.Show.Add(ApplyCritical);
        else
            b.Hide.Add(ApplyCritical);
        var hints = Hints(model, words, controller);
        b.Show.Add(HintBar);
        b.Show.Add(HintBar + "/" + SwfHintBars.LeftBracket);
        b.Show.Add(HintBar + "/" + SwfHintBars.RightBracket);
        b.HintBars.Add(new SwfHintBar(HintBar, hints));
        foreach (var part in Parts(model))
        {
            var sets = new Dictionary<string, SwfCloneSet>
            {
                [ChanceField] = new(Text: part.Chance),
                [NameField] = new(Text: part.Name, Alpha: part.NameShown ? 1 : 0),
                [HealthBar] = new(Alpha: part.HealthShown ? 1 : 0),
                [HealthFill] = new(Width: Math.Max(part.Health, MinHealthFill) * HealthFillWidth),
                [InfoBracket] = new(Alpha: part.Selected ? 1 : 0),
                [TargetBrackets] = new(Alpha: 0),
            };
            b.Sprites.Add(new SwfSprite(PartTemplate, PartParent, part.X, part.Y, 1, Overrides: sets));
            if (part.Brackets > 0)
                b.Sprites.Add(new SwfSprite(BracketTemplates[part.Brackets - 1], PartParent, part.X + BracketOffsetX, part.Y + BracketOffsetY(part.NameShown, part.HealthShown), 1));
        }
        return b;
    }

    public static VatsPoint?[] Spread(IReadOnlyList<VatsPoint?> points)
    {
        var count = points.Count;
        var shift = new (double X, double Y)[count];
        var minSquared = MinPartDistance * MinPartDistance;
        for (var pass = 0; pass < SpreadPasses; pass++)
        {
            for (var i = 1; i < count; i++)
            {
                if (points[i] is not { } self)
                    continue;
                var ax = self.X + shift[i].X;
                var ay = self.Y + shift[i].Y;
                for (var other = 0; other < count; other++)
                {
                    if (other == i || points[other] is not { } near)
                        continue;
                    var dx = near.X - ax;
                    var dy = near.Y - ay;
                    if (dx * dx + dy * dy >= minSquared)
                        continue;
                    var bx = ax - near.X;
                    var by = ay - near.Y;
                    var length = Math.Sqrt(bx * bx + by * by);
                    if (length <= 0)
                        continue;
                    var scale = Math.Max(0, MinPartDistance - length) / length;
                    shift[i] = (shift[i].X + bx * scale, shift[i].Y + by * scale);
                }
            }
        }
        var placed = new VatsPoint?[count];
        for (var i = 0; i < count; i++)
        {
            var length = Math.Sqrt(shift[i].X * shift[i].X + shift[i].Y * shift[i].Y);
            if (length > MaxPartAdjustment)
                shift[i] = (shift[i].X * MaxPartAdjustment / length, shift[i].Y * MaxPartAdjustment / length);
            placed[i] = points[i] is { } p ? new VatsPoint(p.X + shift[i].X, p.Y + shift[i].Y) : null;
        }
        return placed;
    }

    public static IReadOnlyList<VatsPartView> Parts(VatsMenuModel model)
    {
        if (model.Phase != VatsPhase.Targeting || model.Focus is not { } focus)
            return [];
        var snapshot = model.Snapshot;
        var raw = new VatsPoint?[focus.Parts.Count];
        for (var i = 0; i < raw.Length; i++)
        {
            if (focus.Parts[i].Screen is { X: > 0 } at && snapshot.ViewWidth > 0 && snapshot.ViewHeight > 0)
                raw[i] = new VatsPoint(at.X / snapshot.ViewWidth * StageWidth, at.Y / snapshot.ViewHeight * StageHeight);
        }
        var placed = Spread(raw);
        var selected = model.SelectedPart?.Id;
        var views = new List<VatsPartView>();
        for (var i = 0; i < raw.Length; i++)
        {
            if (placed[i] is not { } at)
                continue;
            var part = focus.Parts[i];
            var queued = model.QueuedOn(focus.Id, part.Id);
            var isSelected = part.Id == selected;
            var health = Math.Max(part.Health, 0);
            views.Add(new VatsPartView(part.Id, at.X, at.Y, VatsMenuModel.DisplayChance(part.HitChance, snapshot.MaxChance).ToString(System.Globalization.CultureInfo.InvariantCulture),
                part.Name.ToUpperInvariant(), isSelected, health < 1 || queued > 0 || isSelected, health, Math.Min(queued, VatsMenuModel.MaxBrackets), isSelected, part.Crippled || part.Health <= 0, queued));
        }
        return views;
    }
}
