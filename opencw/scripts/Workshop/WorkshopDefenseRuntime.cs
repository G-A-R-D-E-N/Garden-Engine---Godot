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
using OpenCommonwealth.Services.Papyrus.LiveState;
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
        TickRaid(bench, area, actors);
    }

    private void TickTurrets(Node3D bench, IReadOnlyList<ActorIdentity> actors)
    {
        var evaluator = Evaluator();
        var now = Time.GetTicksMsec() / 1000.0;
        foreach (var state in _states)
        {
            if (!state.IsTurret || IsDamaged(state.Id)) continue;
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
        var origin = turret.GlobalPosition + Vector3.Up * 1.1f;
        var aim = target.Node.GlobalPosition + Vector3.Up * 1.0f;
        var direction = (aim - origin).Normalized();
        var stagger = WeaponOf(shot.WeaponKey)?.StaggerMagnitude ?? 0;
        var launched = PlayerCombatActions.Projectiles is { } host
            && ProjectileHost.TryLaunchFromWeapon(
                new ProjectileLaunch(shot.WeaponKey, shot.TurretId, target.RefKey, (float)shot.Damage, origin, direction, WeaponRecords.ChannelsOf(shot.WeaponKey), stagger),
                host);
        if (!launched)
        {
            if (target.Kind == ActorKind.Player)
            {
                if (PlayerHealth.Target is PlayerVitalsTarget vitals) vitals.Change(TrackedActorValue.Health, -shot.Damage, DamageSource.Ranged);
            }
            else if (ActorCombat.Of(target.Node) is { } combat && !combat.State.IsDead)
                combat.Damage((float)shot.Damage, null, shot.WeaponKey, new ActorDamageSpec { StaggerMagnitude = stagger, HitDirection = direction, Proxy = true });
            CombatSounds.PlayImpact(target.Node, aim, shot.WeaponKey, null, target.NpcKey);
        }
        CombatSounds.PlayWeapon(turret, shot.WeaponKey, CombatSoundRules.FireCues(player: false));
    }

    private void TickRaid(Node3D bench, Func<Vector3, bool> area, IReadOnlyList<ActorIdentity> actors)
    {
        var settlementId = SettlementSim.KeyOf(bench);
        var hostiles = HostileActors(actors);
        var playerInArea = actors.Any(actor => actor.Kind == ActorKind.Player);
        if (settlementId.Length > 0 && SettlementAttackService.Current.IsUnderAttack(settlementId) && playerInArea && hostiles.Count == 0)
            SettlementAttackService.Current.ClearAttack(settlementId);
        var clock = EnvironmentController.Active?.Clock;
        if (clock is null || !_raidDays.Advance(clock.TotalHours)) return;
        var population = actors.Count(IsSettler);
        var evaluator = Evaluator();
        var rating = evaluator.Rating();
        if (settlementId.Length > 0 && SettlementAttackService.Current.ActiveOf(settlementId) is { } activeAttack)
        {
            if (!playerInArea)
                ResolveOffScreenAttack(bench, settlementId, rating.Total, population, activeAttack.AttackerStrength);
            return;
        }
        if (population == 0) return;
        var currentDay = clock.TotalHours / 24.0;
        var snapshot = settlementId.Length > 0 ? SettlementLiveStats.Current.Get(settlementId) : null;
        var food = snapshot?.Food ?? 0;
        var water = snapshot?.Water ?? 0;
        if (settlementId.Length > 0)
        {
            var triggered = SettlementAttackService.Current.TryTriggerDailyAttack(settlementId, food, water, rating.Total, population, currentDay, Random.Shared.NextDouble(), _settings?.AttackCooldownDays ?? SettlementAttackService.DefaultCooldownDays);
            if (triggered is null) return;
            _lastAttackDay = currentDay;
            GameUI.Current?.Hud?.Toasts.Post("Raiders attack the settlement.", ToastKind.Warning);
            if (playerInArea) return;
            ResolveOffScreenAttack(bench, settlementId, rating.Total, population, triggered.AttackerStrength);
            return;
        }
        if (ShouldUseLegacyRaidFallback(settlementId))
        {
            double? days = _lastAttackDay is { } last ? currentDay - last : null;
            var assessment = evaluator.AssessAttack(population, rating.Total, days, Random.Shared.NextDouble());
            if (!assessment.Triggered) return;
            _lastAttackDay = currentDay;
            var outcome = evaluator.ResolveRaid(rating.Total, hostiles.Count);
            GD.Print($"[Workshop] raid assessment triggered: chance={assessment.Chance} defense={rating.Total} attackers={hostiles.Count} captured={outcome.SettlementCaptured} loss={outcome.DefenderLossPoints}");
            if (outcome.SettlementCaptured) GameUI.Current?.Hud?.Toasts.Post("Settlement captured by raiders.", ToastKind.Warning);
            else GameUI.Current?.Hud?.Toasts.Post("Raiders attack the settlement.", ToastKind.Warning);
        }
    }

    internal static bool ShouldUseLegacyRaidFallback(string settlementId) => settlementId.Length == 0;

    private void ResolveOffScreenAttack(Node3D bench, string settlementId, double defense, int population, double attackerStrength)
    {
        var resourceIds = _states.Select(state => state.Id).ToArray();
        var resolved = SettlementAttackService.Current.ResolveOffScreen(settlementId, defense, population, attackerStrength, resourceIds);
        if (!resolved.DefendersWin)
        {
            ApplyRaidDamage(bench, resolved.DamagedObjectIds);
            GameUI.Current?.Hud?.Toasts.Post("Settlement suffered damage from raiders.", ToastKind.Warning);
        }
        else
        {
            GameUI.Current?.Hud?.Toasts.Post("Settlement defended against raiders.", ToastKind.Info);
        }
    }

    private static void ApplyRaidDamage(Node3D bench, IReadOnlyList<string> objectIds)
    {
        var actors = ScriptRuntimeAccess.Of(bench)?.Session?.Services?.ActorState;
        foreach (var objectId in objectIds)
        {
            NativeWorldState.Current.AddDamage(objectId, 100.0);
            if (DestructibleHost.TryFind(objectId, out var target))
                DestructibleHost.Damage(target, 100.0, DamageType.Ballistic, bypass: true, null);
            if (actors is not null)
            {
                foreach (var avName in new[] { SettlementResourceFacts.FoodAvEditorId, SettlementResourceFacts.WaterAvEditorId, SettlementResourceFacts.SafetyAvEditorId, SettlementResourceFacts.PowerAvEditorId })
                {
                    if (actors.ActorValueFormKey(avName) is { } avKey && actors.TryGetActorValue(objectId, avKey, out var entry) && entry.CurrentValue > 0)
                        actors.ModifyActorValue(objectId, avKey, OpenCommonwealth.Core.ActorValueModifierKind.Damage, -entry.CurrentValue);
                }
            }
        }
    }

    private static bool IsDamaged(string objectId) =>
        NativeWorldState.Current.DamageOf(objectId) > 0
        || NativeWorldState.Current.Destruction.Of(objectId) is not null
        || DestroyedReferences.Current.Contains(objectId);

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
        if (_evaluator is null || _builtRevision != BuiltObjectLedger.Current.Revision || _assignmentRevision != SettlerAssignments.Current.Revision || _powerRevision != WorkshopPowerGrid.Current.Revision || DamageChanged())
        {
            _settings = WorkshopDefenseSettings.Read(_reader);
            _states = WorkshopDefenseRecords.StatesOf(_reader, BuiltObjectLedger.Current, _items, SettlerAssignments.Current, InScope, IsDamaged);
            _evaluator = new WorkshopDefenseEvaluator(_settings, _states, GeneratedPower(), _evaluator, WorkshopPowerGrid.Current.IsPowered);
            _builtRevision = BuiltObjectLedger.Current.Revision;
            _assignmentRevision = SettlerAssignments.Current.Revision;
            _powerRevision = WorkshopPowerGrid.Current.Revision;
        }
        return _evaluator;
    }

    private bool DamageChanged()
    {
        foreach (var state in _states)
            if (state.Damaged != IsDamaged(state.Id)) return true;
        return false;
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
        var from = turret.GlobalPosition + Vector3.Up * 1.1f;
        var to = actor.Node.GlobalPosition + Vector3.Up * 1.0f;
        var distance = turret.GlobalPosition.DistanceTo(actor.Node.GlobalPosition) * WorldScale.Fo4UnitsPerMeter;
        var delta = to - from;
        var bearingDegrees = 0.0;
        var flat = new Vector3(delta.X, 0f, delta.Z);
        if (flat.LengthSquared() > 1e-6f)
        {
            var forward = -turret.GlobalBasis.Z;
            var flatForward = new Vector3(forward.X, 0f, forward.Z);
            if (flatForward.LengthSquared() > 1e-6f)
            {
                var dot = Math.Clamp(flatForward.Normalized().Dot(flat.Normalized()), -1.0, 1.0);
                bearingDegrees = Math.Acos(dot) * (180.0 / Math.PI);
            }
        }
        var hasLos = !hostile || !alive || HasLineOfSight(turret, from, to, actor.Node);
        return new DefenseTarget(actor.RefKey, distance, hostile, alive)
        {
            HasLineOfSight = hasLos,
            BearingDegrees = bearingDegrees,
        };
    }

    private static bool HasLineOfSight(Node3D turret, Vector3 from, Vector3 to, Node3D targetNode)
    {
        if (turret.GetWorld3D()?.DirectSpaceState is not { } space) return true;
        var exclude = new Godot.Collections.Array<Rid>();
        CollectCollisionRids(turret, exclude);
        var query = PhysicsRayQueryParameters3D.Create(from, to);
        query.Exclude = exclude;
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0) return true;
        if (!hit.TryGetValue("collider", out var colliderValue)) return false;
        var collider = colliderValue.AsGodotObject() as Node;
        return collider is not null && (collider == targetNode || targetNode.IsAncestorOf(collider));
    }

    private static void CollectCollisionRids(Node node, Godot.Collections.Array<Rid> rids)
    {
        if (node is CollisionObject3D body) rids.Add(body.GetRid());
        foreach (var child in node.GetChildren()) CollectCollisionRids(child, rids);
    }

    private static bool IsSettler(ActorIdentity actor) => actor.Kind == ActorKind.Npc && SettlerCommands.CanCommand(actor.Node);
}
}
