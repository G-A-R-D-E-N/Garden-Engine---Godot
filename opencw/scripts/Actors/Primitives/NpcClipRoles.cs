using System.Collections.Generic;
using System.Linq;
using System;

namespace OpenCommonwealth;

public enum NpcLocoState { Idle, Walk, Run, Sit, Sleep, Use }

public enum HeadingRestore { Skip, Turn, Snap }

// Constraint: no Godot types here so the transitions are unit-testable without the engine; NpcLocomotion feeds it the smoothed and the commanded speed.
public sealed class TurnGate
{
    public const int ArmedFrames = 2;

    private int _frames;

    public bool Armed => _frames > 0;

    // Invariant: the one-shot reports active only after the tree has run, so a fired turn stays armed until it shows active or ArmedFrames ticks pass.
    public bool TryArm(bool active)
    {
        if (Armed || active) return false;
        _frames = ArmedFrames;
        return true;
    }

    public void Tick(bool active)
    {
        if (_frames == 0) return;
        _frames = active ? 0 : _frames - 1;
    }
}

public sealed class NpcLocomotionStates
{
    public const float TimeScaleLimit = 1.5f;

    private readonly bool[] _clips = new bool[Enum.GetValues<NpcLocoState>().Length];
    private NpcLocoState? _wanted;

    public NpcLocomotionStates(float walkSpeed, float runSpeed, float stillSpeed, bool sit, bool sleep, bool use)
    {
        WalkSpeed = walkSpeed;
        RunSpeed = runSpeed;
        StillSpeed = stillSpeed;
        _clips[(int)NpcLocoState.Sit] = sit;
        _clips[(int)NpcLocoState.Sleep] = sleep;
        _clips[(int)NpcLocoState.Use] = use;
    }

    public float WalkSpeed { get; }

    public float RunSpeed { get; }

    public float StillSpeed { get; }

    public NpcLocoState State { get; private set; }

    public static bool IsPose(NpcLocoState state) => state >= NpcLocoState.Sit;

    public bool HasPose(NpcLocoState state) => IsPose(state) && _clips[(int)state];

    public bool Request(NpcLocoState pose)
    {
        if (!HasPose(pose)) return false;
        _wanted = pose;
        return true;
    }

    public bool Release()
    {
        bool posed = _wanted != null || IsPose(State);
        _wanted = null;
        return posed;
    }

    // Constraint: a pose starts only once the smoothed speed is below StillSpeed, and any commanded movement drops the request.
    public NpcLocoState Update(float speed, float commandedSpeed)
    {
        if (commandedSpeed > StillSpeed) _wanted = null;
        State = _wanted is { } pose && speed <= StillSpeed ? pose : Gait(speed);
        return State;
    }

    private NpcLocoState Gait(float speed)
    {
        bool split = RunSpeed > WalkSpeed;
        float cut = split ? (WalkSpeed + RunSpeed) * 0.5f : float.PositiveInfinity, band = split ? (RunSpeed - WalkSpeed) * 0.1f : 0f;
        if (speed > (State == NpcLocoState.Run ? cut - band : cut + band)) return NpcLocoState.Run;
        return speed > (State is NpcLocoState.Walk or NpcLocoState.Run ? StillSpeed * 0.5f : StillSpeed) ? NpcLocoState.Walk : NpcLocoState.Idle;
    }

    // Constraint: a body turn must not start for a posed NPC or while a turn clip plays, or it spins the NPC through its furniture or fights the clip.
    public static bool MayFace(NpcLocoState state, bool turnClipActive) => !IsPose(state) && !turnClipActive;

    // Constraint: a busy NPC (posed, on furniture, walking) keeps its pose; a restore that interrupted a turn or meets a turn clip snaps, since a turn cannot start then; otherwise it turns back.
    public static HeadingRestore RestorePlan(bool busy, bool turnClipActive, bool turnWasRunning, bool alive) =>
        !alive || busy ? HeadingRestore.Skip : turnClipActive || turnWasRunning ? HeadingRestore.Snap : HeadingRestore.Turn;

