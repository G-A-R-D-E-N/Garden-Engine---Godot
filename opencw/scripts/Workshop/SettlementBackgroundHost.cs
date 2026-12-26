using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

public partial class SettlementBackgroundHost : Node
{
    public const string NodeName = "SettlementBackgroundHost";
    private const double TickSeconds = 0.1;
    private const double RefreshSeconds = 5.0;

    private static SettlementBackgroundHost? _instance;

    private readonly List<SettlementSim> _live = [];
    private object? _source;
    private long _simGeneration = -1;
    private BuiltObjectScripts? _scripts;
    private double _step;
    private double _refresh;
    private int _warned;

    public static void Ensure(Node context)
    {
        if (_instance is not null && IsInstanceValid(_instance)) return;
        var host = _instance = new SettlementBackgroundHost { Name = NodeName, ProcessMode = ProcessModeEnum.Always };
        Callable.From(() => Attach(host, context)).CallDeferred();
    }

    private static void Attach(SettlementBackgroundHost host, Node context)
    {
        if (IsInstanceValid(context) && context.IsInsideTree())
        {
            context.AddChild(host);
            return;
        }
        if (ReferenceEquals(_instance, host)) _instance = null;
        host.Free();
    }

    public override void _Ready() => _scripts = new BuiltObjectScripts();

    public override void _ExitTree()
    {
        _scripts?.Dispose();
        _scripts = null;
        if (!ReferenceEquals(_instance, this)) return;
        _instance = null;
        SettlementSim.Clear();
        SettlementLiveStats.Current.Clear();
        WorkshopArtilleryRuntime.Clear();
        WorkshopTrapRuntime.Clear();
    }

    public override void _Process(double delta)
    {
        _step += delta;
        if (_step < TickSeconds) return;
        _refresh += _step;
        _step = 0;
        try { Step(); }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException)
        {
            if (_warned++ < 3) GD.PushWarning($"[Settlements] background step failed: {ex.Message}");
        }
    }

    private void Step()
    {
        if (GetTree() is not { } tree || !GameLoader.HasLoadOrder || UiRecordSources.Current() is not { } sources) return;
        // Workshop mode pauses the tree, and built objects still have to hear what the player did.
        if (!tree.Paused) Simulate(tree, sources);
        else if (_scripts is not { HasNews: true }) return;
        _scripts?.Step(this, sources.Records);
    }

    // Constraint: the daily surplus comes only from the vanilla scripts in the Papyrus VM; Limited Mode (Papyrus failed) makes none.
    public static void NotifyHoursPassed(int hours)
    {
        if (hours <= 0 || _instance is not { } host || !IsInstanceValid(host)) return;
        foreach (var sim in host._live)
        {
            for (int i = 0; i < hours; i++) sim.Tick();
        }
    }

    private void Simulate(SceneTree tree, UiDataSources sources)
    {
        if (_refresh >= RefreshSeconds || !ReferenceEquals(_source, sources) || _simGeneration != SettlementSim.Generation)
        {
            if (_source is not null && !ReferenceEquals(_source, sources))
            {
                SettlementSim.Clear();
                SettlementLiveStats.Current.Clear();
            }
            (_refresh, _source, _simGeneration) = (0, sources, SettlementSim.Generation);
            Rebuild(tree, sources.Records);
        }
        foreach (var sim in _live) sim.Tick();
        WorkshopArtilleryRuntime.Tick(tree, sources.Records, TickSeconds);
        WorkshopTrapRuntime.Tick(tree, sources.Records, TickSeconds);
    }

    private void Rebuild(SceneTree tree, IRecordReader records)
    {
        _live.Clear();
        SettlementSim.PruneDead();
        var primary = new Dictionary<string, Node3D>(StringComparer.Ordinal);
        foreach (var node in tree.GetNodesInGroup("containers"))
        {
            if (node is not Node3D bench || !IsInstanceValid(bench) || bench.IsQueuedForDeletion() || !WorkshopBenches.Is(bench)) continue;
            var id = WorkshopBenches.WorkshopId(tree, bench);
            if (!primary.ContainsKey(id) || SettlementSim.KeyOf(bench) == id) primary[id] = bench;
        }
        foreach (var (id, bench) in primary) _live.Add(SettlementSim.For(bench, id, records));
    }
}
