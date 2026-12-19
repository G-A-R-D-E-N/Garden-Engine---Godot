using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Lists;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal sealed class PackageMarkerStage(Node host, Node3D puppet, Func<string> actor, Func<PackageAnchor?> anchor) : IMarkerStage
{
    internal string? PlacedKey { get; set; }

    public string? AnchorKey
    {
        get
        {
            var key = PlacedKey ?? (anchor() is { } place ? PackageAnchorResolver.AnchorRefKey(actor(), place, host) : null);
            return key is null ? null : RuntimeFormKey.Normalize(key) ?? key;
        }
    }

    internal bool Visit(PackageIdleMarker idles, string key, string package)
    {
        PlacedKey = key;
        if (idles.Settle(this, PackageSeatOutcome.NoFurniture, PackageProcedureKind.UseIdleMarker, NpcLocoState.Use, actor(), package) is { } note) GD.Print(note);
        if (!idles.Holding) PlacedKey = null;
        return idles.Holding;
    }

    internal float StopAtPatrolPoint(PackageIdleMarker idles, string? key, string package, float floorSeconds)
    {
        if (key is not null && ActorEnableState.IsEnabled(key) && GameInteractionRecords.IdleMarker(key) is { Idles.Count: > 0 }) Visit(idles, key, package);
        return PatrolFacts.WaitSeconds(key, floorSeconds);
    }

    internal string? Replay(PackageIdleMarker idles, float delta, string package)
    {
        if (idles.Holding && AnchorKey is { } key && !ActorEnableState.IsEnabled(key))
        {
            End(idles);
            return null;
        }
        return idles.Tick(this, delta, actor(), package);
    }

    internal void End(PackageIdleMarker idles)
    {
        idles.Stop(this);
        PlacedKey = null;
    }

    public (Radicle.Interop.IdleMarkerRecord? Marker, Action Face) ReadMarker() =>
        AnchorKey is { } key ? (GameInteractionRecords.IdleMarker(key), () => Face(key)) : (null, static () => { });

    public bool PlayIdle(string idleKey) =>
        RadicleFormLookup.Idle(idleKey) is { } idle && ActorIdleClip.Entry(idle.AnimationFile) is not null
        && PapyrusActorIdleHost.PlayActorIdle(host, PapyrusSessionHost.IsPlayerReference, actor(), idleKey, clipOnly: true) && IdlePlaying;

    public bool IdlePlaying => puppet.GetNodeOrNull<ActorIdlePlayback>(ActorIdlePlayback.NodeName)?.Active == true;

    public void StopIdle()
    {
        if (GodotObject.IsInstanceValid(puppet)) ActorIdlePlayback.Stop(puppet);
    }

    public bool Pose(NpcLocoState pose) => puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName)?.Request(pose) == true;

    private void Face(string key)
    {
        if (PackageRefIndex.Find(host.GetTree().Root, key) is { } node) puppet.GlobalRotation = new Vector3(0, node.GlobalRotation.Y, 0);
    }
}