    // Constraint: signed yaw about Up from heading (fromX, fromZ) to (toX, toZ), the same sign as Godot's Vector3.SignedAngleTo about Vector3.Up.
    public static float HeadingYaw(float fromX, float fromZ, float toX, float toZ) =>
        MathF.Atan2(fromZ * toX - fromX * toZ, fromX * toX + fromZ * toZ);

    public const float TurnThreshold = 0.8f;
    public const float MaxTurnSeconds = 3f;
    private const float QuarterTurn = MathF.PI / 2f;

    // Constraint: turn first only at or past TurnThreshold (our choice, UNVERIFIED as the engine rule).
    public static bool TurnNeeded(float yawRadians) => float.IsFinite(yawRadians) && MathF.Abs(yawRadians) >= TurnThreshold;

    // Constraint: a body turn with no clip runs at a quarter turn per second, capped like a clip turn.
    public static float FallbackTurnSeconds(float yawRadians) => Math.Min(MathF.Abs(yawRadians) / QuarterTurn, MaxTurnSeconds);

    // Constraint: authored rate, else the clip length is a quarter turn.
    public static float TurnSeconds(float yawRadians, float authoredRate, float clipSeconds)
    {
        float rate = float.IsFinite(authoredRate) && MathF.Abs(authoredRate) >= 0.05f ? MathF.Abs(authoredRate) : QuarterTurn / MathF.Max(clipSeconds, 0.1f);
        return Math.Min(MathF.Abs(yawRadians) / rate, MaxTurnSeconds);
    }

    // Constraint: below the slowest authored gait the blend space already matches speed; only a speed past the fastest gait stretches playback.
    public static float TimeScale(float speed, float fastestAuthored) =>
        fastestAuthored > 0f && speed > fastestAuthored ? Math.Min(speed / fastestAuthored, TimeScaleLimit) : 1f;
}

public enum NpcCombatAction { Attack, Fire, Melee, Draw, Reload, HitReact }

// Constraint: no Godot types here so upper-body blend fade timing is unit-testable without the engine.
public sealed class NpcUpperBodyBlendState
{
    public const float DefaultFadeIn = 0.08f;
    public const float DefaultFadeOut = 0.18f;

    private float _elapsed;
    private float _duration;
    private float _fadeIn;
    private float _fadeOut;

    public bool Active { get; private set; }
    public string? ClipName { get; private set; }
    public float Weight { get; private set; }
    public float Remaining => Active ? MathF.Max(0f, _duration - _elapsed) : 0f;

    public void Trigger(string clipName, float durationSeconds, float fadeInSeconds = DefaultFadeIn, float fadeOutSeconds = DefaultFadeOut)
    {
        if (string.IsNullOrEmpty(clipName) || !float.IsFinite(durationSeconds) || durationSeconds <= 0f)
        {
            Clear();
            return;
        }
        ClipName = clipName;
        _elapsed = 0f;
        _duration = durationSeconds;
        _fadeIn = float.IsFinite(fadeInSeconds) && fadeInSeconds > 0f ? MathF.Min(fadeInSeconds, durationSeconds * 0.5f) : 0f;
        _fadeOut = float.IsFinite(fadeOutSeconds) && fadeOutSeconds > 0f ? MathF.Min(fadeOutSeconds, durationSeconds * 0.5f) : 0f;
        Active = true;
        Weight = _fadeIn <= 0f ? 1f : 0f;
    }

    public void Clear()
    {
        Active = false;
        ClipName = null;
        _elapsed = 0f;
        _duration = 0f;
        Weight = 0f;
    }

