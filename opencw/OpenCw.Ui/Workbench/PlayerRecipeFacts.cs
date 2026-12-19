using System;
using System.Linq;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Scenes;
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
    private readonly Func<KeywordOverlay?>? _keywords;

    public PlayerRecipeFacts(PlayerItems items, Func<double?>? level = null, PlayerPerks? perks = null, Func<FormKey, double?>? global = null, Func<IRecordReader?>? records = null, Func<KeywordOverlay?>? keywords = null)
    {
        _items = items;
        _level = level;
        _perks = perks;
        _global = global;
        _records = records;
        _keywords = keywords;
    }

    public double? Level => _level?.Invoke();

    public bool? HasPerk(FormKey perk) => _perks?.Has(RecordKey.Format(perk));

    public bool? HasKeyword(FormKey keyword)
    {
        if (_keywords?.Invoke()?.Changed(SceneRuntime.PlayerRefKey, keyword.ToString()) is { } changed) return changed;
        if (PlayerBase() is not var (reader, player)) return null;
        var failuresBefore = reader.FailureCount;
        var keywords = reader.FormLinks(player, "KWDA");
        if (reader.FailureCount != failuresBefore) return null;
        return keywords.Contains(RecordKey.Format(keyword), StringComparer.OrdinalIgnoreCase);
    }

    public bool? InFaction(FormKey faction)
    {
        var key = RecordKey.Format(faction);
        if (PlayerFactions.Current.Overrides.TryGetValue(key, out var changed)) return changed >= 0;
        if (PlayerBase() is not var (reader, player)) return null;
        return RecordRows.NpcFactions(reader, player)?.Any(row => row.Rank >= 0 && string.Equals(row.Faction, key, StringComparison.OrdinalIgnoreCase));
    }

    public bool? IsId(FormKey form) =>
        PlayerBase() is var (_, player) ? string.Equals(player, RecordKey.Format(form), StringComparison.OrdinalIgnoreCase) : null;

    private (IRecordReader Reader, string Id)? PlayerBase() =>
        _records?.Invoke() is { } reader && reader.FindEditorId(PlayerIdentity.BaseEditorId, "NPC_") is { } id ? (reader, id) : null;

    public double? Global(FormKey globalKey) => _global?.Invoke(globalKey) ?? GlobalVariables.Current.Get(RecordKey.Format(globalKey));

    public int ItemCount(FormKey item) => _items.CountOf(RecordKey.Format(item));
}

internal sealed class HeldPerkFacts(IRecipeFacts facts, IReadOnlyDictionary<string, int> held) : IRecipeFacts
{
    public double? Level => facts.Level;

    public bool? HasPerk(FormKey perk) => held.ContainsKey(RecordKey.Format(perk));

    public bool? HasKeyword(FormKey keyword) => facts.HasKeyword(keyword);

    public bool? InFaction(FormKey faction) => facts.InFaction(faction);

    public bool? IsId(FormKey form) => facts.IsId(form);

    public double? Global(FormKey globalKey) => facts.Global(globalKey);

    public int ItemCount(FormKey item) => facts.ItemCount(item);
}
