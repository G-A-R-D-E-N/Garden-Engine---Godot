using System;
using System.Collections.Generic;

namespace OpenCommonwealth;

public enum PlayerWeaponAnimEvent
{
    Equip,
    Holster,
    Fire,
    Reload,
    PipBoyRaise,
    PipBoyLower,
    Bolt,
    MagIn,
    ReloadComplete,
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

    private static readonly IReadOnlyList<string>[] WeaponFoldersByType =
    [
        H2hFolders,
        OneHandMeleeFolders,
        OneHandMeleeFolders,
        OneHandMeleeFolders,
        OneHandMeleeFolders,
        TwoHandMeleeFolders,
        TwoHandMeleeFolders,
        PistolFolders,
        RifleFolders,
        HeavyFolders,
        GrenadeFolders,
        MineFolders,
    ];

    private static readonly string[] FirstPersonEquip = ["equip", "wpnequip", "draw"];
    private static readonly string[] ThirdPersonEquip = ["Equip", "WpnEquip", "Draw"];
    private static readonly string[] FirstPersonHolster = ["unequip", "holster", "wpnunequip"];
    private static readonly string[] ThirdPersonHolster = ["Unequip", "Holster", "WpnUnequip"];
    private static readonly string[] FirstPersonFireA = ["firesingle", "attacka", "attackb", "fire"];
    private static readonly string[] FirstPersonFireB = ["firesingle", "attackb", "attacka", "fire"];
    private static readonly string[] ThirdPersonFireA = ["FireSingle", "AttackStandingA", "AttackStandingB", "WpnFire"];
    private static readonly string[] ThirdPersonFireB = ["FireSingle", "AttackStandingB", "AttackStandingA", "WpnFire"];
    private static readonly string[] FirstPersonReload = ["reload", "wpnreload"];
    private static readonly string[] ThirdPersonReload = ["Reload", "WpnReload"];
    private static readonly string[] FirstPersonPipBoyRaise = ["pipboyenter", "pipboyopen", "enter"];
    private static readonly string[] ThirdPersonPipBoyRaise = ["PipboyEnter", "PipBoyEnter", "PipboyOpen"];
    private static readonly string[] FirstPersonPipBoyLower = ["pipboyexit", "pipboyclose", "exit"];
    private static readonly string[] ThirdPersonPipBoyLower = ["PipboyExit", "PipBoyExit", "PipboyClose"];
    private static readonly string[] FirstPersonAimIdle = ["sightsidle", "aimidle", "ironsightsidle", "idle"];
    private static readonly string[] ThirdPersonAimIdle = ["SightsIdle", "AimIdle", "IronSightsIdle", "Idle"];
    private static readonly string[] FirstPersonPipBoyIdle = ["pipboyidle", "idle"];
    private static readonly string[] ThirdPersonPipBoyIdle = ["PipboyIdle", "PipBoyIdle", "Idle"];
    private static readonly string[] FirstPersonRecoil = ["firesingle", "recoil", "attacka"];
    private static readonly string[] ThirdPersonRecoil = ["FireSingle", "Recoil", "AttackStandingA"];
    private static readonly string[] FirstPersonBolt = ["bolt", "chamber", "wpnbolt", "rack"];
    private static readonly string[] ThirdPersonBolt = ["Bolt", "Chamber", "WpnBolt", "Rack"];
    private static readonly string[] FirstPersonMagIn = ["magin", "magazinein", "insertmag", "reloadmag"];
    private static readonly string[] ThirdPersonMagIn = ["MagIn", "MagazineIn", "InsertMag", "ReloadMag"];
    private static readonly string[] FirstPersonReloadComplete = ["reloadcomplete", "reloadend", "reloadfinish"];
    private static readonly string[] ThirdPersonReloadComplete = ["ReloadComplete", "ReloadEnd", "ReloadFinish"];

    public static IReadOnlyList<string> WeaponFolders(int? animationType)
    {
        if (animationType is not { } type || type < 0 || type >= WeaponFoldersByType.Length)
            return H2hFolders;
        return WeaponFoldersByType[type];
    }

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
            return string.Concat(normalized.AsSpan(0, animIdx + "/animations/".Length), cleanFolder, "/");