    public float Step(float delta)
    {
        if (!Active) return 0f;
        if (!float.IsFinite(delta) || delta < 0f) delta = 0f;
        _elapsed += delta;
        if (_elapsed >= _duration)
        {
            Clear();
            return 0f;
        }
        float fadeInWeight = _fadeIn > 0f ? Math.Clamp(_elapsed / _fadeIn, 0f, 1f) : 1f;
        float remaining = _duration - _elapsed;
        float fadeOutWeight = _fadeOut > 0f ? Math.Clamp(remaining / _fadeOut, 0f, 1f) : 1f;
        Weight = MathF.Min(fadeInWeight, fadeOutWeight);
        return Weight;
    }
}

// Constraint: no Godot types here so spine/arm/head bone mask selection is unit-testable without the engine.
public static class UpperBodyBoneFilter
{
    public static readonly string[] StandardUpperBodyBones =
    [
        "Spine1", "Spine2", "Chest", "Neck", "Head", "PipboyBone",
        "LArm_Collarbone", "LArm_UpperArm", "LArm_ForeArm1", "LArm_ForeArm2", "LArm_ForeArm3", "LArm_Hand",
        "LArm_UpperTwist1", "LArm_UpperTwist2",
        "RArm_Collarbone", "RArm_UpperArm", "RArm_ForeArm1", "RArm_ForeArm2", "RArm_ForeArm3", "RArm_Hand",
        "RArm_UpperTwist1", "RArm_UpperTwist2",
        "Weapon", "WeaponBolt", "WeaponExtra1", "WeaponExtra2", "WeaponExtra3",
    ];

    private static readonly string[] LowerBodyTokens =
    [
        "root", "com", "pelvis", "lleg", "rleg", "leg_", "thigh", "calf", "foot", "toe", "tail", "hip",
    ];

    private static readonly string[] UpperBodyTokens =
    [
        "spine", "chest", "torso", "neck", "head", "jaw", "larm", "rarm", "arm_", "clavicle",
        "collarbone", "shoulder", "forearm", "hand", "finger", "thumb", "wrist", "weapon", "pipboy", "claw", "pincer",
    ];

    public static bool IsUpperBodyBone(string boneName)
    {
        if (string.IsNullOrWhiteSpace(boneName)) return false;
        string lower = boneName.Trim().ToLowerInvariant();
        foreach (var lowerToken in LowerBodyTokens)
            if (lower == lowerToken || lower.StartsWith(lowerToken, StringComparison.Ordinal)) return false;
        foreach (var upperToken in UpperBodyTokens)
            if (lower.Contains(upperToken, StringComparison.Ordinal)) return true;
        return false;
    }

    public static IReadOnlyList<string> CollectUpperBodyBones(IReadOnlyList<string> boneNames, IReadOnlyList<int> parentIndices)
    {
        if (boneNames.Count == 0) return StandardUpperBodyBones;
        var included = new bool[boneNames.Count];
        for (int i = 0; i < boneNames.Count; i++)
            included[i] = IsUpperBodyBone(boneNames[i]);

        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 0; i < boneNames.Count && i < parentIndices.Count; i++)
            {
                if (included[i]) continue;
                int parent = parentIndices[i];
                if (parent >= 0 && parent < boneNames.Count && included[parent])
                {
                    included[i] = true;
                    changed = true;
                }
            }
        }

        var result = new List<string>();
        for (int i = 0; i < boneNames.Count; i++)
            if (included[i]) result.Add(boneNames[i]);
        return result.Count > 0 ? result : StandardUpperBodyBones;
    }
}

// Constraint: no Godot types here so combat animation clip resolution and trigger mapping are unit-testable without the engine.
public static class NpcCombatAnimationMap
{
    private static readonly string[] AttackCandidates =
    [
        "attack", "attackstandinga", "attackstandingb", "attackpower", "melee", "wpnfiresingleready", "fire", "swipe", "bite", "claw",
    ];

    private static readonly string[] FireCandidates =
    [
        "wpnfiresingleready", "wpnfireautoready", "wpnfiresinglesighted", "wpnfireautosighted", "wpnfire", "fire", "shoot", "attack",
    ];

    private static readonly string[] MeleeCandidates =
    [
        "attackstandinga", "attackstandingb", "attackpower", "meleeattack", "melee", "h2hattack", "attack", "swipe", "bite", "claw",
    ];

