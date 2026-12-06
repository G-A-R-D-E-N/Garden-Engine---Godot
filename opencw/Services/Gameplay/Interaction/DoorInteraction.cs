namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services.Ui.Lockpick;
using global::OpenCommonwealth.Services.Ui.Trade;
using LockKind = global::Radicle.Interop.Native.LockKind;

public enum DoorAction { Teleport, Open, Close, Unlock, Lockpick, Refuse }

public sealed record DoorDestination(string DoorKey, string? CellKey);

public interface IDoorFacts : ILockFacts
{
    DoorDestination? Destination(string refKey);

    IReadOnlyList<string> RandomDestinations(string refKey) => [];

    string? DoorSpace(string refKey) => null;

    RandomDoorCandidate? RandomSelf(string refKey) => null;

    IReadOnlyList<RandomDoorCandidate> RandomCandidates(string entryKey) => [];
}

public readonly record struct DoorOutcome(DoorAction Action, DoorDestination? Destination = null, float? LandingDistance = null, RandomLanding? Landing = null);
public sealed class DoorController(IDoorFacts facts, ContainerLedger? unlocks = null, Func<int, int>? pickRandom = null)
{
    private readonly ContainerLedger _unlocks = unlocks ?? new();
    private readonly Dictionary<string, RandomLink> _links = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _lastIndex = new(StringComparer.OrdinalIgnoreCase);

    public bool IsOpen(string refKey) => _unlocks.IsOpened(refKey);

    public bool IsLocked(string refKey) => LockGate.Current(facts, refKey, _unlocks) != LockKind.None;

    public void Lock(string refKey) => _unlocks.MarkLocked(refKey);

    public void Unlock(string refKey) => _unlocks.MarkUnlocked(refKey);

    public PromptLock PeekLock(string refKey) => LockGate.Decide(facts, refKey, _unlocks).Access switch
    {
        LockAccess.Open => PromptLock.None,
        LockAccess.KeyUnlock => PromptLock.HasKey,
        LockAccess.Pick => PromptLock.Pickable,
        _ => PromptLock.Locked,
    };

    public static bool Pickable(LockKind kind) => kind is >= LockKind.Novice and <= LockKind.Master;

    public DoorOutcome Activate(string refKey, bool loadDoor)
    {
        switch (LockGate.Decide(facts, refKey, _unlocks).Access)
        {
            case LockAccess.Pick: return new(DoorAction.Lockpick);
            case LockAccess.Refused: return new(DoorAction.Refuse);
            case LockAccess.KeyUnlock: _unlocks.MarkUnlocked(refKey); break;
        }
        return Unlocked(refKey, loadDoor);
    }

    public void MarkPicked(string refKey) => Unlock(refKey);

    private DoorOutcome Unlocked(string refKey, bool loadDoor)
    {
        if (pickRandom is not null && _links.TryGetValue(refKey, out var link)) return Linked(link);
        if (loadDoor)
            return facts.Destination(refKey) is { } destination ? new(DoorAction.Teleport, destination) : new(DoorAction.Refuse);
        if (pickRandom is not null && facts.Destination(refKey) is null && facts.RandomDestinations(refKey) is { Count: > 0 } list)
            return Roll(refKey, list);
        var open = !_unlocks.IsOpened(refKey);
        _unlocks.SetOpened(refKey, open);
        return new(open ? DoorAction.Open : DoorAction.Close);
    }

    private static DoorOutcome Linked(RandomLink link) => new(DoorAction.Teleport, new DoorDestination(link.DoorKey, link.CellKey), link.Distance, link.Landing);

    private DoorOutcome Roll(string refKey, IReadOnlyList<string> list)
    {
        var self = facts.RandomSelf(refKey);
        var memory = self?.BaseKey ?? refKey;
        int? last = _lastIndex.TryGetValue(memory, out var index) ? index : null;
        if (RandomTeleportRule.Pick(list, facts.DoorSpace(refKey), last, facts.RandomCandidates, pickRandom!) is not { } target) return new(DoorAction.Refuse);
        _lastIndex[memory] = target.Index;
        var forward = new RandomLink(target.Door.RefKey, target.Door.CellKey, RandomTeleportRule.Distance(target.Door.BaseFlags), RandomTeleportRule.LandingAt(target.Door));
        _links[refKey] = forward;
        _links[target.Door.RefKey] = new RandomLink(refKey, self?.CellKey, RandomTeleportRule.Distance(self?.BaseFlags ?? 0), self is null ? null : RandomTeleportRule.LandingAt(self));
        return Linked(forward);
    }
}

public sealed class ScriptedDoorLocks(Func<DoorController?> doors, ContainerLedger ledger)
{
    public bool IsLocked(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        return doors() is { } controller ? controller.IsLocked(refKey) : ledger.IsLocked(refKey);
    }

    public void SetLocked(string refKey, bool locked)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return;
        if (doors() is { } controller)
        {
            if (locked) controller.Lock(refKey);
            else controller.Unlock(refKey);
            return;
        }
        if (locked) ledger.MarkLocked(refKey);
        else ledger.MarkUnlocked(refKey);
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
using global::System.IO;

public enum TravelKind { Refuse, EnterInterior, ReturnToExterior }

public readonly record struct TravelStep(TravelKind Kind, string? CellKey = null, string? ScenePath = null);

public sealed class InteriorSceneMap
{
    private readonly Dictionary<string, string> _scenes = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _scenes.Count;

