using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using Radicle.Interop;

namespace OpenCommonwealth.Services;

public interface IPowerArmorRecordSource
{
    FormKey? BatteryKeyword();
    IReadOnlyList<FormKey> KeywordsOf(FormKey item);
    IReadOnlyList<PowerArmorPartId>? PartsOf(FormKey furniture);
}

public sealed class PowerArmorRecords(IPowerArmorRecordSource source)
{
    public const string BatteryKeywordDefaultObject = "PowerArmorBatteryKeyword_DO";

    private FormKey? _battery;
    private bool _resolved;

    public bool IsFusionCore(FormKey item)
    {
        if (!_resolved)
        {
            _battery = source.BatteryKeyword();
            _resolved = true;
        }
        return _battery is { } keyword && source.KeywordsOf(item).Contains(keyword);
    }

    public IReadOnlyList<PowerArmorPartId>? PartsOf(FormKey furniture) => source.PartsOf(furniture);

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

    public static PowerArmorRecords Of(RecordSource records) => new(new RadiclePowerArmorRecordSource(records));

    private sealed class RadiclePowerArmorRecordSource(RecordSource records) : IPowerArmorRecordSource
    {
        public FormKey? BatteryKeyword()
        {
            try { return records.FindEditorId(BatteryKeywordDefaultObject, "DFOB") is { } dfob ? records.LinkKey(dfob, "DFOB\\Object") : null; }
            catch (RadicleException) { return null; }
        }

        public IReadOnlyList<FormKey> KeywordsOf(FormKey item)
        {
            try { return records.Winner(item) is { } record ? records.Keywords(record) : []; }
            catch (RadicleException) { return []; }
        }

        public IReadOnlyList<PowerArmorPartId>? PartsOf(FormKey furniture)
        {
            try { return Pieces(records, furniture); }
            catch (RadicleException) { return null; }
        }
    }
}
