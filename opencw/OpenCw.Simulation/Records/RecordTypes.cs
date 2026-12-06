namespace OpenCommonwealth.Services.Ui.Records
{
using System;
using System.Collections.Generic;
using System.Globalization;
using Radicle.Interop;

public sealed record AliasDisplay(string? Reference, string Display);

public sealed record RecordCondition(RadicleCondition Row, FormKey? Global, FormKey? Param1, FormKey? Param2, FormKey? Reference)
{
    public static RecordCondition From(RecipeCondition condition) =>
        new(condition.Row, condition.Global, condition.Param1, condition.Param2, condition.Reference);
}

public interface IRecordReader
{
    long FailureCount { get; }

    string? Signature(string id);

    string? EditorId(string id);

    string? Name(string id);

    string? Scalar(string id, string path);

    string? Text(string id, string path);

    IReadOnlyList<string>? List(string id, string path);

    string? ResolveFormId(string id, uint rawFormId);

    IReadOnlyList<string> FormLinks(string id, string subrecord);

    IReadOnlyList<RecordCondition>? RecipeConditions(string id);

    IReadOnlyList<RecordCondition>? Conditions(string id) => null;

    int? ConditionCount(string id);

    LockData? Lock(string id);

    IReadOnlyList<string> Winners(string signature);

    string? FindEditorId(string editorId, string? signature = null);

    IReadOnlyList<AliasDisplay> AliasDisplays(string questId);

    IReadOnlyList<string> WorldspaceMapMarkers(string worldspaceId);
}

public static class RecordKey
{
    public static string Format(string plugin, uint localId) =>
        string.Create(CultureInfo.InvariantCulture, $"{localId:X6}:{plugin}");

    public static string Format(FormKey key) => Format(key.Plugin, key.LocalId);

    public static bool TryParse(string? id, out string plugin, out uint localId)
    {
        plugin = string.Empty;
        localId = 0;
        if (id is null)
            return false;
        var colon = id.IndexOf(':');
        if (colon <= 0 || colon == id.Length - 1
            || !uint.TryParse(id.AsSpan(0, colon), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out localId))
            return false;
        plugin = id[(colon + 1)..];
        return true;
    }
}

public static class RadicleKeywords
{
    public static IReadOnlyList<FormKey>? Of(RadicleEnvironment environment, FormKey record)
    {
        try { return environment.Winner(record) is { } found ? environment.RecordKeywords(found) : null; }
        catch (RadicleException) { return null; }
    }
}

public static class GmstSettings
{
    public const string Signature = "GMST";
    public const string FloatPath = "GMST\\FloatValue";
    public const string IntegerPath = "GMST\\IntegerValue";
    public const string StringPath = "GMST\\StringValue";

    public static float Float(IRecordReader reader, string editorId, float fallback)
    {
        try
        {
            return reader.FindEditorId(editorId, Signature) is { } id
                && float.TryParse(reader.Scalar(id, FloatPath), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                && float.IsFinite(value) ? value : fallback;
        }
        catch (Exception)
        {
            return fallback;
        }
    }

    public static int? Int(IRecordReader reader, string editorId) =>
        reader.FindEditorId(editorId, Signature) is { } id
        && int.TryParse(reader.Scalar(id, IntegerPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    public static string? Text(IRecordReader reader, string editorId)
    {
        try
        {
            return reader.FindEditorId(editorId, Signature) is { } id ? reader.Text(id, StringPath)?.TrimEnd((char)0).Trim() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
}

namespace OpenCommonwealth.Services.Ui.Workbench
{
using Radicle.Interop;

public interface IRecipeFacts
{
    double? Level { get; }

    bool? HasPerk(FormKey perk);

    bool? HasKeyword(FormKey keyword);

    double? Global(FormKey global);

    int ItemCount(FormKey item);
}
}

namespace OpenCommonwealth.Services.Ui.Trade
{
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;

public enum BarterActor
{
    Player,
    Vendor,
}

public sealed record HeldPerk(FormKey Perk, int Rank);

public interface IBarterPerkSource
{
    IReadOnlyList<HeldPerk> Held(BarterActor actor);

    PerkEntryPointsRecord? EntryPoints(FormKey perk);

    IRecipeFacts? Facts(BarterActor actor);
}
}
