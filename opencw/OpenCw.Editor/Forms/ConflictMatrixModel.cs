using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Editor.Forms;

public enum FieldConflictStatus
{
    Identical = 0,
    Override = 1,
    Conflict = 2,
}

public sealed record RecordPluginVersion(
    string PluginName,
    int LoadOrderIndex,
    bool IsWinner,
    IReadOnlyDictionary<string, string?> Fields);

public sealed record ConflictFieldRow(
    string FieldPath,
    string? MasterValue,
    string? WinnerValue,
    FieldConflictStatus Status,
    IReadOnlyList<string?> ValuesByPlugin);

public sealed record RecordCopyPlan(
    FormKey SourceKey,
    string SourcePlugin,
    string TargetPlugin,
    bool IsNew,
    string? SuggestedEditorId,
    IReadOnlyDictionary<string, string?> FieldSnapshot);

/// <summary>
/// Multi-plugin load-order conflict comparison model for a single FormKey.
/// Classifies every field as Identical, Override, or Conflict and builds
/// safe Copy-as-Override / Copy-as-New plans targeting an active plugin.
/// </summary>
public sealed class ConflictMatrixModel
{
    public FormKey Key { get; }
    public string Signature { get; }
    public IReadOnlyList<RecordPluginVersion> Plugins { get; }
    public IReadOnlyList<ConflictFieldRow> Rows { get; }
    public RecordPluginVersion? WinningPlugin => Plugins.Count > 0 ? Plugins[^1] : null;
    public IReadOnlyList<RecordPluginVersion> OverridingPlugins =>
        Plugins.Count > 1 ? Plugins.Skip(1).ToArray() : [];

    public int IdenticalCount { get; }
    public int OverrideCount { get; }
    public int ConflictCount { get; }

    public ConflictMatrixModel(
        FormKey key,
        string signature,
        IReadOnlyList<RecordPluginVersion> plugins,
        IReadOnlyList<ConflictFieldRow> rows)
    {
        Key = key;
        Signature = signature ?? throw new ArgumentNullException(nameof(signature));
        Plugins = plugins ?? throw new ArgumentNullException(nameof(plugins));
        Rows = rows ?? throw new ArgumentNullException(nameof(rows));

        var identical = 0;
        var overrides = 0;
        var conflicts = 0;
        foreach (var row in Rows)
        {
            if (row.Status == FieldConflictStatus.Identical) identical++;
            else if (row.Status == FieldConflictStatus.Override) overrides++;
            else if (row.Status == FieldConflictStatus.Conflict) conflicts++;
        }

        IdenticalCount = identical;
        OverrideCount = overrides;
        ConflictCount = conflicts;
    }

