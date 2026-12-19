namespace OpenCommonwealth.Services.Ui.Terminals
{
using global::OpenCommonwealth.Services.Ui.Lockpick;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Workbench;
using global::OpenCommonwealth.Services.Dialogue;
using global::OpenCommonwealth.Services.Papyrus.LiveState;
using global::OpenCommonwealth.Services.Papyrus.Quest;

public sealed class PlayerTerminalConditions : ITerminalConditions
{
    private readonly IRecipeFacts _facts;
    private readonly Func<IQuestState?>? _quests;
    private readonly Func<int?>? _playerSex;

    public PlayerTerminalConditions(IRecipeFacts facts, Func<IQuestState?>? quests = null, Func<int?>? playerSex = null)
    {
        ArgumentNullException.ThrowIfNull(facts);
        _facts = facts;
        _quests = quests;
        _playerSex = playerSex;
    }

    public global::OpenCommonwealth.Services.Conditions.CtdaVerdict Evaluate(IReadOnlyList<RecordCondition> conditions) =>
        RecipeConditionGate.Verdict(conditions, _facts, RecipeConditionGate.RunOnTarget, World);

    private double? World(RecordCondition condition)
    {
        var row = condition.Row;
        var function = row.Function;
        if (function == RadicleConditionIds.Id("GetGlobalValue"))
            return condition.Param1 is { } global ? _facts.Global(global) : null;
        if (function == RadicleConditionIds.Id("GetIsSex"))
        {
            var onPlayer = row.RunOn == RecipeConditionGate.RunOnTarget
                || (row.RunOn == 2 && row.Reference == global::OpenCommonwealth.Services.Interaction.PlayerIdentity.PlayerRefId);
            return onPlayer && _playerSex?.Invoke() is { } sex ? (sex == row.Param1 ? 1 : 0) : null;
        }
        if (condition.Param1 is not { } quest || _quests?.Invoke() is not { } quests || !quests.IsKnown(quest)) return null;
        if (function == RadicleConditionIds.Id("GetStage")) return quests.StageOf(quest);
        if (function == RadicleConditionIds.Id("GetStageDone")) return quests.StageDone(quest, row.Param2) ? 1 : 0;
        if (function == RadicleConditionIds.Id("GetQuestRunning")) return quests.StateOf(quest) == QuestState.Running ? 1 : 0;
        return function == RadicleConditionIds.Id("GetVMQuestVariable") && row.Parameter2String is { Length: > 0 } variable
            ? quests.Variable(quest, variable)
            : null;
    }
}
}

namespace OpenCommonwealth.Services.Ui.Terminals
{
using global::OpenCommonwealth.Services.Ui.Lockpick;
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
    public const string PerkRefusedText = "Requires the Hacker perk. This terminal is locked and cannot be opened without it.";

    public string NoWords { get; init; } = NoWordsText;
    public string PerkRefused { get; init; } = PerkRefusedText;

    public double LockoutSeconds { get; init; } = 10;
    public float Intelligence { get; init; } = 5f;
    public float BaseGuesses { get; init; } = HackingRules.BaseGuesses;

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
    TerminalGmstSettings? Gmst() => null;
    int HackerRank(string terminalId) => 3;
    float Intelligence(string terminalId) => float.NaN;
    double Lockout(string terminalId, double seconds) => seconds;
}

public sealed record HackXpAward(string TerminalId, int HackLevel, int Xp);

public sealed record RecordTerminalHostDelegates(
    Func<int>? Seed = null,
    Func<string, bool>? IsValid = null,
    Func<string, ITagResolver?>? Tags = null,
    Func<string, double, double>? Guesses = null);

