using System;
using System.Linq;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using FormKey = global::Radicle.Interop.FormKey;

namespace OpenCommonwealth.Services.Ui.Workbench;

public sealed class PlayerRecipeFacts : IRecipeFacts
{
    private readonly PlayerItems _items;
    private readonly Func<double?>? _level;
    private readonly PlayerPerks? _perks;
    private readonly Func<FormKey, double?>? _global;
    private readonly Func<IRecordReader?>? _records;

    public PlayerRecipeFacts(PlayerItems items, Func<double?>? level = null, PlayerPerks? perks = null, Func<FormKey, double?>? global = null, Func<IRecordReader?>? records = null)
    {
        _items = items;
        _level = level;
        _perks = perks;
        _global = global;
        _records = records;
    }

    public double? Level => _level?.Invoke();

    public bool? HasPerk(FormKey perk) => _perks?.Has(RecordKey.Format(perk));

    public bool? HasKeyword(FormKey keyword)
    {
        var reader = _records?.Invoke();
        if (reader is null) return null;
        var player = reader.FindEditorId(PlayerIdentity.BaseEditorId, "NPC_");
        if (player is null) return null;
        return reader.FormLinks(player, "KWDA")
            .Contains(RecordKey.Format(keyword), StringComparer.OrdinalIgnoreCase);
    }

    public double? Global(FormKey globalKey) => _global?.Invoke(globalKey) ?? GlobalVariables.Current.Get(RecordKey.Format(globalKey));

    public int ItemCount(FormKey item) => _items.CountOf(RecordKey.Format(item));
}
