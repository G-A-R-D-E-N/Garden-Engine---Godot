using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

public sealed class MagicEffectPresentationHost : IMagicEffectPresentation
{
    public static MagicEffectPresentationHost Current { get; } = new();

    private readonly Dictionary<(string Source, string Effect, string Target), Node3D> _artNodes = new();
    private readonly Dictionary<(string Source, string Effect, string Target), string> _imadKeys = new();
    private readonly Dictionary<(string Source, string Effect, string Target), string> _shaderKeys = new();
    private readonly Dictionary<(string Source, string Effect, string Target), SoundLoop> _loops = new();

    public int ActiveHitShaderCount => _shaderKeys.Count;

    public IReadOnlyCollection<string> ActiveHitShaders => _shaderKeys.Values;

    public event Action<MagicEffectPresentationEvent>? StageEmitted;

    internal static string ResolveTargetKey(string? targetRefKey) =>
        !string.IsNullOrWhiteSpace(targetRefKey) ? targetRefKey! : (ActorRegistry.Player?.RefKey ?? PlayerIdentity.PlayerRefKey);

    internal static Node3D? ResolveAnchor(string? targetRefKey)
    {
        if (!string.IsNullOrWhiteSpace(targetRefKey)
            && ActorRegistry.Find(targetRefKey)?.Node is { } targetNode
            && GodotObject.IsInstanceValid(targetNode))
            return targetNode;
        return ActorRegistry.Player?.Node is { } held && GodotObject.IsInstanceValid(held) ? held : null;
    }

    public void OnStage(MagicEffectPresentationEvent ev)
    {
        var targetKey = ResolveTargetKey(ev.TargetRefKey);
        var key = (ev.Source, ev.Effect, targetKey);
        var anchor = ResolveAnchor(ev.TargetRefKey);
        if (string.Equals(ev.Stage, "Expire", StringComparison.OrdinalIgnoreCase))
        {
            Cleanup(key);
            StageEmitted?.Invoke(ev);
            return;
        }
        if (string.Equals(ev.Stage, "Start", StringComparison.OrdinalIgnoreCase))
        {
            if (!ev.NoHitEffect && !string.IsNullOrWhiteSpace(ev.HitShaderKey))
            {
                _shaderKeys[key] = ev.HitShaderKey!;
                ApplyHitShader(targetKey, ev.HitShaderKey!, ev.DurationSeconds);
            }
            if (!string.IsNullOrWhiteSpace(ev.ImageSpaceModifierKey))
            {
                PlayImageSpaceHost.EnsureResolver();
                PlayImageSpaceHost.Modifiers.Apply(ev.ImageSpaceModifierKey!);
                _imadKeys[key] = ev.ImageSpaceModifierKey!;
            }
            if (anchor is not null && !ev.NoHitEffect)
            {
                var artKey = ev.HitEffectArtKey ?? ev.CastingArtKey ?? ev.EnchantArtKey;
                if (!string.IsNullOrWhiteSpace(artKey))
                    SpawnArt(key, anchor, artKey!);
            }
        }
        if (anchor is not null && !string.IsNullOrWhiteSpace(ev.SoundKey))
            PlayEffectSound(key, anchor, ev.SoundKey!, string.Equals(ev.Stage, "Tick", StringComparison.OrdinalIgnoreCase));
        StageEmitted?.Invoke(ev);
    }

    public void Clear()
    {
        foreach (var loop in _loops.Values) loop.Stop();
        _loops.Clear();
        foreach (var node in _artNodes.Values)
            if (GodotObject.IsInstanceValid(node) && !node.IsQueuedForDeletion())
                node.QueueFree();
        _artNodes.Clear();
        foreach (var imad in _imadKeys.Values)
            PlayImageSpaceHost.Modifiers.Remove(imad);
        _imadKeys.Clear();
        foreach (var (entry, shaderKey) in _shaderKeys)
            RemoveHitShader(entry.Target, shaderKey);
        _shaderKeys.Clear();
    }

    private void Cleanup((string Source, string Effect, string Target) key)
    {
        if (_loops.Remove(key, out var loop)) loop.Stop();
        if (_artNodes.Remove(key, out var node) && GodotObject.IsInstanceValid(node) && !node.IsQueuedForDeletion())
            node.QueueFree();
        if (_imadKeys.Remove(key, out var imad))
            PlayImageSpaceHost.Modifiers.Remove(imad);
        if (_shaderKeys.Remove(key, out var shaderKey))
            RemoveHitShader(key.Target, shaderKey);
    }

    private static void ApplyHitShader(string targetKey, string shaderKey, double durationSeconds)
    {
        if (LiveVisualEffects.Active is not { } vfx) return;
        var timing = new EffectShaderTiming(
            durationSeconds > 0.0 ? durationSeconds : 3.0,
            0.0,
            0.25,
            RemoveOnExpire: true);
        EffectShaderPlan? plan = vfx.Service?.PlanEffectShader(shaderKey, timing.DurationSeconds);
        if (plan is null && PlayRecordAccess.HasRecords)
        {
            PlayRecordAccess.TryReadActiveRecords(
                records => EffectShaderRecords.Read(new RadicleRecordReader(records), shaderKey, timing),
                out plan,
                _ => { });
        }
        if (plan is not null)
            vfx.ApplyShader(targetKey, plan);
    }

    private static void RemoveHitShader(string targetKey, string shaderKey) =>
        LiveVisualEffects.Active?.RemoveShader(targetKey, shaderKey);

    private void SpawnArt((string Source, string Effect, string Target) key, Node3D anchor, string artKey)
    {
        if (_artNodes.ContainsKey(key) || !PlayRecordAccess.HasRecords) return;
        string? model = null;
        PlayRecordAccess.TryReadActiveRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            model = reader.Text(artKey, "ARTO\\Model");
            return true;
        }, out _, _ => { });
        if (string.IsNullOrWhiteSpace(model) || ExplosionArt.Build(model!) is not { } art) return;
        art.Name = $"MgefArt_{key.Effect}";
        anchor.AddChild(art);
        _artNodes[key] = art;
    }

    private void PlayEffectSound((string Source, string Effect, string Target) key, Node3D anchor, string soundKey, bool isLoop)
    {
        if (isLoop && _loops.ContainsKey(key)) return;
        if (!PlayRecordAccess.TryParseFormKey(soundKey, out var fk)) return;
        if (!PlayRecordAccess.TryReadActiveRecords(records => records.Winner(fk), out var rec, _ => { }) || rec is not { } sndr) return;
        if (ActorSounds.RangeOf(sndr) is not { } range) return;
        var played = ActorSounds.PlayRecord(anchor, sndr, range);
        if (isLoop && played is not null) _loops[key] = played;
    }
}
