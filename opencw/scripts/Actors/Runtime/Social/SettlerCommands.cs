using System.Collections.Generic;
using System.Linq;
using System;
using Godot;
using OpenCommonwealth.Services.Companions;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Services;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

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
    internal static string? SettlerName(string refKey, IRecordReader? records) => Service.SettlerName(refKey, records);
    internal static string ResolveRecordName(Node3D node, IRecordReader records, string fallback) => SettlerCommandService.ResolveRecordName(node, records, fallback);
}

public sealed class SettlerCommandService : ICompanionActivationHost
{
    private const string BaseKeyMeta = "fo4_base_form_key";
    private Node3D? _settler;
    private readonly CompanionRoster _roster;
    private readonly SettlerCommandActivation _settlerHandler;

    public SettlerCommandService(SettlerAssignments assignments, CompanionRoster roster)
    {
        _roster = roster ?? throw new ArgumentNullException(nameof(roster));
        Session = new SettlerCommandSession(
            assignments ?? throw new ArgumentNullException(nameof(assignments)),
            SettlementRoutes.Current,
            SupplyLineGraph.Current);
        _settlerHandler = new SettlerCommandActivation(Session, target => Live() && TargetInArea(target) ? SettlerWorkshopPort.Current.ReadWorkshopObject(target) : null, Report);
        Companion = new CompanionActivation(_roster, this);
        Handler = new DelegateActivationHandler(
            target => Companion.HandlesTarget(target) || _settlerHandler.HandlesTarget(target),
            target => Companion.HandlesTarget(target) ? Companion.ActivateTarget(target) : _settlerHandler.ActivateTarget(target));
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
        if (!GodotObject.IsInstanceValid(settler)) return null;
        var refKey = settler.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString();
        var actor = ActorOf(settler);
        if (actor is null || !GodotObject.IsInstanceValid(actor) || !actor.IsInsideTree() || actor.IsQueuedForDeletion() || IsDead(actor)) return null;
        if (ScriptsOf(settler, refKey) is not { } scripts) return null;
        var read = WorkshopNpcScript.Read(scripts);
        return read.HasScript ? new SettlerFacts(read.Commandable, InWorkshop: InBuildArea(actor), Companion: _roster.IsCompanion(refKey)) : null;
    }

    public bool CanAsk(Node3D npc)
    {
        if (!GodotObject.IsInstanceValid(npc)) return false;
        var refKey = npc.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString();
        return CompanionRecruit.CanAsk(true, _roster, refKey)
            && CompanionNpcScript.IsPossibleCompanion(ScriptsOf(npc, refKey) ?? [], () => BaseScriptNames(npc));
    }

    private IReadOnlyList<string> BaseScriptNames(Node3D npc)
    {
        if (!GameLoader.TryParseKey(NpcPuppetMeta.BaseKeyOf(npc), out RadicleKey key)) return [];
        return SettlerWorkshopPort.Current.ReadBaseScriptNames(key);
    }

    private IReadOnlyList<ScriptAttachment>? ScriptsOf(Node3D puppet, string refKey)
    {
        if (refKey.Length == 0 || !GodotObject.IsInstanceValid(puppet) || puppet.GetTree() is not { } tree) return null;
        foreach (var node in tree.GetNodesInGroup(NpcPuppetMeta.MarkerGroup))
            if (node is Node3D marker && GodotObject.IsInstanceValid(marker) && marker.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString() == refKey && marker.HasMeta(ScriptAttachments.MetadataKey))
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

    public bool Tick(Node3D settler, double seconds)
    {
        if (!Live() || _settler != settler) return false;
        if (Session.Tick(seconds, () => InBuildArea(settler))) End();
        return Session.Active is not null;
    }

    private bool TargetInArea(ActivationTarget target) =>
        _settler is { } settler && GodotObject.IsInstanceValid(settler) && settler.IsInsideTree() && settler.GetTree() is { } tree
        && target.Handle is Node3D node && GodotObject.IsInstanceValid(node)
        && node.IsInsideTree() && !node.IsQueuedForDeletion()
        && SettlerWorkshopPort.Current.InSameWorkshopArea(tree, settler.GlobalPosition, node.GlobalPosition);

    private bool InBuildArea(Node3D settler) =>
        GodotObject.IsInstanceValid(settler) && settler.IsInsideTree() && settler.GetTree() is { } tree
        && SettlerWorkshopPort.Current.InWorkshopArea(tree, settler.GlobalPosition);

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
        var text = SettlerWorkshopPort.Current.FormatCommandToast(result, id => SettlerName(id, records));
        if (text is not null) SettlerWorkshopPort.Current.PostInfoToast(text);
    }

