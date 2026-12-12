namespace OpenCommonwealth.Services.Hkx;

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

internal static class NifSkinBoneMapper
{
    private static readonly string[] CreatureRigMarkers =
    [
        "Dog_", "Deathclaw", "Radroach", "Molerat", "Bloatfly", "Bloodbug", "Stingwing", "Mirelurk",
        "YaoGuai", "Brahmin", "Radscorpion", "Handy", "Protectron", "Assaultron", "SentryBot",
        "Robobrain", "Eyebot", "Vertibird", "SuperMutant", "FeralGhoul",
    ];

    private static readonly string[] StandardHumanBones =
    [
        "Root", "COM", "Pelvis", "Chest", "Neck", "Head", "PipboyBone",
        "LLeg_Thigh", "LLeg_Calf", "LLeg_Foot", "LLeg_Toe1",
        "RLeg_Thigh", "RLeg_Calf", "RLeg_Foot", "RLeg_Toe1",
        "LArm_Collarbone", "LArm_UpperArm", "LArm_ForeArm1", "LArm_ForeArm2", "LArm_ForeArm3", "LArm_Hand",
        "RArm_Collarbone", "RArm_UpperArm", "RArm_ForeArm1", "RArm_ForeArm2", "RArm_ForeArm3", "RArm_Hand",
        "LArm_UpperTwist1", "LArm_UpperTwist2", "RArm_UpperTwist1", "RArm_UpperTwist2",
        "Spine1", "Spine2",
    ];

    internal static bool IsHumanSkeleton(IEnumerable<string> boneNames) =>
        !boneNames.Any(name => CreatureRigMarkers.Any(marker => name.Trim().Contains(marker, StringComparison.OrdinalIgnoreCase)));

    internal static Skin BuildSkin(PlainNifSkin plain, bool humanSkeleton)
    {
        var skin = new Skin();
        int count = plain.BoneNames.Length;
        skin.SetBindCount(count);

        var allInvBinds = new Transform3D[count];
        var canonicalInvBind = new Dictionary<string, Transform3D>(StringComparer.OrdinalIgnoreCase);
        for (int b = 0; b < count; b++)
        {
            string rawName = plain.BoneNames[b].Trim();
            string cleanName = CleanBoneName(rawName, humanSkeleton);
            var bind = plain.InverseBinds[b];
            allInvBinds[b] = new Transform3D(
                new Basis(
                    new Vector3(bind.Basis[0], bind.Basis[1], bind.Basis[2]),
                    new Vector3(bind.Basis[3], bind.Basis[4], bind.Basis[5]),
                    new Vector3(bind.Basis[6], bind.Basis[7], bind.Basis[8])),
                new Vector3(bind.Origin[0], bind.Origin[1], bind.Origin[2]));
            if (!WasRemapped(rawName, cleanName)) canonicalInvBind.TryAdd(cleanName, allInvBinds[b]);
        }

        for (int b = 0; b < count; b++)
        {
            string rawName = plain.BoneNames[b].Trim();
            string cleanName = CleanBoneName(rawName, humanSkeleton);
            skin.SetBindName(b, cleanName);
            skin.SetBindPose(b, WasRemapped(rawName, cleanName) && canonicalInvBind.TryGetValue(cleanName, out var canonical) ? canonical : allInvBinds[b]);
        }
        return skin;
    }

