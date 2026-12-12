namespace OpenCommonwealth.Services.Ui.Terminals
{
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Workbench;
public sealed class PlayerTerminalConditions(IRecipeFacts facts) : ITerminalConditions
{
    public global::OpenCommonwealth.Services.Conditions.CtdaVerdict Evaluate(IReadOnlyList<RecordCondition> conditions) =>
        RecipeConditionGate.Verdict(conditions, facts, RecipeConditionGate.RunOnTarget);
}
}

namespace OpenCommonwealth.Services.Ui.Terminals
{
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.TextTags;
using global::OpenCommonwealth.Services.Ui.Trade;
using TerminalItemType = global::Radicle.Interop.Native.TerminalItemType;
using TerminalRecord = global::Radicle.Interop.TerminalRecord;
using RecipeCondition = global::Radicle.Interop.RecipeCondition;

public interface ITerminalRecords
{
    TerminalRecord? Terminal(string baseKey);

    TerminalPlacement? Placement(string refKey);
}

public interface ITerminalConditions
{
    global::OpenCommonwealth.Services.Conditions.CtdaVerdict Evaluate(IReadOnlyList<RecordCondition> conditions);
}

public sealed record TerminalEntryRun(string RefKey, string TerminalKey, ushort? ItemId);

public sealed record RecordTerminalOptions
{
    public const string LockedOutText = "This terminal has locked you out";
    public const string NoWordsText = "No hacking words are available for this terminal.";
    public const string MissingDictionaryText = "Hacking is unavailable: Interface/FalloutDict.txt was not found in the game data.";

    public string NoWords { get; init; } = NoWordsText;

    public double LockoutSeconds { get; init; } = 10;
    public float Intelligence { get; init; } = 5f;
    public float BaseGuesses { get; init; } = HackingRules.BaseGuesses;

    // Invariant: null keeps the existing word-count/attempt rules; a GMST tuning from the record reader replaces only the bounds it actually carries.
    public HackingTuning? Tuning { get; init; }
}

public interface IRecordTerminalHost
{
    double Seconds();
    int NextRecordSeed();
    bool IsValid(string terminalId);
    ITagResolver? Tags(string terminalId);
    double Guesses(string terminalId, double baseGuesses);
    void RunEntry(TerminalEntryRun entry);
}

public sealed class RecordTerminalSource : ITerminalSource
{
    private readonly ITerminalRecords _records;
    private readonly IHackingWords _words;
    private readonly IRecordTerminalHost _host;
    private readonly RecordTerminalOptions _options;
    private readonly ContainerLedger _ledger;
    private readonly ITerminalConditions? _conditions;
    private readonly HashSet<string> _recordedAtGuess = new(StringComparer.Ordinal);

    public RecordTerminalSource(
        ITerminalRecords records,
        IHackingWords words,
        Func<double> seconds,
        Func<int>? seed = null,
        Func<string, bool>? isValid = null,
        RecordTerminalOptions? options = null,
        ContainerLedger? ledger = null,
        ITerminalConditions? conditions = null,
        Func<string, ITagResolver?>? tags = null,
        Func<string, double, double>? guesses = null)
        : this(records, words, new DelegateHost(seconds ?? throw new ArgumentNullException(nameof(seconds)), seed, isValid, tags, guesses), options, ledger, conditions)
    {
    }

    public RecordTerminalSource(ITerminalRecords records, IHackingWords words, IRecordTerminalHost host,
        RecordTerminalOptions? options = null, ContainerLedger? ledger = null, ITerminalConditions? conditions = null)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(host);
        _records = records;
        _words = words;
        _host = host;
        _options = options ?? new RecordTerminalOptions();
        _ledger = ledger ?? new ContainerLedger();
        _conditions = conditions;
    }

    private sealed class DelegateHost(Func<double> seconds, Func<int>? seed, Func<string, bool>? valid,
        Func<string, ITagResolver?>? tags, Func<string, double, double>? guesses) : IRecordTerminalHost
    {
        public double Seconds() => seconds();
        public int NextRecordSeed() => seed?.Invoke() ?? Random.Shared.Next();
        public bool IsValid(string id) => valid?.Invoke(id) ?? true;
        public ITagResolver? Tags(string id) => tags?.Invoke(id);
        public double Guesses(string id, double value) => guesses?.Invoke(id, value) ?? value;
        public void RunEntry(TerminalEntryRun entry) { }
    }

