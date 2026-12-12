using OpenCommonwealth.Services.Ui.Records;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public static class PipBoyHolotapeDecoder
{
    private static readonly IReadOnlyDictionary<string, PipBoyHolotapeKind> Kinds =
        new Dictionary<string, PipBoyHolotapeKind>(StringComparer.Ordinal)
        {
            ["0"] = PipBoyHolotapeKind.Sound,
            ["1"] = PipBoyHolotapeKind.Scene,
            ["2"] = PipBoyHolotapeKind.Program,
            ["3"] = PipBoyHolotapeKind.Terminal,
        };

    public static PipBoyHolotape? Read(IRecordReader reader, string id)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(id) || !string.Equals(reader.Signature(id), PipBoyHolotape.Signature, StringComparison.Ordinal))
            return null;
        var kind = KindOf(reader.Scalar(id, PipBoyHolotape.TypePath));
        var title = TitleOf(reader, id);
        var text = Clean(reader.Description(id)) ?? Clean(reader.Text(id, "NOTE\\Text")) ?? string.Empty;
        var target = kind == PipBoyHolotapeKind.Program ? null : FirstLink(reader, id);
        var program = kind == PipBoyHolotapeKind.Program ? Clean(reader.Scalar(id, PipBoyHolotape.ProgramPath)) : null;
        return new PipBoyHolotape(id, title, kind, text, target, program, reader.EditorId(id));
    }

    private static PipBoyHolotapeKind KindOf(string? raw)
    {
        var trimmed = raw?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return PipBoyHolotapeKind.Text;
        return Kinds.TryGetValue(trimmed, out var kind) ? kind : PipBoyHolotapeKind.Unknown;
    }

    private static string TitleOf(IRecordReader reader, string id) =>
        Clean(reader.Name(id)) ?? Clean(reader.EditorId(id)) ?? id;

    private static string? FirstLink(IRecordReader reader, string id) =>
        reader.FormLinks(id, PipBoyHolotape.TargetLink).FirstOrDefault(link => !string.IsNullOrWhiteSpace(link));

    private static string? Clean(string? text)
    {
        var trimmed = text?.Trim('\0', ' ', '\t', '\r', '\n');
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
