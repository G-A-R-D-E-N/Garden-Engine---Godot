using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Ui.Workbench;

public sealed record WorkbenchOpenResult(RecordBenchRecipes? Bench, string? Notice, int? Type, IReadOnlyList<string> Keywords);

public sealed class WorkbenchService
{
    private readonly IRecordReader _reader;
    private readonly PlayerItems _items;
    private readonly Func<IRecordReader?>? _records;
    private readonly IReadOnlyList<PlayerItems>? _stash;
    private readonly ScrapRules? _scrap;

    public WorkbenchService(IRecordReader reader, PlayerItems items, Func<IRecordReader?>? records = null, IReadOnlyList<PlayerItems>? stash = null, ScrapRules? scrap = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(items);
        _reader = reader;
        _items = items;
        _records = records;
        _stash = stash;
        _scrap = scrap;
    }
    public WorkbenchOpenResult? Open(string furnitureKey, IRecipeFacts? facts = null, PowerArmorFrame? worn = null)
    {
        ArgumentNullException.ThrowIfNull(furnitureKey);
        var signature = _reader.Signature(furnitureKey);
        if (signature is not ("FURN" or "ACTI")) return null;
        var keywords = _reader.KeywordsOf(furnitureKey);
        var rawType = _reader.BenchTypeOf(furnitureKey);
        var frame = _reader.IsPowerArmorFrame(furnitureKey);
        if (BenchRules.IsSuppressed(_reader, rawType, keywords, frame)) return null;
        var benchType = BenchRules.HasKeyword(_reader, keywords, BenchSettings.Default.IgnoreDataObject) ? null : rawType;
        if (BenchRules.Notice(benchType) is { } notice)
            return new WorkbenchOpenResult(null, notice, benchType, keywords);
        if (keywords.Count == 0 && BenchKinds.ItemSignature(benchType) is null) return null;
        var workshop = UiDataSources.WorkbenchKeywordEditorIds
            .Select(name => _reader.FindEditorId(name, "KYWD")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (keywords.Any(workshop.Contains)) return null;
        var title = _reader.Name(furnitureKey) ?? _reader.EditorId(furnitureKey) ?? "Workbench";
        var effectiveFacts = facts ?? new PlayerRecipeFacts(_items, records: _records);
        var bench = new RecordBenchRecipes(_reader, _items, keywords, title, new RecordBenchOptions
        {
            Facts = effectiveFacts,
            BenchType = benchType,
            PieceKeyword = BenchRules.PieceKeyword(_reader, benchType),
            Stash = _stash,
            Scrap = _scrap,
        });
        if (worn is not null && benchType == BenchKinds.PowerArmor)
        {
            worn.StationKey = furnitureKey;
            bench.OfferRepair(worn);
        }
        return bench.RecipeCount == 0 && bench.HiddenCount == 0 && !bench.CanRepair && !bench.HasScrapTargets
            ? null
            : new WorkbenchOpenResult(bench, null, benchType, keywords);
    }
}
