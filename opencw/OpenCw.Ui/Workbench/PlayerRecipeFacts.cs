using System;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Ui.Workbench;

public sealed class PlayerRecipeFacts(PlayerItems items, Func<double?>? level = null, PlayerPerks? perks = null, Func<FormKey, double?>? global = null) : IRecipeFacts
{
    public double? Level => level?.Invoke();

    public bool? HasPerk(FormKey perk) => perks?.Has(RecordKey.Format(perk));

    public bool? HasKeyword(FormKey keyword) => null;

    public double? Global(FormKey globalKey) => global?.Invoke(globalKey) ?? GlobalVariables.Current.Get(RecordKey.Format(globalKey));

    public int ItemCount(FormKey item) => items.CountOf(RecordKey.Format(item));
}
