namespace OpenCommonwealth.Services.Ui.Swf;

using System.Text;

public sealed class SwfTranslations
{
    public static string Entry => $"Interface/Translate_{Records.EngineSettingDefaults.Language}.txt";

    private readonly Dictionary<string, string> _map;
    private readonly Dictionary<string, string> _folded;

    private SwfTranslations(Dictionary<string, string> map)
    {
        _map = map;
        _folded = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in map)
            _folded.TryAdd(key, value);
    }

    public static SwfTranslations Empty { get; } = new([]);

    public static SwfTranslations Parse(byte[]? bytes)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (bytes is not { Length: > 0 })
            return new SwfTranslations(map);
        var (encoding, skip) = bytes switch
        {
            [0xFF, 0xFE, ..] => (Encoding.Unicode, 2),
            [0xFE, 0xFF, ..] => (Encoding.BigEndianUnicode, 2),
            [0xEF, 0xBB, 0xBF, ..] => (Encoding.UTF8, 3),
            _ => (Encoding.UTF8, 0),
        };
        foreach (var raw in encoding.GetString(bytes, skip, bytes.Length - skip).Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var tab = line.IndexOf('\t');
            if (tab > 0 && line[0] == '$')
                map.TryAdd(line[..tab], line[(tab + 1)..]);
        }
        return new SwfTranslations(map);
    }

    public bool TryResolve(string key, out string value) =>
        _map.TryGetValue(key, out value!) || _folded.TryGetValue(key, out value!);

    public bool Has(string key) => TryResolve(key, out _);

    public string Resolve(string text) =>
        !text.StartsWith('$') ? text : _map.TryGetValue(text, out var value) || _folded.TryGetValue(text, out value) ? value : SwfBindings.Clean(text);
}
