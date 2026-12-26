namespace OpenCommonwealth.Services.Ui.Swf
{
using OpenCommonwealth.Services.Ui.PipBoy;

public sealed record PipboyPlan(string Movie, bool ArtList, bool ArtDetail, IReadOnlyList<string> Required, string? ListAnchor = null, double ContentTop = PipboyPages.ContentTop, (double X, double Y, double Width, double Height)? Rect = null);

public static class PipboyPages
{
    public const string DataMovie = "Interface/Pipboy_DataPage.swf";
    public const string RadioMovie = "Interface/Pipboy_RadioPage.swf";
    public const double ContentLeft = 30;
    public const double ContentTop = 112;
    public const double ContentWidth = 816;
    public const double ContentBottom = 582;
    public const double RadioContentTop = 410;

    private static readonly PipboyPlan Status = new(PipboyArt.StatsMovie, true, true,
        ["StatusTab_mc", "SPECIALTab_mc", "StatusTab_mc/ConditionBoy_mc"]);

    private static readonly PipboyPlan Special = new(PipboyArt.StatsMovie, true, true,
        ["SPECIALTab_mc/List_mc", "SPECIALTab_mc/Description_tf", "StatusTab_mc"], "SPECIALTab_mc/List_mc");

    private static readonly PipboyPlan Perks = new(PipboyArt.StatsMovie, true, true,
        ["PerksTab_mc/List_mc", "PerksTab_mc/Description_tf", "StatusTab_mc", "SPECIALTab_mc"], "PerksTab_mc/List_mc");

    private static readonly PipboyPlan Inventory = new(PipboyInvArt.Movie, true, true, ["List_mc", "ItemCard_mc"], "List_mc");

    private static readonly PipboyPlan InventoryComponents = new(PipboyInvArt.Movie, true, true,
        [PipboyComponentArt.ComponentListPath, PipboyComponentArt.ComponentOwnersPath], PipboyComponentArt.ComponentListPath);

    private static readonly PipboyPlan Quests = new(DataMovie, true, true,
        ["QuestsTab_mc/QuestsList_mc", "QuestsTab_mc/Description_tf", "QuestsTab_mc/ObjectivesList_mc", "StatsTab_mc", "WorkshopsTab_mc"], "QuestsTab_mc/QuestsList_mc");

    private static readonly PipboyPlan Statistics = new(DataMovie, true, true,
        ["StatsTab_mc/CategoryList_mc", "StatsTab_mc/ValueList_mc", "QuestsTab_mc", "WorkshopsTab_mc"], "StatsTab_mc/CategoryList_mc");

    private static readonly PipboyPlan Workshops = new(DataMovie, true, true,
        ["WorkshopsTab_mc/List_mc", "WorkshopsTab_mc/ItemCard_mc", "QuestsTab_mc", "StatsTab_mc"], "WorkshopsTab_mc/List_mc");

    private static readonly PipboyPlan Radio = new(RadioMovie, true, true, ["List_mc", "RadioWave_mc", "DeadWave_mc"], "List_mc", RadioContentTop);

    private static readonly PipboyPlan Map = new(PipboyMapArt.Movie, false, false, PipboyMapArt.Required,
        Rect: (PipboyMapArt.MaskX, PipboyMapArt.MaskY, PipboyMapArt.MaskWidth, PipboyMapArt.MaskHeight));

    public static PipboyPlan? Plan(PipBoyTab tab, StatusSubTab sub, DataPage data, bool componentView = false) => tab switch
    {
        PipBoyTab.Stats => sub switch
        {
            StatusSubTab.Status => Status,
            StatusSubTab.Perks => Perks,
            _ => Special,
        },
        PipBoyTab.Inventory => componentView ? InventoryComponents : Inventory,
        PipBoyTab.Data => data switch
        {
            DataPage.Quests => Quests,
            DataPage.Statistics => Statistics,
            DataPage.Workshops => Workshops,
            DataPage.Notes => Quests,
            _ => null,
        },
        PipBoyTab.Radio => Radio,
        PipBoyTab.Map => Map,
        _ => null,
    };

    public static (double X, double Y, double Width, double Height) Content(PipboyPlan? plan)
    {
        if (plan?.Rect is { } rect)
            return rect;
        var top = plan?.ContentTop ?? ContentTop;
        return (ContentLeft, top, ContentWidth, ContentBottom - top);
    }

    public static int HitRow(int first, int count, double top, double height, double y, int rows)
    {
        if (rows <= 0 || height <= 0 || y < top || y >= top + height)
            return -1;
        var row = first + (int)((y - top) / (height / rows));
        return row < count ? row : -1;
    }

    public static bool CanScroll(int count, int visible) => count > visible;

    public static int ClampSelection(int selected, int first, int count, int visible)
    {
        var last = Math.Min(first + visible, count) - 1;
        return selected < 0 || last < first ? selected : Math.Clamp(selected, first, last);
    }

    public static (double X, double Y, double Width, double Height) StarRect(double listLeft, double top, double height, int rows, int slot)
    {
        var row = height / rows;
        return (listLeft - row, top + slot * row, row, row);
    }

    public static bool Usable(PipboyPlan? plan, Func<string, bool> has) => plan is not null && plan.Required.All(has);
}

public readonly record struct ConditionFigureState(uint BodyFlags, bool HeadCrippled)
{
    public string BodyClip => PipboyArt.ConditionBody(BodyFlags);
    public int HeadFrame => HeadCrippled ? PipboyConditionClips.HeadCrippledFrame : PipboyConditionClips.HeadHealthyFrame;
}

public static class PipboyConditionClips
{
    public const uint LeftArmFlag = 1u << 0;
    public const uint RightArmFlag = 1u << 1;
    public const uint LeftLegFlag = 1u << 2;
    public const uint RightLegFlag = 1u << 3;
    public const int HeadHealthyFrame = 0;
    public const int HeadCrippledFrame = 1;

    private static readonly string HeadLimbKey = PlayerStatusModel.LimbKey(LimbKind.Head);

    private static readonly (string Key, uint Flag)[] BodyLimbFlags =
    [
        (PlayerStatusModel.LimbKey(LimbKind.LeftArm), LeftArmFlag),
        (PlayerStatusModel.LimbKey(LimbKind.RightArm), RightArmFlag),
        (PlayerStatusModel.LimbKey(LimbKind.LeftLeg), LeftLegFlag),
        (PlayerStatusModel.LimbKey(LimbKind.RightLeg), RightLegFlag),
    ];

    public static ConditionFigureState StateOf(IReadOnlyList<ConditionRow> condition)
    {
        uint bodyFlags = 0;
        var headCrippled = false;
        for (var i = 0; i < condition.Count; i++)
        {
            var row = condition[i];
            if (!row.Crippled)
                continue;
            if (row.Key == HeadLimbKey)
            {
                headCrippled = true;
                continue;
            }
            for (var j = 0; j < BodyLimbFlags.Length; j++)
            {
                if (row.Key == BodyLimbFlags[j].Key)
                    bodyFlags |= BodyLimbFlags[j].Flag;
            }
        }
        return new ConditionFigureState(bodyFlags, headCrippled);
    }
}
}
