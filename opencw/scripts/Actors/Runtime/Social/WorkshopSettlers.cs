using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public static class WorkshopSettlers
{
    private const string FormKeyMeta = "fo4_form_key";
    private static string[] ObjectGroups() => ["furniture", "activators", SettlerWorkshopPort.Current.BuiltObjectGroup];

    public static (ISettlementProvider Provider, Action Refresh) ProviderFor(Node3D bench, IRecordReader records)
    {
        var area = SettlerWorkshopPort.Current.WorkshopAreaOf(bench);
        var home = HomeOf(bench, records);
        if (bench.HasMeta(FormKeyMeta)) SettlerWorkshopPort.Current.NotePlayerSettlement(home.Id, home.Name);
        return SettlerWorkshopPort.Current.CreateSettlementProvider(home, () => SettlersIn(bench, area, records), () => ObjectsIn(bench, area, records), id => SettlerName(id, records), () => SettlerWorkshopPort.Current.KnownSettlements(), () => SupplyLineGate.CanAssign(records, perk => PlayerPerks.Current.RankOf(perk)));
    }

    public static WorkshopSettlerCard? CardOf(Node3D actor, Node3D bench, IRecordReader records)
    {
        if (!GodotObject.IsInstanceValid(actor) || !actor.IsInsideTree() || !GodotObject.IsInstanceValid(bench) || !actor.HasMeta(NpcPuppetMeta.RefKeyMeta)) return null;
        if (!SettlerCommands.CanCommand(actor) || !SettlerWorkshopPort.Current.WorkshopAreaOf(bench)(actor.GlobalPosition)) return null;
        var benchHome = HomeOf(bench, records);
        if (bench.HasMeta(FormKeyMeta)) SettlerWorkshopPort.Current.NotePlayerSettlement(benchHome.Id, benchHome.Name);
        using var refVar = actor.GetMeta(NpcPuppetMeta.RefKeyMeta);
        var id = refVar.AsString();
        var home = HomeFor(id, benchHome);
        var settleable = SettlerWorkshopPort.Current.KnownSettlements().Count(settlement => settlement.Id != home.Id) > 0
            && SettlerWorkshopPort.Current.Settleable(id, home.Id);
        var hasLocalLeader = SupplyLineGate.CanAssign(records, perk => PlayerPerks.Current.RankOf(perk));
        var canCaravan = settleable && hasLocalLeader;
        var caravanReason = !hasLocalLeader ? SupplyLineGate.LocalLeaderText : settleable ? string.Empty : SettlerWorkshopPort.Current.NotAvailableText;
        return new WorkshopSettlerCard(id, NameOf(actor, records, actor.Name.ToString()))
        {
            JobText = SettlerWorkshopPort.Current.JobWord(id),
            HomeId = home.Id,
            HomeName = home.Name,
            CanCommand = true,
            CanMove = settleable,
            MoveReason = settleable ? string.Empty : SettlerWorkshopPort.Current.NotAvailableText,
            CanCaravan = canCaravan,
            CaravanReason = caravanReason,
        };
    }

    public static string? SettlerName(string refKey, IRecordReader? records) => SettlerCommands.SettlerName(refKey, records);

    public static void RaiseCaravanTransfer(string settlerId, string destinationId) =>
        RaiseTransfer(settlerId, destinationId, SupplyLineGate.AssignCaravanActionEditorId);

    public static void RaiseHomeTransfer(string settlerId, string destinationId) =>
        RaiseTransfer(settlerId, destinationId, SupplyLineGate.AssignHomeActionEditorId);

    private static void RaiseTransfer(string settlerId, string destinationId, string actionEditorId)
    {
        if (ActorRegistry.Find(settlerId)?.Node is not { } node
            || ScriptRuntimeAccess.Of(node) is not { Session: { Services: { } services } session }
            || ScriptRuntimeAccess.OwnerOf?.Invoke(node, out var owner) != true
            || services.ScriptHostState.ReadCurrentLocation(destinationId) is not { } location
            || !PlayRecordAccess.TryReadRecords(
                records => records.FindEditorId(actionEditorId, "KYWD") is { } found ? RecordKey.Format(records.Info(found).FormKey) : null,
                out var keyword, ex => GD.PushWarning($"[Papyrus] {actionEditorId} read failed: {ex.Message}"))
            || keyword is null)
        {
            GD.PushWarning($"[Papyrus] OnWorkshopNPCTransfer not sent for {settlerId} to {destinationId}: no script session, location or keyword");
            return;
        }
        session.SendToReferenceAndAliases("OnWorkshopNPCTransfer", owner, [FormValue(location, "Location"), FormValue(keyword, "Keyword")]);
    }

    private static PapyrusValue FormValue(string key, string scriptType) =>
        PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(key)) { ScriptType = scriptType });

    private static SettlementInfo HomeFor(string settlerId, SettlementInfo benchHome)
    {
        var movedHomeId = SettlementRoutes.Current.HomeOf(settlerId);
        if (string.IsNullOrWhiteSpace(movedHomeId) || movedHomeId == benchHome.Id) return benchHome;
        var movedHome = SettlerWorkshopPort.Current.KnownSettlements().FirstOrDefault(settlement => settlement.Id == movedHomeId);
        return movedHome ?? new SettlementInfo(movedHomeId, movedHomeId, Array.Empty<SettlementMetric>());
    }

    private static SettlementInfo HomeOf(Node3D bench, IRecordReader records)
    {
        if (!GodotObject.IsInstanceValid(bench))
            return new("", "Settlement", Array.Empty<SettlementMetric>());
        using var formVar = bench.GetMeta(FormKeyMeta, bench.Name.ToString());
        var id = formVar.AsString();
        var name = NameOf(bench, records, "Settlement");
        if (SettlementLiveStats.Current.InfoOf(id) is { } live)
            return live with { Name = name };
        return new(id, name, Array.Empty<SettlementMetric>());
    }

    private static string NameOf(Node3D node, IRecordReader records, string fallback) =>
        SettlerCommands.ResolveRecordName(node, records, fallback);

    private static IReadOnlyList<SettlerInfo> SettlersIn(Node3D bench, Func<Vector3, bool> area, IRecordReader records)
    {
        if (!GodotObject.IsInstanceValid(bench) || bench.GetTree() is not { } tree) return [];
        var benchHomeId = HomeOf(bench, records).Id;
        var routes = SettlementRoutes.Current;
        var found = new List<(Node3D Actor, string Key, bool IsMarker)>();
        var puppets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in tree.GetNodesInGroup("actors"))
        {
            if (node is not Node3D actor || !GodotObject.IsInstanceValid(actor) || !actor.IsInsideTree() || actor.IsQueuedForDeletion()
                || !actor.HasMeta(NpcPuppetMeta.RefKeyMeta) || !area(actor.GlobalPosition) || !SettlerCommands.CanCommand(actor)) continue;
            using var refVar = actor.GetMeta(NpcPuppetMeta.RefKeyMeta);
            string key = refVar.AsString();
            bool isMarker = actor.IsInGroup(NpcPuppetMeta.MarkerGroup);
            if (!isMarker) puppets.Add(key);
            found.Add((actor, key, isMarker));
        }
        var result = new List<SettlerInfo>(found.Count);
        for (int i = 0; i < found.Count; i++)
        {
            var entry = found[i];
            if (!entry.IsMarker || !puppets.Contains(entry.Key))
                result.Add(new SettlerInfo(entry.Key, NameOf(entry.Actor, records, entry.Actor.Name.ToString()), routes.HomeOr(entry.Key, benchHomeId)));
        }
        return result;
    }

    internal static IReadOnlyList<WorkObject> ObjectsIn(Node3D bench, Func<Vector3, bool> area, IRecordReader records)
    {
        if (!GodotObject.IsInstanceValid(bench) || bench.GetTree() is not { } tree) return [];
        var objects = new List<WorkObject>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in ObjectGroups())
        {
            if (group.Length == 0) continue;
            foreach (var node in tree.GetNodesInGroup(group))
            {
                if (node is not Node3D item || item == bench || !GodotObject.IsInstanceValid(item) || !item.IsInsideTree() || item.IsQueuedForDeletion() || !area(item.GlobalPosition)) continue;
                if (SettlerWorkshopPort.Current.ReadWorkshopObject(ActivationTargets.From(item)) is not { } command || !(command.RequiresActor || command.IsBed) || !seen.Add(command.ObjectId)) continue;
                var job = command.Job;
                var rating = command.WorkRating;
                if (command.RequiresActor && item.HasMeta("fo4_base_form_key") && job == SettlerJob.Other && rating <= 0)
                {
                    var baseKey = item.GetMeta("fo4_base_form_key").AsString();
                    if (baseKey.Length > 0) (job, rating) = SettlementResourceFacts.JobOf(records, baseKey);
                }
                objects.Add(new WorkObject(command.ObjectId, NameOf(item, records, item.Name.ToString()), command.RequiresActor, command.IsBed, command.AllowPlayerAssignment, job, rating));
            }
        }
        return objects;
    }
}

internal static class ActorDeathCleanup
{
    [ModuleInitializer]
    internal static void Install() => ActorCombat.Dying += OnDying;

    private static void OnDying(Node puppet, ActorIdentity identity)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return;
        NpcDialogue.EndFor(puppet);
        if (puppet.GetNodeOrNull<NpcVoice>(NpcVoice.NodeName) is { } voice) voice.Stop();
        if (puppet.GetNodeOrNull<NpcFacing>(NpcFacing.NodeName) is { } facing) facing.Cancel();
        SettlerAssignments.Current.SettlerGone(identity.RefKey);
        SupplyLineGraph.Current.SettlerGone(identity.RefKey);
        SettlementRoutes.Current.SettlerGone(identity.RefKey);
        ProvisionerLegs.Current.Forget(identity.RefKey);
        SettlerCommands.EndFor(puppet);
    }
}
