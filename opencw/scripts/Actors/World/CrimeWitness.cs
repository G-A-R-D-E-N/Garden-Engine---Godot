using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Services;
using OpenCommonwealth.UI;
using Radicle.Interop;
using CombatReaction = Radicle.Interop.Native.CombatReaction;
using NpcTemplateReason = Radicle.Interop.Native.NpcTemplateReason;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;
using PickpocketSkillRule = OpenCommonwealth.Services.Ui.Trade.PickpocketSkills;
using RadicleKey = Radicle.Interop.FormKey;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal static class CrimeHostWiring
{
    /* Requires: runs once at assembly load; every seam is lazy, so nothing reads a record or a node until a crime is reported. */
    [ModuleInitializer]
    internal static void Install()
    {
        RecordCrimeFacts.DefaultNpcFaction = RadicleCrimeFactions.FactionOfKey;
        CrimeLedger.Current.Witnesses ??= new GodotWitnessSource();
        CrimeLedger.Current.Formula ??= CrimeLedger.BountyFor;
        ActivationDispatcher.Dispatched ??= TrespassHost.OnDispatched;
    }
}

public sealed class GodotWitnessSource : IWitnessSource
{
    private readonly CrimeWitnessService _service = new(RadicleCrimeFactions.FactionOfActor, CrimeWitnessService.IgnoresStealing);

    public IReadOnlyList<WitnessCandidate> Candidates() => _service.Candidates();
}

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
        foreach (var actor in ActorRegistry.Npcs())
        {
            var node = actor.Node;
            if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) continue;
            var detection = node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName);
            double range = detection?.Range ?? PerceptionProfile.DefaultSightRange;
            Vector3 eye = node.GlobalPosition + Vector3.Up * (detection?.EyeHeight ?? PerceptionMath.EyeHeight);
            double distance = eye.DistanceTo(aim);
            bool alive = NpcPuppetMeta.IsAlive(node) && NpcPuppetMeta.IsEnabled(node) && ActorCombat.Of(node)?.State.IsDead != true;
            bool asleep = node.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName) is { } runner && NpcSnapshots.Asleep(runner.Current, runner.Phase);
            bool lineOfSight = alive && !asleep && distance <= range && ActorDetection.CanSee(node, eye, aim, player.Node);
            string? faction = null;
            bool ignores = false;
            if (lineOfSight)
            {
                var baseKey = NpcPuppetMeta.BaseKeyOf(node);
                faction = _factionOfActor(actor.RefKey, baseKey.Length > 0 ? baseKey : actor.BaseKey);
                ignores = faction is not null && _ignoresStealing(faction);
            }
            candidates.Add(new WitnessCandidate(actor.RefKey, alive, asleep, distance, range, lineOfSight, faction, ignores));
        }
        return candidates;
    }

    internal static bool IgnoresStealing(string faction)
    {
        try { return UiRecordSources.Current()?.Records is { } reader && RecordCrimeFacts.IgnoresStealing(reader, faction); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }
}
