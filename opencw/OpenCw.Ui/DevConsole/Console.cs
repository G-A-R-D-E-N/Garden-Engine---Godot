using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.DevConsole;

public sealed class ConsoleModel
{
    public const int MaxLines = 500;
    public const int MaxHistory = 50;
    public const int MaxInput = 512;
    public const string NoCommands = "No commands available.";
    public const string NoTarget = "none";
    public const string EchoPrefix = "> ";
    public const string TargetCleared = "Target cleared.";
    public const int MaxBatchDepth = 4;

    private static readonly TextPromptOptions InputOptions = new() { MaxLength = MaxInput, AllowEmpty = true };

    private readonly IConsoleHost _host;
    private readonly List<ConsoleLine> _lines = new();
    private readonly ConsoleHistory _history = new(MaxHistory);
    private readonly Queue<string> _pending = new();
    private readonly ConcurrentQueue<ConsoleLine> _incoming = new();
    private TextPromptModel _input = new(null, InputOptions);
    private Completion? _completion;
    private int _offset;
    private int _viewLines = 12;
    private List<ConsoleLine>? _capture;
    private int _batchDepth;

    public ConsoleModel(IConsoleHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
    }

    public Func<string, string[]?> ReadBatch { get; init; } = ReadBatchFile;

    public event Action? Changed;

    public event Action? Finished;

    public TextPromptModel Input => _input;

    public IReadOnlyList<ConsoleLine> Lines => _lines;

    public IReadOnlyList<string> History => _history.Entries;

    public ConsoleTarget? Target { get; private set; }

    public string TargetText => "Target: " + (Target?.Name ?? NoTarget);

    public bool IsOpen { get; private set; } = true;

    public int ScrollOffset => _offset;

    public bool HasMoreBelow => _offset > 0;

    public IReadOnlyList<ConsoleLine> VisibleLines
    {
        get
        {
            var end = _lines.Count - _offset;
            var start = Math.Max(0, end - _viewLines);
            return _lines.GetRange(start, end - start);
        }
    }

    private int MaxOffset => Math.Max(0, _lines.Count - _viewLines);