        if (normalized.StartsWith("animations/", StringComparison.OrdinalIgnoreCase))
            return "animations/" + cleanFolder + "/";

        string trimmed = normalized.TrimEnd('/');
        int lastSlash = trimmed.LastIndexOf('/');
        return lastSlash >= 0 ? string.Concat(trimmed.AsSpan(0, lastSlash + 1), cleanFolder, "/") : cleanFolder + "/";
    }

    public static IReadOnlyList<string> ActionClipNames(PlayerWeaponAnimEvent kind, bool firstPerson, bool alternateAttack = false)
    {
        if (kind == PlayerWeaponAnimEvent.Equip) return firstPerson ? FirstPersonEquip : ThirdPersonEquip;
        if (kind == PlayerWeaponAnimEvent.Holster) return firstPerson ? FirstPersonHolster : ThirdPersonHolster;
        if (kind == PlayerWeaponAnimEvent.Fire) return ResolveFireClipNames(firstPerson, alternateAttack);
        if (kind == PlayerWeaponAnimEvent.Reload) return ResolveReloadClipNames(firstPerson);
        if (kind == PlayerWeaponAnimEvent.Bolt) return firstPerson ? FirstPersonBolt : ThirdPersonBolt;
        if (kind == PlayerWeaponAnimEvent.MagIn) return firstPerson ? FirstPersonMagIn : ThirdPersonMagIn;
        if (kind == PlayerWeaponAnimEvent.ReloadComplete) return firstPerson ? FirstPersonReloadComplete : ThirdPersonReloadComplete;
        if (kind == PlayerWeaponAnimEvent.PipBoyRaise) return firstPerson ? FirstPersonPipBoyRaise : ThirdPersonPipBoyRaise;
        if (kind == PlayerWeaponAnimEvent.PipBoyLower) return firstPerson ? FirstPersonPipBoyLower : ThirdPersonPipBoyLower;
        return Array.Empty<string>();
    }

    private static string[] ResolveFireClipNames(bool firstPerson, bool alternateAttack)
    {
        if (firstPerson) return alternateAttack ? FirstPersonFireB : FirstPersonFireA;
        return alternateAttack ? ThirdPersonFireB : ThirdPersonFireA;
    }

    private static string[] ResolveReloadClipNames(bool firstPerson) =>
        firstPerson ? FirstPersonReload : ThirdPersonReload;

    public static IReadOnlyList<string> AimIdleClipNames(bool firstPerson) =>
        firstPerson ? FirstPersonAimIdle : ThirdPersonAimIdle;

    public static IReadOnlyList<string> PipBoyIdleClipNames(bool firstPerson) =>
        firstPerson ? FirstPersonPipBoyIdle : ThirdPersonPipBoyIdle;

    public static IReadOnlyList<string> RecoilClipNames(bool firstPerson) =>
        firstPerson ? FirstPersonRecoil : ThirdPersonRecoil;

    public static string? ResolveFirstExisting(
        string baseClipDir,
        IReadOnlyList<string> folders,
        IReadOnlyList<string> clipNames,
        Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(clipNames);
        ArgumentNullException.ThrowIfNull(exists);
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

    public static double ClipPlaybackRate(double clipLengthSeconds, double targetSeconds, double authoredSpeed)
    {
        double speed = double.IsFinite(authoredSpeed) && authoredSpeed > 0.0 ? authoredSpeed : 1.0;
        if (!double.IsFinite(clipLengthSeconds) || clipLengthSeconds <= 0.0) return speed;
        if (!double.IsFinite(targetSeconds) || targetSeconds <= 0.0) return speed;
        return clipLengthSeconds / targetSeconds;
    }
}

public static class UpperBodyBoneMaskRules
{
    public static IReadOnlyList<string> ResolveUpperBodyBones(IReadOnlyList<string> boneNames, IReadOnlyList<int> parentIndices)
    {
        ArgumentNullException.ThrowIfNull(boneNames);
        ArgumentNullException.ThrowIfNull(parentIndices);
        var upper = UpperIndices(boneNames.Count, parentIndices, boneNames);
        var result = new List<string>();
        for (int i = 0; i < boneNames.Count; i++)
            if (upper.Contains(i) && !string.IsNullOrWhiteSpace(boneNames[i])) result.Add(boneNames[i]);
        return result;
    }

