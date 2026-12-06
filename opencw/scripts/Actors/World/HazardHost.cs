using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Services;
using Radicle.Interop;
using EffectOutcome = OpenCommonwealth.Services.Dialogue.EffectOutcome;
using RadicleKey = Radicle.Interop.FormKey;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

// Requires: main thread; Supports and Place run inside a native callback and never throw, Advance runs outside one because a death runs script events.
public sealed class HazardHost : IFormPlacer
{
    private sealed class LiveEffects : IMagicEffectRecords
    {
        public MagicEffectInfo? Of(string effectKey) =>
            PlayHost.TryReadRecords(records => new RecordMagicEffects(new RadicleRecordReader(records)).Of(effectKey), out var info, ex => GD.PushWarning($"HazardHost.LiveEffects.Of record read failed: {ex.Message}")) ? info : null;
    }

    private readonly HazardField _field = new(new LiveEffects(), WorldScale.UnitsPerMeter);
    private readonly HashSet<string> _told = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<(string Token, string Receiver, string BaseKey, ExplosionInfo Blast, Vector3 At)> _pending = new();
    private readonly Dictionary<string, (string BaseKey, int Id)> _spawned = new(StringComparer.Ordinal);
    private long _tokens;

    public int Live => _field.Count;

    public bool Contains(string token) =>
        _spawned.TryGetValue(token, out var spawn) && _field.Contains(spawn.BaseKey, spawn.Id)
        || _pending.Any(blast => blast.Token == token);

    public bool Supports(string baseFormKey)
        => PlayHost.TryReadRecords(records => new RadicleRecordReader(records).Signature(baseFormKey) is "HAZD" or "EXPL", out var hazard,
            ex => GD.PushWarning($"HazardHost.Supports record read failed: {ex.Message}")) && hazard;

    public string? Place(string receiverRefKey, string baseFormKey)
    {
        if (NifAnimationClipSource.NodeOf(receiverRefKey) is not { } node) return Told(baseFormKey, "receiver has no node");
        return PlaceAt(receiverRefKey, baseFormKey, node.GlobalPosition);
    }

    private string? PlaceAt(string receiverRefKey, string baseFormKey, Vector3 at)
    {
        if (ExplosionAt(receiverRefKey, baseFormKey, at) is { } detonated) return detonated;
        if (!PlayHost.TryReadRecords(records => ReadHazard(records, baseFormKey), out var read, ex => GD.PushWarning($"HazardHost.PlaceAt record read failed: {ex.Message}")))
            return Told(baseFormKey, GameLoader.HasLoadOrder ? "the record read failed" : "no load order");
        if (read.Failure is { } failure) return Told(baseFormKey, failure);
        var info = read.Info!;
        try
        {
            var spawned = _field.Spawn(baseFormKey, info, new System.Numerics.Vector3((float)at.X, (float)at.Y, (float)at.Z), read.Effects!);
            if (spawned.Id is null) return Told(baseFormKey, string.Join("; ", spawned.Skipped.DefaultIfEmpty("refused")));
            Say($"{baseFormKey}/spawn", $"{baseFormKey} radius {info.Radius} unit(s) = {_field.RadiusMeters(info):0.###} m (unit UNVERIFIED)");
            var token = $"hazard-{++_tokens}";
            _spawned[token] = (baseFormKey, spawned.Id.Value);
            Prune();
            return token;
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or ArgumentException or ObjectDisposedException or InvalidOperationException)
        {
            return Told(baseFormKey, ex.Message);
        }
    }

    private static (HazardInfo? Info, IReadOnlyList<ConsumableEffect>? Effects, string? Failure) ReadHazard(RecordSource records, string baseFormKey)
    {
        var reader = new RadicleRecordReader(records);
        if (HazardRecords.Read(reader, baseFormKey) is not { } info) return (null, null, "the hazard record is unreadable");
        var effects = info.SpellKey is { } spell ? new RadicleAlchEffects(records.Environment).ReadSpell(spell) : null;
        if (effects is null) return (null, null, "the hazard spell is missing or unreadable");
        return (info, effects, null);
    }

    // Requires: main thread outside the lock; the link is read under the EnvLifetime read lock, then Place takes the lock itself.
    private string? PlaceFromExplosion(string explosionBaseKey, string receiverRefKey, Vector3 at)
    {
        var hazard = PlayHost.TryReadRecords(records => ExplosionRecords.PlacedHazard(new RadicleRecordReader(records), PlacedObjectOf, explosionBaseKey), out var placed, ex => GD.PushWarning($"HazardHost.PlaceFromExplosion record read failed: {ex.Message}")) ? placed : null;
        return hazard is null ? Told(explosionBaseKey, "the explosion places no hazard") : PlaceAt(receiverRefKey, hazard, at);
    }

