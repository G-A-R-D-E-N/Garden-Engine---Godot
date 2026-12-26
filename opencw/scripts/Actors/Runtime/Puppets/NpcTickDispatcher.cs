using System.Collections.Generic;
using System.Diagnostics;
using Godot;

namespace OpenCommonwealth;

public partial class NpcTickDispatcher : Node
{
    public const string NodeName = "NpcTickDispatcher";
    private const double StationaryPackageInterval = 0.05;

    private static NpcTickDispatcher? _instance;
    private static int _stationaryCursor;
    private static readonly List<PackageSlot> Packages = [];
    private static readonly List<NodeSlot<NpcBodyScaler>> BodyScalers = [];
    private static readonly List<NodeSlot<ActorPerception>> Perceptions = [];
    private static readonly List<NodeSlot<ActorDetection>> Detections = [];
    private static readonly List<NodeSlot<NpcCombatDriver>> CombatDrivers = [];
    private static readonly List<NodeSlot<NpcLocomotion>> Locomotions = [];
    private static readonly List<IdlePlayerSlot> IdlePlayers = [];
    private static readonly Dictionary<ulong, int> PackageIndex = [];
    private static readonly Dictionary<ulong, int> BodyScalerIndex = [];
    private static readonly Dictionary<ulong, int> PerceptionIndex = [];
    private static readonly Dictionary<ulong, int> DetectionIndex = [];
    private static readonly Dictionary<ulong, int> CombatDriverIndex = [];
    private static readonly Dictionary<ulong, int> LocomotionIndex = [];
    private static readonly Dictionary<ulong, int> IdlePlayerIndex = [];
    private static readonly Dictionary<ulong, ulong> IdleAdvanceCounts = [];
    private static readonly Dictionary<ulong, AnimationPlayer> ActiveIdlePlayerByPuppet = [];
    private static readonly Dictionary<ulong, int> IdlePlayerRefCounts = [];

    internal static bool TryGetIdleAdvanceCount(ulong puppetId, out ulong count)
    {
        if (ActiveIdlePlayerByPuppet.TryGetValue(puppetId, out var player)
            && GodotObject.IsInstanceValid(player)
            && player.Active
            && player.IsPlaying())
        {
            return IdleAdvanceCounts.TryGetValue(puppetId, out count);
        }
        count = 0UL;
        return false;
    }

    private readonly struct IdlePlayerSlot
    {
        public readonly ulong Id;
        public readonly ulong PuppetId;
        public readonly Node3D Puppet;
        public readonly AnimationPlayer Player;
        public readonly NpcAnimationCadence Cadence;

        public IdlePlayerSlot(ulong id, ulong puppetId, Node3D puppet, AnimationPlayer player, NpcAnimationCadence cadence)
        {
            Id = id;
            PuppetId = puppetId;
            Puppet = puppet;
            Player = player;
            Cadence = cadence;
        }
    }

    private struct PackageSlot
    {
        public ulong Id;
        public PackageRunner Runner;
        public double Accum;
        public double PhaseAccum;
    }

    private readonly struct NodeSlot<T>
    {
        public readonly ulong Id;
        public readonly T Node;

        public NodeSlot(ulong id, T node)
        {
            Id = id;
            Node = node;
        }
    }

    internal static void Register(PackageRunner runner)
    {
        ulong id = runner.GetInstanceId();
        if (PackageIndex.ContainsKey(id)) return;
        double phase = StationaryPackageInterval * (NpcPuppetMeta.SeedFor(runner.Actor.RefKey) % 1000) / 1000.0;
        PackageIndex[id] = Packages.Count;
        Packages.Add(new PackageSlot { Id = id, Runner = runner, Accum = 0.0, PhaseAccum = phase });
        EnsureAttached(runner);
    }

    internal static void Unregister(PackageRunner runner)
    {
        if (!GodotObject.IsInstanceValid(runner)) return;
        RemovePackageById(runner.GetInstanceId());
    }

    private static void RemovePackageById(ulong id)
    {
        if (!PackageIndex.Remove(id, out int idx)) return;
        int last = Packages.Count - 1;
        if (idx != last)
        {
            var moved = Packages[last];
            Packages[idx] = moved;
            PackageIndex[moved.Id] = idx;
        }
        Packages.RemoveAt(last);
        SyncProcessFlags();
    }

    internal static void Register(NpcBodyScaler scaler)
    {
        ulong id = scaler.GetInstanceId();
        if (BodyScalerIndex.ContainsKey(id)) return;
        BodyScalerIndex[id] = BodyScalers.Count;
        BodyScalers.Add(new NodeSlot<NpcBodyScaler>(id, scaler));
        EnsureAttached(scaler);
    }

