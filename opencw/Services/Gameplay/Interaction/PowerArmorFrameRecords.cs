using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services;

internal sealed class PowerArmorFrameRecords
{
    private readonly PowerArmorFrameArmors _armors;
    private readonly PowerArmorFramePieces _pieces;

    public PowerArmorFrameRecords(RecordSource records)
    {
        _armors = new(records);
        _pieces = new(records, _armors);
    }

    public IReadOnlyList<PowerArmorPartId>? PartsOf(FormKey furniture)
    {
        try { return _pieces.PartsOf(_armors.Of(furniture)); }
        catch (RadicleException) { return null; }
    }

    public IReadOnlyDictionary<PowerArmorPartId, PowerArmorPieceFacts>? PieceFactsOf(FormKey furniture)
    {
        try { return _pieces.FactsOf(_armors.Of(furniture)); }
        catch (RadicleException) { return null; }
    }
}

internal sealed class PowerArmorFrameArmors(RecordSource records)
{
    public List<Record>? Of(FormKey furniture)
    {
        if (records.Winner(furniture) is not { } record || records.Info(record).Signature != "FURN") return null;
        var armors = new List<Record>();
        foreach (var item in records.Environment.Furniture(record).Items)
            if (records.Winner(item.Item) is { } armor && records.Info(armor).Signature == "ARMO") armors.Add(armor);
        return armors;
    }

    public List<string> KeywordNames(Record armor) =>
        records.Keywords(armor).Select(k => records.Winner(k) is { } kw ? records.Info(kw).EditorId ?? "" : "").ToList();
}

internal sealed class PowerArmorFramePieces(RecordSource records, PowerArmorFrameArmors armors)
{
    private readonly PowerArmorFrameArmors _armors = armors;

    public IReadOnlyList<PowerArmorPartId>? PartsOf(List<Record>? armors)
    {
        if (armors is null || armors.Count == 0) return null;
        var names = armors.Select(_armors.KeywordNames).ToList();
        return names.Count == 0 ? null : PowerArmorParts.Present(names);
    }

    public IReadOnlyDictionary<PowerArmorPartId, PowerArmorPieceFacts>? FactsOf(List<Record>? armors)
    {
        if (armors is null || armors.Count == 0) return null;
        var facts = new Dictionary<PowerArmorPartId, PowerArmorPieceFacts>();
        foreach (var armor in armors)
        {
            if (PowerArmorParts.PartOf(_armors.KeywordNames(armor)) is not { } part) continue;
            if (PowerArmorPieceFacts.Read(new RadicleRecordReader(records), RecordKey.Format(records.Info(armor).FormKey)) is not { } piece) continue;
            if (!facts.ContainsKey(part)) facts[part] = piece;
        }
        return facts.Count == 0 ? null : facts;
    }
}
