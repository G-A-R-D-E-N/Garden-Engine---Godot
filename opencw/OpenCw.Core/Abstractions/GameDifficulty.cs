namespace OpenCommonwealth.Core;

public enum GameDifficultyLevel
{
    VeryEasy,
    Easy,
    Normal,
    Hard,
    VeryHard,
    Survival,
}

public static class GameDifficulty
{
    public const int Normal = 2;

    public const int ScriptSurvival = 6;

    public const string SurvivalIndexSetting = "iDifficultySurvivalIndex";

    public const string DifficultyIndexGlobal = "CurrentDifficulty";

    private static IReadOnlyList<string> _choices = Array.Empty<string>();
    private static string _defaultChoice = "";
    private static int _defaultIndex;
    private static int _survivalIndex = -1;
    private static int _current;
    private static bool _hasExplicitCurrent;
    private static bool _survivalOptedOut;
    private static Func<int?>? _survivalIndexSource;
    private static Func<int?>? _currentIndexSource;

    public static IReadOnlyList<string> Choices => _choices;

    public static int Current => _hasExplicitCurrent ? _current : (_currentIndexSource?.Invoke() ?? _current);

    public static event Action<int>? Changed;

    public static bool IsSurvival => IsSurvivalIndex(Current);

    public static bool SurvivalOptedOut => _survivalOptedOut;

    public static bool IsSurvivalAvailable => !_survivalOptedOut;

    public static void SetSurvivalOptedOut(bool optedOut)
    {
        _survivalOptedOut = optedOut;
        if (optedOut && IsSurvival)
            SetIndex(IsSurvivalIndex(_defaultIndex) ? (IsSurvivalIndex(0) ? 1 : 0) : _defaultIndex);
    }

    public static int ScriptValue => IsSurvival ? ScriptSurvival : Current;

    public static int MaxIndex => _choices.Count - 1;

    public static int SurvivalIndex => _survivalIndexSource?.Invoke() ?? _survivalIndex;

    public static int DefaultIndex => _defaultIndex;

    public static GameDifficultyLevel Level => LevelOfChoice(ChoiceAt(Current));

    public static string LevelChoice => ChoiceAt(Current) ?? "normal";

    public static bool IsSurvivalLevel(GameDifficultyLevel level) => level is GameDifficultyLevel.Survival;

    public static bool IsSurvivalChoice(string? choice) => string.Equals(choice, "survival", StringComparison.Ordinal);

    public static bool IsSurvivalIndex(int index) => SurvivalIndex >= 0 && index == SurvivalIndex;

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
        _current = preserved >= 0 ? preserved : _defaultIndex;
    }

    public static void SetSurvivalIndexSource(Func<int?>? source) => _survivalIndexSource = source;

    public static void SetCurrentIndexSource(Func<int?>? source) => _currentIndexSource = source;

    public static int FromChoice(string? choice)
    {
        var index = IndexOf(choice);
        return index >= 0 ? index : _defaultIndex;
    }

    public static GameDifficultyLevel FromChoiceLevel(string? choice) => LevelOfChoice(choice);

    public static void Set(string? choice) => SetIndex(FromChoice(choice));

    public static void SetLevel(GameDifficultyLevel level) => SetIndex(FromChoice(ChoiceOfLevel(level)));

    public static void SetIndex(int difficulty)
    {
        if (_choices.Count == 0 || difficulty < 0 || difficulty > MaxIndex) difficulty = _defaultIndex;
        if (_survivalOptedOut && IsSurvivalIndex(difficulty)) return;
        var changed = _current != difficulty || !_hasExplicitCurrent;
        _current = difficulty;
        _hasExplicitCurrent = true;
        if (changed) Changed?.Invoke(_current);
    }

    private static GameDifficultyLevel LevelOfChoice(string? choice) => choice switch
    {
        "very_easy" => GameDifficultyLevel.VeryEasy,
        "easy" => GameDifficultyLevel.Easy,
        "hard" => GameDifficultyLevel.Hard,
        "very_hard" => GameDifficultyLevel.VeryHard,
        "survival" => GameDifficultyLevel.Survival,
        _ => GameDifficultyLevel.Normal,
    };

    private static string ChoiceOfLevel(GameDifficultyLevel level) => level switch
    {
        GameDifficultyLevel.VeryEasy => "very_easy",
        GameDifficultyLevel.Easy => "easy",
        GameDifficultyLevel.Hard => "hard",
        GameDifficultyLevel.VeryHard => "very_hard",
        GameDifficultyLevel.Survival => "survival",
        _ => "normal",
    };

    private static int IndexOf(string? choice)
    {
        if (string.IsNullOrEmpty(choice)) return -1;
        for (var i = 0; i < _choices.Count; i++)
            if (string.Equals(_choices[i], choice, StringComparison.Ordinal)) return i;
        return -1;
    }
}