    private static readonly string[] DrawCandidates =
    [
        "wpnequip", "equip", "draw", "combatready", "unsheathe",
    ];

    private static readonly string[] ReloadCandidates =
    [
        "wpnreload", "reload", "riflereload", "pistolreload",
    ];

    private static readonly string[] HitReactCandidates =
    [
        "hitreact", "stagger", "wpnrecoil", "recoil", "flinch", "gethit", "hurt", "pain",
    ];

    public static IReadOnlyList<string> CandidatesFor(NpcCombatAction action) => action switch
    {
        NpcCombatAction.Fire => FireCandidates,
        NpcCombatAction.Melee => MeleeCandidates,
        NpcCombatAction.Draw => DrawCandidates,
        NpcCombatAction.Reload => ReloadCandidates,
        NpcCombatAction.HitReact => HitReactCandidates,
        _ => AttackCandidates,
    };

    public static NpcCombatAction ActionForAttack(bool rangedWeapon) =>
        rangedWeapon ? NpcCombatAction.Fire : NpcCombatAction.Melee;

    public static NpcCombatAction? ActionForPhaseTransition(bool wasEngaged, bool isEngaged) =>
        !wasEngaged && isEngaged ? NpcCombatAction.Draw : null;

    public static string? ResolveClip(NpcCombatAction action, IEnumerable<string> availableClips)
    {
        var clips = availableClips.Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
        if (clips.Count == 0) return null;
        var candidates = CandidatesFor(action);

        foreach (var candidate in candidates)
            foreach (var clip in clips)
                if (clip.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                    return clip;

        foreach (var candidate in candidates)
            foreach (var clip in clips)
                if (NormalizeStem(clip).Equals(candidate, StringComparison.OrdinalIgnoreCase))
                    return clip;

        foreach (var candidate in candidates)
            foreach (var clip in clips)
                if (NormalizeStem(clip).Contains(candidate, StringComparison.OrdinalIgnoreCase))
                    return clip;

        return null;
    }

    private static string NormalizeStem(string clip)
    {
        string normalized = clip.Replace('\\', '/').Trim();
        int slash = normalized.LastIndexOf('/');
        if (slash >= 0) normalized = normalized[(slash + 1)..];
        int dot = normalized.LastIndexOf('.');
        if (dot > 0) normalized = normalized[..dot];
        return normalized;
    }
}

// Constraint: no Godot or Radicle types here so the mapping is unit-testable without the engine.
public sealed record NpcBehaviorSource(string Entry, string AnimationRoot, string Directory, bool Mood, bool Supplement, string[] Roles);

public static class NpcClipRoles
{
    public const string HumanRoot = "meshes/actors/character";
    public const string RobotRoot = "meshes/actors/robot";
    public const string RobotSkeletonEntry = "meshes/actors/robot/characterassets/skeleton.hkx";
    public const string DogRoot = "meshes/actors/dogmeat";
    public const string DogSkeletonEntry = DogRoot + "/characterassets/skeleton.hkx";
    public const string SuperMutantRoot = "meshes/actors/supermutant";
    public const string SuperMutantSkeletonEntry = SuperMutantRoot + "/characterassets/skeleton.hkx";
    public const string GhoulRoot = "meshes/actors/feralghoul";
    public const string GhoulSkeletonEntry = GhoulRoot + "/characterassets/skeleton.hkx";
    public const string ProtectronRoot = "meshes/actors/createabot";
    public const string ProtectronSkeletonEntry = ProtectronRoot + "/characterassets/skeleton.hkx";
    public const string DeathclawRoot = "meshes/actors/deathclaw";
    public const string DeathclawSkeletonEntry = DeathclawRoot + "/characterassets/skeleton.hkx";
    public const string MirelurkRoot = "meshes/actors/mirelurk";
    public const string MirelurkSkeletonEntry = MirelurkRoot + "/characterassets/skeleton.hkx";
    public const string MirelurkHunterRoot = "meshes/actors/mirelurkhunter";
    public const string MirelurkHunterSkeletonEntry = MirelurkHunterRoot + "/characterassets/skeleton.hkx";
    public const string MirelurkKingRoot = "meshes/actors/mirelurkking";
    public const string MirelurkKingSkeletonEntry = MirelurkKingRoot + "/characterassets/skeleton.hkx";
    public const string MirelurkQueenRoot = "meshes/actors/mirelurkqueen";
    public const string MirelurkQueenSkeletonEntry = MirelurkQueenRoot + "/characterassets/skeleton.hkx";
    public const string RadroachRoot = "meshes/actors/radroach";
    public const string RadroachSkeletonEntry = RadroachRoot + "/characterassets/skeleton.hkx";
    public const string YaoGuaiRoot = "meshes/actors/yaoguai";
    public const string YaoGuaiSkeletonEntry = YaoGuaiRoot + "/characterassets/skeleton.hkx";
    public const string BrahminRoot = "meshes/actors/brahmin";
    public const string BrahminSkeletonEntry = BrahminRoot + "/characterassets/skeleton.hkx";
    public const string MoleRatRoot = "meshes/actors/molerat";
    public const string MoleRatSkeletonEntry = MoleRatRoot + "/characterassets/skeleton.hkx";
    public const string RadscorpionRoot = "meshes/actors/radscorpion";
    public const string RadscorpionSkeletonEntry = RadscorpionRoot + "/characterassets/skeleton.hkx";
    public const string BloatflyRoot = "meshes/actors/bloatfly";
    public const string BloatflySkeletonEntry = BloatflyRoot + "/characterassets/skeleton.hkx";
    public const string SynthRoot = "meshes/actors/synth";
    public const string SynthSkeletonEntry = SynthRoot + "/characterassets/skeleton.hkx";
    public const string TurretRoot = "meshes/actors/turret";
    public const string TurretStandingSkeletonEntry = TurretRoot + "/characterassets/turretstandingskeleton.hkx";
    public const string TurretMountedSkeletonEntry = TurretRoot + "/characterassets/turretmountedskeleton.hkx";
    public const string TurretWorkshopSkeletonEntry = TurretRoot + "/characterassets/skeletonturretworkshop.hkx";
    public const string MoodFolder = "animations/mt/neutral";
    public const string TurnLeftRole = "turn_left_90";
    public const string TurnRightRole = "turn_right_90";
    public const string AttackRole = "attack";