    public event Action<TerminalEntryRun>? EntryRunRequested;

    public TerminalOpening Open(string terminalId)
    {
        if (_records.Placement(terminalId) is not { } placement || _records.Terminal(placement.BaseKey) is null)
            return new TerminalOpening(TerminalOpenStatus.Unavailable, Reason: TerminalOpening.DefaultFailure);
        if (_ledger.IsUnlocked(terminalId) || (placement.Lock == TerminalLockState.Unlocked && !_ledger.IsLocked(terminalId)))
            return new TerminalOpening(TerminalOpenStatus.Open, placement.BaseKey);
        if (placement.HasKey)
        {
            _ledger.MarkUnlocked(terminalId);
            return new TerminalOpening(TerminalOpenStatus.Open, placement.BaseKey);
        }
        if (_ledger.LockedOutUntil(terminalId) is { } until && _host.Seconds() < until)
            return new TerminalOpening(TerminalOpenStatus.LockedOut, Reason: RecordTerminalOptions.LockedOutText);
        if (placement.Lock == TerminalLockState.Refused)
            return new TerminalOpening(TerminalOpenStatus.Unavailable, Reason: placement.RefusedReason);
        int idBit = RecordKey.TryParse(terminalId, out _, out uint local) ? (int)(local & 1) : 0;
        int length = HackingRules.WordLength(placement.HackLevel, idBit);
        IReadOnlyList<string> pool = _words.OfLength(length);
        if (pool.Count < 2)
            return new TerminalOpening(TerminalOpenStatus.Unavailable, Reason: _options.NoWords);
        var tuning = _options.Tuning;
        // Invariant: a present iHackingMaxAttempts GMST row is the base attempts value fed through the perk adjustment, so a modded row wins both ways (raises and lowers); absent, the existing BaseGuesses stands.
        double baseGuesses = tuning?.MaxAttempts is { } row ? row : _options.BaseGuesses;
        double adjusted = _host.Guesses(terminalId, baseGuesses);
        float guesses = double.IsFinite(adjusted) ? (float)Math.Clamp(adjusted, 1, 5) : (float)baseGuesses;
        int wordCount = tuning is null
            ? HackingRules.WordCount(_options.Intelligence)
            : HackingRules.WordCount(_options.Intelligence, tuning.MinWordsOrDefault, tuning.MaxWordsOrDefault);
        int maxAttempts = HackingRules.Guesses(guesses);
        var board = new HackingBoard(pool, wordCount, maxAttempts, _host.NextRecordSeed(), _ledger.AttemptsRemaining(terminalId), _ledger.HackRestoreUsed(terminalId));
        return new TerminalOpening(TerminalOpenStatus.Locked, placement.BaseKey, Hack: new Recording(board, this, terminalId));
    }

    private void RecordGuess(string terminalId, HackingBoard board, HackingGuess guess)
    {
        if (guess.Kind is HackingGuessKind.Wrong or HackingGuessKind.AttemptsRestored)
            _ledger.SetAttemptsRemaining(terminalId, board.AttemptsRemaining);
        if (guess.Kind == HackingGuessKind.AttemptsRestored)
            _ledger.SetHackRestoreUsed(terminalId, true);
        if (guess.Kind is HackingGuessKind.Correct or HackingGuessKind.LockedOut)
        {
            _ledger.SetAttemptsRemaining(terminalId, null);
            _ledger.SetHackRestoreUsed(terminalId, false);
            _recordedAtGuess.Add(terminalId);
            Record(terminalId, guess.Kind == HackingGuessKind.Correct ? HackingOutcome.Accepted : HackingOutcome.LockedOut);
        }
    }

    public TerminalNode? Node(string terminalId, string nodeId)
    {
        if (_records.Terminal(nodeId) is not { } term)
            return null;
        var tags = _host.Tags(terminalId);
        string body = term.BodyTexts.FirstOrDefault(b => Verdict(b.ConditionCount, b.Conditions) == global::OpenCommonwealth.Services.Conditions.CtdaVerdict.True)?.Text.Text is { } text ? TagExpander.Expand(Clean(text), tags) : string.Empty;
        var entries = new List<TerminalEntry>(term.MenuItems.Count);
        for (int i = 0; i < term.MenuItems.Count; i++)
        {
            var verdict = Verdict(term.MenuItems[i].ConditionCount, term.MenuItems[i].Conditions);
            if (verdict != global::OpenCommonwealth.Services.Conditions.CtdaVerdict.False)
                entries.Add(Entry(i, term.MenuItems[i], verdict == global::OpenCommonwealth.Services.Conditions.CtdaVerdict.True, tags));
        }
        string header = Clean(term.HeaderText.Text ?? term.FullName.Text);
        return new TerminalNode(nodeId, header, Clean(term.WelcomeText.Text), body, entries);
    }

