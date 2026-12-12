using System;
using System.Collections.Generic;
using Godot;

namespace OpenCommonwealth;

internal static class PlayerWeaponClipEvents
{
    private const float MinClipLength = 0.001f;

    public static bool HasReloadClip(int animationType) =>
        PlayerWeaponClipResolver.ResolveFirstExisting(
            PlayerAnimator.ClipDir,
            PlayerWeaponClipResolver.WeaponFolders(animationType),
            PlayerWeaponClipResolver.ActionClipNames(PlayerWeaponAnimEvent.Reload, firstPerson: false),
            PlayerAnimator.PlayerClipExistsPublic) is not null;

    public static void ResetClipTimeline(AnimationNodeBlendTree graph, string nodeName)
    {
        if (graph.GetNode(nodeName) is AnimationNodeAnimation node)
            node.UseCustomTimeline = false;
    }

    public static void ApplyWeaponClipSpeed(
        AnimationNodeBlendTree graph,
        AnimationLibrary lib,
        string nodeName,
        PlayerWeaponAnimEvent kind,
        Func<PlayerWeaponAnimEvent, double?> clipSeconds)
    {
        if (graph.GetNode(nodeName) is not AnimationNodeAnimation node) return;
        node.UseCustomTimeline = false;
        if (kind is not (PlayerWeaponAnimEvent.Reload or PlayerWeaponAnimEvent.Fire)) return;
        string clipName = node.Animation.ToString();
        if (!lib.HasAnimation(clipName)) return;
        double? target = clipSeconds(kind);
        if (target is not { } seconds || !double.IsFinite(seconds) || seconds <= 0.0) return;
        var clip = lib.GetAnimation(clipName);
        if (clip is null || !double.IsFinite(clip.Length) || clip.Length <= 0.0) return;
        node.UseCustomTimeline = true;
        node.TimelineLength = seconds;
    }

    public static double? MarkerFraction(int animationType, string marker) =>
        MarkerFraction(PlayerAnimator.ClipDir, PlayerWeaponClipResolver.WeaponFolders(animationType), marker);

    public static double? MarkerFraction(string clipDir, IReadOnlyList<string> folders, string marker)
    {
        string? resolved = PlayerWeaponClipResolver.ResolveFirstExisting(
            clipDir,
            folders,
            PlayerWeaponClipResolver.ActionClipNames(PlayerWeaponAnimEvent.Reload, firstPerson: false),
            PlayerAnimator.PlayerClipExistsPublic);
        if (resolved is null) return null;
        return PlayerAnimator.LoadPlayerClip(resolved) is { } clip ? FractionOf(clip, marker) : null;
    }

    public static double? FractionOf(Animation clip, string marker)
    {
        if (!GodotObject.IsInstanceValid(clip) || !clip.HasMeta(NpcAnimationEvents.EventsMeta)) return null;
        if (!double.IsFinite(clip.Length) || clip.Length < MinClipLength) return null;
        using var eventsVar = clip.GetMeta(NpcAnimationEvents.EventsMeta);
        using var events = eventsVar.AsGodotArray();
        for (int i = 0; i < events.Count; i++)
        {
            using var item = events[i];
            using var entry = item.AsGodotDictionary();
            using var nameVar = entry["name"];
            using var timeVar = entry["time"];
            if (!string.Equals(nameVar.AsString().Trim(), marker, StringComparison.OrdinalIgnoreCase)) continue;
            double at = timeVar.AsDouble();
            if (!double.IsFinite(at) || at < 0.0 || at > clip.Length) return null;
            return at / clip.Length;
        }
        return null;
    }
}
