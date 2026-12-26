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
    ReloadCancel,
    PowerAttack,
    Throw,
    PlaceMine,
    Bash,
    UseStimpak,
}

public enum PlayerLocomotionRole
{
    Idle,
    Run,
    Sprint,
    Fall,
    Jump,
    Land,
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
    private static readonly string[] TwoHandMeleeLocomotionFolders = ["2hm", "h2h"];
    private static readonly string[] RifleLocomotionFolders = ["2hr", "rifle", "h2h"];
    private static readonly string[] HeavyLocomotionFolders = ["2ha", "heavy", "h2h"];
    private static readonly string[] MineLocomotionFolders = ["mine", "h2h"];
    private static readonly string[] PipBoyFolders = ["pipboy", "mt/neutral", "h2h"];
    private static readonly string[] CommonFolders = ["common"];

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
    private static readonly string[] FirstPersonFireA = ["firesingle", "wpnfiresingleready", "wpnfiresinglereadya", "wpnfiresinglesighted", "attacka", "attackb", "fire"];
    private static readonly string[] FirstPersonFireB = ["firesingle", "wpnfiresingleready", "wpnfiresinglereadyb", "wpnfiresinglesighted", "attackb", "attacka", "fire"];
    private static readonly string[] ThirdPersonFireA = ["FireSingle", "AttackStandingA", "AttackStandingB", "WpnFire"];
    private static readonly string[] ThirdPersonFireB = ["FireSingle", "AttackStandingB", "AttackStandingA", "WpnFire"];
    private static readonly string[] FirstPersonPowerAttack = ["attackpowerstanding", "wpnmelee", "attacka"];
    private static readonly string[] ThirdPersonPowerAttack = ["AttackStandingPower", "AttackStandingA"];
    private static readonly string[] GrenadeThrow = ["WpnGrenadeThrow", "wpngrenadethrow"];
    private static readonly string[] MineThrow = ["WpnMineThrow", "wpnminethrow"];
    private static readonly string[] FirstPersonReload = ["reload", "wpnreload"];
    private static readonly string[] ThirdPersonReload = ["Reload", "WpnReload"];
    private static readonly string[] FirstPersonPipBoyRaise = ["pipboyenter", "pipboyopen", "pipboyup", "enter"];
    private static readonly string[] ThirdPersonPipBoyRaise = ["PipboyEnter", "PipBoyEnter", "PipboyOpen"];
    private static readonly string[] FirstPersonPipBoyLower = ["pipboyexit", "pipboyclose", "pipboydown", "exit"];
    private static readonly string[] ThirdPersonPipBoyLower = ["PipboyExit", "PipBoyExit", "PipboyClose"];
    private static readonly string[] FirstPersonStimpak = ["usestimpakonself"];
    private static readonly string[] ThirdPersonStimpak = ["UseStimpackOnSelf", "usestimpackonself", "usestimpakonself"];
    private static readonly string[] FirstPersonAimIdle = ["sightsidle", "aimidle", "ironsightsidle", "wpnidlesighted", "idle"];
    private static readonly string[] ThirdPersonAimIdle = ["SightsIdle", "AimIdle", "IronSightsIdle", "Idle"];
    private static readonly string[] FirstPersonIdle = ["idle", "wpnidleready", "wpnidlegundown"];
    private static readonly string[] FirstPersonRun = ["runforward", "wpnrunforwardready", "wpnrungundown"];
    private static readonly string[] FirstPersonSprint = ["sprintforward", "wpnsprint", "runforward", "wpnrunforwardready"];
    private static readonly string[] FirstPersonFall = ["jumpfall", "wpnjumpfalladd"];
    private static readonly string[] FirstPersonJump = ["jumpstart", "wpnjumpstartadd"];
    private static readonly string[] FirstPersonLand = ["jumpland", "wpnjumplandadd"];
    private static readonly string[] FirstPersonPipBoyIdle = ["pipboyidle", "idle"];
    private static readonly string[] ThirdPersonPipBoyIdle = ["PipboyIdle", "PipBoyIdle", "Idle"];
    private static readonly string[] FirstPersonRecoil = ["wpnafterjigglefiresingleadd", "firesingle", "wpnfiresingleready", "wpnfiresinglesighted", "recoil", "attacka"];
    private static readonly string[] ThirdPersonRecoil = ["FireSingle", "Recoil", "AttackStandingA"];
    private static readonly string[] FirstPersonBolt = ["bolt", "chamber", "wpnbolt", "rack"];
    private static readonly string[] ThirdPersonBolt = ["Bolt", "Chamber", "WpnBolt", "Rack"];
    private static readonly string[] FirstPersonMagIn = ["magin", "magazinein", "insertmag", "reloadmag"];
    private static readonly string[] ThirdPersonMagIn = ["MagIn", "MagazineIn", "InsertMag", "ReloadMag"];
    private static readonly string[] FirstPersonReloadComplete = ["reloadcomplete", "reloadend", "reloadfinish"];
    private static readonly string[] ThirdPersonReloadComplete = ["ReloadComplete", "ReloadEnd", "ReloadFinish"];

