namespace OpenCommonwealth.Services.Hkx;

using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services;
using Radicle.Interop;

internal static class FaceBoneMorphApplier
{
    private const string CharacterAssetsPrefix = "meshes/actors/character/characterassets/";
    private const string SkinPrefix = "skin_";
    private const string SkinBonePrefix = "skin_bone_";

    internal readonly record struct Axes(float X, float Y, float Z);
    internal readonly record struct BoneAxes(Axes Position, Axes Rotation, Axes Scale);
    internal readonly record struct BoneLimit(string Bone, BoneAxes Minima, BoneAxes Maxima);
    internal readonly record struct BoneRegion(uint Id, IReadOnlyList<BoneLimit> Bones);

    private readonly record struct MorphInput(float[] Position, float[] Rotation, double Scale, double Intensity);

    private struct Aff
    {
        public double R0, R1, R2, R3, R4, R5, R6, R7, R8;
        public double T0, T1, T2;

        public static Aff Identity => new() { R0 = 1, R4 = 1, R8 = 1 };
    }

    internal static float[]? TryApply(
        string nifPath,
        ActorFaceGenData faceGen,
        float[] baseNifPositions,
        float[] currentPositions)
    {
        if (faceGen.FaceBoneMorphs.Count == 0 || baseNifPositions.Length == 0 || baseNifPositions.Length != currentPositions.Length)
            return null;

        try
        {
            var rigBytes = ReadFaceBonesRig(nifPath);
            if (rigBytes is null) return null;
            var skelBytes = ReadFaceBonesSkeleton(faceGen.Female);
            var regionBytes = ReadRegionTable(faceGen.RaceEditorId, faceGen.Female);
            if (skelBytes is null || regionBytes is null)
                return null;

            var regions = ParseRegions(Encoding.UTF8.GetString(regionBytes));
            if (regions.Count == 0) return null;
            var rig = NifFile.FromBytes(rigBytes);
            var skeleton = NifFile.FromBytes(skelBytes);
            if (rig.Shapes.Count == 0) return null;

            var shape = rig.Shapes[0];
            if (!shape.IsSkinned || shape.Positions.Length == 0) return null;

            var rigBaseFo4 = FlattenPositions(shape.Positions);
            var morphedFo4 = ApplyToRigShape(rig, shape, skeleton, regions, faceGen.FaceBoneMorphs, faceGen.FacialMorphIntensity);
            if (morphedFo4 is null) return null;

            float invScale = 1f / WorldScale.Fo4UnitsPerMeter;
            var baseMeters = ScalePositions(rigBaseFo4, invScale);
            var morphedMeters = ScalePositions(morphedFo4, invScale);
            return NifFaceGenSupport.ApplyTriDeltas(baseNifPositions, currentPositions, baseMeters, morphedMeters);
        }
        catch (Exception ex) when (ex is RadicleException or ArgumentException or InvalidOperationException
            or Newtonsoft.Json.JsonException or System.IO.IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static IReadOnlyList<BoneRegion> ParseRegions(string json, Action<string>? warn = null)
    {
        Action<string> report = warn ?? OpenCommonwealth.Core.GardenLog.Warn;
        var arr = JArray.Parse(json);
        var list = new List<BoneRegion>(arr.Count);
        foreach (var token in arr)
        {
            if (token is not JObject obj || obj["ID"] is null || obj["BonesA"] is not JArray bonesArr)
                continue;
            uint id = obj["ID"]!.Value<uint>();
            var bones = new List<BoneLimit>(bonesArr.Count);
            foreach (var bt in bonesArr)
            {
                var bo = bt as JObject;
                string? name = (bo?["Bone"] as JValue)?.Value as string;
                var min = ReadBoneAxes(bo?["Minima"]);
                var max = ReadBoneAxes(bo?["Maxima"]);
                string? invalid = name is null ? "Bone" : min is null ? "Minima" : max is null ? "Maxima" : null;
                if (invalid is not null)
                {
                    report($"FaceBoneMorph region {id}: bone {name ?? "(unnamed)"} has invalid {invalid}; skipped.");
                    continue;
                }
                bones.Add(new BoneLimit(name!, min.Value, max.Value));
            }
            list.Add(new BoneRegion(id, bones));
        }
        return list;
    }

    internal static float[]? ApplyToRigShape(
        NifFile rig,
        NifShape shape,
        NifFile skeleton,
        IReadOnlyList<BoneRegion> regions,
        IReadOnlyList<NpcFaceBoneMorph> morphs,
        float intensity)
    {
        int vertCount = shape.Positions.Length;
        if (shape.Bones.Length == 0 || shape.Weights.Length != vertCount * 4 || shape.BoneIndices.Length != vertCount * 4)
            return null;

        var (parent, restLocal, byName) = BuildRig(rig, skeleton);
        var local = (Aff[])restLocal.Clone();
        if (!AccumulateMorphs(local, byName, regions, morphs, intensity))
            return null;

        var world = ComputeWorld(parent, local);
        var restWorld = ComputeWorld(parent, restLocal);
        var deltas = ComputeSkinDeltas(shape, byName, world, restWorld);

        var outPos = new float[vertCount * 3];
        for (int v = 0; v < vertCount; v++)
        {
            double px = shape.Positions[v].X, py = shape.Positions[v].Y, pz = shape.Positions[v].Z;
            double ox = px, oy = py, oz = pz;
            for (int j = 0; j < 4; j++)
            {
                double w = shape.Weights[4 * v + j];
                if (w == 0.0) continue;
                int bIdx = shape.BoneIndices[4 * v + j];
                if ((uint)bIdx >= (uint)deltas.Length) continue;
                ref readonly var d = ref deltas[bIdx];
                ox += w * (d.R0 * px + d.R1 * py + d.R2 * pz + d.T0);
                oy += w * (d.R3 * px + d.R4 * py + d.R5 * pz + d.T1);
                oz += w * (d.R6 * px + d.R7 * py + d.R8 * pz + d.T2);
            }
            outPos[3 * v] = (float)ox;
            outPos[3 * v + 1] = (float)oy;
            outPos[3 * v + 2] = (float)oz;
        }
        return outPos;
    }

    private static bool AccumulateMorphs(
        Aff[] local,
        Dictionary<string, int> byName,
        IReadOnlyList<BoneRegion> regions,
        IReadOnlyList<NpcFaceBoneMorph> morphs,
        float intensity)
    {
        var table = new Dictionary<uint, BoneRegion>(regions.Count);
        foreach (var r in regions) table[r.Id] = r;

        bool moved = false;
        double scaleIntensity = float.IsFinite(intensity) && intensity > 0f ? intensity : 1.0;
        foreach (var morph in morphs)
        {
            if (!table.TryGetValue(morph.RegionIndex, out var region)) continue;
            if (morph.Position.Length < 3 || morph.Rotation.Length < 3) continue;
            var input = new MorphInput(morph.Position, morph.Rotation, morph.Scale * scaleIntensity, scaleIntensity);
            foreach (var limit in region.Bones)
            {
                if (!byName.TryGetValue(SkinPrefix + limit.Bone, out int idx)) continue;
                ApplyBoneLimit(ref local[idx], limit, in input);
                moved = true;
            }
        }
        return moved;
    }

    private static void ApplyBoneLimit(ref Aff bone, BoneLimit limit, in MorphInput input)
    {
        double s = input.Intensity;
        double dp0 = Interp(input.Position[0] * s, limit.Minima.Position.X, limit.Maxima.Position.X);
        double dp1 = Interp(input.Position[1] * s, limit.Minima.Position.Y, limit.Maxima.Position.Y);
        double dp2 = Interp(input.Position[2] * s, limit.Minima.Position.Z, limit.Maxima.Position.Z);
        double dr0 = -Interp(input.Rotation[0] * s, limit.Minima.Rotation.X, limit.Maxima.Rotation.X);
        double dr1 = -Interp(input.Rotation[1] * s, limit.Minima.Rotation.Y, limit.Maxima.Rotation.Y);
        double dr2 = -Interp(input.Rotation[2] * s, limit.Minima.Rotation.Z, limit.Maxima.Rotation.Z);
        double ds0 = 1.0 + Interp(input.Scale, limit.Minima.Scale.X, limit.Maxima.Scale.X);
        double ds1 = 1.0 + Interp(input.Scale, limit.Minima.Scale.Y, limit.Maxima.Scale.Y);
        double ds2 = 1.0 + Interp(input.Scale, limit.Minima.Scale.Z, limit.Maxima.Scale.Z);

        bone.T0 += bone.R0 * dp0 + bone.R1 * dp1 + bone.R2 * dp2;
        bone.T1 += bone.R3 * dp0 + bone.R4 * dp1 + bone.R5 * dp2;
        bone.T2 += bone.R6 * dp0 + bone.R7 * dp1 + bone.R8 * dp2;

        var rot = Mul(new Aff { R0 = bone.R0, R1 = bone.R1, R2 = bone.R2, R3 = bone.R3, R4 = bone.R4, R5 = bone.R5, R6 = bone.R6, R7 = bone.R7, R8 = bone.R8 }, EulerXyz(dr0, dr1, dr2));
        bone.R0 = rot.R0 * ds0; bone.R1 = rot.R1 * ds1; bone.R2 = rot.R2 * ds2;
        bone.R3 = rot.R3 * ds0; bone.R4 = rot.R4 * ds1; bone.R5 = rot.R5 * ds2;
        bone.R6 = rot.R6 * ds0; bone.R7 = rot.R7 * ds1; bone.R8 = rot.R8 * ds2;
    }

    private static (int[] Parent, Aff[] RestLocal, Dictionary<string, int> ByName) BuildRig(NifFile rig, NifFile skeleton)
    {
        int count = rig.Nodes.Count;
        var byName = new Dictionary<string, int>(count, StringComparer.Ordinal);
        for (int i = 0; i < count; i++) byName[rig.Nodes[i].Name] = i;

        var skelParent = new Dictionary<string, string>(skeleton.Nodes.Count, StringComparer.Ordinal);
        foreach (var node in skeleton.Nodes)
            if (node.ParentIndex >= 0 && node.ParentIndex < skeleton.Nodes.Count)
                skelParent[node.Name] = skeleton.Nodes[node.ParentIndex].Name;

        var origParent = new int[count];
        var origLocal = new Aff[count];
        var parent = new int[count];
        for (int i = 0; i < count; i++)
        {
            var n = rig.Nodes[i];
            origParent[i] = n.ParentIndex;
            origLocal[i] = FromNode(n);
            parent[i] = n.ParentIndex;
            if (n.Name.StartsWith(SkinBonePrefix, StringComparison.Ordinal)
                && skelParent.TryGetValue(n.Name, out var pName)
                && byName.TryGetValue(pName, out int pIdx))
                parent[i] = pIdx;
        }

        var world = ComputeWorld(origParent, origLocal);
        var restLocal = new Aff[count];
        for (int i = 0; i < count; i++)
            restLocal[i] = parent[i] >= 0 ? Mul(Inverse(world[parent[i]]), world[i]) : world[i];
        return (parent, restLocal, byName);
    }

    private static Aff[] ComputeWorld(int[] parent, Aff[] local)
    {
        int count = local.Length;
        var world = new Aff[count];
        var done = new bool[count];
        var chain = new List<int>(16);
        for (int start = 0; start < count; start++)
        {
            chain.Clear();
            for (int at = start; at >= 0 && !done[at]; at = parent[at])
            {
                if (chain.Count > count) throw new InvalidOperationException("Face bone hierarchy has a cycle.");
                chain.Add(at);
            }
            for (int k = chain.Count - 1; k >= 0; k--)
            {
                int idx = chain[k];
                int p = parent[idx];
                world[idx] = p >= 0 ? Mul(world[p], local[idx]) : local[idx];
                done[idx] = true;
            }
        }
        return world;
    }

    private static Aff[] ComputeSkinDeltas(NifShape shape, Dictionary<string, int> byName, Aff[] world, Aff[] restWorld)
    {
        var deltas = new Aff[shape.Bones.Length];
        for (int k = 0; k < shape.Bones.Length; k++)
        {
            var bone = shape.Bones[k];
            if (!byName.TryGetValue(bone.Name, out int node)) continue;
            var bind = FromBone(bone);
            var now = Mul(world[node], bind);
            var rest = Mul(restWorld[node], bind);
            deltas[k] = new Aff
            {
                R0 = now.R0 - rest.R0, R1 = now.R1 - rest.R1, R2 = now.R2 - rest.R2,
                R3 = now.R3 - rest.R3, R4 = now.R4 - rest.R4, R5 = now.R5 - rest.R5,
                R6 = now.R6 - rest.R6, R7 = now.R7 - rest.R7, R8 = now.R8 - rest.R8,
                T0 = now.T0 - rest.T0, T1 = now.T1 - rest.T1, T2 = now.T2 - rest.T2,
            };
        }
        return deltas;
    }

    private static byte[]? ReadFaceBonesRig(string nifPath)
    {
        var key = ActorFaceGenData.NormalizeMeshKey(nifPath);
        if (key.EndsWith(".nif", StringComparison.OrdinalIgnoreCase)) key = key[..^4];
        return TextureService.FindNifData(key + "_facebones.nif")?.Read();
    }

    private static byte[]? ReadFaceBonesSkeleton(bool female) =>
        TextureService.FindNifData(CharacterAssetsPrefix + (female ? "skeleton_female_facebones.nif" : "skeleton_facebones.nif"))?.Read();

    private static byte[]? ReadRegionTable(string? raceEditorId, bool female)
    {
        if (string.IsNullOrWhiteSpace(raceEditorId)) return null;
        string suffix = "facialboneregions" + (female ? "female" : "male") + ".txt";
        return TextureService.FindNifData(CharacterAssetsPrefix + raceEditorId.ToLowerInvariant() + suffix)?.Read();
    }

    private static BoneAxes? ReadBoneAxes(JToken? token) =>
        token is JObject obj && ReadAxes(obj["Position"]) is { } position && ReadAxes(obj["Rotation"]) is { } rotation
            && ReadAxes(obj["Scale"]) is { } scale
            ? new BoneAxes(position, rotation, scale)
            : null;

    private static Axes? ReadAxes(JToken? token) =>
        token is JObject obj && IsNumber(obj["x"]) && IsNumber(obj["y"]) && IsNumber(obj["z"])
            ? new Axes(obj["x"]!.Value<float>(), obj["y"]!.Value<float>(), obj["z"]!.Value<float>())
            : null;

    private static bool IsNumber(JToken? token) => token?.Type is JTokenType.Integer or JTokenType.Float;

    private static double Interp(double value, float min, float max) => value >= 0.0 ? value * max : -value * min;

    private static Aff FromNode(NifNode n) => FromParts(n.Rotation, n.Translation.X, n.Translation.Y, n.Translation.Z, n.Scale);
    private static Aff FromBone(NifBone b) => FromParts(b.Rotation, b.Translation.X, b.Translation.Y, b.Translation.Z, b.Scale);

    private static Aff FromParts(float[] r, float tx, float ty, float tz, float s) => new()
    {
        R0 = r[0] * (double)s, R1 = r[1] * (double)s, R2 = r[2] * (double)s,
        R3 = r[3] * (double)s, R4 = r[4] * (double)s, R5 = r[5] * (double)s,
        R6 = r[6] * (double)s, R7 = r[7] * (double)s, R8 = r[8] * (double)s,
        T0 = tx, T1 = ty, T2 = tz,
    };

    private static Aff Mul(Aff a, Aff b) => new()
    {
        R0 = a.R0 * b.R0 + a.R1 * b.R3 + a.R2 * b.R6,
        R1 = a.R0 * b.R1 + a.R1 * b.R4 + a.R2 * b.R7,
        R2 = a.R0 * b.R2 + a.R1 * b.R5 + a.R2 * b.R8,
        R3 = a.R3 * b.R0 + a.R4 * b.R3 + a.R5 * b.R6,
        R4 = a.R3 * b.R1 + a.R4 * b.R4 + a.R5 * b.R7,
        R5 = a.R3 * b.R2 + a.R4 * b.R5 + a.R5 * b.R8,
        R6 = a.R6 * b.R0 + a.R7 * b.R3 + a.R8 * b.R6,
        R7 = a.R6 * b.R1 + a.R7 * b.R4 + a.R8 * b.R7,
        R8 = a.R6 * b.R2 + a.R7 * b.R5 + a.R8 * b.R8,
        T0 = a.R0 * b.T0 + a.R1 * b.T1 + a.R2 * b.T2 + a.T0,
        T1 = a.R3 * b.T0 + a.R4 * b.T1 + a.R5 * b.T2 + a.T1,
        T2 = a.R6 * b.T0 + a.R7 * b.T1 + a.R8 * b.T2 + a.T2,
    };

    private static Aff Inverse(Aff a)
    {
        double c00 = a.R4 * a.R8 - a.R5 * a.R7;
        double c01 = a.R5 * a.R6 - a.R3 * a.R8;
        double c02 = a.R3 * a.R7 - a.R4 * a.R6;
        double det = a.R0 * c00 + a.R1 * c01 + a.R2 * c02;
        if (Math.Abs(det) < 1e-12) throw new InvalidOperationException("Face bone transform is singular.");
        double inv = 1.0 / det;
        double r0 = c00 * inv, r1 = (a.R2 * a.R7 - a.R1 * a.R8) * inv, r2 = (a.R1 * a.R5 - a.R2 * a.R4) * inv;
        double r3 = c01 * inv, r4 = (a.R0 * a.R8 - a.R2 * a.R6) * inv, r5 = (a.R2 * a.R3 - a.R0 * a.R5) * inv;
        double r6 = c02 * inv, r7 = (a.R1 * a.R6 - a.R0 * a.R7) * inv, r8 = (a.R0 * a.R4 - a.R1 * a.R3) * inv;
        return new Aff
        {
            R0 = r0, R1 = r1, R2 = r2, R3 = r3, R4 = r4, R5 = r5, R6 = r6, R7 = r7, R8 = r8,
            T0 = -(r0 * a.T0 + r1 * a.T1 + r2 * a.T2),
            T1 = -(r3 * a.T0 + r4 * a.T1 + r5 * a.T2),
            T2 = -(r6 * a.T0 + r7 * a.T1 + r8 * a.T2),
        };
    }

    private static Aff EulerXyz(double dx, double dy, double dz)
    {
        const double rad = Math.PI / 180.0;
        double cx = Math.Cos(dx * rad), sx = Math.Sin(dx * rad);
        double cy = Math.Cos(dy * rad), sy = Math.Sin(dy * rad);
        double cz = Math.Cos(dz * rad), sz = Math.Sin(dz * rad);
        var x = new Aff { R0 = 1, R4 = cx, R5 = -sx, R7 = sx, R8 = cx };
        var y = new Aff { R0 = cy, R2 = sy, R4 = 1, R6 = -sy, R8 = cy };
        var z = new Aff { R0 = cz, R1 = -sz, R3 = sz, R4 = cz, R8 = 1 };
        return Mul(Mul(x, y), z);
    }

    private static float[] FlattenPositions(System.Numerics.Vector3[] verts)
    {
        var arr = new float[verts.Length * 3];
        for (int i = 0; i < verts.Length; i++)
        {
            arr[3 * i] = verts[i].X;
            arr[3 * i + 1] = verts[i].Y;
            arr[3 * i + 2] = verts[i].Z;
        }
        return arr;
    }

    private static float[] ScalePositions(float[] positions, float scale)
    {
        var arr = new float[positions.Length];
        for (int i = 0; i < positions.Length; i++) arr[i] = positions[i] * scale;
        return arr;
    }
}
