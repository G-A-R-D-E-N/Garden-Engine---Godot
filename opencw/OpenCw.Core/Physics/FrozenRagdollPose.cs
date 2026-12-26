using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace OpenCommonwealth;

public sealed record FrozenBonePose(
    string Name,
    float PosX,
    float PosY,
    float PosZ,
    float RotX,
    float RotY,
    float RotZ,
    float RotW);

public sealed record FrozenRagdollPose(
    float HipsWorldX,
    float HipsWorldY,
    float HipsWorldZ,
    IReadOnlyList<FrozenBonePose> Bones)
{
    public static bool IsFinite(FrozenRagdollPose? pose)
    {
        if (pose is null || pose.Bones is null) return false;
        if (!float.IsFinite(pose.HipsWorldX) || !float.IsFinite(pose.HipsWorldY) || !float.IsFinite(pose.HipsWorldZ))
            return false;
        foreach (var bone in pose.Bones)
        {
            if (bone is null || string.IsNullOrWhiteSpace(bone.Name)) return false;
            if (!float.IsFinite(bone.PosX) || !float.IsFinite(bone.PosY) || !float.IsFinite(bone.PosZ))
                return false;
            if (!float.IsFinite(bone.RotX) || !float.IsFinite(bone.RotY) || !float.IsFinite(bone.RotZ) || !float.IsFinite(bone.RotW))
                return false;
        }
        return true;
    }

    public static string ToJson(FrozenRagdollPose pose) =>
        JsonSerializer.Serialize(pose);

    public static FrozenRagdollPose? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var pose = JsonSerializer.Deserialize<FrozenRagdollPose>(json);
            return IsFinite(pose) ? pose : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public sealed class FrozenRagdollPoseStore
{
    public const string SectionName = "frozen_ragdoll_poses";

    public static FrozenRagdollPoseStore Current { get; } = new();

    private readonly Dictionary<string, FrozenRagdollPose> _poses = new(StringComparer.OrdinalIgnoreCase);

    public bool IsEmpty => _poses.Count == 0;
    public int Count => _poses.Count;

    public void Clear() => _poses.Clear();

    public void Set(string refKey, FrozenRagdollPose pose)
    {
        if (string.IsNullOrWhiteSpace(refKey) || !FrozenRagdollPose.IsFinite(pose) || pose.Bones.Count == 0)
            return;
        _poses[refKey] = pose;
    }

    public bool TryGet(string refKey, out FrozenRagdollPose pose)
    {
        if (!string.IsNullOrWhiteSpace(refKey) && _poses.TryGetValue(refKey, out var found))
        {
            pose = found;
            return true;
        }
        pose = null!;
        return false;
    }

    public bool Remove(string refKey) =>
        !string.IsNullOrWhiteSpace(refKey) && _poses.Remove(refKey);

    public Dictionary<string, byte[]> Sections()
    {
        var sections = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (_poses.Count == 0) return sections;
        var json = JsonSerializer.Serialize(_poses);
        sections[SectionName] = Encoding.UTF8.GetBytes(json);
        return sections;
    }

    public static Dictionary<string, FrozenRagdollPose> ParseSection(IReadOnlyDictionary<string, byte[]> sections)
    {
        var result = new Dictionary<string, FrozenRagdollPose>(StringComparer.OrdinalIgnoreCase);
        if (!sections.TryGetValue(SectionName, out var payload) || payload.Length == 0)
            return result;
        var parsed = JsonSerializer.Deserialize<Dictionary<string, FrozenRagdollPose>>(payload)
            ?? throw new InvalidDataException($"Save section '{SectionName}' deserialized to null.");
        foreach (var (refKey, pose) in parsed)
        {
            if (string.IsNullOrWhiteSpace(refKey) || !FrozenRagdollPose.IsFinite(pose) || pose.Bones.Count == 0)
                throw new InvalidDataException($"Save section '{SectionName}' contains an invalid frozen ragdoll pose entry.");
            result[refKey] = pose;
        }
        return result;
    }

    public static void Validate(IReadOnlyDictionary<string, byte[]> sections) => _ = ParseSection(sections);

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var parsed = ParseSection(sections);
        _poses.Clear();
        foreach (var (refKey, pose) in parsed)
            _poses[refKey] = pose;
    }
}