    internal string? SettlerName(string refKey, IRecordReader? records) =>
        ActorRegistry.Find(refKey)?.Node is { } node && records is not null ? ResolveRecordName(node, records, node.Name.ToString()) : null;

    internal static string ResolveRecordName(Node3D node, IRecordReader records, string fallback)
    {
        if (!GameLoader.TryParseKey(node.GetMeta(BaseKeyMeta, "").AsString(), out var key)) return fallback;
        return SettlerWorkshopPort.Current.ReadRecordName(records, key, fallback);
    }
}

public partial class SettlerCommandClock : Node
{
    internal SettlerCommandService Service { get; set; } = null!;

    public override void _Process(double delta)
    {
        if (GetParent() is not Node3D settler || !Service.Tick(settler, delta))
        {
            SetProcess(false);
            QueueFree();
        }
    }
}

public static class CompanionMenuHost
{
    public static Action<Node3D>? TalkHandler { get; set; }

    public static Func<Node3D, bool>? Trade { get; set; }

    public static Func<DestinationPickerController, bool>? OpenDestinationPicker { get; set; }

    public static void Open(ActivationTarget target)
    {
        if (target.Handle is not Node3D npc) return;
        var roster = SettlerWorkshopPort.Current.CompanionRoster;
        // Constraint: adopt a dialogue recruit (teammate flag only) into an empty roster; a quest ally must not replace the companion.
        if (roster.Current is null && target.BaseKey.Length > 0 && SettlerCommands.CanAsk(npc)
            && ScriptRuntimeAccess.Of(npc)?.Teammates.IsTeammate(target.RefKey) == true)
            roster.Recruit(target.RefKey, target.BaseKey);
        // Direct-activate bleedout revive prompt for any downed squadmate instead of burying it inside the command menu.
        if ((roster.IsCompanion(target.RefKey) || SquadRoster.Current.IsInSquad(target.RefKey)) && CompanionPackDriver.IsBleedingOut(npc))
        {
            if (CompanionPackDriver.TryUseStimpakRevive(npc))
                SettlerWorkshopPort.Current.PostInfoToast("Companion revived.");
            else
            {
                var kit = CompanionPackDriver.RepairKitName(npc) ?? "stimpak";
                SettlerWorkshopPort.Current.PostInfoToast($"Need a {kit} to revive companion.");
            }
            return;
        }
        IReadOnlyList<(string Label, int Id)> choices;
        if (SquadRoster.Current.Find(target.RefKey) is { } liteMember && liteMember.Role != SquadRole.Leader && !roster.IsCompanion(target.RefKey))
        {
            var liteList = new List<(string Label, int Id)> { ("Talk", (int)CompanionMenuEntry.Talk) };
            if (CompanionPackDriver.IsBleedingOut(npc))
                liteList.Add(("Revive (use stimpak)", (int)CompanionMenuEntry.Revive));
            liteList.Add(("Command", (int)CompanionMenuEntry.Command));
            if (Trade is not null)
                liteList.Add(("Trade", (int)CompanionMenuEntry.Trade));
            liteList.Add(liteMember.Order == SquadTacticalOrder.Hold
                ? ("Follow me", (int)CompanionMenuEntry.Follow)
                : ("Wait here", (int)CompanionMenuEntry.Wait));
            liteList.Add(($"Role: {liteMember.Specialty}", CycleSpecialtyChoiceId));
            liteList.Add(("Make Squad Leader", PromoteLeaderChoiceId));
            liteList.Add(("Squad resupply (stims & ammo)", SquadResupplyChoiceId));
            liteList.Add(("Dismiss", (int)CompanionMenuEntry.Dismiss));
            choices = liteList;
        }
        else
        {
            choices = SettlerWorkshopPort.Current.BuildCompanionMenu(roster, target.RefKey, SettlerCommands.CanAsk(npc), Trade is not null, SettlerWorkshopPort.Current.IsCompanionBleedingOut(target.RefKey));
            if (SquadRoster.Current.Find(target.RefKey) is { } squadMember)
            {
                choices = choices.Append(($"Role: {squadMember.Specialty}", CycleSpecialtyChoiceId)).ToArray();
                if (squadMember.Role != SquadRole.Leader)
                    choices = choices.Append(("Make Squad Leader", PromoteLeaderChoiceId)).ToArray();
                choices = choices.Append(("Squad resupply (stims & ammo)", SquadResupplyChoiceId)).ToArray();
            }
        }
        if (CompanionPackDriver.RepairKitName(npc) is { } kitName)
            choices = choices.Select(choice => choice.Id == (int)CompanionMenuEntry.Revive ? ($"Revive (use {kitName})", choice.Id) : choice).ToArray();
        if (SettlerWorkshopPort.Current.OpenMessageBox(choices, id => ChooseById(id, target, npc)) == false)
            TalkHandler?.Invoke(npc);
    }

