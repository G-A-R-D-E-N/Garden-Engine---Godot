using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Lists;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal sealed class PackageMarkerStage(Node host, Node3D puppet, Func<string> actor, Func<PackageAnchor?> anchor) : IMarkerStage
{
    private Func<bool> _ownsPlayback = static () => false;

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

    public bool PlayIdle(string idleKey)
    {
        var played = RadicleFormLookup.Idle(idleKey) is { } idle && ActorIdleClip.Entry(idle.AnimationFile) is not null
            && PapyrusActorIdleHost.PlayActorIdle(host, PapyrusSessionHost.IsPlayerReference, actor(), idleKey, clipOnly: true) && IdlePlaying;
        if (played) _ownsPlayback = ActorIdlePlayback.Turns.Capture(puppet.GetInstanceId());
        return played;
    }

    public bool IdlePlaying => puppet.GetNodeOrNull<ActorIdlePlayback>(ActorIdlePlayback.NodeName)?.Active == true;

    public void StopIdle()
    {
        if (GodotObject.IsInstanceValid(puppet) && _ownsPlayback()) ActorIdlePlayback.Stop(puppet);
    }

    public bool Pose(NpcLocoState pose) => puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName)?.Request(pose) == true;

    public bool IsInCombat => GodotObject.IsInstanceValid(puppet) && puppet.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName)?.Brain.Engaged == true;

    public bool IsChild => GodotObject.IsInstanceValid(puppet) && PackageSeating.TraitsOf(puppet, actor()).IsChild;

    public bool CanPlayIdle(string idleKey)
    {
        if (RadicleFormLookup.Idle(idleKey) is not { } idle) return false;
        if (idle.Conditions is not { Count: > 0 } conditions) return true;
        var rules = new OpenCommonwealth.Services.Conditions.CtdaRule[conditions.Count];
        var inputs = new OpenCommonwealth.Services.Conditions.CtdaInput[conditions.Count];
        for (int i = 0; i < conditions.Count; i++)
        {
            var c = conditions[i];
            rules[i] = new(c.FlagsByte, c.ComparisonRaw, c.Function, c.RunOn, c.Reference);
            inputs[i] = new OpenCommonwealth.Services.Conditions.CtdaInput(false, 0, false, 0, 0, 0);
        }
        return OpenCommonwealth.Services.Conditions.CtdaEvaluator.Evaluate(rules, inputs).Verdict != OpenCommonwealth.Services.Conditions.CtdaVerdict.False;
    }

    private void Face(string key)
    {
        if (PackageRefIndex.Find(host.GetTree().Root, key) is { } node) puppet.GlobalRotation = new Vector3(0, node.GlobalRotation.Y, 0);
    }
}