    public static bool IsUpperBodyBone(IReadOnlyList<string> boneNames, IReadOnlyList<int> parentIndices, int index)
    {
        ArgumentNullException.ThrowIfNull(boneNames);
        ArgumentNullException.ThrowIfNull(parentIndices);
        return index >= 0 && index < boneNames.Count && UpperIndices(boneNames.Count, parentIndices, boneNames).Contains(index);
    }

    private static readonly string[] UpperMarkers = ["spine", "chest", "torso", "neck", "head", "shoulder", "arm", "hand"];

    private static HashSet<int> UpperIndices(int count, IReadOnlyList<int> parentIndices, IReadOnlyList<string> boneNames)
    {
        var upper = new HashSet<int>();
        if (count == 0) return upper;
        var children = ChildrenOf(parentIndices, count);
        int pelvis = PelvisIndex(parentIndices, boneNames);
        if (pelvis < 0) return upper;
        int best = TorsoChild(children, pelvis, boneNames);
        if (best < 0) best = pelvis;
        var pending = new Stack<int>();
        pending.Push(best);
        while (pending.Count > 0)
        {
            int bone = pending.Pop();
            upper.Add(bone);
            foreach (int nested in children[bone]) pending.Push(nested);
        }
        return upper;
    }

    private static int TorsoChild(List<int>[] children, int pelvis, IReadOnlyList<string> boneNames)
    {
        int best = -1;
        int bestScore = -1;
        foreach (int child in children[pelvis])
        {
            int score = SubtreeDepth(children, child, 0) * 2 + (SubtreeBranches(children, child) ? 1 : 0) + (SubtreeHasUpperMarker(children, child, boneNames) ? 10 : 0);
            if (score > bestScore)
            {
                bestScore = score;
                best = child;
            }
        }
        return best;
    }

    private static bool SubtreeHasUpperMarker(List<int>[] children, int start, IReadOnlyList<string> boneNames)
    {
        var pending = new Stack<int>();
        pending.Push(start);
        while (pending.Count > 0)
        {
            int bone = pending.Pop();
            if (bone >= 0 && bone < boneNames.Count && boneNames[bone] is { } name)
            {
                foreach (string marker in UpperMarkers)
                    if (name.Contains(marker, StringComparison.OrdinalIgnoreCase)) return true;
            }
            foreach (int child in children[bone]) pending.Push(child);
        }
        return false;
    }

    private static int SubtreeDepth(List<int>[] children, int start, int depth)
    {
        int deepest = depth;
        foreach (int child in children[start])
            deepest = Math.Max(deepest, SubtreeDepth(children, child, depth + 1));
        return deepest;
    }

    private static int PelvisIndex(IReadOnlyList<int> parents, IReadOnlyList<string> boneNames)
    {
        for (int i = 0; i < boneNames.Count; i++)
            if (boneNames[i] is { } name && name.Contains("pelvis", StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    private static List<int>[] ChildrenOf(IReadOnlyList<int> parents, int count)
    {
        var children = new List<int>[count];
        for (int i = 0; i < count; i++) children[i] = new List<int>();
        for (int i = 0; i < count; i++)
        {
            int parent = ParentOf(parents, i);
            if (parent >= 0 && parent < count && parent != i) children[parent].Add(i);
        }
        return children;
    }

    private static bool SubtreeBranches(List<int>[] children, int start)
    {
        var pending = new Stack<int>();
        pending.Push(start);
        while (pending.Count > 0)
        {
            int bone = pending.Pop();
            if (children[bone].Count > 1) return true;
            foreach (int child in children[bone]) pending.Push(child);
        }
        return false;
    }

    private static int ParentOf(IReadOnlyList<int> parents, int index) =>
        index >= 0 && index < parents.Count ? parents[index] : -1;
}

public readonly record struct PlayerUpperBodyTargets(float AimBlend, float PipBoyBlend);

public sealed class PlayerUpperBodyState
{
    public const float RecoilDecaySpeed = 12f;

    public float AimBlend { get; private set; }
    public float PipBoyBlend { get; private set; }
    public float RecoilAdd { get; private set; }

    public static bool ShouldApplyWeaponLayers(int upperBodyBoneCount) => upperBodyBoneCount > 0;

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
