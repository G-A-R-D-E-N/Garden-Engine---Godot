namespace OpenCommonwealth.Services.Ui.Swf
{
using System.Globalization;
using OpenCommonwealth.Services.Ui.Character;

public static class FavoritesArt
{
    public const string Movie = "Interface/FavoritesMenu.swf";
    public const string Root = "Menu_mc/";
    public const string Cross = Root + "Cross_mc/";
    public const string Holder = Cross + "EntryHolder_mc/";
    public const string Selection = Cross + "Selection_mc";
    public const string ItemName = Root + "ItemName_tf";
    public const string ItemAmmo = Root + "ItemAmmo_tf";
    public const string QuickkeyField = "/Quickkey_tf";
    public const string IconClip = "/Icon_mc";
    public const string IconTemplatePrefix = "favicon";
    public const string Blank = " ";
    public const int IconFrames = 59;
    public const double Cell = 59;
    public const double EquippedBox = 57;
    public const double EquippedHighlightAlpha = 0.25;
    public const double UnavailableAlpha = 0.5;

    private static readonly (double X, double Y)[] SelectionOffsets =
    [
        (-134.55742263793945, 134.703369140625),
        (-89.6425666809082, 134.703369140625),
        (-44.72771072387695, 134.703369140625),
        (45.10200119018555, 134.703369140625),
        (90.0168571472168, 134.703369140625),
        (134.93171310424805, 134.703369140625),
        (0, 0),
        (0, 44.901123046875),
        (0, 89.80224609375),
        (0, 179.6044921875),
        (0, 224.505615234375),
        (0, 269.40673828125),
    ];

    public static string Entry(int slot) => Holder + "Entry_" + (slot - 1).ToString(CultureInfo.InvariantCulture);

    public static string IconTemplate(int frame) => IconTemplatePrefix + frame.ToString(CultureInfo.InvariantCulture);

    public static int IconFrame(FavoriteEntry? entry) =>
        entry is null ? 0 : Math.Clamp(entry.FavIconType - 1, 0, IconFrames - 1);

    public static IEnumerable<SwfTemplate> Templates() =>
        Enumerable.Range(1, IconFrames - 1).Select(frame => new SwfTemplate(IconTemplate(frame), null, Entry(1) + IconClip, frame));

    public static string NameLine(FavoriteEntry? entry, SwfTranslations words) =>
        entry is null
            ? Blank
            : words.Resolve(entry.Name) + (entry.Count > 1 ? string.Create(CultureInfo.InvariantCulture, $" ({entry.Count})") : "");

    public static string AmmoLine(FavoriteEntry? entry, SwfTranslations words) =>
        entry is { AmmoName: { Length: > 0 } ammo }
            ? words.Resolve(ammo) + string.Create(CultureInfo.InvariantCulture, $" ({entry.AmmoCount})")
            : Blank;

    public static bool IsUnavailable(FavoriteEntry entry) =>
        !entry.Available || (entry.AmmoName is { Length: > 0 } && entry.AmmoCount <= 0);

    public static SwfBindings Build(FavouritesCrossModel model, bool controller, SwfTranslations words)
    {
        var b = new SwfBindings();
        for (var slot = 1; slot <= FavouritesCrossModel.SlotCount; slot++)
        {
            var path = Entry(slot);
            if (!model.IsVisible(slot))
            {
                b.Hide.Add(path);
                continue;
            }
            b.Show.Add(path);
            b.Text[path + QuickkeyField] = FavouritesCrossModel.LabelOf(slot);
            if (controller)
                b.Hide.Add(path + QuickkeyField);
            var entry = model.Slot(slot);
            if (entry is not null && IsUnavailable(entry))
                b.Alpha[path] = UnavailableAlpha;
            if (entry is { Equipped: true })
                b.Sprites.Add(new SwfSprite("", path, 0, 0, EquippedHighlightAlpha, null, new SwfSpriteBar(0, 0, EquippedBox, EquippedBox, 1, 0)));
            var frame = IconFrame(entry);
            if (frame == 0)
                continue;
            var icon = path + IconClip;
            b.Hollow.Add(icon);
            b.Sprites.Add(new SwfSprite(IconTemplate(frame), icon, 0, 0, 1));
        }
        b.Text[ItemName] = NameLine(model.HighlightedEntry, words);
        b.Text[ItemAmmo] = AmmoLine(model.HighlightedEntry, words);
        if (model.Highlighted is { } highlighted)
        {
            var (x, y) = SelectionOffsets[highlighted - 1];
            b.Show.Add(Selection);
            b.Place[Selection] = new SwfPlace(1, x, y);
        }
        else
            b.Hide.Add(Selection);
        return b;
    }
}
}