    public bool IsValid(string terminalId) => _host.IsValid(terminalId);

    public void EntryRun(string terminalId, string nodeId, string entryId)
    {
        ushort? item = _records.Terminal(nodeId) is { } term && int.TryParse(entryId, out int index) && index >= 0 && index < term.MenuItems.Count
            ? term.MenuItems[index].ItemId
            : null;
        var run = new TerminalEntryRun(terminalId, nodeId, item);
        _host.RunEntry(run);
        EntryRunRequested?.Invoke(run);
    }

    public void HackFinished(string terminalId, HackingOutcome outcome)
    {
        if (!_recordedAtGuess.Remove(terminalId))
            Record(terminalId, outcome);
    }

    private void Record(string terminalId, HackingOutcome outcome)
    {
        if (outcome == HackingOutcome.Accepted)
            _ledger.MarkUnlocked(terminalId);
        else if (outcome == HackingOutcome.LockedOut)
        {
            double now = _host.Seconds();
            double lockout = _options.Tuning?.LockoutSecondsOrDefault(_options.LockoutSeconds) ?? _options.LockoutSeconds;
            if (_ledger.LockedOutUntil(terminalId) is not { } until || now >= until)
                _ledger.LockOut(terminalId, now + lockout);
        }
    }

    internal sealed class Recording(HackingBoard inner, RecordTerminalSource source, string terminalId) : IHackingSession
    {
        internal HackingBoard Inner => inner;

        public HackingGeometry Geometry => inner.Geometry;
        public int MaxAttempts => inner.MaxAttempts;
        public int AttemptsRemaining => inner.AttemptsRemaining;
        public bool StillValid => inner.StillValid;
        public char CellAt(int index) => inner.CellAt(index);
        public HackingHit? HitAt(int index) => inner.HitAt(index);

        public HackingGuess Select(HackingHit hit)
        {
            HackingGuess guess = inner.Select(hit);
            source.RecordGuess(terminalId, inner, guess);
            return guess;
        }
    }

    private global::OpenCommonwealth.Services.Conditions.CtdaVerdict Verdict(int count, IReadOnlyList<RecipeCondition>? rows) =>
        count == 0 ? global::OpenCommonwealth.Services.Conditions.CtdaVerdict.True
        : _conditions is null || rows is null || rows.Count != count ? global::OpenCommonwealth.Services.Conditions.CtdaVerdict.Unevaluable
        : _conditions.Evaluate(rows.Select(RecordCondition.From).ToArray());

    private static TerminalEntry Entry(int index, Radicle.Interop.TerminalMenuEntry item, bool passes, ITagResolver? tags)
    {
        string id = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string text = TagExpander.Expand(Clean(item.ItemText.Text), tags);
        string? response = Clean(item.ResponseText.Text) is { Length: > 0 } r ? r : null;
        string? unavailable = passes ? null : string.Empty;
        return item.Type switch
        {
            TerminalItemType.Submenu => new TerminalEntry(id, text, TerminalEntryKind.Submenu, response,
                item.Submenu is { } key ? RecordKey.Format(key) : null, Unavailable: unavailable),
            TerminalItemType.ReturnToTop => new TerminalEntry(id, text, TerminalEntryKind.ReturnToTop, response, Unavailable: unavailable),
            TerminalItemType.ForceRedraw => new TerminalEntry(id, text, TerminalEntryKind.Redraw, response, Unavailable: unavailable),
            TerminalItemType.DisplayText => new TerminalEntry(id, text, TerminalEntryKind.Text, response,
                PageText: Clean(item.DisplayText.Text), Unavailable: unavailable),
            TerminalItemType.DisplayImage => new TerminalEntry(id, text, TerminalEntryKind.Image, response, Unavailable: unavailable),
            _ => new TerminalEntry(id, text, TerminalEntryKind.Unsupported, response, Unavailable: unavailable),
        };
    }

    private static string Clean(string? text) => text?.Replace("\r", string.Empty) ?? string.Empty;
}
}
