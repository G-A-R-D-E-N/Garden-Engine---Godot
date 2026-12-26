using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

/* Requires: main thread only. */
public partial class TrespassWatch : Node
{
    public const string NodeName = "TrespassWatch";
    private const double PollSeconds = 0.5;

    private static TrespassWatch? _current;

    private double _wait;
    private string? _cell;
    private (Radicle.Interop.FormKey Key, int Rank, bool Public, bool HandChanged)? _owned;
    private Node3D? _handler;
    private TrespassWarnings _warnings = new();
    private bool _trespassing;

    public static bool Trespassing => _current is { } watch && GodotObject.IsInstanceValid(watch) && watch._trespassing;

    internal static bool Controls(Node puppet) =>
        _current is { } watch && GodotObject.IsInstanceValid(watch) && ReferenceEquals(watch._handler, puppet);

    [ModuleInitializer]
    internal static void Install() => ActorRegistry.Registered += Attach;

    private static void Attach(ActorIdentity actor)
    {
        if (actor is not { Kind: ActorKind.Player, Node: PlayerController player }) return;
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(player) || player.GetNodeOrNull(NodeName) is not null) return;
            player.AddChild(_current = new TrespassWatch { Name = NodeName });
        }).CallDeferred();
    }

    public override void _ExitTree()
    {
        Release();
        _trespassing = false;
        _cell = null;
    }

    public override void _Process(double delta)
    {
        if ((_wait += delta) < PollSeconds) return;
        var elapsed = _wait;
        _wait = 0;
        if (ActorRegistry.Player is not { } player || !GodotObject.IsInstanceValid(player.Node) || !player.Node.IsInsideTree()) return;
        LiveCrimeExpiry.Tick(player.RefKey);
        var cell = PlayerCellLocation.CellKey();
        if (!string.Equals(cell, _cell, StringComparison.OrdinalIgnoreCase))
        {
            _cell = cell;
            _owned = cell is null ? null : OwnedCell(cell);
            _trespassing = false;
            Release();
        }
        var trespassing = _owned is { } owned && TrespassRules.Trespasses(owned.Public, owned.HandChanged, PlayerOwnership.Allows(owned.Key, owned.Rank));
        if (trespassing && !_trespassing) Entered(player);
        _trespassing = trespassing;
        if (trespassing) React(player, RecordKey.Format(_owned!.Value.Key), elapsed);
        else Release();
    }

    private static (Radicle.Interop.FormKey, int, bool, bool)? OwnedCell(string cell) =>
        PlayRecordAccess.TryReadRecords<(Radicle.Interop.FormKey, int, bool, bool)?>(records =>
        {
            if (!GameLoader.TryParseKey(cell, out var key) || records.Winner(key) is not { } record || records.Info(record).Signature != "CELL") return null;
            var info = records.Environment.Cell(record);
            if (CellOwnership.From(info) is not { } owner) return null;
            var flags = (long)(info.Flags ?? 0);
            return (owner.Owner, owner.Rank ?? 0, Has(flags, TrespassRules.PublicAreaFlag), Has(flags, TrespassRules.HandChangedFlag));
        }, out var found, ex => GD.PushWarning($"TrespassWatch cell read failed: {ex.Message}")) ? found : null;

    private static bool Has(long flags, string name) =>
        Radicle.Interop.RecordFieldSchemaEx.ValueOf("CELL", "CELL\\Flags", name) is { } mask && (flags & mask) != 0;

    private void Entered(ActorIdentity player)
    {
        _warnings = new();
        if (!CombatThreat.PlayerTargeted() && GameText.Of("sTrespassing", "") is { Length: > 0 } text)
            GameUI.Current?.Hud?.Toasts.Post(text, ToastKind.Warning);
        var owner = RecordKey.Format(_owned!.Value.Key);
        var victim = ActorRegistry.Npcs().FirstOrDefault(npc => string.Equals(npc.NpcKey, owner, StringComparison.OrdinalIgnoreCase));
        var location = PlayerCellLocation.LocationOf(_cell!);
        PapyrusRuntime.Find(player.Node)?.Flow.QueueEngineStoryEvent("OnStoryTrespass", new[]
        {
            victim is null ? PapyrusValue.None : PapyrusValue.FromObject(new EngineObjectReference(victim.RefKey)),
            PapyrusValue.FromObject(new EngineObjectReference(PlayerIdentity.PlayerRefKey)),
            string.IsNullOrEmpty(location) ? PapyrusValue.None : PapyrusValue.FromObject(new EngineObjectReference(location) { ScriptType = "Location" }),
            PapyrusValue.FromInt(0),
        });
    }

    private void React(ActorIdentity player, string owner, double elapsed)
    {
        var factions = new RadicleActorFactions();
        bool Owner(ActorIdentity npc) => string.Equals(npc.NpcKey, owner, StringComparison.OrdinalIgnoreCase) || factions.Rank(npc.RefKey, owner) >= 0;
        var handler = _handler is null ? null : ActorRegistry.Npcs().FirstOrDefault(npc => ReferenceEquals(npc.Node, _handler));
        if (handler is null || !Free(handler))
        {
            Release();
            handler = ActorRegistry.Npcs()
                .Where(npc => Free(npc) && Detects(npc, player) && Owner(npc))
                .MinBy(npc => npc.Node.GlobalPosition.DistanceSquaredTo(player.Node.GlobalPosition));
            if (handler is null) return;
            _handler = handler.Node;
        }
        if (!Approached(handler.Node, player.Node.GlobalPosition)) return;
        if (!ReadWarnings(out var limit, out var interval)) return;
        switch (_warnings.Tick(elapsed, limit, interval))
        {
            case TrespassStep.Warn:
                CrimeLines.Say(player.Node, handler.RefKey, CrimeReactions.TrespassWarningLine);
                break;
            case TrespassStep.Alarm:
                Release();
                Alarm(handler, owner);
                break;
        }
    }

    private static bool Free(ActorIdentity npc) =>
        ActorDetection.IsActive(ActorCombat.Of(npc.Node), npc.Node)
        && !NpcCombatDriver.IsTeammate(npc.Node, npc.RefKey)
        && !NpcCombatDriver.Controls(npc.Node)
        && !NpcPuppetMeta.IsSceneBound(npc.Node, npc.RefKey)
        && npc.Node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName) is { AggroTarget: null, ForcedTarget: null, ParkedTarget: null }
        && npc.Node.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName) is not { IsAsleep: true };

    private static bool Detects(ActorIdentity npc, ActorIdentity player) =>
        npc.Node.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName) is { } perception
        && (perception.IsSeeing(player.RefKey) || perception.HasNoticed(player.RefKey));

    private static bool Approached(Node3D puppet, Vector3 player)
    {
        var walker = puppet.GetNodeOrNull<NavWalker>(NavService.WalkerName);
        var locomotion = puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName);
        var near = puppet.GlobalPosition.DistanceTo(player) <= TrespassRules.ApproachUnits / WorldScale.Fo4UnitsPerMeter;
        if (near)
        {
            walker?.Stop();
            locomotion?.SetVelocity(Vector3.Zero);
            NpcAnimation.TurnTo(puppet, player, out _);
            return true;
        }
        walker = NavService.WalkTo(puppet, player, locomotion?.WalkSpeed ?? NavWalker.DefaultSpeed,
            puppet.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName)?.Profile);
        locomotion?.SetVelocity(walker is null ? Vector3.Zero : new Vector3(walker.Speed, 0f, 0f));
        return false;
    }

    private static bool ReadWarnings(out int limit, out float interval)
    {
        var read = PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            return (Limit: GmstSettings.Int(reader, "iTrespassWarnings"), Seconds: GmstSettings.FloatOrNull(reader, "fAITrespassWarningTimer"));
        }, out var found, ex => GD.PushWarning($"TrespassWatch settings read failed: {ex.Message}"));
        limit = found.Limit ?? 0;
        interval = found.Seconds ?? 0f;
        return read && found is { Limit: not null, Seconds: not null };
    }

    private void Alarm(ActorIdentity handler, string owner)
    {
        var ledger = CrimeLedger.Current;
        if (!ledger.Events.Any(crime => crime.Kind == CrimeKind.Trespass && crime.Witnessed && string.Equals(crime.Ref, _cell, StringComparison.OrdinalIgnoreCase)))
            CrimeReactions.Raise(ledger.Report(CrimeKind.Trespass, owner, _cell!, 1, _cell!, witnessed: false));
        LiveCrimeAlarms.Engage(handler.RefKey, PlayerIdentity.PlayerRefKey);
    }

    private void Release()
    {
        if (_handler is null) return;
        if (GodotObject.IsInstanceValid(_handler) && !NpcCombatDriver.Controls(_handler))
        {
            _handler.GetNodeOrNull<NavWalker>(NavService.WalkerName)?.Stop();
            _handler.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName)?.SetVelocity(Vector3.Zero);
        }
        _handler = null;
    }
}
