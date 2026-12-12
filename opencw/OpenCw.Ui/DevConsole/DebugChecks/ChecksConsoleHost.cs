using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OpenCommonwealth.Core;
using OpenCommonwealth.Generated;

namespace OpenCommonwealth.Services.Ui.DevConsole.DebugChecks;

public sealed class ChecksConsoleHost : IConsoleHost
{
    public const string Command = "checks";
    public const string Usage = "Usage: checks | checks run <box> [tier] [test] | checks all | checks changed [base] | checks results | checks cancel | checks panel";
    public const string PanelUnavailable = "The checks panel cannot be opened from here.";

    private readonly IConsoleHost _inner;
    private readonly RdfClient _client;
    private readonly Action<ConsoleSeverity, string> _emit;
    private readonly Func<bool>? _openPanel;

    public ChecksConsoleHost(IConsoleHost inner, RdfClient client, Action<ConsoleSeverity, string> emit, Func<bool>? openPanel = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(emit);
        _inner = inner;
        _client = client;
        _emit = emit;
        _openPanel = openPanel;
    }

    public ConsoleResult Execute(string line, ConsoleTarget? target)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !parts[0].Equals(Command, StringComparison.OrdinalIgnoreCase))
            return _inner.Execute(line, target);
        var verb = parts.Length > 1 ? parts[1] : string.Empty;
        if (!TryArguments(verb, parts, out var arguments))
            return ConsoleResult.Error(Usage);
        var context = new ConsoleCommandContext(this);
        var name = verb.Length == 0 ? Command : Command + "." + verb;
        if (!OpenCwUiGeneratedRegistry.TryDispatchConsoleCommand(name, context, null, arguments, out _))
            return ConsoleResult.Error(Usage);
        return context.Result as ConsoleResult ?? ConsoleResult.Error(Usage);
    }

    private static bool TryArguments(string verb, string[] parts, out EngineValue[] arguments)
    {
        switch (verb.ToLowerInvariant())
        {
            case "":
                arguments = Array.Empty<EngineValue>();
                return parts.Length == 1;
            case "run":
                if (parts.Length < 3)
                {
                    arguments = Array.Empty<EngineValue>();
                    return false;
                }
                arguments =
                [
                    EngineValue.FromString(parts[2]),
                    parts.Length > 3 ? EngineValue.FromString(parts[3]) : EngineValue.None,
                    parts.Length > 4 ? EngineValue.FromString(string.Join(' ', parts[4..])) : EngineValue.None,
                ];
                return true;
            case "changed":
                if (parts.Length > 3)
                {
                    arguments = Array.Empty<EngineValue>();
                    return false;
                }
                arguments = parts.Length > 2 ? [EngineValue.FromString(parts[2])] : Array.Empty<EngineValue>();
                return true;
            case "all":
            case "results":
            case "cancel":
            case "panel":
                arguments = Array.Empty<EngineValue>();
                return parts.Length == 2;
            default:
                arguments = Array.Empty<EngineValue>();
                return false;
        }
    }

    public static class Commands
    {
        [ConsoleCommand(Command)]
        public static void List(ConsoleCommandContext context)
        {
            var host = (ChecksConsoleHost)context.Host!;
            context.Result = host.Start("Listing checks...", host.ListChecks);
        }

        [ConsoleCommand(Command + ".run")]
        public static void Run(ConsoleCommandContext context, string box, string? tier = null, string? test = null)
        {
            var host = (ChecksConsoleHost)context.Host!;
            context.Result = host.Start("Running " + box + "...", () => host.RunBox(box, tier, test));
        }

        [ConsoleCommand(Command + ".all")]
        public static void All(ConsoleCommandContext context)
        {
            var host = (ChecksConsoleHost)context.Host!;
            context.Result = host.Start("Running all checks...", () => host.RunScope(host._client.RunAllAsync(host.OnEvent)));
        }

        [ConsoleCommand(Command + ".changed")]
        public static void Changed(ConsoleCommandContext context, string? baseRef = null)
        {
            var host = (ChecksConsoleHost)context.Host!;
            if (baseRef is not null && !RdfClient.IsSafeRef(baseRef))
            {
                context.Result = ConsoleResult.Error("Not a valid base ref: " + baseRef);
                return;
            }
            context.Result = host.Start("Running changed checks...", () => host.RunScope(host._client.RunChangedAsync(baseRef, host.OnEvent)));
        }

        [ConsoleCommand(Command + ".results")]
        public static void Results(ConsoleCommandContext context)
        {
            var host = (ChecksConsoleHost)context.Host!;
            context.Result = host.Start("Reading results...", host.ShowResults);
        }

        [ConsoleCommand(Command + ".cancel")]
        public static void Cancel(ConsoleCommandContext context) =>
            context.Result = ((ChecksConsoleHost)context.Host!).CancelCommand();

        [ConsoleCommand(Command + ".panel")]
        public static void Panel(ConsoleCommandContext context) =>
            context.Result = ((ChecksConsoleHost)context.Host!).PanelCommand();
    }

    private ConsoleResult CancelCommand()
    {
        if (!_client.IsBusy) return ConsoleResult.Info("Nothing is running.");
        _client.Cancel();
        return ConsoleResult.Info("Cancel requested.");
    }

    private ConsoleResult PanelCommand() => _openPanel is not null && _openPanel()
        ? ConsoleResult.Info("Opened the checks panel.") : ConsoleResult.Error(PanelUnavailable);

    public IReadOnlyList<string> Complete(string prefix)
    {
        var matches = _inner.Complete(prefix).ToList();
        if (Command.StartsWith(prefix ?? string.Empty, StringComparison.OrdinalIgnoreCase) && !matches.Contains(Command))
            matches.Add(Command);
        return matches;
    }

    public ConsoleTarget? Pick(double x, double y) => _inner.Pick(x, y);

    private ConsoleResult Start(string started, Func<Task> work)
    {
        _ = Report(work);
        return ConsoleResult.Info(started);
    }

    private async Task Report(Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _emit(ConsoleSeverity.Warning, "Cancelled. The box may show a stale RUNNING state until its next run.");
        }
        catch (Exception ex)
        {
            _emit(ConsoleSeverity.Error, ex.Message);
        }
    }

    private async Task ListChecks()
    {
        var list = await _client.ListAsync().ConfigureAwait(false);
        foreach (var box in list.Boxes)
            _emit(Severity(box.Last), box.Id + " [" + string.Join(",", box.Tiers) + "] " + box.Last.Text + " - " + box.Title);
        _emit(ConsoleSeverity.Info, list.Boxes.Count + " boxes. Results: " + list.ResultsRoot);
    }

    private async Task RunBox(string box, string? tier, string? test)
    {
        await _client.RunBoxAsync(box, tier, test, OnEvent).ConfigureAwait(false);
        await Finish(box).ConfigureAwait(false);
    }

    private async Task RunScope(Task<RdfEvent?> run)
    {
        await run.ConfigureAwait(false);
        await Finish(null).ConfigureAwait(false);
    }

    private async Task Finish(string? box)
    {
        var list = await _client.ListAsync().ConfigureAwait(false);
        foreach (var entry in list.Boxes.Where(b => box is null ? b.Last.Status == "FAIL" : string.Equals(b.Id, box, StringComparison.OrdinalIgnoreCase)))
        {
            _emit(Severity(entry.Last), entry.Id + ": " + entry.Last.Text);
            foreach (var failing in entry.Last.Failing)
                _emit(ConsoleSeverity.Error, "  failing: " + failing);
        }
    }

    private async Task ShowResults()
    {
        var results = await _client.ResultsAsync().ConfigureAwait(false);
        foreach (var box in results.Boxes)
            _emit(Severity(box.Last), box.Id + " " + box.Last.Text);
        _emit(ConsoleSeverity.Info, results.Boxes.Count + " results. Folder: " + results.ResultsRoot);
    }

    private void OnEvent(RdfEvent evt)
    {
        _emit(evt.IsFailure ? ConsoleSeverity.Error : ConsoleSeverity.Info, evt.Describe());
        if (evt.Kind == RdfEvent.Done && evt.ResultPath is { Length: > 0 } path)
            _emit(ConsoleSeverity.Info, "Result: " + path);
    }

    private static ConsoleSeverity Severity(RdfLast last) =>
        last.Status == "FAIL" ? ConsoleSeverity.Error : last.Status == "PASS" ? ConsoleSeverity.Info : ConsoleSeverity.Warning;
}