    public static InteriorSceneMap Scan(string dir, Func<string, string>? localize = null)
    {
        var map = new InteriorSceneMap();
        if (!Directory.Exists(dir)) return map;
        foreach (var file in Directory.GetFiles(dir, "*.tscn"))
        {
            if (CompiledCellFormat.IsWorkFile(file)) continue;
            var cell = CompiledCellFormat.ReadCompiledCell(file);
            if (string.IsNullOrEmpty(cell.WorldspaceFormKey) && cell.CellFormKey is { Length: > 0 } key && !CompiledCellFormat.IsStale(cell) && !map._scenes.ContainsKey(Normalize(key)))
                map.Add(key, localize?.Invoke(file) ?? file);
        }
        return map;
    }

    public void Add(string cellKey, string scenePath) => _scenes[Normalize(cellKey)] = scenePath;

    private static string Normalize(string key)
    {
        var colon = key.IndexOf(':');
        return colon > 0 && uint.TryParse(key.AsSpan(0, colon), System.Globalization.NumberStyles.HexNumber, null, out var id) ? $"{id:X8}{key[colon..]}" : key;
    }

    public bool TryGet(string? cellKey, out string scenePath)
    {
        scenePath = "";
        return cellKey != null && _scenes.TryGetValue(Normalize(cellKey), out scenePath!);
    }
}
public sealed class WorldTravel(InteriorSceneMap map, Func<string, bool?>? isInteriorCell = null)
{
    private readonly Func<string, bool?> _isInterior = isInteriorCell ?? RadicleCellFacts.IsInterior;

    public InteriorSceneMap Map => map;
    public string? InteriorKey { get; private set; }
    public bool InInterior => InteriorKey != null;

    public TravelStep Plan(string? destinationCellKey)
    {
        if (map.TryGet(destinationCellKey, out var scene)) return new(TravelKind.EnterInterior, destinationCellKey, scene);
        if (!InInterior) return new(TravelKind.Refuse, destinationCellKey);
        return destinationCellKey != null && _isInterior(destinationCellKey) != false ? new(TravelKind.Refuse, destinationCellKey) : new(TravelKind.ReturnToExterior);
    }

    public void Apply(TravelStep step)
    {
        if (step.Kind == TravelKind.EnterInterior) InteriorKey = step.CellKey;
        else if (step.Kind == TravelKind.ReturnToExterior) InteriorKey = null;
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services.Placement;

public sealed record RandomDoorCandidate(string RefKey, string? CellKey, string? BaseKey, IReadOnlyList<string> BaseRandomList, byte BaseFlags, uint FormFlags, bool HasTeleport,
    Vec3? Position = null, Vec3? Rotation = null);

public readonly record struct RandomTeleportTarget(int Index, RandomDoorCandidate Door);

public readonly record struct RandomLanding(Vec3 Position, Vec3 Rotation);

public readonly record struct RandomLink(string DoorKey, string? CellKey, float Distance, RandomLanding? Landing = null);
public static class RandomTeleportRule
{
    public const byte AutomaticFlag = 0x02;
    public const uint ExcludedFormFlags = 0x800820;
    public const float DefaultDistance = 150f;
    public const float AutomaticDistance = 450f;

    public static float Distance(byte baseFlags) => (baseFlags & AutomaticFlag) != 0 ? AutomaticDistance : DefaultDistance;

    public static RandomLanding? LandingAt(RandomDoorCandidate door) =>
        door.Position is { } position && door.Rotation is { } rotation ? Landing(position, rotation, Distance(door.BaseFlags)) : null;
    public static RandomLanding Landing(Vec3 position, Vec3 rotation, float distance)
    {
        var rows = PlacementTransform.Rows(rotation.X, rotation.Y, rotation.Z, 1f);
        double forwardX = -rows[2], forwardY = rows[8];
        var length = Math.Sqrt(forwardX * forwardX + forwardY * forwardY);
        if (length < 1e-6) (forwardX, forwardY, length) = (0, 1, 1);
        var scale = distance / length;
        return new(new Vec3(position.X - (float)(forwardX * scale), position.Y - (float)(forwardY * scale), position.Z),
            new Vec3(rotation.X, rotation.Y, rotation.Z + MathF.PI));
    }

    public static bool Eligible(RandomDoorCandidate door, string space) =>
        (door.FormFlags & ExcludedFormFlags) == 0 && !door.HasTeleport && door.BaseRandomList.Contains(space, StringComparer.OrdinalIgnoreCase);
    public static RandomTeleportTarget? Pick(IReadOnlyList<string> list, string? space, int? lastIndex,
        Func<string, IReadOnlyList<RandomDoorCandidate>> candidates, Func<int, int> next)
    {
        if (space is null || list.Count == 0) return null;
        var visited = new bool[list.Count];
        for (var tried = 0; tried < list.Count; tried++)
        {
            var index = Math.Clamp(next(list.Count), 0, list.Count - 1);
            for (var draws = 1; visited[index]; draws++)
                index = draws < list.Count * 4 ? Math.Clamp(next(list.Count), 0, list.Count - 1) : Array.IndexOf(visited, false);
            visited[index] = true;
            var eligible = new List<RandomDoorCandidate>();
            foreach (var door in candidates(list[index]))
                if (Eligible(door, space)) eligible.Add(door);
            if (eligible.Count == 0 || index == lastIndex) continue;
            return new RandomTeleportTarget(index, eligible[Math.Clamp(next(eligible.Count), 0, eligible.Count - 1)]);
        }
        return null;
    }
}
}
