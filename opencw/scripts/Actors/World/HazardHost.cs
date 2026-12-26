using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public sealed class HazardHost : IFormPlacer
{
    private readonly HazardField _field = new(new HazardLiveEffects(), WorldScale.UnitsPerMeter);
    private readonly HashSet<string> _told = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<(string Token, string Receiver, string? Owner, string BaseKey, ExplosionInfo Blast, Vector3 At, string? Weapon)> _pending = new();
    private readonly Dictionary<string, (string BaseKey, int Id)> _spawned = new(StringComparer.Ordinal);
    private readonly Dictionary<(string BaseKey, int Id), Node3D> _visuals = new();
    private readonly Dictionary<(string BaseKey, int Id), SoundLoop> _sounds = new();
    private readonly Dictionary<(string BaseKey, int Id), string> _imads = new();
    private readonly HashSet<(string BaseKey, int Id)> _activeImads = new();
    private readonly Dictionary<string, int> _imadRefCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HazardLiveEffects _liveEffects = new();
    private readonly List<string> _expiredTokens = [];
    private readonly List<ExplosionArt> _art = [];
    private long _tokens;

    public HazardHost()
    {
        _field.Hit += OnHazardHit;
        _field.Expired += OnHazardExpired;
    }

    private void OnHazardHit(HazardHitEvent ev)
    {
        if (ev.Victim.IsPlayer)
        {
            if (_imads.TryGetValue((ev.BaseKey, ev.HazardId), out var imad) && ev.TaperFactor > 0)
            {
                PlayImageSpaceHost.EnsureResolver();
                PlayImageSpaceHost.Modifiers.Apply(imad, Math.Clamp(ev.TaperFactor, 0.0, 1.0));
                if (_activeImads.Add((ev.BaseKey, ev.HazardId)))
                    _imadRefCounts[imad] = _imadRefCounts.GetValueOrDefault(imad) + 1;
            }
            if (ev.Plan.ExtraEffects.Count > 0 && PlayerHealth.Current is { } vitals)
                DeliverPlayerExtras(ev, vitals);
            return;
        }
        if (ev.Plan.ExtraEffects.Count > 0 && ev.Victim.RefKey is { Length: > 0 } victimKey
            && !string.Equals(ev.OwnerRefKey, victimKey, StringComparison.OrdinalIgnoreCase)
            && ActorRegistry.Find(victimKey) is { } victim && GodotObject.IsInstanceValid(victim.Node) && ActorCombat.Of(victim.Node) is { } combat)
        {
            DeliverNpcExtras(ev, victimKey, combat);
        }
    }

    private void DeliverPlayerExtras(HazardHitEvent ev, PlayerVitals vitals)
    {
        var source = $"hazard:{ev.BaseKey}";
        var runtime = OpenCommonwealth.Lighting.EnvironmentController.Active is { } env ? PapyrusRuntime.Find(env) : null;
        var player = ActorRegistry.Player?.Node as PlayerController;
        bool StartScript(ConsumableEffect effect, bool _)
        {
            if (runtime is null) return false;
            runtime.ActiveMagicEffects.DeliveredInstantScript(OpenCommonwealth.Services.Papyrus.Scenes.SceneRuntime.PlayerRefKey, source, effect.EffectId, effect.Magnitude, ev.OwnerRefKey ?? "");
            return true;
        }
        void OnAction(MagicEffectActionEvent action) => WeaponHitEffectsHost.ApplyPlayerSpecialEffect(action, player);
        var resist = new Func<string, double?>(PlayerWeaponRecords.PlayerStatValue);
        var mitigation = PlayerDamageResistanceService.Settings();
        foreach (var extra in ev.Plan.ExtraEffects)
        {
            if (!VitalsEffects.ApplyHostile(vitals, source, [extra], _liveEffects, resist, mitigation, startScript: StartScript, onAction: OnAction))
                VitalsEffects.Apply(vitals, source, [extra], _liveEffects, startScript: StartScript, onAction: OnAction);
        }
    }

    private void DeliverNpcExtras(HazardHitEvent ev, string victimKey, ActorCombat combat)
    {
        var source = $"hazard:{ev.BaseKey}";
        var runtime = OpenCommonwealth.Lighting.EnvironmentController.Active is { } env ? PapyrusRuntime.Find(env) : null;
        foreach (var extra in ev.Plan.ExtraEffects)
        {
            if (_liveEffects.Of(extra.EffectId) is not { } info) continue;
            var hostile = (info.Flags & (VitalsEffects.HostileFlag | VitalsEffects.DetrimentalFlag)) != 0;
            if (info.Archetype == MagicEffectKind.Script)
            {
                runtime?.ActiveMagicEffects.DeliveredInstantScript(victimKey, source, extra.EffectId, extra.Magnitude, ev.OwnerRefKey ?? "");
            }
            else if (MagicEffectArchetypes.IsStateArchetype(info.Archetype) || MagicEffectArchetypes.IsActionArchetype(info.Archetype))
            {
                var action = new MagicEffectActionEvent(source, extra.EffectId, info.Archetype, extra.Magnitude, extra.Duration, hostile, VitalsEffects.IsPainless(info.Flags), info.AssociatedItemKey, info.ActorValueName);
                WeaponHitEffectsHost.ApplyNpcSpecialEffect(action, combat);
                if (extra.Duration > 0 && !VitalsEffects.HasNoDuration(info.Flags))
                    runtime?.ActiveMagicEffects.Apply(victimKey, source, extra.EffectId, info.Archetype.ToString(), extra.Magnitude > 0 ? extra.Magnitude : 1.0, extra.Duration, ev.OwnerRefKey ?? "");
            }
            else if (extra.Duration > 0 && !VitalsEffects.HasNoDuration(info.Flags) && info.ActorValueName is { Length: > 0 } avName)
            {
                var sign = hostile ? -1.0 : 1.0;
                runtime?.ActiveMagicEffects.Apply(victimKey, source, extra.EffectId, avName, sign * extra.Magnitude, extra.Duration, ev.OwnerRefKey ?? "");
            }
        }
    }

    private void OnHazardExpired(string baseKey, int id)
    {
        if (_imads.Remove((baseKey, id), out var imad) && _activeImads.Remove((baseKey, id)))
        {
            if (_imadRefCounts.TryGetValue(imad, out var count))
            {
                if (count <= 1)
                {
                    _imadRefCounts.Remove(imad);
                    PlayImageSpaceHost.Modifiers.Remove(imad);
                }
                else _imadRefCounts[imad] = count - 1;
            }
        }
        if (_sounds.Remove((baseKey, id), out var loop))
            loop.Stop();
        if (!_visuals.Remove((baseKey, id), out var visual)) return;
        if (GodotObject.IsInstanceValid(visual) && !visual.IsQueuedForDeletion())
            visual.QueueFree();
    }

    public int Live => _field.Count;

    public bool HasToken(string token) =>
        _spawned.TryGetValue(token, out var spawn) && _field.Contains(spawn.BaseKey, spawn.Id)
        || _pending.Any(blast => blast.Token == token);

    public bool Supports(string baseFormKey) => HazardRecordAccess.IsSupported(baseFormKey);

    public string? Place(string receiverRefKey, string baseFormKey)
    {
        if (HazardCombatBridge.ReceiverPosition(receiverRefKey) is not { } pos) return Told(baseFormKey, "receiver has no node");
        return PlaceAtCore(receiverRefKey, null, baseFormKey, pos);
    }

    public string? PlaceAt(string receiverRefKey, string baseFormKey, Vector3 at, string? weaponKey = null) => PlaceAtCore(receiverRefKey, receiverRefKey, baseFormKey, at, weaponKey);

    public string? PlaceAtPosition(string anchorRefKey, string? ownerRefKey, string baseFormKey, Vector3 at, string? weaponKey = null) => PlaceAtCore(anchorRefKey, ownerRefKey, baseFormKey, at, weaponKey);

    private string? PlaceAtCore(string receiverRefKey, string? ownerRefKey, string baseFormKey, Vector3 at, string? weaponKey = null)
    {
        if (ExplosionAt(receiverRefKey, ownerRefKey, baseFormKey, at, weaponKey) is { } detonated) return detonated;
        if (!HazardRecordAccess.TryReadHazard(baseFormKey, out var read))
            return Told(baseFormKey, HazardRecordAccess.HasLoadOrder ? "the record read failed" : "no load order");
        if (read.Failure is { } failure) return Told(baseFormKey, failure);
        var info = read.Info!;
        var details = read.Details;
        try
        {
            var anchor = NifAnimationClipSource.NodeOf(receiverRefKey);
            var validAnchor = anchor is not null && GodotObject.IsInstanceValid(anchor);
            var placement = at;
            var normal = Vector3.Up;
            if (details is not null && validAnchor && (details.HasFlag(HazardFlags.DropToGround) || details.HasFlag(HazardFlags.AlignToImpactNormal)))
            {
                var (_, surfNormal) = ExplosionSurfaceAt(anchor!, at);
                normal = surfNormal;
                if (details.HasFlag(HazardFlags.DropToGround) && anchor!.IsInsideTree() && anchor.GetWorld3D()?.DirectSpaceState is { } space)
                {
                    using var query = PhysicsRayQueryParameters3D.Create(at + Vector3.Up * 0.5f, at + Vector3.Down * 4.0f, PhysicsLayers.FlightMask | PhysicsLayers.Bit(PhysicsLayers.Default));
                    using var hit = space.IntersectRay(query);
                    if (hit.Count > 0 && hit.TryGetValue("position", out var p))
                        placement = p.AsVector3();
                }
            }
            var spawned = _field.Spawn(baseFormKey, info, new System.Numerics.Vector3((float)placement.X, (float)placement.Y, (float)placement.Z),
                read.Effects!, details, ownerRefKey);
            if (spawned.Id is null) return Told(baseFormKey, string.Join("; ", spawned.Skipped.DefaultIfEmpty("refused")));
            SpawnVisuals(baseFormKey, spawned.Id.Value, info, details, placement, normal);
            Say($"{baseFormKey}/spawn", $"{baseFormKey} radius {info.Radius} unit(s) = {_field.RadiusMeters(info):0.###} m (owner {(ownerRefKey ?? "none")})");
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

    private void SpawnVisuals(string baseFormKey, int id, HazardInfo info, HazardDetails? details, Vector3 at, Vector3 normal)
    {
        if (details is null || (details.Model is null && details.Light is null && details.Sound is null && details.ImageSpaceModifier is null)) return;
        if (Engine.GetMainLoop() is not SceneTree tree) return;
        var parent = tree.CurrentScene ?? tree.Root;
        if (parent is null || !GodotObject.IsInstanceValid(parent)) return;
        var holder = new Node3D { Name = $"Hazard_{baseFormKey}_{id}", Position = at };
        if (details.HasFlag(HazardFlags.AlignToImpactNormal) && normal.IsFinite() && normal.LengthSquared() > 1e-4f)
        {
            var up = normal.Normalized();
            var right = Math.Abs(up.Dot(Vector3.Forward)) > 0.99f ? Vector3.Right : up.Cross(Vector3.Forward).Normalized();
            var forward = right.Cross(up).Normalized();
            holder.Basis = new Basis(right, up, forward);
        }
        if (details.Model is { Length: > 0 } model && ExplosionArt.Build(model) is { } art)
            holder.AddChild(art);
        if (details.Light is { Length: > 0 } lightKey && HazardRecordAccess.TryReadLight(lightKey, out var light) && light is { Radius: > 0 })
            holder.AddChild(new OmniLight3D
            {
                LightColor = new Color(light.Red / 255f, light.Green / 255f, light.Blue / 255f),
                OmniRange = light.Radius * WorldScale.Fo4ToGodot,
                LightEnergy = Math.Max(0.1f, light.Fade),
            });
        if (details.ImageSpaceModifier is { Length: > 0 } imad)
            _imads[(baseFormKey, id)] = imad;
        parent.AddChild(holder);
        _visuals[(baseFormKey, id)] = holder;
        if (details.Sound is { Length: > 0 } soundKey
            && PlayRecordAccess.TryParseFormKey(soundKey, out var sk)
            && PlayRecordAccess.TryReadActiveRecords(records => records.Winner(sk), out var soundRec, ex => GD.PushWarning($"[Hazard] sound {soundKey}: {ex.Message}"))
            && soundRec is { } sndr
            && ActorSounds.RangeOf(sndr) is { } range
            && ActorSounds.PlayRecord(holder, sndr, range) is { } loop)
            _sounds[(baseFormKey, id)] = loop;
    }

    private string? PlaceFromExplosion(string explosionBaseKey, string receiverRefKey, string? ownerRefKey, Vector3 at)
    {
        if (HazardRecordAccess.PlacedHazardOf(explosionBaseKey) is { } hazard) return PlaceAtCore(receiverRefKey, ownerRefKey, hazard, at);
        if (HazardRecordAccess.PlacedObjectOf(explosionBaseKey) is not { } placed) return Told(explosionBaseKey, "the explosion places no hazard");
        return Told(explosionBaseKey, $"the explosion places {placed}, which is not a hazard and has no spawn path");
    }

    private string? ExplosionAt(string receiverRefKey, string? ownerRefKey, string baseFormKey, Vector3 at, string? weaponKey)
    {
        if (HazardRecordAccess.TryReadExplosion(baseFormKey) is not { } blast) return null;
        var token = $"explosion-{++_tokens}";
        _pending.Enqueue((token, receiverRefKey, ownerRefKey, baseFormKey, blast, at, weaponKey));
        return token;
    }

    private void Detonate(string receiverRefKey, string? ownerRefKey, string baseFormKey, ExplosionInfo explosion, Vector3 at, string? weaponKey)
    {
        var anchor = NifAnimationClipSource.NodeOf(receiverRefKey);
        bool validAnchor = anchor is not null && GodotObject.IsInstanceValid(anchor);
        var (inRadius, hurt, here) = ExplosionCombatBridge.Detonate(ownerRefKey, explosion, at, weaponKey);
        var hazard = PlaceFromExplosion(baseFormKey, receiverRefKey, ownerRefKey, at);
        Say($"{baseFormKey}/blast", $"{baseFormKey} detonated {explosion.Radii.InnerRadius}..{explosion.Radii.OuterRadius} unit(s) from {here.X:0.#},{here.Y:0.#},{here.Z:0.#}: {inRadius} in radius, {hurt} damaged, hazard {(hazard is null ? "none" : hazard)}");
        if (validAnchor) CombatSounds.PlayExplosion(anchor!, at, baseFormKey);
        if (validAnchor)
        {
            var (surface, normal) = ExplosionSurfaceAt(anchor!, at);
            DynamicDecalHost.Ensure(anchor).PlaceExplosion(baseFormKey, at, normal: normal, surface: surface);
        }
        if (HazardRecordAccess.ModelOf(baseFormKey) is { } model)
            Draw(model, at, (float)(validAnchor && anchor!.IsInsideTree() ? anchor.GlobalRotation.Y : -(RadicleFormLookup.Placement(receiverRefKey)?.Heading ?? 0f)));
    }

    private static (string? Surface, Vector3 Normal) ExplosionSurfaceAt(Node3D anchor, Vector3 at)
    {
        var from = at + Vector3.Up * 0.5f;
        var to = at + Vector3.Down * 2.5f;
        var surface = CombatSounds.SurfaceAlong?.Invoke(from, to);
        var normal = Vector3.Up;
        if (anchor.IsInsideTree() && anchor.GetWorld3D()?.DirectSpaceState is { } space)
        {
            using var query = PhysicsRayQueryParameters3D.Create(from, to, PhysicsLayers.FlightMask | PhysicsLayers.Bit(PhysicsLayers.Default));
            using var hit = space.IntersectRay(query);
            if (hit.Count > 0 && hit.TryGetValue("normal", out var n))
            {
                var candidate = n.AsVector3();
                if (candidate.IsFinite() && candidate.LengthSquared() > 1e-6f) normal = candidate.Normalized();
            }
        }
        return (surface, normal);
    }

    private void Draw(string model, Vector3 at, float yaw)
    {
        if (Engine.GetMainLoop() is not SceneTree tree || ExplosionArt.Build(model) is not { } art) return;
        var parent = tree.CurrentScene ?? tree.Root;
        if (parent is null || !GodotObject.IsInstanceValid(parent))
        {
            GD.PushWarning($"[Hazard] explosion art {model} dropped: the scene tree has no valid scene to parent it to.");
            art.Free();
            return;
        }
        art.Position = at;
        art.Rotation = new Vector3(0f, yaw, 0f);
        parent.AddChild(art);
        _art.RemoveAll(old => !GodotObject.IsInstanceValid(old));
        _art.Add(art);
    }

    public void Advance(double delta)
    {
        while (_pending.TryDequeue(out var blast))
        {
            try { Detonate(blast.Receiver, blast.Owner, blast.BaseKey, blast.Blast, blast.At, blast.Weapon); }
            catch (Exception e) { GD.PrintErr($"[Hazard] {blast.BaseKey} detonation failed: {e.Message}"); }
        }
        if (_field.Count == 0) return;
        _field.Advance(delta, HazardCombatBridge.Victims);
        Prune();
    }

    public void Clear()
    {
        _pending.Clear();
        _field.Clear();
        _spawned.Clear();
        _expiredTokens.Clear();
        foreach (var loop in _sounds.Values)
            loop.Stop();
        _sounds.Clear();
        foreach (var visual in _visuals.Values)
            if (GodotObject.IsInstanceValid(visual) && !visual.IsQueuedForDeletion())
                visual.QueueFree();
        _visuals.Clear();
        foreach (var imad in _imadRefCounts.Keys)
            PlayImageSpaceHost.Modifiers.Remove(imad);
        _imadRefCounts.Clear();
        _activeImads.Clear();
        _imads.Clear();
        for (int i = 0; i < _art.Count; i++)
        {
            var art = _art[i];
            if (GodotObject.IsInstanceValid(art) && !art.IsQueuedForDeletion())
                art.QueueFree();
        }
        _art.Clear();
    }

    private void Prune()
    {
        if (_spawned.Count == 0) return;
        _expiredTokens.Clear();
        foreach (var pair in _spawned)
            if (!_field.Contains(pair.Value.BaseKey, pair.Value.Id))
                _expiredTokens.Add(pair.Key);
        for (int i = 0; i < _expiredTokens.Count; i++)
            _spawned.Remove(_expiredTokens[i]);
        _expiredTokens.Clear();
    }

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