    public static ConflictMatrixModel Build(
        FormKey key,
        string signature,
        IReadOnlyList<RecordPluginVersion> versions)
    {
        ArgumentNullException.ThrowIfNull(signature);
        ArgumentNullException.ThrowIfNull(versions);

        if (versions.Count == 0)
            return new ConflictMatrixModel(key, signature, [], []);

        var ordered = versions
            .OrderBy(v => v.LoadOrderIndex)
            .ThenBy(v => v.PluginName, StringComparer.OrdinalIgnoreCase)
            .Select((v, idx) => v with { IsWinner = idx == versions.Count - 1 })
            .ToArray();

        var fieldNames = ordered
            .SelectMany(v => v.Fields.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var rows = new List<ConflictFieldRow>(fieldNames.Length);
        foreach (var fieldPath in fieldNames)
        {
            var values = new string?[ordered.Length];
            for (var i = 0; i < ordered.Length; i++)
                values[i] = LookupField(ordered[i].Fields, fieldPath);

            var status = ClassifyField(values);
            rows.Add(new ConflictFieldRow(
                fieldPath,
                MasterValue: values[0],
                WinnerValue: values[^1],
                Status: status,
                ValuesByPlugin: values));
        }

        return new ConflictMatrixModel(key, signature, ordered, rows);
    }

    public static FieldConflictStatus ClassifyField(IReadOnlyList<string?> values)
    {
        if (values is null || values.Count <= 1)
            return FieldConflictStatus.Identical;

        var masterValue = values[0];
        var anyDiffFromMaster = false;
        for (var i = 1; i < values.Count; i++)
        {
            if (!ValuesEqual(values[i], masterValue))
            {
                anyDiffFromMaster = true;
                break;
            }
        }

        if (!anyDiffFromMaster)
            return FieldConflictStatus.Identical;

        // Compare overriding plugins (indices 1..N-1). If every override agrees on the same
        // new value, it is a clean Override; if overrides disagree with each other (including
        // reverting back to the master value after an earlier override), it is a Conflict.
        if (values.Count >= 3)
        {
            var firstOverride = values[1];
            for (var i = 2; i < values.Count; i++)
            {
                if (!ValuesEqual(values[i], firstOverride))
                    return FieldConflictStatus.Conflict;
            }
        }

        return FieldConflictStatus.Override;
    }

    public RecordCopyPlan CreateCopyAsOverridePlan(string targetPlugin, string? sourcePlugin = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPlugin);
        var source = ResolveSourcePlugin(sourcePlugin);
        return new RecordCopyPlan(
            SourceKey: Key,
            SourcePlugin: source.PluginName,
            TargetPlugin: targetPlugin.Trim(),
            IsNew: false,
            SuggestedEditorId: LookupField(source.Fields, "EDID"),
            FieldSnapshot: new Dictionary<string, string?>(source.Fields, StringComparer.OrdinalIgnoreCase));
    }

    public RecordCopyPlan CreateCopyAsNewPlan(string targetPlugin, string? newEditorId = null, string? sourcePlugin = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPlugin);
        var source = ResolveSourcePlugin(sourcePlugin);
        var snapshot = new Dictionary<string, string?>(source.Fields, StringComparer.OrdinalIgnoreCase);

        var baseEdid = LookupField(source.Fields, "EDID") ?? Key.LocalId.ToString("X6");
        var suggested = string.IsNullOrWhiteSpace(newEditorId) ? $"{baseEdid}_Copy" : newEditorId.Trim();
        snapshot["EDID"] = suggested;

        return new RecordCopyPlan(
            SourceKey: Key,
            SourcePlugin: source.PluginName,
            TargetPlugin: targetPlugin.Trim(),
            IsNew: true,
            SuggestedEditorId: suggested,
            FieldSnapshot: snapshot);
    }

    public ConflictFieldRow? GetRow(string fieldPath)
    {
        foreach (var row in Rows)
        {
            if (string.Equals(row.FieldPath, fieldPath, StringComparison.OrdinalIgnoreCase))
                return row;
        }
        return null;
    }

    private RecordPluginVersion ResolveSourcePlugin(string? sourcePlugin)
    {
        if (Plugins.Count == 0)
            throw new InvalidOperationException($"No plugin versions available for {Key}.");

        if (string.IsNullOrWhiteSpace(sourcePlugin))
            return Plugins[^1];

        foreach (var plugin in Plugins)
        {
            if (string.Equals(plugin.PluginName, sourcePlugin, StringComparison.OrdinalIgnoreCase))
                return plugin;
        }

        throw new KeyNotFoundException($"Plugin '{sourcePlugin}' does not contain a version of {Key}.");
    }

    private static string? LookupField(IReadOnlyDictionary<string, string?> fields, string key)
    {
        if (fields.TryGetValue(key, out var exact))
            return exact;
        foreach (var kv in fields)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                return kv.Value;
        }
        return null;
    }

    private static bool ValuesEqual(string? a, string? b) =>
        string.Equals(a ?? string.Empty, b ?? string.Empty, StringComparison.Ordinal);
}