    internal static void Unregister(NpcBodyScaler scaler)
    {
        if (!GodotObject.IsInstanceValid(scaler)) return;
        RemoveSwap(BodyScalers, BodyScalerIndex, scaler.GetInstanceId());
        SyncProcessFlags();
    }

    internal static void Register(ActorPerception perception)
    {
        ulong id = perception.GetInstanceId();
        if (PerceptionIndex.ContainsKey(id)) return;
        PerceptionIndex[id] = Perceptions.Count;
        Perceptions.Add(new NodeSlot<ActorPerception>(id, perception));
        EnsureAttached(perception);
    }

    internal static void Unregister(ActorPerception perception)
    {
        if (!GodotObject.IsInstanceValid(perception)) return;
        RemoveSwap(Perceptions, PerceptionIndex, perception.GetInstanceId());
        SyncProcessFlags();
    }

    internal static void Register(ActorDetection detection)
    {
        ulong id = detection.GetInstanceId();
        if (DetectionIndex.ContainsKey(id)) return;
        DetectionIndex[id] = Detections.Count;
        Detections.Add(new NodeSlot<ActorDetection>(id, detection));
        EnsureAttached(detection);
    }

    internal static void Unregister(ActorDetection detection)
    {
        if (!GodotObject.IsInstanceValid(detection)) return;
        RemoveSwap(Detections, DetectionIndex, detection.GetInstanceId());
        SyncProcessFlags();
    }

    internal static void Register(NpcCombatDriver driver)
    {
        ulong id = driver.GetInstanceId();
        if (CombatDriverIndex.ContainsKey(id)) return;
        CombatDriverIndex[id] = CombatDrivers.Count;
        CombatDrivers.Add(new NodeSlot<NpcCombatDriver>(id, driver));
        EnsureAttached(driver);
    }

    internal static void Unregister(NpcCombatDriver driver)
    {
        if (!GodotObject.IsInstanceValid(driver)) return;
        RemoveSwap(CombatDrivers, CombatDriverIndex, driver.GetInstanceId());
        SyncProcessFlags();
    }

    internal static void Register(NpcLocomotion locomotion)
    {
        ulong id = locomotion.GetInstanceId();
        if (LocomotionIndex.ContainsKey(id)) return;
        LocomotionIndex[id] = Locomotions.Count;
        Locomotions.Add(new NodeSlot<NpcLocomotion>(id, locomotion));
        EnsureAttached(locomotion);
    }

    internal static void Unregister(NpcLocomotion locomotion)
    {
        if (!GodotObject.IsInstanceValid(locomotion)) return;
        RemoveSwap(Locomotions, LocomotionIndex, locomotion.GetInstanceId());
        SyncProcessFlags();
    }

    private static void RemoveSwap<T>(List<NodeSlot<T>> list, Dictionary<ulong, int> index, ulong id)
    {
        if (!index.Remove(id, out int idx)) return;
        int last = list.Count - 1;
        if (idx != last)
        {
            var moved = list[last];
            list[idx] = moved;
            index[moved.Id] = idx;
        }
        list.RemoveAt(last);
    }

    private static void EnsureAttached(Node caller)
    {
        if (_instance is not null && GodotObject.IsInstanceValid(_instance))
        {
            if (_instance.IsInsideTree()) SyncProcessFlags();
            return;
        }
        var root = caller.GetTree()?.Root;
        if (root is null || !GodotObject.IsInstanceValid(root)) return;
        if (root.GetNodeOrNull<NpcTickDispatcher>(NodeName) is { } existing && GodotObject.IsInstanceValid(existing))
        {
            _instance = existing;
            SyncProcessFlags();
            return;
        }
        var dispatcher = new NpcTickDispatcher { Name = NodeName, ProcessPriority = 1000, ProcessMode = ProcessModeEnum.Always };
        _instance = dispatcher;
        root.CallDeferred(Node.MethodName.AddChild, dispatcher);
    }

    internal static void RegisterIdlePlayer(Node3D puppet, AnimationPlayer player)
    {
        ulong id = player.GetInstanceId();
        if (IdlePlayerIndex.ContainsKey(id)) return;
        ulong puppetId = puppet.GetInstanceId();
        IdlePlayerIndex[id] = IdlePlayers.Count;
        IdleAdvanceCounts.TryAdd(puppetId, 0UL);
        ActiveIdlePlayerByPuppet[puppetId] = player;
        IdlePlayerRefCounts[puppetId] = IdlePlayerRefCounts.TryGetValue(puppetId, out int rc) ? rc + 1 : 1;
        var cadence = new NpcAnimationCadence((id % 16UL) * (1.0 / 480.0));
        IdlePlayers.Add(new IdlePlayerSlot(id, puppetId, puppet, player, cadence));
        EnsureAttached(player);
    }

