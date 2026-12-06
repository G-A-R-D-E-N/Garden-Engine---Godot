using System.Collections.Generic;
using System.Linq;
using System;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Services;
using RadicleKey = Radicle.Interop.FormKey;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

/* Requires: main thread only; one settler at a time is in the command state and the state ends when its node is freed or another conversation starts. */
public static class SettlerCommands
{
    private static readonly SettlerCommandService Service = new(SettlerWorkshopPort.Current.Assignments, SettlerWorkshopPort.Current.CompanionRoster);

    public static SettlerCommandSession Session => Service.Session;
    public static Func<bool> Sneaking { get => Service.Sneaking; set => Service.Sneaking = value; }
    public static CompanionActivation Companion => Service.Companion;
    public static IActivationHandler Handler => Service.Handler;
    public static SettlerFacts? FactsOf(Node3D settler) => Service.FactsOf(settler);
    public static bool CanAsk(Node3D npc) => Service.CanAsk(npc);
    public static bool CanCommand(Node3D settler) => Service.CanCommand(settler);
    public static bool Start(Node3D settler) => Service.Start(settler);
    public static bool Tick(Node3D settler, double seconds) => Service.Tick(settler, seconds);
    public static void EndFor(Node settler) => Service.EndFor(settler);
    public static void End() => Service.End();
}

public sealed class SettlerCommandService : ICompanionActivationHost
{
    private Node3D? _settler;
    private readonly CompanionRoster _roster;
    private readonly SettlerCommandActivation _settlerHandler;

    public SettlerCommandService(SettlerAssignments assignments, CompanionRoster roster)
    {
        _roster = roster ?? throw new ArgumentNullException(nameof(roster));
        Session = new SettlerCommandSession(assignments ?? throw new ArgumentNullException(nameof(assignments)));
        _settlerHandler = new SettlerCommandActivation(Session, target => Live() && TargetInArea(target) ? SettlerWorkshopPort.Current.ReadWorkshopObject(target) : null, Report);
        Companion = new CompanionActivation(_roster, this);
        Handler = new DelegateActivationHandler(
            target => Companion.Handles(target) || _settlerHandler.Handles(target),
            target => Companion.Handles(target) ? Companion.Activate(target) : _settlerHandler.Activate(target));
    }

    bool ICompanionActivationHost.CanOpen => true;
    bool ICompanionActivationHost.CanAsk(ActivationTarget target) => target.Handle is Node3D node && CanAsk(node);
    NpcRoute ICompanionActivationHost.RouteOf(ActivationTarget target) => RouteOf(target);
    void ICompanionActivationHost.Open(ActivationTarget target) => CompanionMenuHost.Open(target);

    public SettlerCommandSession Session { get; }
    public Func<bool> Sneaking { get; set; } = () => false;
    public CompanionActivation Companion { get; }
    public IActivationHandler Handler { get; }

    public SettlerFacts? FactsOf(Node3D settler)
    {
        var refKey = settler.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString();
        var actor = ActorOf(settler);
        if (actor is null || !actor.IsInsideTree() || actor.IsQueuedForDeletion() || IsDead(actor)) return null;
        if (ScriptsOf(settler, refKey) is not { } scripts) return null;
        var read = WorkshopNpcScript.Read(scripts);
        return read.HasScript ? new SettlerFacts(read.Commandable, InWorkshop: InBuildArea(actor), Companion: _roster.IsCompanion(refKey)) : null;
    }

    public bool CanAsk(Node3D npc)
    {
        var refKey = npc.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString();
        return CompanionRecruit.CanAsk(true, _roster, refKey)
            && CompanionNpcScript.IsPossibleCompanion(ScriptsOf(npc, refKey) ?? [], () => BaseScriptNames(npc));
    }

