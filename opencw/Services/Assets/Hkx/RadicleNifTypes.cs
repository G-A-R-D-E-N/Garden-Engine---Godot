namespace OpenCommonwealth.Services.Hkx
{
using System;
using System.Collections.Generic;
using Godot;
using Radicle.Interop;
using GodotVector3 = Godot.Vector3;


public static class RadicleCollision
{
    private static bool warnedOwnerScale;

    public static IReadOnlyList<CollisionService.PlainBodyInput> ReadBodies(ReadOnlySpan<byte> nifFile, out uint skippedShapes, out uint undecodableSystems)
    {
        var plain = PlainCollision.FromBytes(nifFile);
        skippedShapes = plain.SkippedShapes;
        undecodableSystems = plain.UndecodableSystems;
        var bodies = new List<CollisionService.PlainBodyInput>();
        foreach (var body in plain.Bodies)
        {
            if (body.Owner is not { } owner) continue;
            WarnOwnerScale(owner.Transform.Scale);
            bodies.Add(new CollisionService.PlainBodyInput(body.Dynamic, body.Mass, body.TriggerType != 0, body.Layer,
                ToGodot(owner.Transform.Translation), owner.Transform.Rotation, body.Shapes.Select(ToInput).ToList(), owner.TargetNodeIndex));
        }
        return bodies;
    }

    private static void WarnOwnerScale(float scale)
    {
        if (warnedOwnerScale || Mathf.Abs(scale - 1f) <= 1e-3f) return;
        warnedOwnerScale = true;
        GD.PrintErr("collision: owner node chain has scale; shapes are placed without it");
    }

    private static CollisionService.PlainShapeInput ToInput(PlainCollisionShape s) =>
        new((CollisionService.PlainKind)s.Kind, ToGodot(s.Origin), s.Basis, ToGodot(s.HalfExtents), s.Radius, ToGodot(s.PointA),
            ToGodot(s.PointB), s.Points, s.Indices);

    private static GodotVector3 ToGodot(Radicle.Interop.Vector3 v) => new(v.X, v.Y, v.Z);
}
}

namespace OpenCommonwealth.Services.Hkx
{
using Godot;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services.Materials;
using Radicle.Interop;


internal static class RadicleHairTint
{
    public static void ApplyToShapes(byte[] nifBytes, JArray shapes)
    {
        IReadOnlyDictionary<string, float[]> tints;
        try { tints = ByShape(nifBytes); }
        catch (Exception e) when (e is RadicleException or RadicleAbiMismatchException or DllNotFoundException or BadImageFormatException)
        {
            GD.PrintErr($"[RadicleHairTint] hair tint read failed, shapes keep their material tint: {e.GetType().Name}: {e.Message}");
            return;
        }
        foreach (var shape in shapes.OfType<JObject>())
            if (shape["name"] is { } name && tints.TryGetValue((string)name!, out var tint) && shape["lighting"] is JObject lighting)
            {
                lighting["shaderType"] = MaterialResolver.ShaderTypeHairTint;
                lighting["hairTintColor"] = new JArray(tint);
            }
    }

    public static Dictionary<string, float[]> ByShape(byte[] nifBytes)
    {
        var nif = NifFile.FromBytes(nifBytes);
        var result = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var shape in nif.Shapes)
        {
            if (shape.ShaderReference < 0) continue;
            NifLightingShaderInfo info;
            try { info = nif.ReadLightingShader(shape.ShaderReference); }
            catch (RadicleException) { continue; }
            if (info.HairTint is { Length: 3 } tint && tint.Any(c => c > 0f)) result[shape.Name] = tint;
        }
        return result;
    }
}
}