public sealed record RecordTerminalSourceConfig(
    RecordTerminalOptions? Options = null,
    ContainerLedger? Ledger = null,
    ITerminalConditions? Conditions = null);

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
        RecordTerminalHostDelegates? delegates = null,
        RecordTerminalSourceConfig? config = null,
        Func<int>? seed = null,
        Func<string, bool>? isValid = null,
        RecordTerminalOptions? options = null,
        ContainerLedger? ledger = null,
        ITerminalConditions? conditions = null,
        Func<string, ITagResolver?>? tags = null,
        Func<string, double, double>? guesses = null)
        : this(records, words, new DelegateHost(seconds ?? throw new ArgumentNullException(nameof(seconds)),
            delegates ?? new RecordTerminalHostDelegates(seed, isValid, tags, guesses)),
            new RecordTerminalSourceConfig(options, ledger, conditions))
    {
    }

    public RecordTerminalSource(ITerminalRecords records, IHackingWords words, IRecordTerminalHost host,
        RecordTerminalOptions? options = null, ContainerLedger? ledger = null, ITerminalConditions? conditions = null)
        : this(records, words, host, new RecordTerminalSourceConfig(options, ledger, conditions))
    {
    }

    public RecordTerminalSource(ITerminalRecords records, IHackingWords words, IRecordTerminalHost host, RecordTerminalSourceConfig? config)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(host);
        _records = records;
        _words = words;
        _host = host;
        _options = config?.Options ?? new RecordTerminalOptions();
        _ledger = config?.Ledger ?? new ContainerLedger();
        _conditions = config?.Conditions;
    }

    private sealed class DelegateHost : IRecordTerminalHost
    {
        private readonly Func<double> _seconds;
        private readonly RecordTerminalHostDelegates _delegates;

        public DelegateHost(Func<double> seconds, RecordTerminalHostDelegates? delegates = null)
        {
            ArgumentNullException.ThrowIfNull(seconds);
            _seconds = seconds;
            _delegates = delegates ?? new RecordTerminalHostDelegates();
        }

        public DelegateHost(Func<double> seconds, Func<int>? seed, Func<string, bool>? valid,
            Func<string, ITagResolver?>? tags, Func<string, double, double>? guesses)
            : this(seconds, new RecordTerminalHostDelegates(seed, valid, tags, guesses))
        {
        }

        public double Seconds() => _seconds();
        public int NextRecordSeed() => _delegates.Seed?.Invoke() ?? Random.Shared.Next();
        public bool IsValid(string id) => _delegates.IsValid?.Invoke(id) ?? true;
        public ITagResolver? Tags(string id) => _delegates.Tags?.Invoke(id);
        public double Guesses(string id, double value) => _delegates.Guesses?.Invoke(id, value) ?? value;
        public void RunEntry(TerminalEntryRun entry) { }
    }

    public event Action<TerminalEntryRun>? EntryRunRequested;

    public event Action<HackXpAward>? HackXpAwarded;

    public TerminalGmstSettings Gmst => _host.Gmst() ?? TerminalGmstSettings.Default;

    private sealed class HostHacker : OpenCommonwealth.Services.Ui.Lockpick.IPerkTierGate
    {
        private readonly IRecordTerminalHost _host;

        public HostHacker(IRecordTerminalHost host) => _host = host;

        public int LocksmithRank(string playerKey) => 3;

        public int HackerRank(string playerKey) => _host.HackerRank(playerKey);
    }

    public TerminalOpening Open(string terminalId)
    {
        if (OpenablePlacement(terminalId) is not { } placement)
            return Unavailable;
        if (AlreadyOpen(terminalId, placement) is { } open)
            return open;
        if (EarlyRefusal(terminalId, placement) is { } refused)
            return refused;
        return LockedOpening(terminalId, placement);
    }

    private static readonly TerminalOpening Unavailable = new(TerminalOpenStatus.Unavailable, Reason: TerminalOpening.DefaultFailure);

    private TerminalPlacement? OpenablePlacement(string terminalId)
    {
        if (_records.Placement(terminalId) is not { } placement || _records.Terminal(placement.BaseKey) is null)
            return null;
        return placement;
    }

    private TerminalOpening? AlreadyOpen(string terminalId, TerminalPlacement placement)
    {
        var unlocked = _ledger.IsUnlocked(terminalId) || placement.Lock == TerminalLockState.Unlocked && !_ledger.IsLocked(terminalId);
        if (!unlocked && !placement.HasKey)
            return null;
        if (placement.HasKey)
            _ledger.MarkUnlocked(terminalId);
        return new TerminalOpening(TerminalOpenStatus.Open, placement.BaseKey);
    }

    private TerminalOpening? EarlyRefusal(string terminalId, TerminalPlacement placement)
    {
        if (_ledger.LockedOutUntil(terminalId) is { } until && _host.Seconds() < until)
            return new TerminalOpening(TerminalOpenStatus.LockedOut, Reason: RecordTerminalOptions.LockedOutText);
        if (placement.Lock == TerminalLockState.Refused)
            return new TerminalOpening(TerminalOpenStatus.Unavailable, Reason: placement.RefusedReason);
        if (!DevicePerkGates.HackingGate(terminalId, placement.HackLevel, new HostHacker(_host)).Allowed)
            return new TerminalOpening(TerminalOpenStatus.Unavailable, Reason: PerkRefusedFor(placement.HackLevel));
        return null;
    }

    private string PerkRefusedFor(int hackLevel)
    {
        var required = Math.Clamp(hackLevel, 0, 3);
        return _options.PerkRefused == RecordTerminalOptions.PerkRefusedText
            ? $"Requires Hacker rank {required + 1}. This terminal is locked and cannot be opened without it."
            : _options.PerkRefused;
    }

    private TerminalOpening LockedOpening(string terminalId, TerminalPlacement placement)
    {
        int idBit = RecordKey.TryParse(terminalId, out _, out uint local) ? (int)(local & 1) : 0;
        int length = HackingRules.WordLength(placement.HackLevel, idBit);
        IReadOnlyList<string> pool = _words.OfLength(length);
        if (pool.Count < 2)
            return new TerminalOpening(TerminalOpenStatus.Unavailable, Reason: _options.NoWords);
        var board = BuildBoard(terminalId, placement, pool);
        return new TerminalOpening(TerminalOpenStatus.Locked, placement.BaseKey, Hack: new Recording(board, this, terminalId));
    }

    private HackingBoard BuildBoard(string terminalId, TerminalPlacement placement, IReadOnlyList<string> pool)
    {
        var gmst = _host.Gmst() ?? TerminalGmstSettings.Default;
        var tuning = _options.Tuning;
        double baseGuesses = tuning?.MaxAttempts is { } row ? row : _options.BaseGuesses;
        double adjusted = _host.Guesses(terminalId, baseGuesses);
        float guesses = double.IsFinite(adjusted) ? (float)Math.Clamp(adjusted, 1, 5) : (float)baseGuesses;
        var bounds = gmst.WordBounds();
        int minWords = tuning?.MinWords is { } tunedMin ? Math.Clamp(tunedMin, 1, HackingRules.MaxWords) : bounds.Min;
        int maxWords = tuning?.MaxWords is { } tunedMax ? Math.Clamp(tunedMax, 1, HackingRules.MaxWords) : bounds.Max;
        if (maxWords < minWords) maxWords = minWords;
        float hostIntel = _host.Intelligence(terminalId);
        float intelligence = float.IsFinite(hostIntel) ? hostIntel : _options.Intelligence;
        int wordCount = HackingRules.WordCount(intelligence, minWords, maxWords);
        int maxAttempts = HackingRules.Guesses(guesses);
        return new HackingBoard(pool, wordCount, maxAttempts, _host.NextRecordSeed());
    }

    private void RecordGuess(string terminalId, HackingBoard board, HackingGuess guess)
    {
        if (guess.Kind is HackingGuessKind.Correct or HackingGuessKind.LockedOut)
        {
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
        string header = TagExpander.Expand(Clean(term.HeaderText.Text ?? term.FullName.Text), tags);
        return new TerminalNode(nodeId, header, TagExpander.Expand(Clean(term.WelcomeText.Text), tags), body, entries);
    }

    public TerminalEntry? RanEntry(string terminalId, string nodeId, string entryId) =>
        _records.Terminal(nodeId) is { } term && int.TryParse(entryId, out int index) && index >= 0 && index < term.MenuItems.Count
            ? Entry(index, term.MenuItems[index], true, _host.Tags(terminalId))
            : null;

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
        {
            _ledger.MarkUnlocked(terminalId);
            var level = _records.Placement(terminalId)?.HackLevel ?? 0;
            var xp = Gmst.XpForLevel(level);
            if (xp > 0)
                HackXpAwarded?.Invoke(new HackXpAward(terminalId, level, xp));
        }
        else if (outcome == HackingOutcome.LockedOut)
        {
            double now = _host.Seconds();
            double fromGm = Gmst.LockoutSeconds > 0 ? Gmst.LockoutSeconds : 0;
            double lockout = _options.Tuning?.LockoutSeconds is { } tuned && double.IsFinite(tuned) && tuned > 0
                ? tuned
                : fromGm > 0 ? fromGm : _options.LockoutSeconds;
            lockout = _host.Lockout(terminalId, lockout);
            if (lockout > 0 && (_ledger.LockedOutUntil(terminalId) is not { } until || now >= until))
                _ledger.LockOut(terminalId, now + lockout);
        }
    }

    internal sealed class Recording : IHackingSession
    {
        private readonly HackingBoard _inner;
        private readonly RecordTerminalSource _source;
        private readonly string _terminalId;

        public Recording(HackingBoard inner, RecordTerminalSource source, string terminalId)
        {
            ArgumentNullException.ThrowIfNull(inner);
            ArgumentNullException.ThrowIfNull(source);
            ArgumentNullException.ThrowIfNull(terminalId);
            _inner = inner;
            _source = source;
            _terminalId = terminalId;
        }

        internal HackingBoard Inner => _inner;

        public HackingGeometry Geometry => _inner.Geometry;
        public int MaxAttempts => _inner.MaxAttempts;
        public int AttemptsRemaining => _inner.AttemptsRemaining;
        public bool StillValid => _inner.StillValid;
        public char CellAt(int index) => _inner.CellAt(index);
        public HackingHit? HitAt(int index) => _inner.HitAt(index);

        public HackingGuess Select(HackingHit hit)
        {
            HackingGuess guess = _inner.Select(hit);
            _source.RecordGuess(_terminalId, _inner, guess);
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
        string? response = Clean(item.ResponseText.Text) is { Length: > 0 } r ? TagExpander.Expand(r, tags) : null;
        string? unavailable = passes ? null : string.Empty;
        return item.Type switch
        {
            TerminalItemType.Submenu => new TerminalEntry(id, text, TerminalEntryKind.Submenu, response,
                item.Submenu is { } key ? RecordKey.Format(key) : null, Unavailable: unavailable),
            TerminalItemType.ReturnToTop => new TerminalEntry(id, text, TerminalEntryKind.ReturnToTop, response, Unavailable: unavailable),
            TerminalItemType.ForceRedraw => new TerminalEntry(id, text, TerminalEntryKind.Redraw, response, Unavailable: unavailable),
            TerminalItemType.DisplayText => new TerminalEntry(id, text, TerminalEntryKind.Text, response,
                PageText: TagExpander.Expand(Clean(item.DisplayText.Text), tags), Unavailable: unavailable),
            TerminalItemType.DisplayImage => new TerminalEntry(id, text, TerminalEntryKind.Image, response, Unavailable: unavailable),
            _ => new TerminalEntry(id, text, TerminalEntryKind.Unsupported, response, Unavailable: unavailable),
        };
    }

    private static string Clean(string? text) => text?.Replace("\r", string.Empty) ?? string.Empty;
}
}
