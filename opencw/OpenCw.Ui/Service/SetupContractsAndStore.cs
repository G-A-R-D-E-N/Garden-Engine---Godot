using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Service;

public sealed record SetupStepInfo(string Id, string Title, string Description, bool Editable = false, bool Runs = false, int MaxLength = SetupStepInfo.DefaultMaxLength)
{
    public const int DefaultMaxLength = 260;
}

public readonly record struct SetupValidation(bool Ok, string Message);

public enum SetupItemState
{
    Written,
    Skipped,
    Error,
}

public sealed record SetupItemResult(string Item, SetupItemState State, string Message = "");

public sealed record SetupProgress(string Phase, int PhaseIndex, int PhaseCount, int Done, int Total, string Item)
{
    public double Fraction
    {
        get
        {
            if (PhaseCount <= 0) return 0;
            var inPhase = Total <= 0 ? 0 : Math.Clamp((double)Done / Total, 0, 1);
            return Math.Clamp((PhaseIndex + inPhase) / PhaseCount, 0, 1);
        }
    }
}

public interface ISetupRun
{
    SetupProgress Progress { get; }

    bool Finished { get; }

    bool Cancelled { get; }

    IReadOnlyList<SetupItemResult> Results { get; }

    bool Advance();

    void Cancel();
}

public interface ISetupSteps
{
    IReadOnlyList<SetupStepInfo> Steps { get; }

    bool IsComplete { get; }

    string Detect(string stepId);

    SetupValidation Validate(string stepId, string value);

    ISetupRun? Start(string stepId, string value);

    ServiceResult MarkComplete();
}

public enum SetupStepState
{
    Pending,
    Invalid,
    Running,
    Cancelled,
    Done,
}

public sealed class SetupStepRow
{
    public SetupStepRow(SetupStepInfo info, string value)
    {
        Info = info;
        Value = value;
    }

    public SetupStepInfo Info { get; }

    public string Value { get; set; }

    public SetupStepState State { get; set; }

    public string Message { get; set; } = string.Empty;
}

public sealed class InMemorySetupSteps : ISetupSteps
{
    public const string ArchiveStep = "archive";
    public const string OutputStep = "output";
    public const string RunStep = "run";

    private static readonly string[] Phases = ["Extracting movies", "Converting art"];

    private readonly SetupStepInfo[] _steps =
    [
        new(ArchiveStep, "Game interface archive", "The archive that holds the original menu files. Edit the path if it was not found.", Editable: true),
        new(OutputStep, "Output folder", "Where converted menu data is written under your user data.", Editable: true),
        new(RunStep, "Extract and convert", "Reads the archive and writes converted menu data. Can be cancelled and resumed.", Runs: true),
    ];

    public InMemorySetupSteps(IEnumerable<string> items)
    {
        Items = items.ToList();
    }

    public List<string> Items { get; }

    public HashSet<string> FailItems { get; } = new();

    public string ArchiveDetected { get; set; } = "Interface.ba2";

    public string OutputDetected { get; set; } = "Converted";

    public ServiceResult CompleteResult { get; set; } = ServiceResult.Success();

    public int CompleteCalls { get; private set; }

    public int StartCalls { get; private set; }

    public IReadOnlyList<SetupStepInfo> Steps => _steps;

    public bool IsComplete { get; private set; }

    private static readonly Dictionary<string, Func<InMemorySetupSteps, string>> Detectors = new()
    {
        [ArchiveStep] = static model => model.ArchiveDetected,
        [OutputStep] = static model => model.OutputDetected,
    };

    private static readonly Dictionary<string, Func<string, SetupValidation>> Validators = new()
    {
        [ArchiveStep] = static value => value.EndsWith(".ba2", StringComparison.OrdinalIgnoreCase)
            ? new SetupValidation(true, "Archive found.")
            : new SetupValidation(false, "The archive path must end in .ba2."),
        [OutputStep] = static value => value.Trim().Length > 0
            ? new SetupValidation(true, "Output folder is usable.")
            : new SetupValidation(false, "Enter an output folder."),
    };

    public string Detect(string stepId) =>
        stepId is not null && Detectors.TryGetValue(stepId, out var detect) ? detect(this) : string.Empty;

    public SetupValidation Validate(string stepId, string value) =>
        stepId is not null && Validators.TryGetValue(stepId, out var validate) ? validate(value) : new SetupValidation(true, string.Empty);

    public ISetupRun? Start(string stepId, string value)
    {
        if (stepId != RunStep) return null;
        StartCalls++;
        return new Run(Items.ToList(), FailItems);
    }

    public ServiceResult MarkComplete()
    {
        CompleteCalls++;
        if (CompleteResult.Ok) IsComplete = true;
        return CompleteResult;
    }

    private sealed class Run : ISetupRun
    {
        private readonly List<string> _items;
        private readonly HashSet<string> _fail;
        private readonly List<SetupItemResult> _results = new();
        private int _position;

        public Run(List<string> items, HashSet<string> fail)
        {
            _items = items;
            _fail = fail;
            Progress = new SetupProgress(Phases[0], 0, Phases.Length, 0, items.Count, string.Empty);
            Finished = items.Count == 0;
        }

        public SetupProgress Progress { get; private set; }

        public bool Finished { get; private set; }

        public bool Cancelled { get; private set; }

        public IReadOnlyList<SetupItemResult> Results => _results;

        public bool Advance()
        {
            if (Finished) return false;
            if (Cancelled)
            {
                Finished = true;
                return false;
            }
            var item = _items[_position % _items.Count];
            _results.Add(_fail.Contains(item)
                ? new SetupItemResult(item, SetupItemState.Error, "Could not read this item.")
                : new SetupItemResult(item, SetupItemState.Written));
            _position++;
            var nextPhase = Math.Min(_position / _items.Count, Phases.Length - 1);
            var done = _position >= _items.Count * Phases.Length ? _items.Count : _position % _items.Count;
            Progress = new SetupProgress(Phases[nextPhase], nextPhase, Phases.Length, done, _items.Count, item);
            if (_position >= _items.Count * Phases.Length) Finished = true;
            return !Finished;
        }

        public void Cancel()
        {
            if (!Finished) Cancelled = true;
        }
    }
}