    private static void RemoveIdlePlayerById(ulong id)
    {
        if (!IdlePlayerIndex.Remove(id, out int idx)) return;
        ulong puppetId = IdlePlayers[idx].PuppetId;
        var removedPlayer = IdlePlayers[idx].Player;
        int last = IdlePlayers.Count - 1;
        if (idx < last)
        {
            var moved = IdlePlayers[last];
            IdlePlayers[idx] = moved;
            IdlePlayerIndex[moved.Id] = idx;
        }
        IdlePlayers.RemoveAt(last);
        if (IdlePlayerRefCounts.TryGetValue(puppetId, out int rc) && rc > 1)
        {
            IdlePlayerRefCounts[puppetId] = rc - 1;
            if (ActiveIdlePlayerByPuppet.TryGetValue(puppetId, out var cur) && ReferenceEquals(cur, removedPlayer))
                ActiveIdlePlayerByPuppet.Remove(puppetId);
        }
        else
        {
            IdlePlayerRefCounts.Remove(puppetId);
            ActiveIdlePlayerByPuppet.Remove(puppetId);
            IdleAdvanceCounts.Remove(puppetId);
        }
        SyncProcessFlags();
    }

    private static void SyncProcessFlags()
    {
        if (_instance is null || !GodotObject.IsInstanceValid(_instance)) return;
        _instance.SetProcess(Packages.Count > 0 || BodyScalers.Count > 0 || CombatDrivers.Count > 0 || Locomotions.Count > 0 || IdlePlayers.Count > 0);
        _instance.SetPhysicsProcess(Perceptions.Count > 0 || Detections.Count > 0);
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        _instance = this;
        SyncProcessFlags();
    }

    public override void _ExitTree()
    {
        if (ReferenceEquals(_instance, this))
        {
            _instance = null;
            ClearAll();
        }
        SetProcess(false);
        SetPhysicsProcess(false);
        base._ExitTree();
    }

    private static void ClearAll()
    {
        Packages.Clear();
        BodyScalers.Clear();
        Perceptions.Clear();
        Detections.Clear();
        CombatDrivers.Clear();
        Locomotions.Clear();
        IdlePlayers.Clear();
        PackageIndex.Clear();
        BodyScalerIndex.Clear();
        PerceptionIndex.Clear();
        DetectionIndex.Clear();
        CombatDriverIndex.Clear();
        LocomotionIndex.Clear();
        IdlePlayerIndex.Clear();
        IdleAdvanceCounts.Clear();
        ActiveIdlePlayerByPuppet.Clear();
        IdlePlayerRefCounts.Clear();
        _stationaryCursor = 0;
    }

    public override void _Process(double delta)
    {
        if (Packages.Count > 0 && GetTree() is { Paused: false })
            NpcDialogue.TickBarksOncePerFrame(delta);
        TickPackages(delta);
        TickCombatDrivers(delta);
        TickLocomotions(delta);
        TickIdlePlayers(delta);
        TickBodyScalers(delta);
    }

    public override void _PhysicsProcess(double delta)
    {
        TickPerceptions(delta);
        TickDetections(delta);
    }

    private static void TickPackages(double delta)
    {
        bool anyStationaryDue = false;
        for (int i = Packages.Count - 1; i >= 0; i--)
        {
            if (i >= Packages.Count) continue;
            var slot = Packages[i];
            var runner = slot.Runner;
            if (!GodotObject.IsInstanceValid(runner) || !runner.IsInsideTree())
            {
                RemovePackageById(slot.Id);
                continue;
            }
            if (!runner.CanProcess()) continue;
            if (runner.HasActiveWalker)
            {
                double dt = delta + slot.Accum;
                slot.Accum = 0.0;
                slot.PhaseAccum = StationaryPackageCadence.AdvanceRemainder(slot.PhaseAccum + delta, StationaryPackageInterval);
                Packages[i] = slot;
                runner.Tick(dt);
                continue;
            }
            slot.Accum += delta;
            slot.PhaseAccum += delta;
            if (slot.PhaseAccum >= StationaryPackageInterval) anyStationaryDue = true;
            Packages[i] = slot;
        }
        if (anyStationaryDue) TickStationaryPackages();
    }

    private static void TickStationaryPackages()
    {
        int count = Packages.Count;
        if (count == 0) return;
        if (_stationaryCursor >= count) _stationaryCursor = 0;
        long start = Stopwatch.GetTimestamp();
        int ticked = 0;
        for (int visited = 0; visited < count && Packages.Count > 0; visited++)
        {
            int idx = _stationaryCursor % Packages.Count;
            _stationaryCursor = (idx + 1) % Packages.Count;
            var slot = Packages[idx];
            var runner = slot.Runner;
            if (!GodotObject.IsInstanceValid(runner) || !runner.IsInsideTree())
            {
                RemovePackageById(slot.Id);
                continue;
            }
            if (!runner.CanProcess() || runner.HasActiveWalker || slot.PhaseAccum < StationaryPackageInterval)
                continue;
            double elapsedMs = ticked == 0 ? 0.0 : Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (!StationaryPackageCadence.WithinBudget(ticked, elapsedMs))
            {
                _stationaryCursor = idx;
                break;
            }
            if (!StationaryPackageCadence.TryConsumeStationary(ref slot.Accum, ref slot.PhaseAccum, StationaryPackageInterval, out double step))
                continue;
            Packages[idx] = slot;
            ticked++;
            runner.Tick(step);
        }
    }

