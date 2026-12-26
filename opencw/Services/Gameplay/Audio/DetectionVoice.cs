using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using ActorBodyPart = OpenCommonwealth.Services.Papyrus.Actors.ActorBodyPart;
using WorldScale = OpenCommonwealth.Services.WorldScale;

namespace OpenCommonwealth.Services.Audio;

/* Requires: main thread. A group is the actors fighting the same target that are not enemies of each other. */
internal static class DetectionVoice
{
    private sealed class Member(ActorIdentity actor, string target)
    {
        public ActorIdentity Actor { get; } = actor;
        public string Target { get; } = target;
        public string Group { get; set; } = "";
        public int State { get; set; }
        public bool Detected { get; set; }
        public bool Attacked { get; set; }
    }

    private static readonly Dictionary<string, Member> Members = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, int> Searches = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, int> Taunts = new(StringComparer.OrdinalIgnoreCase);
    private static int _session;
    private static int _timer;

    [ModuleInitializer]
    internal static void Install()
    {
        NpcCombatDriver.CombatStateChanged += OnCombatState;
        NpcCombatDriver.CombatTargetChanged += OnCombatState;
        ActorCombat.Hit += OnHit;
        ActorCombat.Dying += OnDying;
    }

    private static void OnDying(Node puppet, ActorIdentity dead)
    {
        if (puppet is not Node3D body || !Members.TryGetValue(dead.RefKey, out var fallen)) return;
        if (CombatVoice.Value("fCombatGroupMemberKilledCommentDistance") is { } units)
        {
            var reach = units / WorldScale.Fo4UnitsPerMeter;
            var witness = GroupOf(fallen).Where(m => m.State > 0 && Sees(m.Actor.Node, body, reach))
                .MinBy(m => m.Actor.Node.GlobalPosition.DistanceSquaredTo(body.GlobalPosition));
            if (witness is not null) Say(witness, SpeechSubtypes.AllyKilled);
        }
        Leave(dead.RefKey);
    }

