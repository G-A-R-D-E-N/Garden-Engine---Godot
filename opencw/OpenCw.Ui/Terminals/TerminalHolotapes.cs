using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Terminals;

public enum HolotapeKind
{
    Sound,
    Scene,
    Program,
    Terminal,
    Unknown,
}

public sealed record Holotape(string Key, string Name, HolotapeKind Kind, string? Target = null, string? Program = null)
{
    public const string Signature = "NOTE";

    public static Holotape? Read(IRecordReader reader, string key)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (!string.Equals(reader.Signature(key), Signature, StringComparison.Ordinal))
            return null;
        HolotapeKind kind = reader.Scalar(key, "NOTE\\Type") switch
        {
            "0" => HolotapeKind.Sound,
            "1" => HolotapeKind.Scene,
            "2" => HolotapeKind.Program,
            "3" => HolotapeKind.Terminal,
            _ => HolotapeKind.Unknown,
        };
        string name = reader.Name(key) is { Length: > 0 } full ? full : reader.EditorId(key) ?? key;
        string? target = kind == HolotapeKind.Program ? null : reader.FormLinks(key, "SNAM").FirstOrDefault();
        string? program = kind == HolotapeKind.Program ? reader.Scalar(key, "NOTE\\ProgramFile") : null;
        return new Holotape(key, name, kind, target, program);
    }
}

public sealed record HolotapeStrings
{
    public string Load { get; init; } = "Load Holotape";
    public string Header { get; init; } = "HOLOTAPE DRIVE";
    public string Choose { get; init; } = "Select a holotape to load.";
    public string Playing { get; init; } = "Playing audio holotape:\n\n{0}";
    public string ProgramLoaded { get; init; } = "{0}\n\nProgram loaded.";
    public string AudioUnavailable { get; init; } = "{0}\n\nThis audio holotape cannot be played right now.";
    public string Unreadable { get; init; } = "{0}\n\nThis holotape cannot be read.";
}

public interface ITerminalSource
{
    TerminalOpening Open(string terminalId);

    TerminalNode? Node(string terminalId, string nodeId);

    // The entry that just ran, even when its own script made its conditions fail.
    TerminalEntry? RanEntry(string terminalId, string nodeId, string entryId) =>
        Node(terminalId, nodeId)?.Entries.FirstOrDefault(entry => entry.Id == entryId);

    bool IsValid(string terminalId);

    void EntryRun(string terminalId, string nodeId, string entryId);

    void HackFinished(string terminalId, HackingOutcome outcome);
}

public sealed class HolotapeTerminalSource : ITerminalSource
{
    public const string DriveNode = "holotape-drive";

    private readonly ITerminalSource _inner;
    private readonly IRecordReader _reader;
    private readonly Func<IEnumerable<string>> _carried;
    private readonly Action<Holotape>? _loaded;
    private readonly Func<Holotape, bool> _playable;
    private readonly HolotapeStrings _strings;
    private readonly Dictionary<string, string> _roots = new(StringComparer.OrdinalIgnoreCase);

    public HolotapeTerminalSource(ITerminalSource inner, IRecordReader reader, Func<IEnumerable<string>> carried,
        Action<Holotape>? loaded = null, HolotapeStrings? strings = null, Func<Holotape, bool>? playable = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(carried);
        _inner = inner;
        _reader = reader;
        _carried = carried;
        _loaded = loaded;
        _strings = strings ?? new HolotapeStrings();
        _playable = playable ?? (tape => tape.Kind == HolotapeKind.Sound);
    }

    public IReadOnlyList<Holotape> Carried() =>
        _carried().Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(key => Holotape.Read(_reader, key))
            .OfType<Holotape>()
            .OrderBy(tape => tape.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public TerminalOpening Open(string terminalId)
    {
        TerminalOpening opening = _inner.Open(terminalId);
        if (!string.IsNullOrEmpty(opening.RootNode))
            _roots[terminalId] = opening.RootNode;
        return opening;
    }

    public TerminalNode? Node(string terminalId, string nodeId)
    {
        if (nodeId == DriveNode)
            return Drive();
        if (_inner.Node(terminalId, nodeId) is not { } node)
            return null;
        if (!_roots.TryGetValue(terminalId, out string? root) || root != nodeId || !_carried().Any(key => Holotape.Read(_reader, key) is not null))
            return node;
        var entries = new List<TerminalEntry>(node.Entries)
        {
            new(DriveNode, _strings.Load, TerminalEntryKind.Submenu, TargetNode: DriveNode),
        };
        return node with { Entries = entries };
    }

    public TerminalEntry? RanEntry(string terminalId, string nodeId, string entryId) =>
        nodeId == DriveNode ? null : _inner.RanEntry(terminalId, nodeId, entryId);

    public bool IsValid(string terminalId) => _inner.IsValid(terminalId);

    public void EntryRun(string terminalId, string nodeId, string entryId)
    {
        if (nodeId == DriveNode)
        {
            if (_carried().Contains(entryId, StringComparer.OrdinalIgnoreCase) && Holotape.Read(_reader, entryId) is { } tape && (Plays(tape) || tape.Kind is not (HolotapeKind.Sound or HolotapeKind.Scene)))
                _loaded?.Invoke(tape);
            return;
        }
        if (entryId != DriveNode)
            _inner.EntryRun(terminalId, nodeId, entryId);
    }

    public void HackFinished(string terminalId, HackingOutcome outcome) => _inner.HackFinished(terminalId, outcome);

    private bool Plays(Holotape tape) =>
        tape.Kind is HolotapeKind.Sound or HolotapeKind.Scene && !string.IsNullOrEmpty(tape.Target) && _playable(tape);

    private TerminalNode Drive() =>
        new(DriveNode, _strings.Header, _strings.Choose, string.Empty, Carried().Select(Entry).ToArray());

    private TerminalEntry Entry(Holotape tape) => tape.Kind switch
    {
        HolotapeKind.Terminal when !string.IsNullOrEmpty(tape.Target) =>
            new TerminalEntry(tape.Key, tape.Name, TerminalEntryKind.Submenu, TargetNode: tape.Target),
        HolotapeKind.Sound or HolotapeKind.Scene when Plays(tape) =>
            new TerminalEntry(tape.Key, tape.Name, TerminalEntryKind.Text, PageText: string.Format(_strings.Playing, tape.Name)),
        HolotapeKind.Sound or HolotapeKind.Scene =>
            new TerminalEntry(tape.Key, tape.Name, TerminalEntryKind.Text, PageText: string.Format(_strings.AudioUnavailable, tape.Name)),
        HolotapeKind.Program =>
            new TerminalEntry(tape.Key, tape.Name, TerminalEntryKind.Text, PageText: string.Format(_strings.ProgramLoaded, tape.Name)),
        _ => new TerminalEntry(tape.Key, tape.Name, TerminalEntryKind.Text, PageText: string.Format(_strings.Unreadable, tape.Name)),
    };
}
