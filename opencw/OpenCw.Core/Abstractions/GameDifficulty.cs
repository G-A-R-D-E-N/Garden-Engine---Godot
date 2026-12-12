namespace OpenCommonwealth.Core;

public static class GameDifficulty
{
    private static IReadOnlyList<string> _choices = Array.Empty<string>();
    private static string _defaultChoice = "";
    private static int _defaultIndex;
    private static int _survivalIndex = -1;

    public static IReadOnlyList<string> Choices => _choices;

    public static int Current { get; private set; }

    public static event Action<int>? Changed;

    public static bool IsSurvival => _survivalIndex >= 0 && Current == _survivalIndex;

    public static int MaxIndex => _choices.Count - 1;

    public static int SurvivalIndex => _survivalIndex;

    public static int DefaultIndex => _defaultIndex;

    public static string? ChoiceAt(int index) => index >= 0 && index < _choices.Count ? _choices[index] : null;

    public static void Configure(IReadOnlyList<string>? choices, string? defaultChoice, int? survivalIndex = null)
    {
        if (choices is null || choices.Count == 0) return;
        var previousChoice = ChoiceAt(Current);
        _choices = choices;
        _defaultChoice = defaultChoice ?? "";
        _defaultIndex = IndexOf(_defaultChoice);
        if (_defaultIndex < 0) _defaultIndex = 0;
        _survivalIndex = survivalIndex is { } index
            ? (index >= 0 && index < _choices.Count ? index : -1)
            : IndexOf("survival");
        var preserved = IndexOf(previousChoice);
        Current = preserved >= 0 ? preserved : _defaultIndex;
    }

    public static int FromChoice(string? choice)
    {
        var index = IndexOf(choice);
        return index >= 0 ? index : _defaultIndex;
    }

    public static void Set(string? choice) => SetIndex(FromChoice(choice));

    public static void SetIndex(int difficulty)
    {
        if (_choices.Count == 0 || difficulty < 0 || difficulty > MaxIndex) difficulty = _defaultIndex;
        if (Current == difficulty) return;
        Current = difficulty;
        Changed?.Invoke(Current);
    }

    private static int IndexOf(string? choice)
    {
        if (string.IsNullOrEmpty(choice)) return -1;
        for (var i = 0; i < _choices.Count; i++)
            if (string.Equals(_choices[i], choice, StringComparison.Ordinal)) return i;
        return -1;
    }
}
