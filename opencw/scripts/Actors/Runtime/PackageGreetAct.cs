using Godot;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Lists;

namespace OpenCommonwealth;

internal sealed class PackageGreetAct
{
    private const ulong RetryMs = 5000;
    private const int MaxTries = 3;

    private string? _greeted;
    private string? _asking;
    private ulong _retryAt;
    private int _tries;
    private int _ask;
    private bool _ended;

    public void Reset()
    {
        _greeted = null;
        _ended = false;
        CancelAsk();
    }

    public void CancelAsk()
    {
        _asking = null;
        _ask++;
    }

    public void Ended() => _ended = true;

    public void PackageChanged()
    {
        if (!_ended) CancelAsk();
        _ended = false;
    }

    public Vector3? Step(Node runtimeScope, string actorRefKey, Node3D puppet, ActivePackage package)
    {
        if (!package.Greets || _greeted == package.Id) return null;
        if (package.GreetTopic is not { } topic)
        {
            if (!Due(package.Id)) return null;
            _tries++;
            NpcDialogue.TryBark(puppet, BarkKind.Greeting, NpcDialogue.BarkClockSeconds, () => _greeted = package.Id);
            return null;
        }
        if (ActorRegistry.Player?.Node is not { } player || !GodotObject.IsInstanceValid(player)) return null;
        bool walksToPlayer = WalksToPlayer(runtimeScope, actorRefKey, package);
        if (!walksToPlayer && package.Kind != PackageProcedureKind.Travel && package.GreetWait is { } wait
            && PackageAnchorResolver.Place(puppet, actorRefKey, wait, puppet.GlobalPosition) is { Inside: false } away)
        {
            CancelAsk();
            return away.Centre;
        }
        double reach = walksToPlayer && package.RadiusMeters > 0f ? package.RadiusMeters : NpcDialogue.CameraSettings.ProximityRangeValue;
        bool InReach() => !walksToPlayer && package.GreetPlayer is { } place && GodotObject.IsInstanceValid(player) && player.IsInsideTree()
            && PackageAnchorResolver.Place(puppet, actorRefKey, place, player.GlobalPosition) is { } held
                ? held.Inside
                : IsWithin(puppet, player, reach);
        if (!InReach())
        {
            CancelAsk();
            return walksToPlayer ? player.GlobalPosition : null;
        }
        var id = package.Id;
        if (!Due(id)) return null;
        var ask = _ask;
        if (PlayerDialogueCoordinator.ForceGreet(puppet, topic, () => ask == _ask && InReach(), () => _greeted = id)) _tries++;
        return null;
    }

    private bool Due(string id)
    {
        if (_asking != id) (_asking, _tries, _retryAt) = (id, 0, 0);
        if (_tries >= MaxTries || Time.GetTicksMsec() < _retryAt) return false;
        _retryAt = Time.GetTicksMsec() + RetryMs;
        return true;
    }

    private static bool WalksToPlayer(Node runtimeScope, string actorRefKey, ActivePackage package) =>
        package.Kind == PackageProcedureKind.Travel && package.Anchor is { } anchor
            && PackageAnchorResolver.AnchorRefKey(actorRefKey, anchor, runtimeScope) is { } key
            && LiveFactionOwner.IsPlayer(RuntimeFormKey.Normalize(key) ?? key);

    private static bool IsWithin(Node3D puppet, Node3D player, double reach) =>
        GodotObject.IsInstanceValid(puppet) && puppet.IsInsideTree() && GodotObject.IsInstanceValid(player) && player.IsInsideTree()
            && puppet.GlobalPosition.DistanceTo(player.GlobalPosition) <= reach;
}

