namespace OpenCommonwealth
{
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;

public sealed class WorkshopDefenseRuntime
{
    private readonly IRecordReader _reader;
    private readonly IReadOnlyDictionary<string, WorkshopItem> _items;
    private readonly Dictionary<string, WeaponInfo?> _weapons = new(StringComparer.Ordinal);
    private WorkshopDefenseSettings? _settings;
    private WorkshopDefenseEvaluator? _evaluator;
    private IReadOnlyList<DefenseObjectState> _states = [];
    private long _builtRevision = -1;
    private long _assignmentRevision = -1;
    private long _powerRevision = -1;
    private double? _lastAttackDay;
    private readonly SettlementDayGate _raidDays = new();

    public void Invalidate() => _evaluator = null;

    public WorkshopDefenseRuntime(IRecordReader reader, IReadOnlyDictionary<string, WorkshopItem> items)
    {
        _reader = reader;
        _items = items;
    }

    public Func<BuiltObject, bool>? InScope { get; init; }

    public DefenseRating Rating() => Evaluator().Rating();

    public void Tick(Node3D bench, Func<Vector3, bool> area)
    {
        var actors = LiveActors(bench, area);
        TickTurrets(bench, actors);
        TickRaid(actors);
    }

    private void TickTurrets(Node3D bench, IReadOnlyList<ActorIdentity> actors)
    {
        var evaluator = Evaluator();
        var now = Time.GetTicksMsec() / 1000.0;
        foreach (var state in _states)
        {
            if (!state.IsTurret) continue;
            var node = NodeOf(bench, state.Id);
            if (node is null) continue;
            var targets = actors.Select(actor => TargetOf(node, actor)).ToList();
            var shot = evaluator.TryFire(state.Id, targets, now, WeaponOf);
            if (shot is null) continue;
            var target = actors.FirstOrDefault(actor => actor.RefKey == shot.TargetId);
            if (target is not null) Fire(shot, node, target);
        }
    }

    private void Fire(TurretShot shot, Node3D turret, ActorIdentity target)
    {
        var stagger = WeaponOf(shot.WeaponKey)?.StaggerMagnitude ?? 0;
        if (target.Kind == ActorKind.Player)
        {
            if (PlayerHealth.Target is PlayerVitalsTarget vitals) vitals.Change(TrackedActorValue.Health, -shot.Damage, DamageSource.Ranged);
        }
        else if (ActorCombat.Of(target.Node) is { } combat && !combat.State.IsDead)
            combat.Damage((float)shot.Damage, ActorRegistry.Player, shot.WeaponKey, new ActorDamageSpec { StaggerMagnitude = stagger, Proxy = true });
        CombatSounds.PlayWeapon(turret, shot.WeaponKey, CombatSoundRules.FireCues(player: false));
        CombatSounds.PlayImpact(target.Node, target.Node.GlobalPosition + Vector3.Up, shot.WeaponKey, null, target.NpcKey);
    }

    private void TickRaid(IReadOnlyList<ActorIdentity> actors)
    {
        var clock = EnvironmentController.Active?.Clock;
        if (clock is null || !_raidDays.Advance(clock.TotalHours)) return;
        var population = actors.Count(IsSettler);
        if (population == 0) return;
        var evaluator = Evaluator();
        var rating = evaluator.Rating();
        double? days = _lastAttackDay is { } last ? clock.TotalHours / 24.0 - last : null;
        var assessment = evaluator.AssessAttack(population, rating.Total, days, Random.Shared.NextDouble());
        if (!assessment.Triggered) return;
        _lastAttackDay = clock.TotalHours / 24.0;
        var attackers = HostileActors(actors);
        var outcome = evaluator.ResolveRaid(rating.Total, attackers.Count);
        GD.Print($"[Workshop] raid assessment triggered: chance={assessment.Chance} defense={rating.Total} attackers={attackers.Count} captured={outcome.SettlementCaptured} loss={outcome.DefenderLossPoints}");
        if (outcome.SettlementCaptured) GameUI.Current?.Hud?.Toasts.Post("Settlement captured by raiders.", ToastKind.Warning);
        else GameUI.Current?.Hud?.Toasts.Post("Raiders attack the settlement.", ToastKind.Warning);
    }

