using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Natives;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public sealed class HazardHost : IFormPlacer
{
    private readonly HazardField _field = new(new HazardLiveEffects(), WorldScale.UnitsPerMeter);
    private readonly HashSet<string> _told = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<(string Token, string Receiver, string BaseKey, ExplosionInfo Blast, Vector3 At)> _pending = new();
    private readonly Dictionary<string, (string BaseKey, int Id)> _spawned = new(StringComparer.Ordinal);
    private readonly List<string> _expiredTokens = [];
    private readonly List<ExplosionArt> _art = [];
    private long _tokens;

    public int Live => _field.Count;

    public bool HasToken(string token) =>
        _spawned.TryGetValue(token, out var spawn) && _field.Contains(spawn.BaseKey, spawn.Id)
        || _pending.Any(blast => blast.Token == token);

    public bool Supports(string baseFormKey) => HazardRecordAccess.IsSupported(baseFormKey);

    public string? Place(string receiverRefKey, string baseFormKey)
    {
        if (HazardCombatBridge.ReceiverPosition(receiverRefKey) is not { } pos) return Told(baseFormKey, "receiver has no node");
        return PlaceAtCore(receiverRefKey, baseFormKey, pos);
    }

    public string? PlaceAt(string receiverRefKey, string baseFormKey, Vector3 at) => PlaceAtCore(receiverRefKey, baseFormKey, at);

    public string? PlaceAtPosition(string receiverRefKey, string baseFormKey, Vector3 at) => PlaceAtCore(receiverRefKey, baseFormKey, at);

    private string? PlaceAtCore(string receiverRefKey, string baseFormKey, Vector3 at)
    {
        if (ExplosionAt(receiverRefKey, baseFormKey, at) is { } detonated) return detonated;
        if (!HazardRecordAccess.TryReadHazard(baseFormKey, out var read))
            return Told(baseFormKey, HazardRecordAccess.HasLoadOrder ? "the record read failed" : "no load order");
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

    private string? PlaceFromExplosion(string explosionBaseKey, string receiverRefKey, Vector3 at)
    {
        if (HazardRecordAccess.PlacedHazardOf(explosionBaseKey) is { } hazard) return PlaceAtCore(receiverRefKey, hazard, at);
        if (HazardRecordAccess.PlacedObjectOf(explosionBaseKey) is not { } placed) return Told(explosionBaseKey, "the explosion places no hazard");
        return Told(explosionBaseKey, $"the explosion places {placed}, which is not a hazard and has no spawn path");
    }

    private string? ExplosionAt(string receiverRefKey, string baseFormKey, Vector3 at)
    {
        if (HazardRecordAccess.TryReadExplosion(baseFormKey) is not { } blast) return null;
        var token = $"explosion-{++_tokens}";
        _pending.Enqueue((token, receiverRefKey, baseFormKey, blast, at));
        return token;
    }

    private void Detonate(string receiverRefKey, string baseFormKey, ExplosionInfo explosion, Vector3 at)
    {
        var anchor = NifAnimationClipSource.NodeOf(receiverRefKey);
        bool validAnchor = anchor is not null && GodotObject.IsInstanceValid(anchor);
        var (inRadius, hurt, here) = HazardCombatBridge.Detonate(receiverRefKey, explosion, at);
        var hazard = PlaceFromExplosion(baseFormKey, receiverRefKey, at);
        Say($"{baseFormKey}/blast", $"{baseFormKey} detonated {explosion.Radii.InnerRadius}..{explosion.Radii.OuterRadius} unit(s) from {here.X:0.#},{here.Y:0.#},{here.Z:0.#}: {inRadius} in radius, {hurt} damaged, hazard {(hazard is null ? "none" : hazard)}");
        if (validAnchor) CombatSounds.PlayExplosion(anchor!, at, baseFormKey);
        if (validAnchor) DynamicDecalHost.Ensure(anchor).PlaceExplosion(baseFormKey, at, explosion.OuterRadius);
        if (HazardRecordAccess.ModelOf(baseFormKey) is { } model)
            Draw(model, at, (float)(validAnchor && anchor!.IsInsideTree() ? anchor.GlobalRotation.Y : -(RadicleFormLookup.Placement(receiverRefKey)?.Heading ?? 0f)));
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
            try { Detonate(blast.Receiver, blast.BaseKey, blast.Blast, blast.At); }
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