    private static readonly string[] ExtendedCreatureRoles = ["idle", "walk", "run", TurnLeftRole, TurnRightRole, AttackRole];
    private static readonly string[] TurretRoles = ["idle", TurnLeftRole, TurnRightRole, AttackRole];

    private static readonly NpcBehaviorSource[] Human =
    [
        new(HumanRoot + "/behaviors/locomotion_8wayblend.hkx", HumanRoot, "animations/1hm", false, false, ["walk", "run"]),
        new(HumanRoot + "/behaviors/mtbehavior.hkx", HumanRoot, "animations/", true, false, [TurnLeftRole, TurnRightRole]),
    ];

    private static readonly NpcBehaviorSource[] Robot =
    [
        new(RobotRoot + "/behaviors/handybehavior.hkx", RobotRoot, "", false, true, ["walk", "run", TurnLeftRole, TurnRightRole]),
    ];

    private static readonly NpcBehaviorSource[] Dog =
    [
        new(DogRoot + "/behaviors/dogmeatdefault.hkx", DogRoot, "", false, true, ["walk", "run", TurnLeftRole, TurnRightRole]),
    ];

    private static readonly NpcBehaviorSource[] SuperMutant =
    [
        new(SuperMutantRoot + "/behaviors/supermutantbehavior.hkx", SuperMutantRoot, "", false, true, ["walk", "run", TurnLeftRole, TurnRightRole]),
    ];

