using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.Materials.OpenPbr;
using OpenCommonwealth.Services.Ui.Records;
using GodotDict = Godot.Collections.Dictionary;

namespace OpenCommonwealth.Services.Worldspace;

internal sealed record NativeStaticBuild(string CellKey, Node3D Root, int Count, int Built, IReadOnlyDictionary<string, int> Skipped);

internal sealed record NativeStaticBuildRequest(int Session, Radicle.Interop.FormKey Worldspace, Vector2I Grid, string? RadicleLibPath, string MeshesDirRes,
    IReadOnlyCollection<string>? SkipRefs = null);

internal readonly record struct NativeStaticBuildResult(NativeStaticBuild? Build, string? Error)
{
    public static NativeStaticBuildResult Failed(string error) => new(null, error);
}

internal static class NativeStaticBuildBridge
{
    public const string BuildMethod = "build_exterior_static_nodes_v1";

    private static readonly Lazy<bool> _supported = new(() => GardenBakerConverterBridge.ProbeBakerMethod(BuildMethod));
    private static readonly ConditionalWeakTable<object, ConcurrentDictionary<string, float>> FadeRadii = new();
    private static int _latchedOff;

    public static bool Available => _latchedOff == 0 && _supported.Value;

    public static NativeStaticBuildResult TryBuildUnderRecordLock(RecordSource records, NativeStaticBuildRequest request)
    {
        if (!Available) return NativeStaticBuildResult.Failed("native static builds are switched off for this process");
        if (string.IsNullOrEmpty(request.RadicleLibPath) || LoadSession.NativeEnvironmentPointer(records) is not { } pointer)
            return NativeStaticBuildResult.Failed("the native environment pointer or library path is unavailable");
        var radii = FadeRadii.GetValue(records.Environment, static _ => new ConcurrentDictionary<string, float>());
        try
        {
            var first = Call(request, pointer, request.RadicleLibPath, radii);
            if (first.Missing.Count == 0) return first.Result;
            first.Result.Build?.Root.Free();
            try
            {
                foreach (var baseKey in first.Missing) radii[baseKey] = FadeRadius(records, baseKey);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return NativeStaticBuildResult.Failed($"base record read failed: {ex.Message}");
            }
            var second = Call(request, pointer, request.RadicleLibPath, radii);
            return second.Result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return NativeStaticBuildResult.Failed(LatchOff(ex.Message));
        }
    }

    internal static float FadeRadius(RecordSource records, string baseKey)
    {
        var env = records.Environment;
        if (!PlayRecordAccess.TryParseFormKey(baseKey, out var key) || env.Winner(key) is not { } rec) return 0f;
        var standIns = RadicleHlodRecordDoorway.Create(env);
        return DistantCoverageRecords.HasLodPaths(standIns, rec) ? 0f : DistantCoverageRecords.BoundsRadiusFo4(standIns, rec);
    }

    private static (NativeStaticBuildResult Result, IReadOnlyList<string> Missing) Call(NativeStaticBuildRequest request, long pointer, string radicleLibPath,
        ConcurrentDictionary<string, float> radii)
    {
        var (_, worldspace, grid, _, meshesDirRes, skipRefs) = request;
        var facts = new GodotDict();
        foreach (var (baseKey, radius) in radii)
            facts[baseKey] = (double)radius;
        var spec = new GodotDict
        {
            ["radicle_lib_path"] = radicleLibPath,
            ["env_handle"] = pointer,
            ["worldspace_plugin"] = worldspace.Plugin,
            ["worldspace_local_id"] = (long)worldspace.LocalId,
            ["grid_x"] = grid.X,
            ["grid_y"] = grid.Y,
            ["meshes_dir_res"] = meshesDirRes,
            ["fo4_to_godot"] = (double)WorldGrid.Fo4ToGodot,
            ["origin_x"] = (double)(grid.X * WorldGrid.CellSizeFo4),
            ["origin_y"] = (double)(grid.Y * WorldGrid.CellSizeFo4),
            ["fade"] = new GodotDict
            {
                ["projection_scale"] = ScreenError.ReferenceProjectionScale,
                ["pixels"] = ClutterFade.DefaultPixels,
                ["min_end_metres"] = ClutterFade.MinEndMetres,
                ["max_end_metres"] = ClutterFade.MaxEndMetres,
                ["margin_fraction"] = ClutterFade.MarginFraction,
            },
            ["base_facts"] = facts,
        };
        if (skipRefs is { Count: > 0 }) spec["skip_refs"] = new List<string>(skipRefs).ToArray();
        var result = Engine.GetSingleton(GardenBakerConverterBridge.BakerSingletonName).Call(BuildMethod, spec).AsGodotDictionary();
        if (!result.TryGetValue("ok", out var ok)) return (NativeStaticBuildResult.Failed(LatchOff("the native build returned no status")), []);
        if (!ok.AsBool())
            return (NativeStaticBuildResult.Failed(result.TryGetValue("error", out var error) ? error.AsString() : "no error text"), []);
        return Parse(result);
    }

    private static (NativeStaticBuildResult Result, IReadOnlyList<string> Missing) Parse(GodotDict result)
    {
        Node3D? root = result.TryGetValue("root", out var rootValue) && rootValue.VariantType == Variant.Type.Object
            ? rootValue.AsGodotObject() as Node3D
            : null;
        try
        {
            var missing = new List<string>(result["missing_bases"].AsStringArray());
            if (!result["found"].AsBool())
            {
                if (root != null) { var unused = root; root = null; unused.Free(); }
                return (new NativeStaticBuildResult(null, null), missing);
            }
            if (root == null)
                return (NativeStaticBuildResult.Failed("the native build returned no root node"), []);
            var skipped = new Dictionary<string, int>();
            foreach (var (name, count) in result["skipped"].AsGodotDictionary()) skipped[name.AsString()] = count.AsInt32();
            var build = new NativeStaticBuild(result["cell_key"].AsString(), root, result["count"].AsInt32(), result["built"].AsInt32(), skipped);
            return (new NativeStaticBuildResult(build, null), missing);
        }
        catch
        {
            root?.Free();
            throw;
        }
    }

    private static string LatchOff(string reason)
    {
        if (System.Threading.Interlocked.Exchange(ref _latchedOff, 1) == 0)
            GD.PushWarning($"[live-cell-static] native static builds switched off for the rest of this process: {reason}");
        return reason;
    }
}