    private string? ExplosionAt(string receiverRefKey, string baseFormKey, Vector3 at)
    {
        if (!PlayHost.TryReadRecords(records =>
            {
                var reader = new RadicleRecordReader(records);
                return reader.Signature(baseFormKey) is "EXPL" ? ExplosionRecords.Read(reader, baseFormKey) : null;
            }, out var explosion, ex => GD.PushWarning($"HazardHost.ExplosionAt record read failed: {ex.Message}"))
            || explosion is not { } blast) return null;
        var token = $"explosion-{++_tokens}";
        _pending.Enqueue((token, receiverRefKey, baseFormKey, blast, at));
        return token;
    }

    private void Detonate(string receiverRefKey, string baseFormKey, ExplosionInfo explosion, Vector3 at)
    {
        var placer = ActorRegistry.Find(receiverRefKey);
        var here = new System.Numerics.Vector3((float)at.X, (float)at.Y, (float)at.Z);
        var rows = new List<ExplosionTarget>();
        var deliver = new Dictionary<string, Action<float>>(StringComparer.OrdinalIgnoreCase);
        if (ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node) && PlayerHealth.Target is { } vitals)
        {
            rows.Add(new ExplosionTarget(player.RefKey, UnitsFrom(here, player.Node)));
            deliver[player.RefKey] = amount => vitals.Change(VitalsEffects.HealthValue, -amount);
        }
        foreach (var actor in ActorRegistry.Npcs())
        {
            if (!GodotObject.IsInstanceValid(actor.Node) || ActorCombat.Of(actor.Node) is not { } combat) continue;
            rows.Add(new ExplosionTarget(actor.RefKey, UnitsFrom(here, actor.Node)));
            deliver[actor.RefKey] = amount => { if (GodotObject.IsInstanceValid(combat)) combat.Damage(amount, placer); };
        }
        var hits = ExplosionDelivery.ResolveHits(explosion, rows);
        var hurt = 0;
        foreach (var hit in hits)
            if (hit.MitigatedDamage > 0 && deliver.TryGetValue(hit.TargetId, out var apply))
            {
                apply((float)hit.MitigatedDamage);
                hurt++;
            }
        var hazard = PlaceFromExplosion(baseFormKey, receiverRefKey, at);
        Say($"{baseFormKey}/blast", $"{baseFormKey} detonated {explosion.InnerRadius}..{explosion.OuterRadius} unit(s) from {here.X:0.#},{here.Y:0.#},{here.Z:0.#}: {hits.Count} in radius, {hurt} damaged, hazard {(hazard is null ? "none" : hazard)}");
    }

    private static double UnitsFrom(System.Numerics.Vector3 origin, Node3D at) =>
        System.Numerics.Vector3.Distance(origin, ToNumerics(at)) * WorldScale.Fo4UnitsPerMeter;

    public void Advance(double delta)
    {
        while (_pending.TryDequeue(out var blast))
        {
            try { Detonate(blast.Receiver, blast.BaseKey, blast.Blast, blast.At); }
            catch (Exception e) { GD.PrintErr($"[Hazard] {blast.BaseKey} detonation failed: {e.Message}"); }
        }
        if (_field.Count == 0) return;
        _field.Advance(delta, Victims);
        Prune();
    }

    private static IReadOnlyList<HazardVictim> Victims()
    {
        var victims = new List<HazardVictim>();
        if (ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node) && PlayerHealth.Target is { } target)
            victims.Add(new HazardVictim(ToNumerics(player.Node), true, target));
        foreach (var actor in ActorRegistry.Npcs())
            if (GodotObject.IsInstanceValid(actor.Node) && ActorCombat.Of(actor.Node) is { } combat)
                victims.Add(new HazardVictim(ToNumerics(actor.Node), false, ActorCombatTarget.Of(combat)));
        return victims;
    }

    public void Clear()
    {
        _pending.Clear();
        _field.Clear();
        _spawned.Clear();
    }

    private void Prune()
    {
        foreach (var token in _spawned.Where(pair => !_field.Contains(pair.Value.BaseKey, pair.Value.Id)).Select(pair => pair.Key).ToArray())
            _spawned.Remove(token);
    }

    private static string? PlacedObjectOf(string explosionKey) =>
        PlayHost.TryReadRecords(records =>
        {
            var env = records.Environment;
            if (!RecordKey.TryParse(explosionKey, out var plugin, out var local) || env.Winner(new Radicle.Interop.FormKey(plugin, local)) is not { } record) return null;
            return records.LinkKey(record, "EXPL\\ImpactPlacedObject") is { } placed ? RecordKey.Format(placed) : null;
        }, out var key, ex => GD.PushWarning($"HazardHost.PlacedObjectOf record read failed: {ex.Message}")) ? key : null;

    private static System.Numerics.Vector3 ToNumerics(Node3D node) => new((float)node.GlobalPosition.X, (float)node.GlobalPosition.Y, (float)node.GlobalPosition.Z);

    private string? Told(string baseKey, string reason)
    {
        Say(baseKey, $"{baseKey} not spawned: {reason}");
        return null;
    }

    private void Say(string key, string text)
    {
        if (_told.Add(key)) GD.Print($"[Hazard] {text}");
    }
}