    /* Requires: main thread; the read reuses a held GameLoader.EnvLifetime read lock; an unreadable base record reads as no scripts. */
    private IReadOnlyList<string> BaseScriptNames(Node3D npc)
    {
        if (!GameLoader.TryParseKey(NpcPuppetMeta.BaseKeyOf(npc), out RadicleKey key)) return [];
        return SettlerWorkshopPort.Current.ReadBaseScriptNames(key);
    }

    private IReadOnlyList<ScriptAttachment>? ScriptsOf(Node3D puppet, string refKey)
    {
        if (refKey.Length == 0) return null;
        foreach (var node in puppet.GetTree().GetNodesInGroup(NpcPuppetMeta.MarkerGroup))
            if (node is Node3D marker && marker.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString() == refKey && marker.HasMeta(ScriptAttachments.MetadataKey))
                return ScriptAttachments.Parse(marker.GetMeta(ScriptAttachments.MetadataKey).AsString());
        return null;
    }

    private NpcRoute RouteOf(ActivationTarget target)
    {
        var sneaking = Sneaking();
        return target.Handle is Node3D node ? NpcInteraction.Route(NpcSnapshots.Read(node, sneaking), sneaking) : NpcRoute.Refused;
    }

    private Node3D? ActorOf(Node3D settler) =>
        settler.IsInGroup(NpcPuppetMeta.MarkerGroup)
            ? ActorRegistry.Find(settler.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString())?.Node
            : settler;

    public bool CanCommand(Node3D settler) => FactsOf(settler) is { Commandable: true, InWorkshop: true, Companion: false };

    public bool Start(Node3D settler)
    {
        if (ActorOf(settler) is not { } actor || FactsOf(actor) is not { } facts || !Session.Start(actor.GetMeta(NpcPuppetMeta.RefKeyMeta).AsString(), facts)) return false;
        if (_settler != actor)
        {
            if (_settler is { } previous && GodotObject.IsInstanceValid(previous)) previous.TreeExiting -= End;
            _settler = actor;
            actor.TreeExiting += End;
        }
        if (!actor.GetChildren().OfType<SettlerCommandClock>().Any(clock => !clock.IsQueuedForDeletion())) actor.AddChild(new SettlerCommandClock { Service = this });
        return true;
    }

    /* Requires: called every frame by the settler's SettlerCommandClock; false once the state is over so the clock frees itself. */
    public bool Tick(Node3D settler, double seconds)
    {
        if (!Live() || _settler != settler) return false;
        if (Session.Tick(seconds, () => InBuildArea(settler))) End();
        return Session.Active is not null;
    }

    private bool TargetInArea(ActivationTarget target) =>
        _settler is { } settler && target.Handle is Node3D node && GodotObject.IsInstanceValid(node)
        && node.IsInsideTree() && !node.IsQueuedForDeletion()
        && SettlerWorkshopPort.Current.InSameWorkshopArea(settler.GetTree(), settler.GlobalPosition, node.GlobalPosition);

    private bool InBuildArea(Node3D settler) =>
        SettlerWorkshopPort.Current.InWorkshopArea(settler.GetTree(), settler.GlobalPosition);

    private bool IsDead(Node settler) => ActorCombat.Of(settler)?.State.IsDead == true;

    public void EndFor(Node settler)
    {
        if (_settler == settler) End();
    }

    public void End()
    {
        if (_settler is { } actor && GodotObject.IsInstanceValid(actor)) actor.TreeExiting -= End;
        Session.Cancel();
        _settler = null;
    }

    private bool Live()
    {
        if (Session.Active is null) return false;
        if (_settler is { } node && GodotObject.IsInstanceValid(node) && !node.IsQueuedForDeletion() && !IsDead(node)) return true;
        End();
        return false;
    }

    private void Report(CommandResult result)
    {
        if (Session.Active is null) End();
        var records = SettlerWorkshopPort.Current.CurrentUiRecords();
        var text = SettlerWorkshopPort.Current.FormatCommandToast(result, id => WorkshopSettlers.SettlerName(id, records));
        if (text is not null) SettlerWorkshopPort.Current.PostInfoToast(text);
    }
}