    private static readonly IReadOnlyList<string>[] LocomotionFoldersByType =
    [
        H2hFolders,
        OneHandMeleeFolders,
        OneHandMeleeFolders,
        OneHandMeleeFolders,
        OneHandMeleeFolders,
        TwoHandMeleeLocomotionFolders,
        TwoHandMeleeLocomotionFolders,
        PistolFolders,
        RifleLocomotionFolders,
        HeavyLocomotionFolders,
        GrenadeFolders,
        MineLocomotionFolders,
    ];

    public static IReadOnlyList<string> WeaponFolders(int? animationType)
    {
        if (animationType is not { } type || type < 0 || type >= WeaponFoldersByType.Length)
            return H2hFolders;
        return WeaponFoldersByType[type];
    }

    public static IReadOnlyList<string> LocomotionFolders(int? animationType)
    {
        if (animationType is not { } type || type < 0 || type >= LocomotionFoldersByType.Length)
            return H2hFolders;
        return LocomotionFoldersByType[type];
    }

    public static IReadOnlyList<string> PipBoyFolderCandidates() => PipBoyFolders;

    public static IReadOnlyList<string> CommonFolderCandidates() => CommonFolders;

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
        if (kind == PlayerWeaponAnimEvent.UseStimpak) return firstPerson ? FirstPersonStimpak : ThirdPersonStimpak;
        return AttackClipNames(kind, firstPerson);
    }

    private static string[] AttackClipNames(PlayerWeaponAnimEvent kind, bool firstPerson) => kind switch
    {
        PlayerWeaponAnimEvent.PowerAttack or PlayerWeaponAnimEvent.Bash => firstPerson ? FirstPersonPowerAttack : ThirdPersonPowerAttack,
        PlayerWeaponAnimEvent.Throw => GrenadeThrow,
        PlayerWeaponAnimEvent.PlaceMine => MineThrow,
        _ => [],
    };

    // Invariant: guns, bare hands, and melee weapons swing on the button press; throwables and mines swing when released.
    public static bool SwingsOnPress(string? weaponKey, int? animationType) => weaponKey is null || animationType is >= 0 and <= 9;

    private static string[] ResolveFireClipNames(bool firstPerson, bool alternateAttack)
    {
        if (firstPerson) return alternateAttack ? FirstPersonFireB : FirstPersonFireA;
        return alternateAttack ? ThirdPersonFireB : ThirdPersonFireA;
    }

    private static string[] ResolveReloadClipNames(bool firstPerson) =>
        firstPerson ? FirstPersonReload : ThirdPersonReload;

    public static IReadOnlyList<string> AimIdleClipNames(bool firstPerson) =>
        firstPerson ? FirstPersonAimIdle : ThirdPersonAimIdle;

    public static IReadOnlyList<string> LocomotionClipNames(PlayerLocomotionRole role) => role switch
    {
        PlayerLocomotionRole.Idle => FirstPersonIdle,
        PlayerLocomotionRole.Run => FirstPersonRun,
        PlayerLocomotionRole.Sprint => FirstPersonSprint,
        PlayerLocomotionRole.Fall => FirstPersonFall,
        PlayerLocomotionRole.Jump => FirstPersonJump,
        _ => FirstPersonLand,
    };

    public static IReadOnlyList<string> WeaponFolderNames(IEnumerable<string> entries, string root)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(root);
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "h2h" };
        foreach (string entry in entries)
        {
            string normalized = entry.Replace('\\', '/');
            if (!normalized.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            int slash = normalized.IndexOf('/', root.Length);
            if (slash <= root.Length) continue;
            string folder = normalized.Substring(root.Length, slash - root.Length).ToLowerInvariant();
            if (seen.Add(folder)) names.Add(folder);
        }
        names.Sort(StringComparer.Ordinal);
        return names;
    }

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

    public static bool IsBipedSkeleton(IReadOnlyList<string> boneNames)
    {
        ArgumentNullException.ThrowIfNull(boneNames);
        for (int i = 0; i < boneNames.Count; i++)
        {
            if (boneNames[i] is not { } name) continue;
            foreach (string marker in BipedMarkers)
                if (name.Contains(marker, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public static bool ShouldWarnEmptyUpperBodyFilter(IReadOnlyList<string> boneNames, IReadOnlyList<int> parentIndices)
    {
        ArgumentNullException.ThrowIfNull(boneNames);
        ArgumentNullException.ThrowIfNull(parentIndices);
        return IsBipedSkeleton(boneNames) && ResolveUpperBodyBones(boneNames, parentIndices).Count == 0;
    }

    public static bool ShouldWarnEmptyUpperBodyFilter(bool hasSkeleton, IReadOnlyList<string> boneNames, IReadOnlyList<int> parentIndices) =>
        !hasSkeleton || ShouldWarnEmptyUpperBodyFilter(boneNames, parentIndices);

    private static readonly string[] BipedMarkers = ["pelvis", "bip01", "lleg", "rleg", "larm", "rarm", "spine", "chest"];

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
            if (!upper.Add(bone)) continue;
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
        var visited = new HashSet<int>();
        var pending = new Stack<int>();
        pending.Push(start);
        while (pending.Count > 0)
        {
            int bone = pending.Pop();
            if (!visited.Add(bone)) continue;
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
        var visited = new HashSet<int>();
        var pending = new Stack<(int Bone, int Depth)>();
        pending.Push((start, depth));
        int deepest = depth;
        while (pending.Count > 0)
        {
            var (bone, currentDepth) = pending.Pop();
            if (!visited.Add(bone)) continue;
            if (currentDepth > deepest) deepest = currentDepth;
            foreach (int child in children[bone]) pending.Push((child, currentDepth + 1));
        }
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
        var visited = new HashSet<int>();
        var pending = new Stack<int>();
        pending.Push(start);
        while (pending.Count > 0)
        {
            int bone = pending.Pop();
            if (!visited.Add(bone)) continue;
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

    public void TriggerRecoil(float strength = 1f) =>
        RecoilAdd = float.IsFinite(strength) ? Math.Clamp(strength, 0f, 1f) : 0f;

    public void Step(float dt, float blendSharpness, PlayerUpperBodyTargets targets)
    {
        if (!float.IsFinite(dt) || dt <= 0f)
            return;
        float sharpness = float.IsFinite(blendSharpness) && blendSharpness > 0f ? blendSharpness : 0f;
        float k = sharpness > 0f ? 1f - MathF.Exp(-sharpness * dt) : 0f;
        float aimTarget = float.IsFinite(targets.AimBlend) ? Math.Clamp(targets.AimBlend, 0f, 1f) : 0f;
        float pipBoyTarget = float.IsFinite(targets.PipBoyBlend) ? Math.Clamp(targets.PipBoyBlend, 0f, 1f) : 0f;
        AimBlend += (aimTarget - AimBlend) * k;
        PipBoyBlend += (pipBoyTarget - PipBoyBlend) * k;
        if (RecoilAdd > 0f)
            RecoilAdd = MathF.Max(0f, RecoilAdd * MathF.Exp(-RecoilDecaySpeed * dt) - 0.01f * dt);
    }

    public void Reset()
    {
        AimBlend = 0f;
        PipBoyBlend = 0f;
        RecoilAdd = 0f;
    }
}

public static class WeaponBoneResolver
{
    public static readonly IReadOnlyList<string> Candidates = ["Weapon", "WEAPON", "RArm_Hand", "RArm_Hand_skin"];

    public static string? Resolve(Func<string, int> findBone)
    {
        foreach (var name in Candidates)
            if (findBone(name) >= 0) return name;
        return null;
    }

    public static string? Resolve(Func<string, int> findBone, int boneCount, Func<int, string> boneNameAt)
    {
        if (Resolve(findBone) is { } exact) return exact;
        foreach (var candidate in Candidates)
            for (int i = 0; i < boneCount; i++)
            {
                string name = boneNameAt(i);
                if (string.Equals(name, candidate, StringComparison.OrdinalIgnoreCase)) return name;
            }
        return null;
    }
}

public static class WeaponModelPathResolver
{
    public static IReadOnlyList<string> SelectModKeys(IReadOnlyList<string>? instanceMods, Func<IReadOnlyList<string>> defaultMods) =>
        instanceMods is { Count: > 0 } ? instanceMods : defaultMods();

    public static IReadOnlyList<string> Collect(string? primaryModel, string? firstPersonModel, IEnumerable<string?>? modModels = null)
    {
        string? root = !string.IsNullOrWhiteSpace(primaryModel) ? primaryModel : firstPersonModel;
        if (string.IsNullOrWhiteSpace(root)) return Array.Empty<string>();
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Add(result, seen, root);
        if (modModels is not null)
            foreach (var mod in modModels)
                Add(result, seen, mod);
        return result;
    }

    private static void Add(List<string> result, HashSet<string> seen, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string trimmed = path.Trim();
        if (seen.Add(trimmed)) result.Add(trimmed);
    }
}

public readonly record struct WeaponAttachmentStep(bool Reload, bool Visible, bool Changed);

public sealed class WeaponAttachmentState
{
    private string? _key;
    private string? _loadedKey;
    private string[]? _loadedMods;
    private bool _loadedHasMods;
    private bool _visible;

    public string? Key => _key;

    public WeaponAttachmentStep Sync(string? weaponKey, bool isDrawn, IReadOnlyList<string>? modKeys = null)
    {
        weaponKey = string.IsNullOrEmpty(weaponKey) ? null : weaponKey;
        bool visible = isDrawn && weaponKey is not null;
        if (visible)
        {
            bool reload = !MatchesLoaded(weaponKey, modKeys);
            bool changed = reload || !_visible;
            if (reload) SetLoaded(weaponKey, modKeys);
            _visible = true;
            _key = weaponKey;
            return new WeaponAttachmentStep(reload, true, changed);
        }
        bool unload = _loadedKey is not null && (weaponKey is null || !MatchesLoaded(weaponKey, modKeys));
        bool hideChanged = unload || _visible;
        if (unload) InvalidateLoad();
        _visible = false;
        _key = weaponKey;
        return new WeaponAttachmentStep(unload, false, hideChanged);
    }

    public void InvalidateLoad()
    {
        _loadedKey = null;
        _loadedMods = null;
        _loadedHasMods = false;
    }

    public void Reset()
    {
        _key = null;
        InvalidateLoad();
        _visible = false;
    }

    private bool MatchesLoaded(string? weaponKey, IReadOnlyList<string>? modKeys)
    {
        if (!string.Equals(_loadedKey, weaponKey, StringComparison.Ordinal)) return false;
        if (modKeys is null) return !_loadedHasMods;
        if (!_loadedHasMods) return false;
        var loaded = _loadedMods;
        int count = modKeys.Count;
        if ((loaded?.Length ?? 0) != count) return false;
        for (int i = 0; i < count; i++)
            if (!string.Equals(loaded![i], modKeys[i], StringComparison.Ordinal)) return false;
        return true;
    }

    private void SetLoaded(string? weaponKey, IReadOnlyList<string>? modKeys)
    {
        _loadedKey = weaponKey;
        if (modKeys is null)
        {
            _loadedHasMods = false;
            _loadedMods = null;
            return;
        }
        _loadedHasMods = true;
        if (modKeys.Count == 0)
        {
            _loadedMods = Array.Empty<string>();
            return;
        }
        var copy = new string[modKeys.Count];
        for (int i = 0; i < copy.Length; i++) copy[i] = modKeys[i];
        _loadedMods = copy;
    }
}

public static class AnimObjectBoneResolver
{
    public const string StimpakSkinnedModel = "meshes/animobjects/animobjectstimpackskinned.nif";
    public const string StimpakRigidModel = "meshes/animobjects/stimpakanimobject.nif";
    public static readonly IReadOnlyList<string> StimpakCandidates = ["AnimObjectL1", "AnimObjectL2", "LArm_Hand", "AnimObjectA"];

    public static string? Resolve(Func<string, int> findBone, int boneCount, Func<int, string> boneNameAt, IReadOnlyList<string>? candidates = null)
    {
        var names = candidates ?? StimpakCandidates;
        foreach (var candidate in names)
            if (findBone(candidate) >= 0) return candidate;
        foreach (var candidate in names)
            for (int i = 0; i < boneCount; i++)
            {
                string name = boneNameAt(i);
                if (string.Equals(name, candidate, StringComparison.OrdinalIgnoreCase)) return name;
            }
        return null;
    }
}

public sealed class AnimObjectVisibilityState
{
    public string? ActiveModel { get; private set; }
    public bool Visible { get; private set; }

    public (bool Load, bool Visible) Show(string modelPath)
    {
        bool load = !string.Equals(ActiveModel, modelPath, StringComparison.OrdinalIgnoreCase);
        ActiveModel = modelPath;
        Visible = true;
        return (load, true);
    }

    public bool Hide()
    {
        bool changed = Visible;
        Visible = false;
        return changed;
    }

    public void Reset()
    {
        ActiveModel = null;
        Visible = false;
    }
}
