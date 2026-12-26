using System.Globalization;
using System.Numerics;
using System.Text;

namespace OpenCommonwealth.Services.GameDataConversion;

public readonly record struct AnimationPoseData(
    Vector3 Translation,
    Quaternion Rotation,
    Vector3 Scale);

public sealed record AnimationSkeletonData(
    string[] BoneNames,
    int[] Parents,
    AnimationPoseData[] Rest);

public static class AnimationSkeletonTscnWriter
{
    public const string SkeletonNodeName = "Skeleton3D";

    public static string Write(AnimationSkeletonData skeleton)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        ArgumentNullException.ThrowIfNull(skeleton.BoneNames);
        ArgumentNullException.ThrowIfNull(skeleton.Parents);
        ArgumentNullException.ThrowIfNull(skeleton.Rest);

        int count = skeleton.BoneNames.Length;
        if (skeleton.Parents.Length != count || skeleton.Rest.Length != count)
        {
            throw new InvalidDataException(
                $"Plain skeleton has {count} bones but {skeleton.Parents.Length} parents and {skeleton.Rest.Length} rest poses.");
        }

        var sb = new StringBuilder(64 + (count * 256));
        sb.Append("[gd_scene format=3]\n\n");
        sb.Append("[node name=\"").Append(SkeletonNodeName).Append("\" type=\"Skeleton3D\"]\n");
        for (int i = 0; i < count; i++)
            AppendBone(sb, skeleton, i);
        return sb.ToString();
    }

    public static void WriteFile(string path, AnimationSkeletonData skeleton)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string text = Write(skeleton);
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        string temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    private static void AppendBone(StringBuilder sb, AnimationSkeletonData skeleton, int index)
    {
        string name = skeleton.BoneNames[index] ?? throw new InvalidDataException($"Skeleton bone {index} has a null name.");
        int rawParent = skeleton.Parents[index];
        int parent = rawParent >= 0 && rawParent < index ? rawParent : -1;
        AnimationPoseData rest = skeleton.Rest[index];
        ValidatePose(rest, index);

        string prefix = $"bones/{index}/";
        sb.Append(prefix).Append("name = \"").Append(EscapeString(name)).Append("\"\n");
        sb.Append(prefix).Append("parent = ").Append(parent.ToString(CultureInfo.InvariantCulture)).Append('\n');
        sb.Append(prefix).Append("rest = ");
        AppendTransform3D(sb, rest);
        sb.Append('\n');
        sb.Append(prefix).Append("enabled = true\n");
        sb.Append(prefix).Append("position = ");
        AppendVector3(sb, rest.Translation);
        sb.Append('\n');
        sb.Append(prefix).Append("rotation = ");
        AppendQuaternion(sb, rest.Rotation);
        sb.Append('\n');
        sb.Append(prefix).Append("scale = ");
        AppendVector3(sb, rest.Scale);
        sb.Append('\n');
    }

    private static void ValidatePose(in AnimationPoseData pose, int index)
    {
        if (!IsFinite(pose.Translation) || !IsFinite(pose.Rotation) || !IsFinite(pose.Scale))
            throw new InvalidDataException($"Skeleton bone {index} contains a non-finite rest pose.");
    }

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static bool IsFinite(Quaternion q) =>
        float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);

    private static void AppendTransform3D(StringBuilder sb, in AnimationPoseData pose)
    {
        Quaternion q = pose.Rotation;
        float xx = q.X * q.X;
        float yy = q.Y * q.Y;
        float zz = q.Z * q.Z;
        float xy = q.X * q.Y;
        float xz = q.X * q.Z;
        float yz = q.Y * q.Z;
        float wx = q.W * q.X;
        float wy = q.W * q.Y;
        float wz = q.W * q.Z;

        Vector3 s = pose.Scale;
        Vector3 t = pose.Translation;

        sb.Append("Transform3D(");
        AppendFloat(sb, (1f - (2f * (yy + zz))) * s.X);
        sb.Append(", ");
        AppendFloat(sb, (2f * (xy - wz)) * s.X);
        sb.Append(", ");
        AppendFloat(sb, (2f * (xz + wy)) * s.X);
        sb.Append(", ");
        AppendFloat(sb, (2f * (xy + wz)) * s.Y);
        sb.Append(", ");
        AppendFloat(sb, (1f - (2f * (xx + zz))) * s.Y);
        sb.Append(", ");
        AppendFloat(sb, (2f * (yz - wx)) * s.Y);
        sb.Append(", ");
        AppendFloat(sb, (2f * (xz - wy)) * s.Z);
        sb.Append(", ");
        AppendFloat(sb, (2f * (yz + wx)) * s.Z);
        sb.Append(", ");
        AppendFloat(sb, (1f - (2f * (xx + yy))) * s.Z);
        sb.Append(", ");
        AppendFloat(sb, t.X);
        sb.Append(", ");
        AppendFloat(sb, t.Y);
        sb.Append(", ");
        AppendFloat(sb, t.Z);
        sb.Append(')');
    }

    private static void AppendVector3(StringBuilder sb, Vector3 v)
    {
        sb.Append("Vector3(");
        AppendFloat(sb, v.X);
        sb.Append(", ");
        AppendFloat(sb, v.Y);
        sb.Append(", ");
        AppendFloat(sb, v.Z);
        sb.Append(')');
    }

    private static void AppendQuaternion(StringBuilder sb, Quaternion q)
    {
        sb.Append("Quaternion(");
        AppendFloat(sb, q.X);
        sb.Append(", ");
        AppendFloat(sb, q.Y);
        sb.Append(", ");
        AppendFloat(sb, q.Z);
        sb.Append(", ");
        AppendFloat(sb, q.W);
        sb.Append(')');
    }

    private static void AppendFloat(StringBuilder sb, float value)
    {
        float normalized = value == 0f ? 0f : value;
        sb.Append(normalized.ToString("G9", CultureInfo.InvariantCulture));
    }

    private static string EscapeString(string value)
    {
        if (value.IndexOfAny(['\\', '"', '\n', '\r', '\t']) < 0)
            return value;
        var sb = new StringBuilder(value.Length + 4);
        foreach (char ch in value)
        {
            string? escaped = ch switch
            {
                '\\' => "\\\\",
                '"' => "\\\"",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ => null,
            };
            if (escaped is not null)
                sb.Append(escaped);
            else
                sb.Append(ch);
        }
        return sb.ToString();
    }
}
