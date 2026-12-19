using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Dialogue;

public static class DialogueRecordReads
{
    public const string ChallengePath = "INFO\\Challenge";
    public const string InfoSignature = "INFO";
    public const string VoiceTypeSignature = "VTYP";

    public static int Difficulty(IRecordReader? records, FormKey info)
    {
        if (records is null)
            return 0;
        var text = records.Scalar(RecordKey.Format(info), ChallengePath);
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var read) ? read : 0;
    }

    public static FormKey? ByEditorId(IRecordReader? records, string? editorId, string signature)
    {
        if (records is null || string.IsNullOrEmpty(editorId))
            return null;
        var found = records.FindEditorId(editorId, signature);
        return found is not null && RecordKey.TryParse(found, out var plugin, out var local)
            ? new FormKey(plugin, local)
            : null;
    }

    public static FormKey? PlayerVoiceKey(IRecordReader? records, bool female, string maleEditorId, string femaleEditorId) =>
        ByEditorId(records, female ? femaleEditorId : maleEditorId, VoiceTypeSignature);

    public static double? GmstFloat(IRecordReader? records, string editorId)
    {
        if (records is null || string.IsNullOrEmpty(editorId))
            return null;
        var id = records.FindEditorId(editorId, "GMST");
        return id is null ? null : Number(records.Scalar(id, "GMST\\FloatValue"));
    }

    public static string? ResultActions(IRecordReader? records, FormKey info, IReadOnlyList<string> fieldPaths)
    {
        ArgumentNullException.ThrowIfNull(fieldPaths);
        if (records is null || !string.Equals(records.Signature(RecordKey.Format(info)), InfoSignature, StringComparison.Ordinal))
            return "INFO winner not found";
        var found = new List<string>();
        foreach (var path in ResultFieldPaths(fieldPaths))
        {
            var value = records.Scalar(RecordKey.Format(info), path);
            if (!string.IsNullOrEmpty(value))
                found.Add(path + "=" + value);
        }
        return found.Count == 0 ? "no VMAD/script/fragment field has a value for this INFO" : string.Join("; ", found);
    }

    public static IReadOnlyList<string> ResultFieldPaths(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return paths.Where(path =>
                path.Contains("VMAD", StringComparison.OrdinalIgnoreCase)
                || path.Contains("Script", StringComparison.OrdinalIgnoreCase)
                || path.Contains("Fragment", StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
}