    private const int PromoteLeaderChoiceId = 9001;
    private const int SquadResupplyChoiceId = 9002;
    private const int CycleSpecialtyChoiceId = 9003;

    private static void ChooseById(int id, ActivationTarget target, Node3D npc)
    {
        if (id == CycleSpecialtyChoiceId)
        {
            var next = SquadRuntime.CycleSpecialty(target.RefKey);
            var member = SquadRoster.Current.Find(target.RefKey);
            SettlerWorkshopPort.Current.PostInfoToast(member is null
                ? $"Squad role: {next}."
                : $"{member.DisplayName} role: {next}.");
            return;
        }
        if (id == PromoteLeaderChoiceId)
        {
            SquadRuntime.PromoteLeader(target.RefKey);
            return;
        }
        if (id == SquadResupplyChoiceId)
        {
            var medOps = SquadRuntime.DistributeSquadMedical();
            var ammoOps = SquadRuntime.TopUpSquadAmmo();
            var total = medOps.Count + ammoOps.Count;
            SettlerWorkshopPort.Current.PostInfoToast(total > 0
                ? $"Resupplied squad ({medOps.Count} med, {ammoOps.Count} ammo transfers)."
                : "Squad is already supplied (or player lacks stock).");
            return;
        }
        Choose((CompanionMenuEntry)id, target, npc);
    }

    private static void Choose(CompanionMenuEntry entry, ActivationTarget target, Node3D npc)
    {
        if (!GodotObject.IsInstanceValid(npc) || !npc.IsInsideTree()) return;
        if (IsReviveChoice(entry))
        {
            if (IsCompanion(target) && CompanionPackDriver.TryUseStimpakRevive(npc))
                SettlerWorkshopPort.Current.PostInfoToast("Companion revived.");
            else
                SettlerWorkshopPort.Current.PostInfoToast("That did not work.");
            return;
        }
        if (entry == CompanionMenuEntry.Talk)
        {
            TalkHandler?.Invoke(npc);
            return;
        }
        if (entry == CompanionMenuEntry.Command)
        {
            if (CompanionCommandSession.Current.Enter(target.RefKey))
                SettlerWorkshopPort.Current.PostInfoToast("Aim at a target and press Activate to issue a command.");
            return;
        }
        if (entry == CompanionMenuEntry.Trade)
        {
            if (Trade?.Invoke(npc) != true) SettlerWorkshopPort.Current.PostInfoToast("That did not work.");
            return;
        }
        if (entry == CompanionMenuEntry.Dismiss && TryOpenDismissPicker(target, npc))
            return;
        if (entry == CompanionMenuEntry.ComeWithMe && SquadRoster.Current.Config.Enabled && SquadRoster.Current.Config.MultiCompanionEnabled)
        {
            var outcome = SquadRuntime.RecruitNpc(npc, target.RefKey, target.BaseKey);
            var message = outcome == SquadRecruitOutcome.RecruitedAsFreeDogmeat
                ? "Dogmeat joined your squad (free slot)."
                : outcome == SquadRecruitOutcome.RecruitedAsLeader
                    ? "Companion joined as Squad Leader."
                    : outcome == SquadRecruitOutcome.RecruitedAsAlly
                        ? "Companion joined your squad."
                        : outcome == SquadRecruitOutcome.CapacityFull
                            ? "Your squad is full."
                            : "Could not recruit companion.";
            SettlerWorkshopPort.Current.PostInfoToast(message);
            return;
        }
        var roster = SettlerWorkshopPort.Current.CompanionRoster;
        if (entry == CompanionMenuEntry.Dismiss && SquadRoster.Current.IsInSquad(target.RefKey) && !roster.IsCompanion(target.RefKey))
        {
            SquadRuntime.DismissMember(target.RefKey);
            SettlerWorkshopPort.Current.PostInfoToast("Squadmate dismissed.");
            return;
        }
        if (entry is CompanionMenuEntry.Follow or CompanionMenuEntry.Wait && SquadRoster.Current.IsInSquad(target.RefKey) && !roster.IsCompanion(target.RefKey))
        {
            var order = entry == CompanionMenuEntry.Wait ? SquadTacticalOrder.Hold : SquadTacticalOrder.Follow;
            SquadRoster.Current.ApplyCommand(new SquadCommandRequest(SquadOwner.Local, true, order, MemberRefKey: target.RefKey));
            SettlerWorkshopPort.Current.PostInfoToast(entry == CompanionMenuEntry.Wait ? "Squadmate waiting here." : "Squadmate following.");
            return;
        }
        var possible = target.BaseKey.Length > 0 && SettlerCommands.CanAsk(npc);
        if (!SettlerWorkshopPort.Current.ApplyCompanionCommand(entry, roster, target.RefKey, target.BaseKey, possible, out var notice))
        {
            SettlerWorkshopPort.Current.PostInfoToast("That did not work.");
            return;
        }
        if (notice is { } text) SettlerWorkshopPort.Current.PostInfoToast(text);
    }