    private static readonly NpcBehaviorSource[] Ghoul =
    [
        new(GhoulRoot + "/behaviors/rootbehavior.hkx", GhoulRoot, "", false, true, ["walk", "run", TurnLeftRole, TurnRightRole]),
    ];

    private static readonly NpcBehaviorSource[] Protectron =
    [
        new(ProtectronRoot + "/behaviors/protectronwrappingbehavior.hkx", ProtectronRoot, "", false, true, ["walk", "run", TurnLeftRole, TurnRightRole]),
    ];

    private static readonly NpcBehaviorSource[] Deathclaw =
    [
        new(DeathclawRoot + "/behaviors/deathclawrootbehavior.hkx", DeathclawRoot, "", false, true, ExtendedCreatureRoles),
    ];

    private static readonly NpcBehaviorSource[] Mirelurk =
    [
        new(MirelurkRoot + "/behaviors/rootbehavior.hkx", MirelurkRoot, "", false, true, ExtendedCreatureRoles),
    ];

    private static readonly NpcBehaviorSource[] MirelurkHunter =
    [
        new(MirelurkHunterRoot + "/behaviors/mirelurkhunterrootbehavior.hkx", MirelurkHunterRoot, "", false, true, ExtendedCreatureRoles),
    ];

    private static readonly NpcBehaviorSource[] MirelurkKing =
    [
        new(MirelurkKingRoot + "/behaviors/mirelurkkingrootbehavior.hkx", MirelurkKingRoot, "", false, true, ExtendedCreatureRoles),
    ];

    private static readonly NpcBehaviorSource[] MirelurkQueen =
    [
        new(MirelurkQueenRoot + "/behaviors/mirelurkqueenrootbehavior.hkx", MirelurkQueenRoot, "", false, true, ExtendedCreatureRoles),
    ];

    private static readonly NpcBehaviorSource[] Radroach =
    [
        new(RadroachRoot + "/behaviors/radroachrootbehavior.hkx", RadroachRoot, "", false, true, ExtendedCreatureRoles),
    ];

    // Constraint: Fallout 4's archive spells Yao Guai's root behavior with British "behaviour".
    private static readonly NpcBehaviorSource[] YaoGuai =
    [
        new(YaoGuaiRoot + "/behaviors/yaoguairootbehaviour.hkx", YaoGuaiRoot, "", false, true, ExtendedCreatureRoles),
    ];

    private static readonly NpcBehaviorSource[] Brahmin =
    [
        new(BrahminRoot + "/behaviors/brahminrootbehavior.hkx", BrahminRoot, "", false, true, ExtendedCreatureRoles),
    ];

    private static readonly NpcBehaviorSource[] MoleRat =
    [
        new(MoleRatRoot + "/behaviors/moleratrootbehavior.hkx", MoleRatRoot, "", false, true, ExtendedCreatureRoles),
    ];

    private static readonly NpcBehaviorSource[] Radscorpion =
    [
        new(RadscorpionRoot + "/behaviors/radscorpionrootbehavior.hkx", RadscorpionRoot, "", false, true, ExtendedCreatureRoles),
    ];

    private static readonly NpcBehaviorSource[] Bloatfly =
    [
        new(BloatflyRoot + "/behaviors/bloatflyrootbehavior.hkx", BloatflyRoot, "", false, true, ExtendedCreatureRoles),
    ];

    private static readonly NpcBehaviorSource[] TurretStanding =
    [
        new(TurretRoot + "/behaviors/turretstandingrootbehavior.hkx", TurretRoot, "", false, true, TurretRoles),
    ];

    private static readonly NpcBehaviorSource[] TurretMounted =
    [
        new(TurretRoot + "/behaviors/turretmountedrootbehavior.hkx", TurretRoot, "", false, true, TurretRoles),
    ];

    private static readonly NpcBehaviorSource[] TurretWorkshop =
    [
        new(TurretRoot + "/behaviors/turretworkshoprootbehavior.hkx", TurretRoot, "", false, true, TurretRoles),
    ];

