using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Simulation;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;
using JsonConvert = Newtonsoft.Json.JsonConvert;
using RadicleKey = Radicle.Interop.FormKey;
using ScriptAttachments = OpenCommonwealth.Services.Papyrus.ScriptAttachments;

namespace OpenCommonwealth;

internal sealed class BuiltObjectScripts : IDisposable
{
    private const int RelinkSteps = 10;

    private static readonly Dictionary<string, (RadicleKey Keyword, string Bench)> Links = new(StringComparer.Ordinal);
    private static readonly Queue<(Node3D Bench, bool Start)> Modes = new();

    private readonly Queue<(BuiltChange Change, string Token)> _changes = new();
    private readonly Dictionary<ulong, string> _nodes = new();
    private readonly Dictionary<ulong, string> _unread = new();
    private readonly Dictionary<ulong, string> _unlinked = new();
    private (string, double, double, double, double)[] _edited = [];
    private int _relinkWait;
    private long _powerSeen;
    private BuiltReferenceScripts? _scripts;
    private GameSession? _session;
    private bool _reset;

    public BuiltObjectScripts() => BuiltObjectLedger.Current.Changed += OnChanged;

    public void Dispose()
    {
        BuiltObjectLedger.Current.Changed -= OnChanged;
        Links.Clear();
        Modes.Clear();
    }

    public bool HasNews => _changes.Count > 0 || Modes.Count > 0 || _unread.Count > 0 || _unlinked.Count > 0
        || _powerSeen != WorkshopPowerGrid.Current.Revision;

    public static void WorkshopMode(Node3D bench, bool start)
    {
        Modes.Enqueue((bench, start));
        if (start) return;
        // Constraint: checked a frame later, when a scene torn down by a load or quit has already freed the bench.
        Callable.From(() =>
        {
            if (GodotObject.IsInstanceValid(bench) && bench.IsInsideTree())
                AutosaveCellResetHost.RequestAutosave(AutosaveTrigger.Workshop, null, GameSaveService.DefaultDirectory);
        }).CallDeferred();
    }

    public static string? LinkedRef(string token, RadicleKey? keyword) =>
        keyword is { } wanted && Links.TryGetValue(token, out var link) && link.Keyword.Equals(wanted) ? link.Bench : null;

    public void Step(Node host, IRecordReader records)
    {
        if (PapyrusRuntime.Find(host) is not { Session: { } session } runtime || runtime.Initialization.State != StartupState.Ready) return;
        if (!ReferenceEquals(_session, session))
        {
            (_session, _scripts, _reset) = (session, new BuiltReferenceScripts(session), false);
            Forget();
        }
        if (_reset)
        {
            _reset = false;
            if (!Rows().SequenceEqual(_edited)) _changes.Clear();
            _scripts!.Reset(BuiltObjectLedger.Current.Contains);
            Forget();
        }
        var tree = host.GetTree();
        var present = LoadNew(tree, records);
        Relink(tree, records);
        Drain();
        Unload(present);
        session.DiscardClosedReferences();
        _powerSeen = WorkshopPowerGrid.Current.Revision;
        foreach (var token in _nodes.Values) _scripts!.Powered(token, WorkshopPowerGrid.Current.IsPowered(token));
        while (Modes.TryDequeue(out var mode))
            if (GodotObject.IsInstanceValid(mode.Bench) && PapyrusReferenceLookup.TryOwner(PrimaryBench(tree, mode.Bench), out var workshop))
                _scripts!.WorkshopMode(workshop, mode.Start);
    }

    private void OnChanged(BuiltChange change, string token)
    {
        if (change == BuiltChange.Reset)
        {
            _reset = true;
            return;
        }
        _changes.Enqueue((change, token));
        _edited = Rows();
    }

    private static (string, double, double, double, double)[] Rows() =>
        [.. BuiltObjectLedger.Current.All.Select(built => (built.Token, built.X, built.Y, built.Z, built.Yaw))];

    private void Forget()
    {
        _nodes.Clear();
        _unread.Clear();
        _unlinked.Clear();
        Links.Clear();
    }

    private void Relink(SceneTree tree, IRecordReader records)
    {
        if (_unlinked.Count == 0 || ++_relinkWait < RelinkSteps) return;
        _relinkWait = 0;
        foreach (var (id, token) in _unlinked.ToArray())
        {
            if (GodotObject.InstanceFromId(id) is not Node3D node || Link(tree, records, node, token) is not { } workshop || !Links.ContainsKey(token)) continue;
            _unlinked.Remove(id);
            _scripts!.Linked(token, workshop);
        }
    }

    private void Drain()
    {
        for (var left = _changes.Count; left > 0; left--)
        {
            var next = _changes.Dequeue();
            // A standing object hears its news once its scripts are attached and its workshop is found.
            if (BuiltObjectLedger.Current.Contains(next.Token) && (!_scripts!.Loaded.Contains(next.Token) || AwaitsWorkshop(next.Token)))
            {
                _changes.Enqueue(next);
                continue;
            }
            if (next.Change == BuiltChange.Placed) _scripts!.Placed(next.Token);
            else if (next.Change == BuiltChange.Moved) _scripts!.Moved(next.Token);
            else if (next.Change == BuiltChange.Grabbed) _scripts!.Grabbed(next.Token);
            else if (next.Change == BuiltChange.Repaired) _scripts!.Repaired(next.Token);
            else
            {
                _scripts!.Destroyed(next.Token);
                Links.Remove(next.Token);
            }
        }
    }