    public void Open()
    {
        IsOpen = true;
        _offset = 0;
        _completion = null;
        _history.ResetCursor();
        SetInput(string.Empty);
        Notify();
    }

    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;
        Finished?.Invoke();
        Notify();
    }

    public void SetViewLines(int lines)
    {
        lines = Math.Max(1, lines);
        if (lines == _viewLines) return;
        _viewLines = lines;
        _offset = Math.Min(_offset, MaxOffset);
        Notify();
    }

    public void Append(ConsoleSeverity severity, string text)
    {
        _incoming.Enqueue(new ConsoleLine(severity, Clean(text)));
        while (_incoming.Count > MaxLines)
            _incoming.TryDequeue(out _);
    }

    public void Tick(double deltaSeconds)
    {
        var changed = false;
        while (_incoming.TryDequeue(out var line))
        {
            Add(line);
            changed = true;
        }
        while (_pending.Count > 0)
        {
            Run(_pending.Dequeue());
            changed = true;
        }
        if (changed) Notify();
    }

    public string EditText(string? text, int caretUtf16)
    {
        var clean = _input.ReplaceAll(text, caretUtf16);
        Notify();
        return clean;
    }

    public bool Submit()
    {
        var line = _input.Result;
        if (!IsOpen || line.Length == 0) return false;
        Add(new ConsoleLine(ConsoleSeverity.Echo, EchoPrefix + Clean(line)));
        _offset = 0;
        _history.Record(line);
        _pending.Enqueue(line);
        SetInput(string.Empty);
        Notify();
        return true;
    }

    public IReadOnlyList<ConsoleLine> RunNow(string line)
    {
        var clean = Clean(line).Trim();
        var output = new List<ConsoleLine>();
        if (clean.Length == 0) return output;
        Add(new ConsoleLine(ConsoleSeverity.Echo, EchoPrefix + clean));
        _capture = output;
        try { Run(clean); }
        finally { _capture = null; }
        Notify();
        return output;
    }

    public bool HistoryPrevious()
    {
        if (!_history.TryPrevious(_input.Value, out var next)) return false;
        SetInput(next);
        Notify();
        return true;
    }

    public bool HistoryNext()
    {
        if (!_history.TryNext(out var next)) return false;
        SetInput(next);
        Notify();
        return true;
    }

    public bool Complete()
    {
        var value = _input.Value;
        if (_completion is { } active && active.Text == value)
            return Apply(active with { Index = (active.Index + 1) % active.Matches.Count });
        var head = value[.._input.Caret];
        var start = head.LastIndexOf(' ') + 1;
        List<string>? matches;
        try
        {
            matches = _host.Complete(head[start..])?.Where(match => !string.IsNullOrEmpty(match)).ToList();
        }
        catch (Exception ex)
        {
            Add(new ConsoleLine(ConsoleSeverity.Error, Clean(ex.Message)));
            Notify();
            return false;
        }
        if (matches is null || matches.Count == 0)
        {
            _completion = null;
            return false;
        }
        return Apply(new Completion(matches, value[..start], value[_input.Caret..], 0, value));
    }

    public void Scroll(int lines)
    {
        var next = (int)Math.Clamp((long)_offset + lines, 0L, MaxOffset);
        if (next == _offset) return;
        _offset = next;
        Notify();
    }

    public void ScrollPage(int direction) => Scroll(direction * Math.Max(1, _viewLines - 1));

    public void ScrollToStart() => Scroll(MaxOffset);

    public void ScrollToEnd() => Scroll(-_offset);

    public void PickAt(double x, double y)
    {
        ConsoleTarget? picked;
        try
        {
            picked = _host.Pick(x, y);
        }
        catch (Exception ex)
        {
            Add(new ConsoleLine(ConsoleSeverity.Error, Clean(ex.Message)));
            Notify();
            return;
        }
        if (picked is null && Target is null) return;
        Target = picked;
        Add(new ConsoleLine(ConsoleSeverity.Info, picked is null ? TargetCleared : "Picked " + Clean(picked.Name) + "."));
        Notify();
    }

    public bool Handle(MenuInputAction action)
    {
        if (!InputCommands.TryGetValue(action, out var command)) return false;
        command(this);
        return true;
    }

    private static readonly IReadOnlyDictionary<MenuInputAction, Action<ConsoleModel>> InputCommands =
        new Dictionary<MenuInputAction, Action<ConsoleModel>>
        {
            [MenuInputAction.Up] = static model => model.HistoryPrevious(),
            [MenuInputAction.Down] = static model => model.HistoryNext(),
            [MenuInputAction.PageUp] = static model => model.ScrollPage(1),
            [MenuInputAction.PageDown] = static model => model.ScrollPage(-1),
            [MenuInputAction.TabNext] = static model => model.Complete(),
            [MenuInputAction.Accept] = static model => model.Submit(),
            [MenuInputAction.Back] = static model => model.Close(),
        };

    private bool Apply(Completion next)
    {
        var word = next.Matches[next.Index];
        _input.ReplaceAll(next.Head + word + next.Tail, next.Head.Length + word.Length);
        _completion = next with { Text = _input.Value };
        Notify();
        return true;
    }

    private void Run(string line)
    {
        if (line.Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            Help();
            return;
        }
        if (line.Equals("clear", StringComparison.OrdinalIgnoreCase))
        {
            _lines.Clear();
            _offset = 0;
            return;
        }
        var words = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 0 && words[0].Equals("bat", StringComparison.OrdinalIgnoreCase))
        {
            Batch(words.Length > 1 ? words[1].Trim().Trim('"') : string.Empty);
            return;
        }
        try
        {
            var result = _host.Execute(line, Target);
            if (result is null) return;
            foreach (var entry in result.Lines ?? Array.Empty<ConsoleLine>())
                Add(new ConsoleLine(entry.Severity, Clean(entry.Text)));
            if (result.Target is not null) Target = result.Target;
        }
        catch (Exception ex)
        {
            Add(new ConsoleLine(ConsoleSeverity.Error, Clean(ex.Message)));
        }
    }

    private void Batch(string path)
    {
        if (!IsSafeBatchPath(path) && path.Length > 0)
        {
            Add(new ConsoleLine(ConsoleSeverity.Error, "bat: file not found: " + path));
            return;
        }
        if (path.Length == 0 || _batchDepth >= MaxBatchDepth)
        {
            Add(new ConsoleLine(ConsoleSeverity.Error, path.Length == 0 ? "Usage: bat <file>" : "bat: nested too deeply."));
            return;
        }
        string[]? lines;
        try
        {
            lines = ReadBatch(path);
        }
        catch (Exception ex)
        {
            Add(new ConsoleLine(ConsoleSeverity.Error, Clean(ex.Message)));
            return;
        }
        if (lines is null)
        {
            Add(new ConsoleLine(ConsoleSeverity.Error, "bat: file not found: " + path));
            return;
        }
        _batchDepth++;
        try
        {
            foreach (var entry in lines.Select(line => Clean(line).Trim()).Where(line => line.Length > 0 && line[0] is not (';' or '#')))
            {
                Add(new ConsoleLine(ConsoleSeverity.Echo, EchoPrefix + entry));
                Run(entry);
            }
        }
        finally
        {
            _batchDepth--;
        }
    }

    private static string[]? ReadBatchFile(string path)
    {
        if (!IsSafeBatchPath(path)) return null;
        var found = File.Exists(path) ? path : File.Exists(path + ".txt") ? path + ".txt" : null;
        return found is null ? null : File.ReadAllLines(found);
    }
    private static bool IsSafeBatchPath(string path)
    {
        var ext = Path.GetExtension(path);
        return path.Length > 0
            && (ext.Length == 0 || ext.Equals(".txt", StringComparison.OrdinalIgnoreCase))
            && Path.GetFileName(path) == path
            && !path.Contains("..", StringComparison.Ordinal)
            && path.IndexOfAny([':', '\\', '/']) < 0;
    }

    private void Help()
    {
        try
        {
            var names = _host.Complete(string.Empty);
            Add(new ConsoleLine(ConsoleSeverity.Info, names is null || names.Count == 0 ? NoCommands : Clean(string.Join(", ", names))));
        }
        catch (Exception ex)
        {
            Add(new ConsoleLine(ConsoleSeverity.Error, Clean(ex.Message)));
        }
    }

    private void Add(ConsoleLine line)
    {
        _capture?.Add(line);
        _lines.Add(line);
        if (_offset > 0) _offset++;
        if (_lines.Count > MaxLines) _lines.RemoveRange(0, _lines.Count - MaxLines);
        _offset = Math.Min(_offset, MaxOffset);
    }

    private void SetInput(string text) => _input = new TextPromptModel(text, InputOptions);

    private void Notify() => Changed?.Invoke();

    private static string Clean(string? text) =>
        text is null ? string.Empty : new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray());

    private sealed record Completion(IReadOnlyList<string> Matches, string Head, string Tail, int Index, string Text);
}
