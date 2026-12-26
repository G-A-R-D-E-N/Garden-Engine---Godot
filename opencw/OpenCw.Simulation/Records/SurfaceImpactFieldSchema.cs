namespace OpenCommonwealth.Services.Ui.Records
{
    using global::System;
    using global::System.Collections.Generic;
    using global::System.Linq;
    using global::Radicle.Interop;

internal static class FieldSchema
{
    public static string ForGait(Combat.FootstepCategory category) => category switch
    {
        Combat.FootstepCategory.Running or Combat.FootstepCategory.Landing => "RunningFootsteps",
        Combat.FootstepCategory.Sprinting => "SprintingFootsteps",
        Combat.FootstepCategory.Sneaking => "SneakingFootsteps",
        Combat.FootstepCategory.Swimming => "SwimmingFootsteps",
        _ => "WalkingFootsteps",
    };

    public static IReadOnlyList<string?> Links(IRecordReader reader, string id, string signature, string suffix)
    {
        var path = PathOf(signature, suffix);
        var direct = signature + "\\" + suffix;
        var found = ReadLinks(reader, id, path);
        if (found.Count > 0 || string.Equals(path, direct, StringComparison.OrdinalIgnoreCase))
            return found;
        return ReadLinks(reader, id, direct);
    }

    private static IReadOnlyList<string?> ReadLinks(IRecordReader reader, string id, string? path)
    {
        if (path is null) return [];
        if (reader.List(id, path) is { } listed)
            return listed.Select(RecordRows.Format).ToArray();
        var single = RecordRows.Link(reader, id, path);
        return single is not null ? [single] : [];
    }

    private static string? PathOf(string signature, string suffix)
    {
        var wanted = suffix.Trim();
        foreach (var field in SchemaFor(signature))
        {
            var leaf = Leaf(field.Path);
            if (leaf.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                || leaf.Contains(wanted, StringComparison.OrdinalIgnoreCase))
                return field.Path;
        }
        return signature + "\\" + suffix;
    }

    private static string Leaf(string path)
    {
        var cut = path.LastIndexOf('\\');
        return cut >= 0 ? path[(cut + 1)..] : path;
    }

    private static IReadOnlyList<FieldRow> SchemaFor(string signature)
    {
        var rows = new List<FieldRow>();
        try
        {
            foreach (var entry in RecordFieldSchemaEx.For(signature))
                rows.Add(new FieldRow(entry.Path));
            foreach (var entry in RecordFieldSchema.For(signature))
                rows.Add(new FieldRow(entry.Path));
        }
        catch (DllNotFoundException)
        {
            return rows;
        }
        return rows;
    }

    private readonly record struct FieldRow(string Path);
}
}
