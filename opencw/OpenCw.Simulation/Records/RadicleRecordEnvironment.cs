namespace OpenCommonwealth.Services.Papyrus.Records
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Radicle.Interop;

public sealed class RecordEnvironmentAdapter : IRecordEnvironment
{
    private static readonly ConditionalWeakTable<RadicleEnvironment, RecordEnvironmentAdapter> Adapters = new();

    private readonly RadicleEnvironment _env;

    private RecordEnvironmentAdapter(RadicleEnvironment env) => _env = env;

    public static RecordEnvironmentAdapter Of(RadicleEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return Adapters.GetValue(env, static value => new RecordEnvironmentAdapter(value));
    }

    public static IRecordEnvironment Of(IRecordEnvironment? env) => env ?? throw new ArgumentNullException(nameof(env));

    public static IRecordEnvironment? Wrap(RadicleEnvironment? env) => env is null ? null : Of(env);

    public static string? SceneActionTypeNameOf(ushort type) => RadicleEnvironment.SceneActionTypeName(type);

    public Record? Winner(FormKey key) => _env.Winner(key);

    public RecordInfo Info(Record record) => _env.Info(record);

    public string? GetField(Record record, string path, int index = 0) => _env.GetField(record, path, index);

    public bool TryListSize(Record record, string path, out int size) => _env.TryListSize(record, path, out size);

    public Record? FindEditorId(string editorId, string? signature = null) =>
        OpenCommonwealth.Services.Ui.Records.RadicleEditorIdIndex.Find(_env, editorId, signature);

    public IReadOnlyList<Record> LiveWinnersOf(string signature) => _env.LiveWinnersOf(signature);

    public FormKey? ResolveFormId(Record record, uint rawFormId) => _env.ResolveFormId(record, rawFormId);

    public SceneFragmentsResult SceneFragments(Record record) => _env.SceneFragments(record);

    public Scene SceneRecord(Record record) => _env.Scene(record);

    public CellInfo CellRecord(Record record) => _env.Cell(record);

    public RecordContainer ContainerRecord(Record record) => _env.Container(record);

    public Package PackageRecord(Record record) => _env.Package(record);

    public PlacedReference PlacedReference(Record record) => _env.PlacedReference(record);

    public LocationRefTypes LocationRefTypes(Record record) => _env.LocationRefTypes(record);

    public ArmorBipedSlotFacts ArmorBipedSlots(Record record)
    {
        var slots = _env.ArmorBipedSlots(record);
        return new ArmorBipedSlotFacts(slots.HasBod2, slots.FirstPersonFlags);
    }

    public bool TryScripts(Record record, out IReadOnlyList<VmadScriptInfo> scripts) => _env.TryScripts(record, out scripts);

    public IReadOnlyList<RadicleTypedCondition> ConditionParameters(Record record, IReadOnlyList<RadicleCondition> rows) =>
        _env.ConditionParameters(record, rows);

    public IReadOnlyList<ConditionInput> ConditionInputs(Record record, IReadOnlyList<RadicleCondition> rows, IConditionLiveState state) =>
        _env.ConditionInputs(record, rows, state);

    public LeveledPickCountOutcome LeveledPickCount(FormKey key, uint level, ulong seed, uint count, LeveledFlagsOverride flags) =>
        _env.LeveledPickCount(key, level, seed, count, flags);

    public Weather WeatherRecord(Record record) => _env.Weather(record);

    public float? WeatherVolatilityMult(Record record) => _env.WeatherVolatilityMult(record);

    public Climate ClimateRecord(Record record) => _env.Climate(record);

    public IReadOnlyList<RegionWeather> RegionWeathers(Record record) => _env.RegionWeathers(record);

    public double? GlobalConstantValue(FormKey global) =>
        Winner(global) is { } record && Info(record).Signature == "GLOB" ? _env.GlobalValue(record, constantOnly: true).Value : null;

    public double? GlobalValue(FormKey global) =>
        Winner(global) is { } record && Info(record).Signature == "GLOB" ? _env.GlobalValue(record, constantOnly: false).Value : null;

    public string? SceneActionTypeName(ushort type) => RadicleEnvironment.SceneActionTypeName(type);

    public IReadOnlyList<EnvQuestBulkRow> ReadQuestBulk() => EnvQuestBulk.Read(_env);

    public QuestRuntimeData ReadQuestRuntime(FormKey quest) => Radicle.Interop.QuestRuntime.Decode(_env, quest);

    public IReadOnlyList<QuestRuntimePropertyEntry> ReadQuestProperties(FormKey quest) =>
        Radicle.Interop.QuestRuntime.Properties(_env, quest);

    public QuestStructureFacts? ReadQuestStructure(FormKey quest)
    {
        if (QuestStructure.ReadEnv(_env, quest) is not { } read) return null;
        var structure = OpenCommonwealth.Services.Papyrus.Quest.QuestAliasIds.WithAliasIds(read.Structure);
        var indices = structure.Objectives.Select(item => (int)item.Index).ToArray();
        return new QuestStructureFacts(structure, structure.ObjectivesSupported, indices);
    }

    public void BindRuntimeFormData(PapyrusRuntime runtime, Func<PapyrusObjectRef, FormKey?> formKeyOf, Func<FormKey, ulong?> objectFor) =>
        runtime.SetFormData(_env, formKeyOf, objectFor);

    public FormKey? PrimaryModelMaterialSwap(Record record) => _env.PrimaryModelMaterialSwap(record);

    public float? PrimaryModelColorRemappingIndex(Record record) => _env.PrimaryModelColorRemappingIndex(record);

    public FormKey? PlacedMaterialSwap(Record record) => _env.PlacedMaterialSwap(record);

    public IReadOnlyList<FormKey> FormLinks(Record record, string subrecord) => _env.FormLinks(record, subrecord);

    public FormKey? ResolveCell(string id) => _env.ResolveCell(id);

    public IReadOnlyList<StaticPart> StaticCollection(Record record) => _env.StaticCollection(record);

    public IReadOnlyList<MaterialSubstitution> MaterialSwap(Record record) => _env.MaterialSwap(record);

    public bool GetRecordFlag(Record record, string path) => _env.GetRecordFlag(record, path);

    public BendableSpline BendableSpline(Record record) => _env.BendableSpline(record);

    public TextureSetInfo TextureSet(Record record) => _env.TextureSet(record);

    public IReadOnlyList<RecordReferenceHit> ReferencedBy(FormKey key) => _env.ReferencedBy(key);

    public IReadOnlyList<PluginInfo> Plugins => _env.Plugins;
}
}