    private static readonly Dictionary<string, NpcBehaviorSource[]> Creatures = new(StringComparer.OrdinalIgnoreCase)
    {
        [DogSkeletonEntry] = Dog,
        [SuperMutantSkeletonEntry] = SuperMutant,
        [GhoulSkeletonEntry] = Ghoul,
        [ProtectronSkeletonEntry] = Protectron,
        [DeathclawSkeletonEntry] = Deathclaw,
        [MirelurkSkeletonEntry] = Mirelurk,
        [MirelurkHunterSkeletonEntry] = MirelurkHunter,
        [MirelurkKingSkeletonEntry] = MirelurkKing,
        [MirelurkQueenSkeletonEntry] = MirelurkQueen,
        [RadroachSkeletonEntry] = Radroach,
        [YaoGuaiSkeletonEntry] = YaoGuai,
        [BrahminSkeletonEntry] = Brahmin,
        [MoleRatSkeletonEntry] = MoleRat,
        [RadscorpionSkeletonEntry] = Radscorpion,
        [BloatflySkeletonEntry] = Bloatfly,
        [SynthSkeletonEntry] = Human,
        [TurretStandingSkeletonEntry] = TurretStanding,
        [TurretMountedSkeletonEntry] = TurretMounted,
        [TurretWorkshopSkeletonEntry] = TurretWorkshop,
    };

    public static IReadOnlyList<NpcBehaviorSource> BehaviorsFor(string skeletonEntry, string humanSkeleton)
    {
        string normalized = skeletonEntry.Replace('\\', '/');
        string normalizedHuman = humanSkeleton.Replace('\\', '/');
        return normalized.Equals(normalizedHuman, StringComparison.OrdinalIgnoreCase) ? Human
            : Creatures.TryGetValue(normalized, out var creature) ? creature
            : normalized.Equals(RobotSkeletonEntry, StringComparison.OrdinalIgnoreCase) ? Robot
            : [];
    }

    // Constraint: only an entry directly inside the animations folder is a mood-relative name; a deeper entry already names its folder.
    public static string? MoodEntry(string entry, bool female)
    {
        string path = entry.Replace('\\', '/').ToLowerInvariant();
        string prefix = HumanRoot + "/animations/";
        if (!path.StartsWith(prefix, StringComparison.Ordinal) || path.IndexOf('/', prefix.Length) >= 0 || path.Length == prefix.Length) return null;
        return HumanRoot + "/" + MoodFolder + (female ? "/female/" : "/") + path[prefix.Length..];
    }

    // Constraint: Radicle's table has a key for turnleft90 but not for the robot's bare turnleft/turnright, so those two names are mapped here.
    public static string? RobotRole(string animation)
    {
        string name = Key(animation);
        return name switch
        {
            "turnleft" => TurnLeftRole,
            "turnright" => TurnRightRole,
            _ => null,
        };
    }

    public static IEnumerable<(string Role, string Entry)> SupplementRoles(IEnumerable<string> animations, string animationRoot)
    {
        var seen = new HashSet<string>();
        foreach (var animation in animations)
        {
            if (RobotRole(animation) is not { } role || !seen.Add(role)) continue;
            if (Entry(animation, animationRoot) is { } entry) yield return (role, entry);
        }
    }

    public static string? Entry(string animation, string animationRoot)
    {
        string path = animation.Replace('\\', '/').ToLowerInvariant().Trim('/');
        int dot = path.LastIndexOf('.');
        if (dot > path.LastIndexOf('/')) path = path[..dot];
        if (path.Length == 0 || path.Contains(':') || path.Split('/').Any(s => s is ".." or ".")) return null;
        return animationRoot.TrimEnd('/') + "/" + path + ".hkx";
    }

    private static string Key(string animation)
    {
        string name = animation.Replace('\\', '/').ToLowerInvariant();
        name = name[(name.LastIndexOf('/') + 1)..];
        int dot = name.LastIndexOf('.');
        return dot >= 0 ? name[..dot] : name;
    }
}
