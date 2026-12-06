using System;
using System.Collections.Generic;
using Godot;

namespace OpenCommonwealth;

public enum PlayerWeaponAnimEvent
{
    Equip,
    Holster,
    Fire,
    Reload,
    PipBoyRaise,
    PipBoyLower,
}

public static class PlayerWeaponClipResolver
{
    private static readonly string[] H2hFolders = ["h2h"];
    private static readonly string[] OneHandMeleeFolders = ["1hm", "h2h"];
    private static readonly string[] TwoHandMeleeFolders = ["2hm", "1hm", "h2h"];
    private static readonly string[] PistolFolders = ["1hp", "pistol", "h2h"];
    private static readonly string[] RifleFolders = ["2hr", "rifle", "1hp", "h2h"];
    private static readonly string[] HeavyFolders = ["2ha", "heavy", "2hr", "h2h"];
    private static readonly string[] GrenadeFolders = ["grenade", "h2h"];
    private static readonly string[] MineFolders = ["mine", "grenade", "h2h"];
    private static readonly string[] PipBoyFolders = ["pipboy", "mt/neutral", "h2h"];

    public static IReadOnlyList<string> WeaponFolders(int? animationType) => animationType switch
    {
        null or 0 => H2hFolders,
        >= 1 and <= 4 => OneHandMeleeFolders,
        5 or 6 => TwoHandMeleeFolders,
        7 => PistolFolders,
        8 => RifleFolders,
        9 => HeavyFolders,
        10 => GrenadeFolders,
        11 => MineFolders,
        _ => H2hFolders,
    };

    public static IReadOnlyList<string> PipBoyFolderCandidates() => PipBoyFolders;

    public static string PrimaryFolder(int? animationType) => WeaponFolders(animationType)[0];

    public static string ResolveClipDir(string baseClipDir, string folder)
    {
        if (string.IsNullOrWhiteSpace(baseClipDir)) return folder.Trim('/') + "/";
        string normalized = baseClipDir.Replace('\\', '/');
        if (!normalized.EndsWith('/')) normalized += "/";
        string cleanFolder = folder.Trim('/');
        if (string.IsNullOrEmpty(cleanFolder)) return normalized;

        int animIdx = normalized.LastIndexOf("/animations/", StringComparison.OrdinalIgnoreCase);
        if (animIdx >= 0)
            return normalized[..(animIdx + "/animations/".Length)] + cleanFolder + "/";

        if (normalized.StartsWith("animations/", StringComparison.OrdinalIgnoreCase))
            return "animations/" + cleanFolder + "/";

        string trimmed = normalized.TrimEnd('/');
        int lastSlash = trimmed.LastIndexOf('/');
        return lastSlash >= 0 ? trimmed[..(lastSlash + 1)] + cleanFolder + "/" : cleanFolder + "/";
    }

    public static IReadOnlyList<string> ActionClipNames(PlayerWeaponAnimEvent kind, bool firstPerson, bool alternateAttack = false) => kind switch
    {
        PlayerWeaponAnimEvent.Equip => firstPerson
            ? ["equip", "wpnequip", "draw"]
            : ["Equip", "WpnEquip", "Draw"],
        PlayerWeaponAnimEvent.Holster => firstPerson
            ? ["unequip", "holster", "wpnunequip"]
            : ["Unequip", "Holster", "WpnUnequip"],
        PlayerWeaponAnimEvent.Fire => firstPerson
            ? (alternateAttack
                ? ["firesingle", "attackb", "attacka", "fire"]
                : ["firesingle", "attacka", "attackb", "fire"])
            : (alternateAttack
                ? ["FireSingle", "AttackStandingB", "AttackStandingA", "WpnFire"]
                : ["FireSingle", "AttackStandingA", "AttackStandingB", "WpnFire"]),
        PlayerWeaponAnimEvent.Reload => firstPerson
            ? ["reload", "wpnreload"]
            : ["Reload", "WpnReload"],
        PlayerWeaponAnimEvent.PipBoyRaise => firstPerson
            ? ["pipboyenter", "pipboyopen", "enter"]
            : ["PipboyEnter", "PipBoyEnter", "PipboyOpen"],
        PlayerWeaponAnimEvent.PipBoyLower => firstPerson
            ? ["pipboyexit", "pipboyclose", "exit"]
            : ["PipboyExit", "PipBoyExit", "PipboyClose"],
        _ => Array.Empty<string>(),
    };

    public static IReadOnlyList<string> AimIdleClipNames(bool firstPerson) => firstPerson
        ? ["sightsidle", "aimidle", "ironsightsidle", "idle"]
        : ["SightsIdle", "AimIdle", "IronSightsIdle", "Idle"];

