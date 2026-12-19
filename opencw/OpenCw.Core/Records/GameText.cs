using System;
using System.Text;
using System.Text.Unicode;

namespace OpenCommonwealth.Services;

public static class GameText
{
    private static readonly Encoding Cp1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    public static Func<string, string?>? Lookup { get; set; }

    public static string Of(string setting, string fallback) => Lookup?.Invoke(setting) is { Length: > 0 } text ? text : fallback;

    // Constraint: same rule as Radicle bytes_to_utf8; FO4 English tables are CP1252, other languages UTF-8.
    public static string Decode(ReadOnlySpan<byte> bytes) => (Utf8.IsValid(bytes) ? Encoding.UTF8 : Cp1252).GetString(bytes);
}
