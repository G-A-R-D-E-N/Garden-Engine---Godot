using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Trade;

public static class CrimeForgiveness
{
    public const string FavorMultSetting = "fCrimeFavorMult";
    public const string FavorBaseSetting = "iCrimeFavorBaseValue";

    public static bool Forgives(int rank, int amount, int favorCost, double favorMult, int favorBase) =>
        (int)(Math.Max(1L, (long)amount + favorCost) * favorMult + favorBase) <= rank;

    public static Dictionary<string, int> RanksWith(IRecordReader records, string npc)
    {
        var ranks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in records.Winners("RELA"))
        {
            var parent = RecordKey.FormatNonZero(records.Scalar(id, "RELA\\Parent"));
            var child = RecordKey.FormatNonZero(records.Scalar(id, "RELA\\Child"));
            var other = string.Equals(parent, npc, StringComparison.OrdinalIgnoreCase) ? child
                : string.Equals(child, npc, StringComparison.OrdinalIgnoreCase) ? parent : null;
            if (other is not null && int.TryParse(records.Scalar(id, "RELA\\Rank"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var stored))
                ranks[other] = 4 - stored;
        }
        return ranks;
    }
}
