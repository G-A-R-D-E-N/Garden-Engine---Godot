namespace OpenCommonwealth.Services.Ui.Swf;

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

    public static SwfTranslations Parse(byte[]? bytes) =>
        new(global::Radicle.Interop.UiTextFiles.TranslationPairs(bytes).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));

    public bool TryResolve(string key, out string value) =>
        _map.TryGetValue(key, out value!) || _folded.TryGetValue(key, out value!);

    public bool Has(string key) => TryResolve(key, out _);

    public string Resolve(string text) =>
        !text.StartsWith('$') ? text : _map.TryGetValue(text, out var value) || _folded.TryGetValue(text, out value) ? value : SwfBindings.Clean(text);
}