    private static bool WasRemapped(string rawName, string cleanName)
    {
        var stripped = rawName.EndsWith("_skin", StringComparison.OrdinalIgnoreCase) ? rawName[..^5] : rawName;
        return !string.Equals(stripped, cleanName, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsHairAuxiliaryBone(string clean) =>
        clean.StartsWith("Hair_", StringComparison.OrdinalIgnoreCase)
        || clean.StartsWith("Hairline", StringComparison.OrdinalIgnoreCase)
        || clean.StartsWith("HairBone", StringComparison.OrdinalIgnoreCase)
        || clean.StartsWith("HairSim", StringComparison.OrdinalIgnoreCase)
        || clean.StartsWith("Bangs", StringComparison.OrdinalIgnoreCase)
        || clean.StartsWith("Ponytail", StringComparison.OrdinalIgnoreCase)
        || clean.StartsWith("SideTail", StringComparison.OrdinalIgnoreCase)
        || clean.StartsWith("Pigtail", StringComparison.OrdinalIgnoreCase)
        || clean.StartsWith("Braid", StringComparison.OrdinalIgnoreCase)
        || clean.StartsWith("C_Hair", StringComparison.OrdinalIgnoreCase)
        || clean.StartsWith("L_Hair", StringComparison.OrdinalIgnoreCase)
        || clean.StartsWith("R_Hair", StringComparison.OrdinalIgnoreCase)
        || clean.StartsWith("F_Hair", StringComparison.OrdinalIgnoreCase)
        || clean.StartsWith("B_Hair", StringComparison.OrdinalIgnoreCase)
        || clean.StartsWith("C_Bang", StringComparison.OrdinalIgnoreCase)
        || clean.StartsWith("L_Bang", StringComparison.OrdinalIgnoreCase)
        || clean.StartsWith("R_Bang", StringComparison.OrdinalIgnoreCase)
        || clean.StartsWith("F_Bang", StringComparison.OrdinalIgnoreCase)
        || clean.StartsWith("B_Bang", StringComparison.OrdinalIgnoreCase)
        || clean.Contains("_Hair_", StringComparison.OrdinalIgnoreCase);

    internal static string CleanBoneName(string name, bool humanSkeleton)
    {
        if (string.IsNullOrEmpty(name)) return name;

        string clean = name.Trim();

        if (clean.EndsWith("_skin", StringComparison.OrdinalIgnoreCase))
            clean = clean.Substring(0, clean.Length - 5);

        if (IsHairAuxiliaryBone(clean)) return "Head";

        if (!humanSkeleton) return clean;

        if (clean.Equals("SPINE", StringComparison.OrdinalIgnoreCase)) return "Spine1";
        if (clean.Equals("SPINE1", StringComparison.OrdinalIgnoreCase)) return "Spine1";
        if (clean.Equals("SPINE2", StringComparison.OrdinalIgnoreCase)) return "Spine2";
        if (clean.Equals("Pelvis_Rear", StringComparison.OrdinalIgnoreCase)) return "Pelvis";
        if (clean.Equals("Belly", StringComparison.OrdinalIgnoreCase)) return "Pelvis";
        if (clean.Equals("UpperBelly", StringComparison.OrdinalIgnoreCase)) return "Spine1";
        if (clean.Equals("Neck_Low", StringComparison.OrdinalIgnoreCase)) return "Neck";
        if (clean.Equals("Chest_Rear", StringComparison.OrdinalIgnoreCase)) return "Chest";
        if (clean.Equals("Chest_Upper", StringComparison.OrdinalIgnoreCase)) return "Chest";

        if (clean.StartsWith("LBreast", StringComparison.OrdinalIgnoreCase)) return "Chest";
        if (clean.StartsWith("RBreast", StringComparison.OrdinalIgnoreCase)) return "Chest";
        if (clean.StartsWith("LButtFat", StringComparison.OrdinalIgnoreCase)) return "Pelvis";
        if (clean.StartsWith("RButtFat", StringComparison.OrdinalIgnoreCase)) return "Pelvis";
        if (clean.StartsWith("L_RibHelper", StringComparison.OrdinalIgnoreCase)) return "Chest";
        if (clean.StartsWith("R_RibHelper", StringComparison.OrdinalIgnoreCase)) return "Chest";
        if (clean.StartsWith("LArm_Shoulder", StringComparison.OrdinalIgnoreCase)) return "LArm_UpperArm";
        if (clean.StartsWith("RArm_Shoulder", StringComparison.OrdinalIgnoreCase)) return "RArm_UpperArm";

        foreach (var std in StandardHumanBones)
        {
            if (string.Equals(std, clean, StringComparison.OrdinalIgnoreCase))
                return std;
        }

        foreach (var std in StandardHumanBones)
        {
            if (std.Length >= 4 && clean.StartsWith(std, StringComparison.OrdinalIgnoreCase))
                return std;
        }

        if (clean.StartsWith("LArm_Upper", StringComparison.OrdinalIgnoreCase)) return "LArm_UpperArm";
        if (clean.StartsWith("RArm_Upper", StringComparison.OrdinalIgnoreCase)) return "RArm_UpperArm";
        if (clean.StartsWith("LArm_Fore", StringComparison.OrdinalIgnoreCase)) return "LArm_ForeArm1";
        if (clean.StartsWith("RArm_Fore", StringComparison.OrdinalIgnoreCase)) return "RArm_ForeArm1";
        if (clean.StartsWith("LLeg_Thigh", StringComparison.OrdinalIgnoreCase)) return "LLeg_Thigh";
        if (clean.StartsWith("RLeg_Thigh", StringComparison.OrdinalIgnoreCase)) return "RLeg_Thigh";
        if (clean.StartsWith("LLeg_Calf", StringComparison.OrdinalIgnoreCase)) return "LLeg_Calf";
        if (clean.StartsWith("RLeg_Calf", StringComparison.OrdinalIgnoreCase)) return "RLeg_Calf";

        foreach (var std in StandardHumanBones)
        {
            if (std.Length >= 4 && clean.Contains(std, StringComparison.OrdinalIgnoreCase))
                return std;
        }

        return clean;
    }
}
