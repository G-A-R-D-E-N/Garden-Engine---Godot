using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Lists;

namespace OpenCommonwealth.Services.Ui.Character;

public enum NameProblem { None, Empty, TooLong, InvalidCharacter }

public readonly record struct NameCheck(string Name, NameProblem Problem, int MaxLength)
{
    public bool IsValid => Problem == NameProblem.None;

    private static readonly IReadOnlyDictionary<NameProblem, string> Messages = new Dictionary<NameProblem, string>
    {
        [NameProblem.Empty] = "Enter a name",
        [NameProblem.InvalidCharacter] = "Name has characters that are not allowed",
    };

    public string? Message => Problem == NameProblem.TooLong
        ? string.Create(CultureInfo.InvariantCulture, $"Name is too long (at most {MaxLength})")
        : Messages.GetValueOrDefault(Problem);
}

public interface ICharacterNameRules
{
    int MaxLength { get; }

    NameCheck Check(string? raw);
}

public sealed class CharacterNameRules : ICharacterNameRules
{
    public static readonly CharacterNameRules Special = new(26, true);

    public static readonly CharacterNameRules NewGame = new(64, false);

    private readonly bool _strip;

    public CharacterNameRules(int maxLength, bool stripUnsafe)
    {
        if (maxLength < 1) throw new ArgumentOutOfRangeException(nameof(maxLength));
        MaxLength = maxLength;
        _strip = stripUnsafe;
    }

    public int MaxLength { get; }

    public NameCheck Check(string? raw)
    {
        var text = raw ?? string.Empty;
        if (_strip) text = new string(text.Where(c => c != '<' && c != '>' && !char.IsControl(c)).ToArray());
        text = text.Trim();
        if (text.Length == 0) return new NameCheck(text, NameProblem.Empty, MaxLength);
        if (!_strip && text.Any(char.IsControl)) return new NameCheck(text, NameProblem.InvalidCharacter, MaxLength);
        return new NameCheck(text, text.Length > MaxLength ? NameProblem.TooLong : NameProblem.None, MaxLength);
    }
}

public sealed class CharacterNameModel
{
    private readonly ICharacterNameRules _rules;
    private TextPromptModel? _editor;

    public CharacterNameModel(string? initial, ICharacterNameRules? rules = null)
    {
        _rules = rules ?? CharacterNameRules.Special;
        Name = _rules.Check(initial).Name;
    }

    public event Action? Changed;

    public string Name { get; private set; }

    public bool IsEditing => _editor is not null;

    public string EditText => _editor?.Value ?? string.Empty;

    public TextPromptModel? Editor => _editor;

    public NameCheck CurrentCheck => _rules.Check(IsEditing ? EditText : Name);

    public bool BeginEdit()
    {
        if (IsEditing) return false;
        _editor = new TextPromptModel(Name, new TextPromptOptions
        {
            MaxLength = _rules.MaxLength,
            Trim = TrimMode.None,
            AllowEmpty = true,
            SelectAllInitially = true,
        });
        _editor.Changed += OnEditorChanged;
        Changed?.Invoke();
        return true;
    }

    public bool EndEdit()
    {
        if (_editor is null) return false;
        _editor.Changed -= OnEditorChanged;
        Name = _rules.Check(_editor.Value).Name;
        _editor = null;
        Changed?.Invoke();
        return true;
    }

    public bool CancelEdit()
    {
        if (_editor is null) return false;
        _editor.Changed -= OnEditorChanged;
        _editor = null;
        Changed?.Invoke();
        return true;
    }

    private void OnEditorChanged() => Changed?.Invoke();
}

public sealed record DerivedStat(string Id, string Label, Func<IReadOnlyDictionary<string, double>, double> Formula,
                                 bool HigherIsBetter = true);

public enum SheetChange { None, Better, Worse }

public sealed record SheetRow(string Id, string Label, double Current, double After, double Delta, SheetChange Change)
{
    public bool Changed => Change != SheetChange.None;
}

public sealed class CharacterSheetModel
{
    private const double Epsilon = 1e-9;

    private readonly DerivedStat[] _derived;
    private readonly Dictionary<string, double> _base;
    private Dictionary<string, double> _pending = new();

    public CharacterSheetModel(IReadOnlyList<DerivedStat> derived, IReadOnlyDictionary<string, double> baseInputs)
    {
        _derived = derived.ToArray();
        if (_derived.Select(d => d.Id).Distinct().Count() != _derived.Length)
            throw new ArgumentException("Derived stat ids must be unique.", nameof(derived));
        _base = new Dictionary<string, double>(baseInputs);
    }

    public event Action? Changed;

    public IReadOnlyList<SheetRow> Rows
    {
        get
        {
            var after = Merge();
            var view = new CompareView<IReadOnlyDictionary<string, double>>(
                _base, after, _derived.Select(d => new CompareStat<IReadOnlyDictionary<string, double>>(d.Id, d.Formula, d.HigherIsBetter)).ToArray());
            return view.Rows.Select((row, i) => ToRow(_derived[i], row)).ToArray();
        }
    }

    public void SetPending(IReadOnlyDictionary<string, double> overrides)
    {
        _pending = new Dictionary<string, double>(overrides);
        Changed?.Invoke();
    }

    public void SetPending(IReadOnlyDictionary<string, int> overrides) =>
        SetPending(overrides.ToDictionary(p => p.Key, p => (double)p.Value));

    private Dictionary<string, double> Merge()
    {
        var merged = new Dictionary<string, double>(_base);
        foreach (var (key, value) in _pending) merged[key] = value;
        return merged;
    }

    private static SheetRow ToRow(DerivedStat stat, StatComparison row)
    {
        var change = Math.Abs(row.Delta) <= Epsilon ? SheetChange.None : row.RightIsBetter ? SheetChange.Better : SheetChange.Worse;
        return new SheetRow(stat.Id, stat.Label, row.Left, row.Right, row.Delta, change);
    }
}
