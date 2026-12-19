using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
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
        return SettlerWorkshopPort.Current.CreateSettlementProvider(home, () => SettlersIn(bench, area, records), () => ObjectsIn(bench, area, records), id => SettlerName(id, records), () => PlayerSettlements.Current.All.Select(known => new SettlementInfo(known.Id, known.Name, Array.Empty<SettlementMetric>())).ToArray(), () => SupplyLineGate.CanAssign(records, perk => PlayerPerks.Current.RankOf(perk)));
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
        return new WorkshopSettlerCard(id, NameOf(actor, records, actor.Name.ToString()))
        {
            JobText = SettlerWorkshopPort.Current.JobWord(id),
            HomeId = home.Id,
            HomeName = home.Name,
            CanCommand = true,
            CanMove = settleable,
            MoveReason = settleable ? string.Empty : SettlerWorkshopPort.Current.NotAvailableText,
            CanCaravan = settleable,
            CaravanReason = settleable ? string.Empty : SettlerWorkshopPort.Current.NotAvailableText,
        };
    }

    public static string? SettlerName(string refKey, IRecordReader? records) => SettlerCommands.SettlerName(refKey, records);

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
        return new(formVar.AsString(), NameOf(bench, records, "Settlement"), Array.Empty<SettlementMetric>());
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
                objects.Add(new WorkObject(command.ObjectId, NameOf(item, records, item.Name.ToString()), command.RequiresActor, command.IsBed, command.AllowPlayerAssignment));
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