/* Requires: main thread only; a child of the commanded settler that drives SettlerCommands.Tick and frees itself when the command state ends; it is freed with the settler. */
public partial class SettlerCommandClock : Node
{
    internal SettlerCommandService Service { get; set; } = null!;

    public override void _Process(double delta)
    {
        if (GetParent() is not Node3D settler || !Service.Tick(settler, delta)) QueueFree();
    }
}

public static class SettlerAssignmentPolicy
{
    public static ActivePackage? Apply(ActivePackage? scheduled, string? workObject, string? bed, Func<string, bool> resolves)
    {
        if (scheduled?.Kind == PackageProcedureKind.Sleep && bed is not null && resolves(bed))
            return new ActivePackage("assigned-bed", PackageProcedureKind.Sleep, new PackageAnchor(RefKey: bed));
        if (workObject is not null && scheduled?.Kind is null or PackageProcedureKind.Sandbox or PackageProcedureKind.Wander or PackageProcedureKind.Stay && resolves(workObject))
            return new ActivePackage("assigned-work", PackageProcedureKind.Travel, new PackageAnchor(RefKey: workObject));
        return scheduled;
    }
}

/* Requires: main thread only; a menu that is already open must not start dialogue; Talk and Trade are set by the player controller and the menu is the shared MessageBoxMenu, so only one is open at a time. */
public static class CompanionMenuHost
{
    public static Action<Node3D>? Talk { get; set; }

    public static Func<Node3D, bool>? Trade { get; set; }

    public static void Open(ActivationTarget target)
    {
        if (target.Handle is not Node3D npc) return;
        var roster = SettlerWorkshopPort.Current.CompanionRoster;
        var choices = SettlerWorkshopPort.Current.BuildCompanionMenu(roster, target.RefKey, SettlerCommands.CanAsk(npc), Trade is not null);
        if (SettlerWorkshopPort.Current.OpenMessageBox(choices, id => Choose((CompanionMenuEntry)id, target, npc)) == false)
            Talk?.Invoke(npc);
    }

    private static void Choose(CompanionMenuEntry entry, ActivationTarget target, Node3D npc)
    {
        if (!GodotObject.IsInstanceValid(npc) || !npc.IsInsideTree()) return;
        if (entry == CompanionMenuEntry.Talk)
        {
            Talk?.Invoke(npc);
            return;
        }
        if (entry == CompanionMenuEntry.Trade)
        {
            if (Trade?.Invoke(npc) != true) SettlerWorkshopPort.Current.PostInfoToast("That did not work.");
            return;
        }
        var roster = SettlerWorkshopPort.Current.CompanionRoster;
        var possible = target.BaseKey.Length > 0 && SettlerCommands.CanAsk(npc);
        if (!SettlerWorkshopPort.Current.ApplyCompanionCommand(entry, roster, target.RefKey, target.BaseKey, possible, out var notice))
        {
            SettlerWorkshopPort.Current.PostInfoToast("That did not work.");
            return;
        }
        if (notice is { } text) SettlerWorkshopPort.Current.PostInfoToast(text);
    }
}

public static class WorkshopSettlers
{
    private const string FormKeyMeta = "fo4_form_key";
    private const string BaseKeyMeta = "fo4_base_form_key";
    private static string[] ObjectGroups() => ["furniture", "activators", SettlerWorkshopPort.Current.BuiltObjectGroup];

    public static (ISettlementProvider Provider, Action Refresh) ProviderFor(Node3D bench, IRecordReader records)
    {
        var area = SettlerWorkshopPort.Current.WorkshopAreaOf(bench);
        var home = HomeOf(bench, records);
        if (bench.HasMeta(FormKeyMeta)) SettlerWorkshopPort.Current.NotePlayerSettlement(home.Id, home.Name);
        return SettlerWorkshopPort.Current.CreateSettlementProvider(home, () => SettlersIn(bench, area, records, home.Id), () => ObjectsIn(bench, area, records), id => SettlerName(id, records));
    }

