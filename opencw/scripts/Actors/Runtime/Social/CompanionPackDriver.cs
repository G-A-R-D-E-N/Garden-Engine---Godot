using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Companions;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal static class CompanionPackDriver
{
    internal const string FollowersQuestEditorId = "Followers";
    internal const string WaitingValueEditorId = "WaitingForPlayer";
    internal const string RomanceValueEditorId = "CA_IsRomantic";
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
        _lastFavorRevision = -1;
        _favorSessionOwner = null;
        CompanionCommandHost.Clear();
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
        Action<string, string> handler = (reference, value) => OnValueChanged(runtimeKey, reference, value);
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

    private static long _lastFavorRevision = -1;
    private static string? _favorSessionOwner;

    internal static void SyncFavorFromOverlay(Node? scope, string refKey)
    {
        if (scope is null || !GodotObject.IsInstanceValid(scope)) return;
        var overlay = PapyrusRuntime.Find(scope)?.ActorRuntimeOverlay;
        if (overlay is null || overlay.FavorRevision == _lastFavorRevision) return;
        _lastFavorRevision = overlay.FavorRevision;
        if (overlay.IsDoingFavor(refKey) && !overlay.IsDoingFavorWorkshop(refKey))
        {
            if (CompanionCommandSession.Current.Enter(refKey))
                _favorSessionOwner = refKey;
        }
        else if (string.Equals(_favorSessionOwner, refKey, StringComparison.OrdinalIgnoreCase))
        {
            _favorSessionOwner = null;
            if (string.Equals(CompanionCommandSession.Current.ActiveCompanionRefKey, refKey, StringComparison.OrdinalIgnoreCase))
                CompanionCommandSession.Current.Cancel();
        }
    }

    private static void OnValueChanged(string runtimeKey, string reference, string value)
    {
        if (!Watched.TryGetValue(runtimeKey, out var watch)) return;
        if (!watch.Roster.IsCompanion(reference)) return;
        if (string.Equals(value, WaitingValue(), StringComparison.OrdinalIgnoreCase))
        {
            var waiting = IsWaiting(watch.Actors, watch.Overlay, reference);
            MirrorWaiting(watch.Roster, reference, waiting);
            if (waiting && watch.Scope is { } held && GodotObject.IsInstanceValid(held))
            {
                EndForced(held, reference);
                ReevaluateAfterCommand(reference, watch.Actors, allowWaiting: true);
            }
            return;
        }
        var reader = UiRecordSources.Current()?.Records;
        if (reader is null) return;
        if (RomanceValue(reader) is { } romanceKey && string.Equals(value, romanceKey, StringComparison.OrdinalIgnoreCase))
        {
            if (LiveValue(watch.Actors, watch.Overlay, reference, romanceKey) is { } romanced && double.IsFinite(romanced))
                CompanionAffinityStore.Current.SetRomanced(reference, romanced > 0.0);
            return;
        }
        if (NpcAffinity.Resolve(reader) is not { } affinityKey) return;
        if (!string.Equals(value, affinityKey, StringComparison.OrdinalIgnoreCase)) return;
        if (LiveValue(watch.Actors, watch.Overlay, reference, affinityKey) is not { } live || !double.IsFinite(live)) return;
        if (watch.Scope is not { } scope || !GodotObject.IsInstanceValid(scope)) return;
        var flightKey = runtimeKey + "|" + reference.ToLowerInvariant();
        if (!AffinityInFlight.Add(flightKey)) return;
        try
        {
            ApplyLiveValue(watch.Roster, reference, live);
        }
        finally
        {
            AffinityInFlight.Remove(flightKey);
        }
    }

    private static double? LiveValue(IActorStateService? actors, ActorValueOverlay overlay, string reference, string valueKey) =>
        actors is not null && actors.TryGetActorValue(reference, valueKey, out var entry) ? entry.CurrentValue : overlay.Get(reference, valueKey);

    internal static string? WaitingValue() => UiRecordSources.Current()?.Records.FindEditorId(WaitingValueEditorId, "AVIF");

    internal static string? RomanceValue(IRecordReader? reader = null) =>
        (reader ?? UiRecordSources.Current()?.Records)?.FindEditorId(RomanceValueEditorId, "AVIF");

    internal static bool IsWaiting(IActorStateService? actors, ActorValueOverlay overlay, string refKey) =>
        WaitingValue() is { } value && LiveValue(actors, overlay, refKey, value) > 0;

    internal static bool IsWaiting(Node? scope, string refKey) =>
        scope is not null && GodotObject.IsInstanceValid(scope) && PapyrusRuntime.Find(scope) is { } runtime
        && IsWaiting(runtime.Session?.Services?.ActorState, runtime.ActorValueOverlay, refKey);

    internal static void SetWaiting(IActorStateService? actors, string refKey, bool waiting)
    {
        if (actors is null || WaitingValue() is not { } value) return;
        if (!waiting && !(actors.TryGetActorValue(refKey, value, out var entry) && entry.CurrentValue > 0)) return;
        actors.SetActorValue(refKey, value, waiting ? 1 : 0);
    }

    private static void MirrorWaiting(CompanionRoster roster, string refKey, bool waiting)
    {
        if (roster.Current is not { } held || held.RefKey != refKey) return;
        var state = waiting ? CompanionState.Wait : CompanionState.Follow;
        if (held.State != state) roster.Configure(refKey, state, held.Distance, held.Stance);
        if (waiting && roster.Current is { Spot: null } && ActorRegistry.Find(refKey)?.Node is { } node && GodotObject.IsInstanceValid(node)
            && PlayerCellLocation.CellKeyOf(node) is { } cell)
            roster.SetSpot(refKey, new CompanionSpot(cell, (float)node.GlobalPosition.X, (float)node.GlobalPosition.Y, (float)node.GlobalPosition.Z));
    }

    /* Requires: main thread; only an empty roster adopts, and only a script teammate the Followers quest holds with follower packages, so a quest ally never takes the companion slot. */
    internal static void AdoptScriptFollower(CompanionRoster roster)
    {
        if (roster.Current is not null) return;
        foreach (var actor in ActorRegistry.Npcs())
        {
            var node = actor.Node;
            if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree() || actor.BaseKey.Length == 0 || !NpcPuppetMeta.IsAlive(node)) continue;
            if (ScriptRuntimeAccess.Of(node) is not { QuestAliases: { } aliases } runtime || !runtime.Teammates.IsScriptGranted(actor.RefKey)) continue;
            if (UiRecordSources.Current()?.Records.FindEditorId(FollowersQuestEditorId, "QUST") is not { } quest
                || PlanPackages(aliases, quest, actor.RefKey).Count == 0 || !SettlerCommands.CanAsk(node)) continue;
            if (!roster.Recruit(actor.RefKey, actor.BaseKey)) continue;
            EnsureProfile(actor.RefKey, actor.BaseKey);
            MirrorWaiting(roster, actor.RefKey, IsWaiting(node, actor.RefKey));
            SyncAffinity(runtime.Session?.Services?.ActorState, roster, actor.RefKey);
            return;
        }
    }

    internal static bool EnsureProfile(string refKey, string? baseKey = null, IRecordReader? reader = null)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        if (CompanionAffinityStore.Current.HasProfile(refKey)) return true;
        var resolvedBase = !string.IsNullOrWhiteSpace(baseKey)
            ? baseKey
            : ContainerLedger.Current.Companions.Current is { } held && string.Equals(held.RefKey, refKey, StringComparison.OrdinalIgnoreCase)
                ? held.BaseKey
                : ActorRegistry.Find(refKey)?.BaseKey;
        if (string.IsNullOrWhiteSpace(resolvedBase) || !GameLoader.TryParseKey(resolvedBase, out Radicle.Interop.FormKey key))
            return false;
        if (!PlayRecordAccess.TryReadRecords(
                records => records.Winner(key) is { } record
                    ? BaseScripts.Read(RecordEnvironmentAdapter.Of(records.Environment), record)
                    : new BaseScripts.Result(null, false),
                out var read,
                ex => GD.PushWarning($"[Companion] affinity profile for {resolvedBase} did not load: {ex.Message}")))
            return false;
        var script = read?.Scripts?.FirstOrDefault(item => string.Equals(item.Name, CompanionNpcScript.ScriptName, StringComparison.OrdinalIgnoreCase));
        if (script is null) return false;
        reader ??= UiRecordSources.Current()?.Records;
        var profile = BuildProfileFromScript(script, reader);
        CompanionAffinityStore.Current.RegisterProfile(refKey, profile);
        return true;
    }

    internal static CompanionAffinityProfile BuildProfileFromScript(ScriptEntry script, IRecordReader? reader)
    {
        var preferences = new Dictionary<string, AffinityReaction>(StringComparer.OrdinalIgnoreCase);
        var customWeights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        string? idolizedPerk = null;

        foreach (var property in script.Properties)
        {
            if (idolizedPerk is null && property.Type == "Object" && !property.None && !string.IsNullOrWhiteSpace(property.Value)
                && property.Name.Contains("perk", StringComparison.OrdinalIgnoreCase))
            {
                if (reader is null || string.Equals(reader.Signature(property.Value), "PERK", StringComparison.OrdinalIgnoreCase))
                    idolizedPerk = property.Value;
                continue;
            }
            if (string.Equals(property.Name, "EventData_Array", StringComparison.OrdinalIgnoreCase) && property.Elements is { } events)
            {
                foreach (var entry in events)
                    AddEventPreference(entry, reader, preferences, customWeights);
                continue;
            }
            if (idolizedPerk is null && string.Equals(property.Name, "ThresholdData_Array", StringComparison.OrdinalIgnoreCase) && property.Elements is { } thresholds)
                idolizedPerk = FindIdolizedPerk(thresholds, reader);
        }

        return new CompanionAffinityProfile(preferences, idolizedPerk, customWeights.Count > 0 ? customWeights : null);
    }

    private static void AddEventPreference(ScriptProperty entry, IRecordReader? reader,
        Dictionary<string, AffinityReaction> preferences, Dictionary<string, double> customWeights)
    {
        if (entry.Members is not { Count: > 0 } members) return;
        string? eventKey = null;
        double? numeric = null;
        var isReactionEnum = false;
        foreach (var member in members)
        {
            if (eventKey is null && member.Type is "Object" or "String" && !member.None && !string.IsNullOrWhiteSpace(member.Value)
                && (member.Name.Contains("event", StringComparison.OrdinalIgnoreCase) || member.Name.Contains("keyword", StringComparison.OrdinalIgnoreCase)))
            {
                eventKey = member.Value;
            }
            else if (numeric is null && member.Type is "Int" or "Float"
                && double.TryParse(member.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                && double.IsFinite(parsed))
            {
                numeric = parsed;
                isReactionEnum = member.Type == "Int" && Math.Abs(parsed) <= 2.0;
            }
        }
        if (eventKey is null || numeric is not { } value || value == 0.0) return;
        var reaction = isReactionEnum
            ? (AffinityReaction)Math.Clamp((int)Math.Round(value), (int)AffinityReaction.Hate, (int)AffinityReaction.Love)
            : value <= CompanionAffinityStore.DefaultHateDelta ? AffinityReaction.Hate
            : value < 0.0 ? AffinityReaction.Dislike
            : value >= CompanionAffinityStore.DefaultLoveDelta ? AffinityReaction.Love
            : AffinityReaction.Like;
        var editorId = reader?.EditorId(eventKey);
        RegisterEventKey(preferences, customWeights, eventKey, reaction, isReactionEnum ? null : value);
        if (!string.IsNullOrWhiteSpace(editorId))
        {
            RegisterEventKey(preferences, customWeights, editorId, reaction, isReactionEnum ? null : value);
            var trimmed = StripEventPrefix(editorId);
            if (!string.Equals(trimmed, editorId, StringComparison.OrdinalIgnoreCase))
                RegisterEventKey(preferences, customWeights, trimmed, reaction, isReactionEnum ? null : value);
        }
    }

    private static string StripEventPrefix(string editorId)
    {
        if (editorId.StartsWith("CA_CustomEvent_", StringComparison.OrdinalIgnoreCase)) return editorId["CA_CustomEvent_".Length..];
        if (editorId.StartsWith("CA_Event_", StringComparison.OrdinalIgnoreCase)) return editorId["CA_Event_".Length..];
        return editorId;
    }

    private static void RegisterEventKey(Dictionary<string, AffinityReaction> preferences,
        Dictionary<string, double> customWeights, string key, AffinityReaction reaction, double? customWeight)
    {
        preferences[key] = reaction;
        if (customWeight is { } weight) customWeights[key] = weight;
    }

    private static string? FindIdolizedPerk(IReadOnlyList<ScriptProperty> thresholds, IRecordReader? reader)
    {
        string? bestPerk = null;
        var bestScore = double.NegativeInfinity;
        foreach (var entry in thresholds)
        {
            if (entry.Members is not { Count: > 0 } members) continue;
            string? perk = null;
            var score = double.NegativeInfinity;
            foreach (var member in members)
            {
                if (member.Type == "Object" && !member.None && !string.IsNullOrWhiteSpace(member.Value)
                    && (member.Name.Contains("perk", StringComparison.OrdinalIgnoreCase)
                        || (reader is not null && string.Equals(reader.Signature(member.Value), "PERK", StringComparison.OrdinalIgnoreCase))))
                {
                    perk = member.Value;
                }
                else if (member.Type is "Int" or "Float"
                    && double.TryParse(member.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                    && double.IsFinite(parsed))
                {
                    score = parsed;
                }
            }
            if (perk is null) continue;
            if (bestPerk is null || score > bestScore)
            {
                bestPerk = perk;
                bestScore = score;
            }
        }
        return bestPerk;
    }

    internal static void ApplyLiveValue(CompanionRoster roster, string reference, double live)
    {
        EnsureProfile(reference);
        CompanionAffinityStore.Current.SetAffinity(reference, live, perkId => OpenCommonwealth.Services.Ui.Character.PlayerPerks.Current.Add(perkId));
        if (roster.Current!.Affinity == live) return;
        roster.SetAffinity(reference, live);
    }

    internal static AffinityEventResult? SendAffinityEvent(Node? scope, string eventId, double? nowGameHours = null)
    {
        if (string.IsNullOrWhiteSpace(eventId)) return null;
        var held = ContainerLedger.Current.Companions.Current;
        if (held is null && SquadRoster.Current.Count == 0) return null;
        if (SquadRoster.Current.Config.SharedAffinityEnabled && SquadRoster.Current.Count > 1)
        {
            SquadRuntime.PropagateAffinityFromPlayerAction(eventId, nowGameHours);
            return null;
        }
        if (held is null) return null;
        EnsureProfile(held.RefKey, held.BaseKey);
        var hours = nowGameHours ?? OpenCommonwealth.Lighting.EnvironmentController.Active?.Clock.TotalHours ?? 0.0;
        var result = CompanionAffinityStore.Current.SendAffinityEvent(
            held.RefKey,
            eventId,
            hours,
            grantPerk: perkId => OpenCommonwealth.Services.Ui.Character.PlayerPerks.Current.Add(perkId));
        if (result.BlockedByCooldown || result.Reaction == AffinityReaction.Neutral) return result;
        ContainerLedger.Current.Companions.SetAffinity(held.RefKey, result.NewAffinity);
        var runtime = scope is not null && GodotObject.IsInstanceValid(scope) ? PapyrusRuntime.Find(scope) : null;
        var reader = UiRecordSources.Current()?.Records;
        if (runtime?.Session?.Services?.ActorState is { } actors && reader is not null && NpcAffinity.Resolve(reader) is { } affinityKey)
            actors.SetActorValue(held.RefKey, affinityKey, result.NewAffinity);
        if (GameUI.Current is { } ui && GodotObject.IsInstanceValid(ui))
        {
            var verb = result.Reaction switch
            {
                AffinityReaction.Love => "loved",
                AffinityReaction.Like => "liked",
                AffinityReaction.Dislike => "disliked",
                AffinityReaction.Hate => "hated",
                _ => null,
            };
            if (verb is not null)
                ui.Hud?.Toasts.Post($"Companion {verb} that.", OpenCommonwealth.Services.Ui.Hud.ToastKind.Info);
            if (result.ThresholdCrossed)
                ui.Hud?.Toasts.Post($"Companion affinity: {result.NewThreshold}.", OpenCommonwealth.Services.Ui.Hud.ToastKind.Success);
        }
        return result;
    }

    internal static List<string> AliasPackagesOf(string questKey, int aliasId)
    {
        var reader = UiRecordSources.Current()?.Records;
        if (reader is null) return [];
        return new List<string>(reader.AliasPackages(questKey, aliasId));
    }

    internal static void AfterCommand(Node scope, CompanionMenuEntry entry, CompanionRoster roster, string refKey, string? displaced)
    {
        if (!GodotObject.IsInstanceValid(scope)) return;
        var runtime = PapyrusRuntime.Find(scope);
        var actors = runtime?.Session?.Services?.ActorState;
        if (runtime is not null)
            WatchAffinity(RuntimeKey(runtime), runtime.ActorValueOverlay, actors, roster, scope);
        if (entry is CompanionMenuEntry.Dismiss or CompanionMenuEntry.Wait) EndForced(scope, refKey);
        if (entry is CompanionMenuEntry.Follow or CompanionMenuEntry.Wait or CompanionMenuEntry.ComeWithMe or CompanionMenuEntry.Dismiss)
            SetWaiting(actors, refKey, entry == CompanionMenuEntry.Wait);
        if (entry == CompanionMenuEntry.Dismiss)
        {
            runtime?.Teammates.Set(refKey, false);
            if (SquadRoster.Current.IsInSquad(refKey))
                SquadRuntime.DismissMember(refKey);
        }
        if (entry == CompanionMenuEntry.ComeWithMe)
        {
            runtime?.Teammates.Recruit(refKey, displaced);
            SyncAffinity(actors, roster, refKey);
        }
        if (entry == CompanionMenuEntry.Follow) SyncAffinity(actors, roster, refKey);
        if (entry is CompanionMenuEntry.Dismiss or CompanionMenuEntry.Wait)
            ReevaluateAfterCommand(refKey, actors, allowWaiting: entry == CompanionMenuEntry.Wait);
    }

    internal static bool ReevaluateAfterCommand(string refKey, IActorStateService? actors, bool allowWaiting)
    {
        if (allowWaiting
            && ActorRegistry.Find(refKey)?.Node is { } node && GodotObject.IsInstanceValid(node)
            && node.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName) is { } runner)
        {
            runner.EvaluatePackageForCompanionCommand();
            return true;
        }
        return actors?.EvaluatePackages(refKey) == true;
    }

    internal static void SyncAffinity(IActorStateService? actors, CompanionRoster roster, string refKey, IRecordReader? reader = null)
    {
        reader ??= UiRecordSources.Current()?.Records;
        if (reader is null) return;
        var held = roster.IsCompanion(refKey) ? roster.Current : null;
        if (held is null) return;
        if (RomanceValue(reader) is { } romanceKey
            && actors is not null
            && actors.TryGetActorValue(refKey, romanceKey, out var romanceEntry)
            && double.IsFinite(romanceEntry.CurrentValue))
        {
            CompanionAffinityStore.Current.SetRomanced(refKey, romanceEntry.CurrentValue > 0.0);
        }
        if (NpcAffinity.Resolve(reader) is not { } affinityKey) return;
        var floor = NpcAffinity.DefaultOf(reader);
        if (floor is { } low && !double.IsFinite(low)) return;
        var affinity = StoredAffinity(actors, refKey, affinityKey) ?? HeldOrFloor(held.Affinity, floor);
        if (affinity is not { } value || !double.IsFinite(value)) return;
        if (!roster.SetAffinity(refKey, value) && roster.Current?.Affinity != value) return;
        EnsureProfile(refKey, held.BaseKey, reader);
        CompanionAffinityStore.Current.SetAffinity(refKey, value, perkId => OpenCommonwealth.Services.Ui.Character.PlayerPerks.Current.Add(perkId));
        actors?.SetActorValue(refKey, affinityKey, value);
    }

    private static double? StoredAffinity(IActorStateService? actors, string refKey, string affinityKey) =>
        actors is not null && actors.TryGetActorValue(refKey, affinityKey, out var entry) && double.IsFinite(entry.CurrentValue)
            ? entry.CurrentValue
            : null;

    private static double? HeldOrFloor(double? held, double? floor) =>
        held is { } value && double.IsFinite(value) ? value : floor;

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
        var itemKey = ReviveAid.ResolveReviveItem(reader, keyword => HasKeyword(puppet, keyword));
        if (string.IsNullOrWhiteSpace(itemKey) || PlayerItems.Current.CountOf(itemKey) <= 0) return false;
        var priorHealth = combat.State.Health;
        var priorLife = combat.State.Life;
        if (!combat.State.RestoreHealth(plan.Health, ActorLife.Alive)) return false;
        if (!ReviveAid.CommitRevive(plan, restored: true, PlayerItems.Current, itemKey))
        {
            if (priorHealth is { } health) combat.State.RestoreHealth(health, priorLife);
            return false;
        }
        combat.State.StaggerClock.Reset();
        ActorCombatPuppet.EndRagdoll(puppet);
        ActorCombatPuppet.RestoreAliveAnimations?.Invoke(puppet);
        NpcPickBody.RefitToStanding(puppet);
        NotifyHealedTeammate(puppet);
        SendAffinityEvent(puppet, CompanionAffinityStore.EventHealTeammate);
        return true;
    }

    // Requires: main thread; null when the downed actor takes a stimpak.
    internal static string? RepairKitName(Node3D puppet)
    {
        if (UiRecordSources.Current()?.Records is not { } reader
            || ReviveAid.NeedsRepairKit(reader, keyword => HasKeyword(puppet, keyword)) != true) return null;
        return ReviveAid.ResolveReviveItem(reader, _ => true) is { } kit
            ? reader.Name(kit) ?? reader.EditorId(kit) ?? "repair kit"
            : "repair kit";
    }

    private static bool HasKeyword(Node3D puppet, string keyword)
    {
        var refKey = puppet.HasMeta(NpcPuppetMeta.RefKeyMeta) ? puppet.GetMeta(NpcPuppetMeta.RefKeyMetaSn).AsString() : string.Empty;
        if (EngineLiveState.Store.Keywords?.Changed(refKey, keyword) is { } changed) return changed;
        var recorded = RecordedKeywords(puppet)?.Select(key => RecordKey.Format(key)).ToArray() ?? [];
        var held = ScriptRuntimeAccess.Of(puppet)?.Session?.ObjectMods?.Keywords(refKey, ObjectModStack.Self, recorded) ?? recorded;
        return held.Contains(keyword, StringComparer.OrdinalIgnoreCase);
    }

    // Invariant: the NPC's keywords follow its template flags; the furniture lookup covers actors with no NPC facts.
    private static IReadOnlyCollection<Radicle.Interop.FormKey>? RecordedKeywords(Node3D puppet)
    {
        var npcKey = puppet.GetMeta(NpcPuppetMeta.ResolvedMeta, puppet.GetMeta(NpcPuppetMeta.BaseKeyMeta, string.Empty)).AsString();
        if (GameLoader.TryParseKey(npcKey, out Radicle.Interop.FormKey npc)
            && PlayRecordAccess.TryReadRecords(records => RadicleNpcRecords.For(records).FactsOf(npc).Keywords, out var keywords,
                ex => GD.PushWarning($"[Companion] keywords for {npcKey} did not load: {ex.Message}"))
            && keywords is not null) return keywords;
        return FurnitureClipSource.ActorKeywords(puppet);
    }

    private static void NotifyHealedTeammate(Node3D puppet)
    {
        if (ScriptRuntimeAccess.Of(puppet)?.Session is not { } session
            || ActorRegistry.Player?.Node is not { } player
            || ScriptRuntimeAccess.OwnerOf?.Invoke(player, out var playerOwner) != true
            || ScriptRuntimeAccess.OwnerOf(puppet, out var teammate) != true) return;
        var args = new[] { PapyrusValue.FromObject(new EngineObjectReference(teammate) { ScriptType = "Actor" }) };
        Callable.From(() =>
        {
            if (ReferenceEquals(ScriptRuntimeAccess.Of(puppet)?.Session, session)) session.SendToReferenceAndAliases("OnPlayerHealTeammate", playerOwner, args);
        }).CallDeferred();
    }

    private static bool FormKeyComparerMatches(string quest, string questKey)
    {
        if (string.Equals(quest, questKey, StringComparison.OrdinalIgnoreCase)) return true;
        return GameLoader.TryParseKey(quest, out var left) && GameLoader.TryParseKey(questKey, out var right) && left == right;
    }
}
