using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal static class CompanionPackDriver
{
    internal const string FollowersQuestEditorId = "Followers";
    private const string Context = "companion command";

    private static readonly Dictionary<string, List<(string Package, object? Invocation)>> Invocations = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (ActorValueOverlay Overlay, Action<string, string> Handler, CompanionRoster Roster, IActorStateService? Actors, Node? Scope)> Watched = new(StringComparer.Ordinal);
    private static readonly HashSet<string> AffinityInFlight = new(StringComparer.Ordinal);

    private static string RuntimeKey(PapyrusRuntime runtime) => runtime.Name + "|" + runtime.GetInstanceId();

    private static string InvocationKey(Node scope, string refKey)
    {
        var runtime = PapyrusRuntime.Find(scope);
        return runtime is null ? refKey : RuntimeKey(runtime) + "|" + refKey;
    }

    private static bool TryGetInvocations(Node scope, string refKey, out List<(string Package, object? Invocation)> invocations)
    {
        invocations = new List<(string, object?)>();
        if (scope is null || !GodotObject.IsInstanceValid(scope)) return false;
        var runtime = PapyrusRuntime.Find(scope);
        var key = runtime is null ? refKey : RuntimeKey(runtime) + "|" + refKey;
        return Invocations.TryGetValue(key, out var held) && held.Count > 0 && (invocations = held) is not null;
    }

    internal static void ClearSession()
    {
        foreach (var (runtimeKey, watch) in Watched)
        {
            watch.Overlay.Changed -= watch.Handler;
            ResetInvocations(runtimeKey, watch.Scope);
        }
        Invocations.Clear();
        AffinityInFlight.Clear();
        Watched.Clear();
    }

    private static void ResetInvocations(string runtimeKey, Node? scope)
    {
        var prefix = runtimeKey + "|";
        var host = scope is not null && GodotObject.IsInstanceValid(scope) ? PapyrusRuntime.Find(scope)?.SceneHost : null;
        List<string> keys = new();
        foreach (var key in Invocations.Keys)
            if (key.StartsWith(prefix, StringComparison.Ordinal)) keys.Add(key);
        foreach (var key in keys)
        {
            var held = Invocations[key];
            Invocations.Remove(key);
            if (host is null) continue;
            var refKey = key[prefix.Length..];
            foreach (var (package, invocation) in held) host.EndPackage(package, refKey, invocation);
        }
    }

    internal static void WatchSession(PapyrusRuntime runtime)
    {
        var actors = runtime.Session?.Services?.ActorState;
        var runtimeKey = RuntimeKey(runtime);
        if (!Watched.TryGetValue(runtimeKey, out var current) || !ReferenceEquals(current.Overlay, runtime.ActorValueOverlay))
            ResetInvocations(runtimeKey, runtime);
        WatchAffinity(runtimeKey, runtime.ActorValueOverlay, actors, ContainerLedger.Current.Companions, runtime);
    }

    internal static void WatchAffinity(string runtimeKey, ActorValueOverlay overlay, IActorStateService? actors, CompanionRoster roster, Node? scope = null)
    {
        if (Watched.TryGetValue(runtimeKey, out var current) && ReferenceEquals(current.Overlay, overlay))
        {
            Watched[runtimeKey] = (overlay, current.Handler, roster, actors, scope ?? current.Scope);
            return;
        }
        UnwatchAffinity(runtimeKey);
        Action<string, string> handler = (reference, value) => OnAffinityChanged(runtimeKey, reference, value);
        overlay.Changed += handler;
        Watched[runtimeKey] = (overlay, handler, roster, actors, scope);
    }

    internal static void UnwatchAffinity(string runtimeKey)
    {
        ResetInvocations(runtimeKey, Watched.TryGetValue(runtimeKey, out var watch) ? watch.Scope : null);
        if (!Watched.TryGetValue(runtimeKey, out watch)) return;
        watch.Overlay.Changed -= watch.Handler;
        Watched.Remove(runtimeKey);
    }

    private static void OnAffinityChanged(string runtimeKey, string reference, string value)
    {
        if (!Watched.TryGetValue(runtimeKey, out var watch)) return;
        if (!watch.Roster.IsCompanion(reference)) return;
        var reader = UiRecordSources.Current()?.Records;
        if (reader is null || NpcAffinity.Resolve(reader) is not { } affinityKey) return;
        if (!string.Equals(value, affinityKey, StringComparison.OrdinalIgnoreCase)) return;
        if (LiveValue(watch, reference, affinityKey) is not { } live || !double.IsFinite(live)) return;
        if (watch.Scope is not { } scope || !GodotObject.IsInstanceValid(scope)) return;
        var flightKey = runtimeKey + "|" + reference.ToLowerInvariant();
        if (!AffinityInFlight.Add(flightKey)) return;
        try
        {
            ApplyLiveValue(watch, reader, reference, affinityKey, live, scope);
        }
        finally
        {
            AffinityInFlight.Remove(flightKey);
        }
    }

    private static double? LiveValue(
        (ActorValueOverlay Overlay, Action<string, string> Handler, CompanionRoster Roster, IActorStateService? Actors, Node? Scope) watch,
        string reference,
        string affinityKey)
    {
        if (watch.Actors is not null && watch.Actors.TryGetActorValue(reference, affinityKey, out var liveEntry))
            return liveEntry.CurrentValue;
        return watch.Overlay.Get(reference, affinityKey);
    }

    private static void ApplyLiveValue(
        (ActorValueOverlay Overlay, Action<string, string> Handler, CompanionRoster Roster, IActorStateService? Actors, Node? Scope) watch,
        IRecordReader reader,
        string reference,
        string affinityKey,
        double live,
        Node scope)
    {
        var stored = watch.Roster.Current!.Affinity;
        var floor = NpcAffinity.DefaultOf(reader);
        if (NpcAffinity.Adjust(stored, live - (stored ?? live), floor) is not { } adjusted || !double.IsFinite(adjusted)) return;
        var delta = adjusted - (stored ?? live);
        if (delta == 0 && stored is not null) return;
        if (!AdjustAffinity(scope, watch.Roster, reference, delta)) return;
        if (watch.Roster.Current!.Affinity != adjusted) return;
        if (watch.Actors is not null && watch.Actors.TryGetActorValue(reference, affinityKey, out var adjustedEntry) && adjustedEntry.CurrentValue != adjusted)
            watch.Actors.SetActorValue(reference, affinityKey, adjusted);
        ClampOverlay(watch, reader, reference, affinityKey, adjusted);
    }

    private static void ClampOverlay(
        (ActorValueOverlay Overlay, Action<string, string> Handler, CompanionRoster Roster, IActorStateService? Actors, Node? Scope) watch,
        IRecordReader reader,
        string reference,
        string affinityKey,
        double adjusted)
    {
        if (watch.Overlay.Get(reference, affinityKey) is not { } currentOverlay || currentOverlay == adjusted) return;
        var overlayFloor = NpcAffinity.DefaultOf(reader);
        if (NpcAffinity.Adjust(watch.Roster.Current!.Affinity, currentOverlay - watch.Roster.Current.Affinity!.Value, overlayFloor) is { } clamped && clamped == adjusted)
            watch.Overlay.Set(reference, affinityKey, adjusted);
    }

    internal static List<string> AliasPackagesOf(string questKey, int aliasId)
    {
        var reader = UiRecordSources.Current()?.Records;
        if (reader is null) return [];
        return new List<string>(reader.AliasPackages(questKey, aliasId));
    }

    internal static void AfterCommand(Node scope, CompanionMenuEntry entry, CompanionRoster roster, string refKey)
    {
        if (!GodotObject.IsInstanceValid(scope)) return;
        var runtime = PapyrusRuntime.Find(scope);
        var actors = runtime?.Session?.Services?.ActorState;
        if (runtime is not null)
            WatchAffinity(RuntimeKey(runtime), runtime.ActorValueOverlay, actors, roster, scope);
        if (entry is CompanionMenuEntry.ComeWithMe or CompanionMenuEntry.Dismiss)
        {
            runtime?.Teammates.Set(refKey, entry == CompanionMenuEntry.ComeWithMe);
            if (entry == CompanionMenuEntry.ComeWithMe) SyncAffinity(actors, roster, refKey);
        }
        if (entry == CompanionMenuEntry.Follow) SyncAffinity(actors, roster, refKey);
        if (entry == CompanionMenuEntry.Dismiss) EndForced(scope, refKey);
    }

    internal static void SyncAffinity(IActorStateService? actors, CompanionRoster roster, string refKey)
    {
        var reader = UiRecordSources.Current()?.Records;
        if (reader is null || NpcAffinity.Resolve(reader) is not { } affinityKey) return;
        var held = roster.IsCompanion(refKey) ? roster.Current : null;
        if (held is null) return;
        var floor = NpcAffinity.DefaultOf(reader);
        if (floor is { } low && !double.IsFinite(low)) return;
        var affinity = StoredAffinity(actors, refKey, affinityKey) ?? HeldOrFloor(held.Affinity, floor);
        if (affinity is not { } value || !double.IsFinite(value)) return;
        if (NpcAffinity.Adjust(held.Affinity, value - (held.Affinity ?? value), floor) is not { } adjusted || !double.IsFinite(adjusted)) return;
        if (!roster.SetAffinity(refKey, adjusted) && roster.Current?.Affinity != adjusted) return;
        actors?.SetActorValue(refKey, affinityKey, adjusted);
    }

    private static double? StoredAffinity(IActorStateService? actors, string refKey, string affinityKey) =>
        actors is not null && actors.TryGetActorValue(refKey, affinityKey, out var entry) && double.IsFinite(entry.CurrentValue)
            ? entry.CurrentValue
            : null;

    private static double? HeldOrFloor(double? held, double? floor) =>
        held is { } value && double.IsFinite(value) ? value : floor;

    internal static bool AdjustAffinity(Node scope, CompanionRoster roster, string refKey, double delta)
    {
        if (!GodotObject.IsInstanceValid(scope)) return false;
        var runtime = PapyrusRuntime.Find(scope);
        var actors = runtime?.Session?.Services?.ActorState;
        var reader = UiRecordSources.Current()?.Records;
        if (reader is null || NpcAffinity.Resolve(reader) is not { } affinityKey) return false;
        var held = roster.IsCompanion(refKey) ? roster.Current : null;
        if (held is null) return false;
        if (!double.IsFinite(delta)) return false;
        var current = HeldOrFloor(held.Affinity, null) ?? StoredAffinity(actors, refKey, affinityKey);
        if (NpcAffinity.Adjust(current, delta, NpcAffinity.DefaultOf(reader)) is not { } value) return false;
        if (!double.IsFinite(value)) return false;
        WriteAffinity(runtime, actors, roster, refKey, affinityKey, value, scope);
        return true;
    }

    private static void WriteAffinity(
        PapyrusRuntime? runtime,
        IActorStateService? actors,
        CompanionRoster roster,
        string refKey,
        string affinityKey,
        double value,
        Node scope)
    {
        roster.SetAffinity(refKey, value);
        actors?.SetActorValue(refKey, affinityKey, value);
        if (runtime is not null)
            WatchAffinity(RuntimeKey(runtime), runtime.ActorValueOverlay, actors, roster, scope);
    }

    internal static bool ForceFollowerPackages(Node scope, string refKey)
    {
        var runtime = PapyrusRuntime.Find(scope);
        var host = runtime?.SceneHost;
        var aliases = runtime is null ? null : ScriptRuntimeAccess.Of(scope)?.QuestAliases;
        if (host is null || aliases is null || !GameLoader.HasLoadOrder) return false;
        var reader = UiRecordSources.Current()?.Records;
        var questKey = reader?.FindEditorId(FollowersQuestEditorId, "QUST");
        if (questKey is null) return false;
        var plan = PlanPackages(aliases, questKey, refKey);
        if (plan.Count == 0) return TryGetInvocations(scope, refKey, out _);
        if (TryGetInvocations(scope, refKey, out var existing) && SamePackages(existing, plan)) return true;
        var key = InvocationKey(scope, refKey);
        var prior = Invocations.TryGetValue(key, out var heldPrior) ? new List<(string Package, object? Invocation)>(heldPrior) : null;
        var next = new List<(string Package, object? Invocation)>();
        foreach (var package in plan)
        {
            if (TakePrior(prior, package) is { } reused) next.Add(reused);
            else if (host.BeginPackage(Context, package, refKey) is { Applied: true } result) next.Add((package, result.Invocation));
        }
        if (prior is not null) EndUnplanned(host, refKey, prior, plan);
        if (next.Count == 0)
        {
            Invocations.Remove(key);
            return false;
        }
        Invocations[key] = next;
        return true;
    }

    private static List<string> PlanPackages(QuestAliasResolver aliases, string questKey, string refKey)
    {
        var plan = new List<string>();
        foreach (var slot in aliases.ActiveSlotsFor(refKey))
        {
            if (!FormKeyComparerMatches(slot.Quest, questKey)) continue;
            foreach (var package in AliasPackagesOf(questKey, slot.Alias))
                if (!plan.Contains(package)) plan.Add(package);
        }
        return plan;
    }

    private static bool SamePackages(List<(string Package, object? Invocation)> existing, List<string> plan)
    {
        if (existing.Count != plan.Count) return false;
        for (var index = 0; index < plan.Count; index++)
            if (!string.Equals(existing[index].Package, plan[index], StringComparison.Ordinal)) return false;
        return true;
    }

    private static (string Package, object? Invocation)? TakePrior(List<(string Package, object? Invocation)>? prior, string package)
    {
        if (prior is null) return null;
        var matched = prior.FindIndex(entry => string.Equals(entry.Package, package, StringComparison.Ordinal));
        if (matched < 0) return null;
        var held = prior[matched];
        prior.RemoveAt(matched);
        return held;
    }

    private static void EndUnplanned(SceneWorld host, string refKey, List<(string Package, object? Invocation)> prior, List<string> plan)
    {
        foreach (var (package, invocation) in prior)
            if (!plan.Contains(package)) host.EndPackage(package, refKey, invocation);
    }

    internal static void EndForced(Node? scope, string refKey)
    {
        if (scope is null || !GodotObject.IsInstanceValid(scope)) return;
        if (!TryGetInvocations(scope, refKey, out var invocations)) return;
        Invocations.Remove(InvocationKey(scope, refKey));
        var host = PapyrusRuntime.Find(scope)?.SceneHost;
        if (host is null) return;
        foreach (var (package, invocation) in invocations) host.EndPackage(package, refKey, invocation);
    }

    internal static bool IsBleedingOut(Node3D puppet) =>
        ActorCombat.Of(puppet)?.State is { IsEssentialDown: true, NoBleedoutRecovery: false };

    internal static bool TryUseStimpakRevive(Node3D puppet)
    {
        var combat = ActorCombat.Of(puppet);
        if (combat is null || !combat.State.IsEssentialDown || combat.State.NoBleedoutRecovery) return false;
        var reader = UiRecordSources.Current()?.Records;
        if (reader is null) return false;
        var plan = ReviveAid.Plan(combat.State.Health, combat.State.MaxHealth, ActorCombatPuppet.DownSettings());
        if (!plan.Revived) return false;
        var stimpakKey = ReviveAid.ResolveStimpak(reader);
        if (string.IsNullOrWhiteSpace(stimpakKey) || PlayerItems.Current.CountOf(stimpakKey) <= 0) return false;
        var priorHealth = combat.State.Health;
        var priorLife = combat.State.Life;
        if (!combat.State.RestoreHealth(plan.Health, ActorLife.Alive)) return false;
        if (!ReviveAid.CommitRevive(plan, restored: true, PlayerItems.Current, stimpakKey))
        {
            if (priorHealth is { } health) combat.State.RestoreHealth(health, priorLife);
            return false;
        }
        combat.State.StaggerClock.Reset();
        ActorCombatPuppet.EndRagdoll(puppet);
        ActorCombatPuppet.RestoreAliveAnimations?.Invoke(puppet);
        NpcPickBody.RefitToStanding(puppet);
        return true;
    }

    private static bool FormKeyComparerMatches(string quest, string questKey)
    {
        if (string.Equals(quest, questKey, StringComparison.OrdinalIgnoreCase)) return true;
        return GameLoader.TryParseKey(quest, out var left) && GameLoader.TryParseKey(questKey, out var right) && left == right;
    }
}
