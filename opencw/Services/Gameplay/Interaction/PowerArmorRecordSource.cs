using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using Radicle.Interop;

namespace OpenCommonwealth.Services;

public interface IPowerArmorRecordSource
{
    FormKey? BatteryKeyword();
    IReadOnlyList<FormKey> KeywordsOf(FormKey item);
    IReadOnlyList<PowerArmorPartId>? PartsOf(FormKey furniture);
    double? CoreCapacity(FormKey core);
    IReadOnlyDictionary<PowerArmorPartId, PowerArmorPieceFacts>? PieceFactsOf(FormKey furniture);
}

public sealed class RadiclePowerArmorRecordSource : IPowerArmorRecordSource
{
    private readonly RecordSource _records;

    public RadiclePowerArmorRecordSource(RecordSource records)
    {
        ArgumentNullException.ThrowIfNull(records);
        _records = records;
    }

    public FormKey? BatteryKeyword()
    {
        try { return _records.FindEditorId(PowerArmorRecords.BatteryKeywordDefaultObject, "DFOB") is { } dfob ? _records.LinkKey(dfob, "DFOB\\Object") : null; }
        catch (RadicleException) { return null; }
    }

    public IReadOnlyList<FormKey> KeywordsOf(FormKey item)
    {
        try { return _records.Winner(item) is { } record ? _records.Keywords(record) : []; }
        catch (RadicleException) { return []; }
    }

    public IReadOnlyList<PowerArmorPartId>? PartsOf(FormKey furniture)
    {
        try { return Pieces(_records, furniture); }
        catch (RadicleException) { return null; }
    }

    public double? CoreCapacity(FormKey core) => new PowerArmorCoreRecords(_records).CoreCapacity(core);

    public IReadOnlyDictionary<PowerArmorPartId, PowerArmorPieceFacts>? PieceFactsOf(FormKey furniture)
    {
        try { return new PowerArmorFrameRecords(_records).PieceFactsOf(furniture); }
        catch (RadicleException) { return null; }
    }

    // Constraint: the pieces of a frame are the ARMO entries of its base FURN item list (a placed reference carries no inventory field); a piece's part is read from its dn_PowerArmor_* keyword.
    private static IReadOnlyList<PowerArmorPartId>? Pieces(RecordSource records, FormKey furniture)
    {
        if (records.Winner(furniture) is not { } record || records.Info(record).Signature != "FURN") return null;
        var names = new List<IReadOnlyList<string>>();
        foreach (var item in records.Environment.Furniture(record).Items)
        {
            if (records.Winner(item.Item) is not { } armor || records.Info(armor).Signature != "ARMO") continue;
            names.Add(records.Keywords(armor).Select(k => records.Winner(k) is { } kw ? records.Info(kw).EditorId ?? "" : "").ToList());
        }
        return names.Count == 0 ? null : PowerArmorParts.Present(names);
    }
}