    public static WorkshopSettlerCard? CardOf(Node3D actor, Node3D bench, IRecordReader records)
    {
        if (!SettlerCommands.CanCommand(actor) || !SettlerWorkshopPort.Current.WorkshopAreaOf(bench)(actor.GlobalPosition)) return null;
        var home = HomeOf(bench, records);
        var id = actor.GetMeta(NpcPuppetMeta.RefKeyMeta).AsString();
        return new WorkshopSettlerCard(id, NameOf(actor, records, actor.Name.ToString()))
        {
            JobText = SettlerWorkshopPort.Current.JobWord(id),
            HomeId = home.Id,
            HomeName = home.Name,
            CanCommand = true,
            CanMove = false,
            MoveReason = SettlerWorkshopPort.Current.NotAvailableText,
            CanCaravan = false,
            CaravanReason = SettlerWorkshopPort.Current.NotAvailableText,
        };
    }

    public static string? SettlerName(string refKey, IRecordReader? records) =>
        ActorRegistry.Find(refKey)?.Node is { } node && records is not null ? NameOf(node, records, node.Name.ToString()) : null;

    private static SettlementInfo HomeOf(Node3D bench, IRecordReader records) =>
        new(bench.GetMeta(FormKeyMeta, bench.Name.ToString()).AsString(), NameOf(bench, records, "Settlement"), Array.Empty<SettlementMetric>());

    private static string NameOf(Node3D node, IRecordReader records, string fallback)
    {
        if (!GameLoader.TryParseKey(node.GetMeta(BaseKeyMeta, "").AsString(), out var key)) return fallback;
        return SettlerWorkshopPort.Current.ReadRecordName(records, key, fallback);
    }

    private static IReadOnlyList<SettlerInfo> SettlersIn(Node3D bench, Func<Vector3, bool> area, IRecordReader records, string homeId)
    {
        var found = new List<(Node3D Actor, string Key)>();
        foreach (var node in bench.GetTree().GetNodesInGroup("actors"))
        {
            if (node is not Node3D actor || !GodotObject.IsInstanceValid(actor) || actor.IsQueuedForDeletion()
                || !area(actor.GlobalPosition) || !SettlerCommands.CanCommand(actor)) continue;
            found.Add((actor, actor.GetMeta(NpcPuppetMeta.RefKeyMeta).AsString()));
        }
        var puppets = found.Where(f => !f.Actor.IsInGroup(NpcPuppetMeta.MarkerGroup)).Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        var settlers = found
            .Where(f => !f.Actor.IsInGroup(NpcPuppetMeta.MarkerGroup) || !puppets.Contains(f.Key))
            .Select(f => new SettlerInfo(f.Key, NameOf(f.Actor, records, f.Actor.Name.ToString()), homeId))
            .ToList();
        return settlers;
    }

    internal static IReadOnlyList<WorkObject> ObjectsIn(Node3D bench, Func<Vector3, bool> area, IRecordReader records)
    {
        var objects = new List<WorkObject>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in ObjectGroups())
        {
            if (group.Length == 0) continue;
            foreach (var node in bench.GetTree().GetNodesInGroup(group))
            {
                if (node is not Node3D item || item == bench || !GodotObject.IsInstanceValid(item) || item.IsQueuedForDeletion() || !area(item.GlobalPosition)) continue;
                if (SettlerWorkshopPort.Current.ReadWorkshopObject(ActivationTargets.From(item)) is not { } command || !(command.RequiresActor || command.IsBed) || !seen.Add(command.ObjectId)) continue;
                objects.Add(new WorkObject(command.ObjectId, NameOf(item, records, item.Name.ToString()), command.RequiresActor, command.IsBed, command.AllowPlayerAssignment));
            }
        }
        return objects;
    }
}