    private bool AwaitsWorkshop(string token) => _unlinked.ContainsValue(token)
        && BuiltObjectLedger.Current.All.Any(built => built.Token == token && built.Workshop.Length > 0);

    private HashSet<ulong> LoadNew(SceneTree tree, IRecordReader records)
    {
        var present = new HashSet<ulong>();
        var cells = new HashSet<Node3D>();
        var added = new List<(Node3D Node, Node3D Cell)>();
        foreach (var node in tree.GetNodesInGroup(BuiltObjectGroups.BuiltGroup))
        {
            if (node is not Node3D built || built.IsQueuedForDeletion()) continue;
            present.Add(built.GetInstanceId());
            if (_nodes.ContainsKey(built.GetInstanceId()) || WorkshopScene.CellOf(built) is not { } cell) continue;
            cells.Add(cell);
            added.Add((built, cell));
        }
        foreach (var cell in cells) ReferenceEnable.Register(cell);
        foreach (var (node, cell) in added) Load(tree, records, node, cell);
        return present;
    }

    private void Load(SceneTree tree, IRecordReader records, Node3D node, Node3D cell)
    {
        if (!PapyrusReferenceLookup.TryOwner(node, out var owner)) return;
        var token = owner.Discriminator;
        var id = node.GetInstanceId();
        var read = ScriptsOf(owner.BaseFormKey, ex =>
        {
            if (!_unread.ContainsKey(id)) GD.PushWarning($"BuiltObjectScripts.ScriptsOf record read failed: {ex.Message}");
        });
        // A failed record read is not remembered, so the next tick reads it again.
        if (read is null)
        {
            _unread[id] = token;
            return;
        }
        var late = _unread.Remove(id);
        var workshop = Link(tree, records, node, token);
        var cellKey = cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString();
        var refusal = _scripts!.Load(new BuiltReference(owner, cellKey, read.Value.Scripts, read.Value.Incomplete, workshop), late);
        if (refusal is not null) GD.PushWarning($"[BuiltScripts] {token}: {refusal}");
        _nodes[id] = token;
        if (workshop is null || !Links.ContainsKey(token)) _unlinked[id] = token;
    }

    private void Unload(HashSet<ulong> present)
    {
        foreach (var id in _unread.Keys.Where(id => !present.Contains(id)).ToArray()) _unread.Remove(id);
        foreach (var id in _unlinked.Keys.Where(id => !present.Contains(id)).ToArray()) _unlinked.Remove(id);
        foreach (var id in _nodes.Keys.Where(id => !present.Contains(id)).ToArray())
        {
            var token = _nodes[id];
            _nodes.Remove(id);
            if (!_nodes.ContainsValue(token)) _scripts!.Unload(token);
        }
    }

    private static (string? Scripts, bool Incomplete)? ScriptsOf(string baseKey, Action<Exception> onError)
    {
        if (!GameLoader.TryParseKey(baseKey, out var key)) return (null, false);
        if (!PlayRecordAccess.TryReadRecords(records => records.BaseScriptsOf(key), out var read, onError))
            return null;
        var scripts = read.Scripts is null ? null
            : ScriptAttachments.ToMetadataJson(ScriptAttachments.Parse(JsonConvert.SerializeObject(PlacedRefJson.Scripts(read.Scripts))));
        return (scripts, read.Incomplete);
    }

    private static PapyrusOwnerId? Link(SceneTree tree, IRecordReader records, Node3D node, string token)
    {
        var claimed = BuiltObjectLedger.Current.All.FirstOrDefault(built => built.Token == token)?.Workshop;
        var bench = tree.GetNodesInGroup("containers").OfType<Node3D>().FirstOrDefault(candidate =>
            !candidate.IsQueuedForDeletion() && WorkshopBenches.Is(candidate)
            && (string.IsNullOrEmpty(claimed) ? WorkshopBenches.AreaOf(candidate)(node.GlobalPosition) : SettlementSim.KeyOf(candidate) == claimed));
        if (bench is null || !PapyrusReferenceLookup.TryOwner(string.IsNullOrEmpty(claimed) ? PrimaryBench(tree, bench) : bench, out var workshop)) return null;
        if (records.FindEditorId(WorkshopKeyword.EditorId, "KYWD") is { } found && GameLoader.TryParseKey(found, out var keyword))
            Links[token] = (keyword, workshop.Discriminator);
        return workshop;
    }

    private static Node3D PrimaryBench(SceneTree tree, Node3D bench)
    {
        var id = WorkshopBenches.WorkshopId(tree, bench);
        return tree.GetNodesInGroup("containers").OfType<Node3D>().FirstOrDefault(candidate => SettlementSim.KeyOf(candidate) == id) ?? bench;
    }
}