    public static IReadOnlyList<string> PipBoyIdleClipNames(bool firstPerson) => firstPerson
        ? ["pipboyidle", "idle"]
        : ["PipboyIdle", "PipBoyIdle", "Idle"];

    public static IReadOnlyList<string> RecoilClipNames(bool firstPerson) => firstPerson
        ? ["firesingle", "recoil", "attacka"]
        : ["FireSingle", "Recoil", "AttackStandingA"];

    public static string? ResolveFirstExisting(
        string baseClipDir,
        IReadOnlyList<string> folders,
        IReadOnlyList<string> clipNames,
        Func<string, bool> exists)
    {
        foreach (string folder in folders)
        {
            string dir = ResolveClipDir(baseClipDir, folder);
            foreach (string clipName in clipNames)
            {
                string path = dir + clipName + ".res";
                if (exists(path)) return path;
            }
        }
        if (!string.IsNullOrWhiteSpace(baseClipDir))
        {
            string fallbackDir = baseClipDir.EndsWith('/') ? baseClipDir : baseClipDir + "/";
            foreach (string clipName in clipNames)
            {
                string path = fallbackDir + clipName + ".res";
                if (exists(path)) return path;
            }
        }
        return null;
    }
}

public static class UpperBodyBoneMask
{
    private static readonly string[] LowerBodyTokens =
    [
        "pelvis", "root", "com", "lleg", "rleg", "leg", "thigh", "calf", "shin", "knee", "foot", "toe", "ankle",
    ];

    private static readonly string[] UpperBodyTokens =
    [
        "spine", "chest", "torso", "neck", "head",
        "larm", "rarm", "arm", "clavicle", "collarbone", "shoulder",
        "upperarm", "forearm", "hand", "wrist", "finger", "thumb",
        "weapon", "pipboy",
    ];

    public static bool IsUpperBodyBone(string boneName)
    {
        if (string.IsNullOrWhiteSpace(boneName)) return false;
        string lower = boneName.ToLowerInvariant();
        foreach (string excluded in LowerBodyTokens)
        {
            if (lower == excluded || lower.StartsWith(excluded + "_", StringComparison.Ordinal) || lower.Contains("_" + excluded, StringComparison.Ordinal))
                return false;
        }
        foreach (string token in UpperBodyTokens)
        {
            if (lower.Contains(token, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public static void ApplyToNode(AnimationNode node, Skeleton3D skeleton, string skeletonNodeName = "Skeleton3D")
    {
        int boneCount = skeleton.GetBoneCount();
        int matched = 0;
        for (int i = 0; i < boneCount; i++)
        {
            string name = skeleton.GetBoneName(i);
            if (!IsUpperBodyBone(name)) continue;
            node.SetFilterPath(new NodePath($"{skeletonNodeName}:{name}"), true);
            matched++;
        }
        node.FilterEnabled = matched > 0;
    }
}

public readonly record struct PlayerUpperBodyTargets(float AimBlend, float PipBoyBlend);

public sealed class PlayerUpperBodyState
{
    public const float RecoilDecaySpeed = 12f;

    public float AimBlend { get; private set; }
    public float PipBoyBlend { get; private set; }
    public float RecoilAdd { get; private set; }

    public static PlayerUpperBodyTargets ComputeTargets(
        bool isWeaponDrawn,
        bool isAiming,
        bool isPipBoyOpen,
        bool isSwimming,
        bool isCharGenActive)
    {
        if (isSwimming || isCharGenActive)
            return new PlayerUpperBodyTargets(0f, 0f);
        if (isPipBoyOpen)
            return new PlayerUpperBodyTargets(0f, 1f);
        float aim = isWeaponDrawn && isAiming ? 1f : 0f;
        return new PlayerUpperBodyTargets(aim, 0f);
    }

    public void TriggerRecoil(float strength = 1f) => RecoilAdd = Math.Clamp(strength, 0f, 1f);

    public void Step(float dt, float blendSharpness, PlayerUpperBodyTargets targets)
    {
        float k = dt > 0f ? 1f - MathF.Exp(-blendSharpness * dt) : 0f;
        AimBlend += (targets.AimBlend - AimBlend) * k;
        PipBoyBlend += (targets.PipBoyBlend - PipBoyBlend) * k;
        if (RecoilAdd > 0f && dt > 0f)
            RecoilAdd = MathF.Max(0f, RecoilAdd * MathF.Exp(-RecoilDecaySpeed * dt) - 0.01f * dt);
    }

    public void Reset()
    {
        AimBlend = 0f;
        PipBoyBlend = 0f;
        RecoilAdd = 0f;
    }
}
