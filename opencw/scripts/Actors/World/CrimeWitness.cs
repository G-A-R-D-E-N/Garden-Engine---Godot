using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public sealed class CrimeWitnessService : IWitnessSource
{
    private readonly Func<string, string, string?> _factionOfActor;
    private readonly Func<string, bool> _ignoresStealing;

    public CrimeWitnessService(Func<string, string, string?> factionOfActor, Func<string, bool> ignoresStealing)
    {
        _factionOfActor = factionOfActor ?? throw new ArgumentNullException(nameof(factionOfActor));
        _ignoresStealing = ignoresStealing ?? throw new ArgumentNullException(nameof(ignoresStealing));
    }

    /* Requires: main thread. The sight range and eye height are the actor's own ActorDetection values (UNVERIFIED placeholders there); line of sight and the crime faction are only read for an awake actor inside that range. */
    public IReadOnlyList<WitnessCandidate> Candidates()
    {
        var candidates = new List<WitnessCandidate>();
        var player = ActorRegistry.Player;
        if (player is null || !GodotObject.IsInstanceValid(player.Node) || !player.Node.IsInsideTree()) return candidates;
        Vector3 aim = player.Node.GlobalPosition + Vector3.Up * PerceptionMath.TargetHeight;
        bool sneaking = ActorPerception.IsTargetSneaking(player);
        foreach (var actor in ActorRegistry.Npcs())
        {
            var node = actor.Node;
            if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) continue;
            var detection = node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName);
            double range = detection?.Range ?? PerceptionProfile.DefaultSightRange;
            Vector3 eye = node.GlobalPosition + Vector3.Up * (detection?.EyeHeight ?? PerceptionMath.EyeHeight);
            double distance = eye.DistanceTo(aim);
            bool alive = NpcPuppetMeta.IsAlive(node) && NpcPuppetMeta.IsEnabled(node) && ActorCombat.Of(node)?.State.IsDead != true;
            bool asleep = node.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName) is { } runner && NpcSnapshots.Asleep(runner.Current, runner.CurrentPhase);
            bool lineOfSight = alive && !asleep && distance <= range && ActorDetection.CanSee(node, eye, aim, player.Node);
            string? faction = null;
            bool ignores = false;
            if (lineOfSight)
            {
                var baseKey = NpcPuppetMeta.BaseKeyOf(node);
                faction = _factionOfActor(actor.RefKey, baseKey.Length > 0 ? baseKey : actor.BaseKey);
                ignores = faction is not null && _ignoresStealing(faction);
            }
            bool unnoticed = sneaking
                && !string.Equals(detection?.AggroTarget, player.RefKey, StringComparison.OrdinalIgnoreCase)
                && node.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName) is { } perception
                && !perception.HasNoticed(player.RefKey);
            candidates.Add(new WitnessCandidate(actor.RefKey, alive, asleep, distance, range, lineOfSight, faction, ignores) { PlayerUnnoticed = unnoticed });
        }
        return candidates;
    }

    internal static bool IgnoresStealing(string faction)
    {
        try { return UiRecordSources.Current()?.Records is { } reader && RecordCrimeFacts.IgnoresStealing(reader, faction); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }
}