    private static bool TryOpenDismissPicker(ActivationTarget target, Node3D npc)
    {
        if (OpenDestinationPicker is not { } openPicker) return false;
        var settlements = SettlerWorkshopPort.Current.KnownSettlements();
        if (settlements.Count == 0) return false;
        var defaultHome = SettlementRoutes.Current.HomeOf(target.RefKey);
        var settled = false;
        var picker = CompanionDismissFlow.TryCreatePicker(
            settlements,
            defaultHome,
            destinationId =>
            {
                settled = true;
                CompleteDismiss(target, npc, destinationId);
                return new OpenCommonwealth.Services.Ui.Menus.ActionResult(true);
            });
        if (picker is null) return false;
        picker.Finished += ok =>
        {
            if (!ok && !settled)
                CompleteDismiss(target, npc, CompanionDismissFlow.FallbackHomeId(settlements, defaultHome));
        };
        return openPicker(picker);
    }

    private static void CompleteDismiss(ActivationTarget target, Node3D npc, string? destinationId)
    {
        if (!string.IsNullOrWhiteSpace(destinationId))
        {
            SettlementRoutes.Current.MoveHome(target.RefKey, destinationId, known: true);
            WorkshopSettlers.RaiseHomeTransfer(target.RefKey, destinationId);
        }
        var roster = SettlerWorkshopPort.Current.CompanionRoster;
        if (SquadRoster.Current.IsInSquad(target.RefKey) && !roster.IsCompanion(target.RefKey))
        {
            SquadRuntime.DismissMember(target.RefKey);
            SettlerWorkshopPort.Current.PostInfoToast("Squadmate dismissed.");
            return;
        }
        var possible = target.BaseKey.Length > 0 && SettlerCommands.CanAsk(npc);
        if (!SettlerWorkshopPort.Current.ApplyCompanionCommand(CompanionMenuEntry.Dismiss, roster, target.RefKey, target.BaseKey, possible, out var notice))
        {
            SettlerWorkshopPort.Current.PostInfoToast("That did not work.");
            return;
        }
        if (notice is { } text) SettlerWorkshopPort.Current.PostInfoToast(text);
    }

    private static bool IsReviveChoice(CompanionMenuEntry entry) => entry is CompanionMenuEntry.Revive;

    private static bool IsCompanion(ActivationTarget target) =>
        SettlerWorkshopPort.Current.CompanionRoster.IsCompanion(target.RefKey);
}