    internal WorkshopSettlement Strip(Node3D bench, Func<Vector3, bool> area)
    {
        var rating = Rating();
        return new WorkshopSettlement
        {
            Values = new Dictionary<SettlementStat, int>
            {
                [SettlementStat.Defense] = (int)Math.Round(rating.Total),
                [SettlementStat.Power] = GeneratedPower(),
                [SettlementStat.People] = LiveActors(bench, area).Count(IsSettler),
            },
            Alerts = rating.UnpoweredTurrets > 0 ? new HashSet<SettlementStat> { SettlementStat.Defense } : new HashSet<SettlementStat>(),
        };
    }

    private WorkshopDefenseEvaluator Evaluator()
    {
        if (_evaluator is null || _builtRevision != BuiltObjectLedger.Current.Revision || _assignmentRevision != SettlerAssignments.Current.Revision || _powerRevision != WorkshopPowerGrid.Current.Revision)
        {
            _settings = WorkshopDefenseSettings.Read(_reader);
            _states = WorkshopDefenseRecords.StatesOf(_reader, BuiltObjectLedger.Current, _items, SettlerAssignments.Current, InScope);
            _evaluator = new WorkshopDefenseEvaluator(_settings, _states, GeneratedPower(), _evaluator, WorkshopPowerGrid.Current.IsPowered);
            _builtRevision = BuiltObjectLedger.Current.Revision;
            _assignmentRevision = SettlerAssignments.Current.Revision;
            _powerRevision = WorkshopPowerGrid.Current.Revision;
        }
        return _evaluator;
    }

    internal int GeneratedPower()
    {
        var mine = BuiltObjectLedger.Current.All.Where(built => InScope?.Invoke(built) ?? true).ToList();
        return WorkshopPowerGrid.Current.LiveSupply(mine.Select(built => built.Token).ToHashSet(StringComparer.Ordinal))
            ?? WorkshopPowerGrid.Total(mine.Select(built => _items.TryGetValue(built.Recipe, out var item) ? Math.Max(0, item.Produces.Power) : 0));
    }

    private WeaponInfo? WeaponOf(string key) =>
        _weapons.TryGetValue(key, out var cached) ? cached : _weapons[key] = WorkshopDefenseRecords.ReadWeapon(_reader, key) ?? WeaponRecords.Of(key);

    private Node3D? NodeOf(Node3D bench, string token)
    {
        if (bench.GetTree() is not { } tree) return null;
        foreach (var node in tree.GetNodesInGroup(BuiltObjectGroups.BuiltGroup))
            if (node is Node3D spatial && spatial.HasMeta("fo4_form_key") && spatial.GetMeta("fo4_form_key").AsString() == token) return spatial;
        return null;
    }

    private static IReadOnlyList<ActorIdentity> LiveActors(Node3D bench, Func<Vector3, bool> area)
    {
        if (bench.GetTree() is not { } tree) return [];
        var actors = new List<ActorIdentity>();
        if (ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node) && player.Node.IsInsideTree() && !player.Node.IsQueuedForDeletion() && area(player.Node.GlobalPosition)) actors.Add(player);
        foreach (var node in tree.GetNodesInGroup(NpcPickBody.ActorsGroup))
        {
            if (node is not Node3D spatial || !GodotObject.IsInstanceValid(spatial) || !spatial.IsInsideTree() || spatial.IsQueuedForDeletion()) continue;
            using var refKey = spatial.GetMeta(NpcPuppetMeta.RefKeyMeta, "");
            if (ActorRegistry.Find(refKey.AsString()) is { } identity && identity.Kind == ActorKind.Npc && area(spatial.GlobalPosition) && !ActorDetection.IsDead(identity)) actors.Add(identity);
        }
        return actors;
    }

    private static IReadOnlyList<ActorIdentity> HostileActors(IReadOnlyList<ActorIdentity> actors)
    {
        var player = ActorRegistry.Player;
        if (player is null) return [];
        return actors.Where(actor => ActorRelations.Source.Between(player, actor) == ActorRelation.Enemy).ToList();
    }

    private static DefenseTarget TargetOf(Node3D turret, ActorIdentity actor)
    {
        var player = ActorRegistry.Player;
        var hostile = player is not null && ActorRelations.Source.Between(player, actor) == ActorRelation.Enemy;
        var alive = actor.Kind == ActorKind.Player ? PlayerHealth.Current is { } vitals && vitals.Health > 0 : !ActorDetection.IsDead(actor);
        var distance = turret.GlobalPosition.DistanceTo(actor.Node.GlobalPosition) * WorldScale.Fo4UnitsPerMeter;
        return new DefenseTarget(actor.RefKey, distance, hostile, alive);
    }

    private static bool IsSettler(ActorIdentity actor) => actor.Kind == ActorKind.Npc && SettlerCommands.CanCommand(actor.Node);
}
}