    private static bool Sees(Node3D watcher, Node3D body, double reach)
    {
        if (watcher.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName) is not { } detection) return false;
        var eye = watcher.GlobalPosition + Vector3.Up * detection.EyeHeight;
        var aim = body.GlobalPosition + Vector3.Up * detection.TargetHeight;
        return eye.DistanceTo(aim) <= reach && ActorDetection.CanSee(watcher, eye, aim, body);
    }

    private static void ScheduleTaunt(string refKey, int taunt, double? seconds)
    {
        if (seconds is not { } delay || !Members.TryGetValue(refKey, out var member) || !GodotObject.IsInstanceValid(member.Actor.Node)) return;
        var session = _session;
        member.Actor.Node.GetTree().CreateTimer(delay, processAlways: false).Timeout += () =>
        {
            if (session != GameLoader.SessionId || Taunts.GetValueOrDefault(refKey) != taunt
                || !Members.TryGetValue(refKey, out var current) || current.State == 0 || !Alive(current.Actor)) return;
            var said = MayTaunt(current) && CombatVoice.Say(current.Actor.Node, SpeechSubtypes.Taunt, current.Target);
            ScheduleTaunt(refKey, taunt, said ? CombatVoice.Seconds(CombatSpeechGate.TauntElapsed) : CombatVoice.Seconds(CombatSpeechGate.TauntRetryMin, CombatSpeechGate.TauntRetryMax));
        };
    }

    private static bool MayTaunt(Member member) =>
        member.State == 1
        && member.Actor.Node.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName) is { Brain.Phase: CombatPhase.Pursue or CombatPhase.Attack }
        && ActorRegistry.Find(member.Target) is { } foe && !Down(foe)
        && (foe.Kind == ActorKind.Player || ActorCombat.Of(foe.Node)?.State.CanAct == true);

    private static void OnHit(ActorCombat combat, ActorIdentity? source, string? weapon, ActorBodyPart? part, float? mitigated, bool multiplied)
    {
        if (source is null) return;
        var victim = combat.Identity.RefKey;
        if (Members.TryGetValue(victim, out var hit) && hit.Target == source.RefKey) hit.Attacked = true;
        if (Members.TryGetValue(source.RefKey, out var hitter) && hitter.Target == victim) hitter.Attacked = true;
    }

    private static void OnCombatState(ActorIdentity actor, string? target, int state)
    {
        if (_session != GameLoader.SessionId)
        {
            _session = GameLoader.SessionId;
            Members.Clear();
            Searches.Clear();
            Taunts.Clear();
        }
        if (!Alive(actor))
        {
            Leave(actor.RefKey);
            return;
        }
        if (Members.TryGetValue(actor.RefKey, out var member) && !ReferenceEquals(member.Actor.Node, actor.Node))
            member = null;
        var joined = target is not null && member?.Target != target;
        if (target is not null && joined)
        {
            var carried = member?.State ?? 0;
            Leave(actor.RefKey);
            Members[actor.RefKey] = member = new Member(actor, target) { State = carried };
            var joining = member;
            var others = Members.Values.Where(other => other != joining && other.Target == target && Alive(other.Actor)).ToList();
            member.Group = SpeechGroups.KeyFor(member, others, other => other.Group, Enemies, $"group:{target}/{actor.RefKey}");
        }
        if (member is null) return;
        var group = GroupOf(member);
        var before = DetectionLines.Before(group.Where(m => m != member).Select(m => m.State).ToList(), member.State, joined);
        var was = member.State;
        member.State = state;
        if (was == 0 && state > 0)
        {
            Taunts[actor.RefKey] = ++_timer;
            ScheduleTaunt(actor.RefKey, _timer, CombatVoice.Seconds(CombatSpeechGate.TauntElapsed));
        }
        var after = DetectionLines.GroupState(group.Select(m => m.State));
        var foe = ActorRegistry.Find(member.Target);
        var lost = false;
        var noticed = false;
        if (state > 0 && actor.Node.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName) is { } perception)
        {
            lost = was == 0 && perception.FightState(member.Target, fleeing: false) is CombatMemoryState.Lost or CombatMemoryState.Dropped;
            noticed = perception.IsSeeing(member.Target) || perception.HasNoticed(member.Target);
            member.Detected |= noticed;
        }
        if (was > 0 && state != 1 && foe is not null && Down(foe))
        {
            Say(member, SpeechSubtypes.CombatToNormal);
            foreach (var other in group) Members.Remove(other.Actor.RefKey);
            Searches.Remove(member.Group);
            return;
        }
        var line = DetectionLines.For(before, after, lost, noticed, group.Any(m => m.Detected), group.Any(m => m.Attacked));
        if (line is not null)
        {
            var speaker = before > 0 && after != 1 && foe is not null ? Nearest(group, foe) ?? member : member;
            Say(speaker, line);
        }
        Reconcile(member.Group);
    }

    private static void Leave(string refKey)
    {
        if (Members.Remove(refKey, out var gone)) Reconcile(gone.Group);
    }

    private static List<Member> InGroup(string group) =>
        Members.Values.Where(member => member.Group == group && Alive(member.Actor)).ToList();

    // Invariant: a group holds a search timer exactly while it is searching.
    private static void Reconcile(string group)
    {
        var members = InGroup(group);
        var state = DetectionLines.GroupState(members.Select(m => m.State));
        if (state != 2) Searches.Remove(group);
        else if (!Searches.ContainsKey(group))
        {
            Searches[group] = ++_timer;
            ScheduleSearchLine(members.First(m => m.State == 2), _timer);
        }
        if (state != 0) return;
        foreach (var member in members) Members.Remove(member.Actor.RefKey);
    }

    private static bool Alive(ActorIdentity actor) =>
        GodotObject.IsInstanceValid(actor.Node) && actor.Node.IsInsideTree() && ActorCombat.Of(actor.Node)?.State.IsDead != true;

    private static bool Down(ActorIdentity foe) =>
        foe.Kind == ActorKind.Player ? PlayerHealth.Current is { Health: <= 0 } : ActorDetection.IsDead(foe);

    private static List<Member> GroupOf(Member member) =>
        InGroup(member.Group).Where(other => other == member || !Enemies(member, other)).ToList();

    private static bool Enemies(Member one, Member other) =>
        ActorRelations.Source.Between(one.Actor, other.Actor) == ActorRelation.Enemy
        || ActorRelations.Source.Between(other.Actor, one.Actor) == ActorRelation.Enemy;

    private static Member? Nearest(IEnumerable<Member> group, ActorIdentity foe) =>
        GodotObject.IsInstanceValid(foe.Node) && foe.Node.IsInsideTree()
            ? group.MinBy(m => m.Actor.Node.GlobalPosition.DistanceSquaredTo(foe.Node.GlobalPosition))
            : null;

    private static void Say(Member speaker, string code) =>
        CombatVoice.Say(speaker.Actor.Node, code, speaker.Target, owner: speaker.Group);

    private static void ScheduleSearchLine(Member anchor, int search)
    {
        if (CombatVoice.Seconds(CombatSpeechGate.DetectionIdleElapsed) is not { } seconds || !GodotObject.IsInstanceValid(anchor.Actor.Node)) return;
        var session = _session;
        anchor.Actor.Node.GetTree().CreateTimer(seconds, processAlways: false).Timeout += () =>
        {
            if (session != GameLoader.SessionId || Searches.GetValueOrDefault(anchor.Group) != search) return;
            var searching = InGroup(anchor.Group).Where(m => m.State == 2).ToList();
            if (searching.Count == 0)
            {
                Searches.Remove(anchor.Group);
                return;
            }
            Say(searching[Random.Shared.Next(searching.Count)], DetectionLines.Searching(searching.Any(m => m.Detected), searching.Any(m => m.Attacked)));
            ScheduleSearchLine(searching[0], search);
        };
    }
}