    private static void TickBodyScalers(double delta)
    {
        for (int i = BodyScalers.Count - 1; i >= 0; i--)
        {
            if (i >= BodyScalers.Count) continue;
            var slot = BodyScalers[i];
            if (!GodotObject.IsInstanceValid(slot.Node) || !slot.Node.IsInsideTree())
            {
                RemoveSwap(BodyScalers, BodyScalerIndex, slot.Id);
                SyncProcessFlags();
                continue;
            }
            if (slot.Node.CanProcess()) slot.Node.ApplyScales(delta);
        }
    }

    private static void TickPerceptions(double delta)
    {
        for (int i = Perceptions.Count - 1; i >= 0; i--)
        {
            if (i >= Perceptions.Count) continue;
            var slot = Perceptions[i];
            if (!GodotObject.IsInstanceValid(slot.Node) || !slot.Node.IsInsideTree())
            {
                RemoveSwap(Perceptions, PerceptionIndex, slot.Id);
                SyncProcessFlags();
                continue;
            }
            if (slot.Node.CanProcess()) slot.Node.Step(delta);
        }
    }

    private static void TickDetections(double delta)
    {
        for (int i = Detections.Count - 1; i >= 0; i--)
        {
            if (i >= Detections.Count) continue;
            var slot = Detections[i];
            if (!GodotObject.IsInstanceValid(slot.Node) || !slot.Node.IsInsideTree())
            {
                RemoveSwap(Detections, DetectionIndex, slot.Id);
                SyncProcessFlags();
                continue;
            }
            if (slot.Node.CanProcess()) slot.Node.StepPhysics(delta);
        }
    }

    private static void TickCombatDrivers(double delta)
    {
        for (int i = CombatDrivers.Count - 1; i >= 0; i--)
        {
            if (i >= CombatDrivers.Count) continue;
            var slot = CombatDrivers[i];
            if (!GodotObject.IsInstanceValid(slot.Node) || !slot.Node.IsInsideTree())
            {
                RemoveSwap(CombatDrivers, CombatDriverIndex, slot.Id);
                SyncProcessFlags();
                continue;
            }
            if (slot.Node.CanProcess()) slot.Node.TickProcess(delta);
        }
    }

    private static void TickLocomotions(double delta)
    {
        double safeDelta = OpenCommonwealth.Core.SimulationTickClamp.ClampRenderDelta(delta);
        if (safeDelta <= 0.0) return;
        for (int i = Locomotions.Count - 1; i >= 0; i--)
        {
            if (i >= Locomotions.Count) continue;
            var slot = Locomotions[i];
            if (!GodotObject.IsInstanceValid(slot.Node) || !slot.Node.IsInsideTree())
            {
                RemoveSwap(Locomotions, LocomotionIndex, slot.Id);
                SyncProcessFlags();
                continue;
            }
            if (slot.Node.CanProcess()) slot.Node.Step(safeDelta);
        }
    }

    private static void TickIdlePlayers(double delta)
    {
        if (IdlePlayers.Count == 0) return;
        double safeDelta = OpenCommonwealth.Core.SimulationTickClamp.ClampRenderDelta(delta);
        if (safeDelta <= 0.0) return;
        for (int i = IdlePlayers.Count - 1; i >= 0; i--)
        {
            if (i >= IdlePlayers.Count) continue;
            var slot = IdlePlayers[i];
            if (!GodotObject.IsInstanceValid(slot.Player) || !slot.Player.IsInsideTree() || !GodotObject.IsInstanceValid(slot.Puppet))
            {
                RemoveIdlePlayerById(slot.Id);
                continue;
            }
            if (!slot.Player.Active || !slot.Player.IsPlaying() || !slot.Player.CanProcess()) continue;
            if (!slot.Puppet.IsVisibleInTree() || NpcCrowdBudget.TierOf(slot.Puppet) == CrowdTier.Hidden) continue;
            if (NpcLocomotion.TryConsumeIdleCadence(slot.Player, slot.Puppet, slot.Cadence, safeDelta, out double adv))
            {
                slot.Player.Advance(adv);
                IdleAdvanceCounts[slot.PuppetId] = IdleAdvanceCounts.TryGetValue(slot.PuppetId, out ulong c) ? c + 1UL : 1UL;
            }
        }
    }
}
