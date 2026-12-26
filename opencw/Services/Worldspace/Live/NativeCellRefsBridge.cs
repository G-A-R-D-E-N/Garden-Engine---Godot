using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Materials.OpenPbr;
using GodotDict = Godot.Collections.Dictionary;

namespace OpenCommonwealth.Services.Worldspace;

internal readonly record struct NativeCellRef(
    string Key, string BaseKey, string RecordType, string ModelPath,
    Vector3 Position, Vector3 Rotation, float Scale, bool Persistent, bool InitiallyDisabled);

internal sealed record NativeCellRefs(string CellKey, IReadOnlyList<NativeCellRef> Refs);

internal readonly record struct NativeCellRead(NativeCellRefs? Cell, string? Error)
{
    public static NativeCellRead Failed(string error) => new(null, error);
}

internal static class NativeCellRefsBridge
{
    public const string ReadExteriorCellRefsMethod = "read_exterior_cell_refs_v1";

    private static readonly Lazy<bool> _supported = new(() => GardenBakerConverterBridge.ProbeBakerMethod(ReadExteriorCellRefsMethod));
    private static int _latchedOff;

    public static bool Available => _latchedOff == 0 && _supported.Value;

    public static NativeCellRead TryReadUnderRecordLock(long? envPointer, Radicle.Interop.FormKey worldspace, Vector2I grid, string? radicleLibPath)
    {
        if (!Available) return NativeCellRead.Failed("native cell reads are switched off for this session");
        if (string.IsNullOrEmpty(radicleLibPath) || envPointer is not { } pointer)
            return NativeCellRead.Failed(LatchOff("the native environment pointer or library path is unavailable"));
        try
        {
            var spec = new GodotDict
            {
                ["radicle_lib_path"] = radicleLibPath,
                ["env_handle"] = pointer,
                ["worldspace_plugin"] = worldspace.Plugin,
                ["worldspace_local_id"] = (long)worldspace.LocalId,
                ["grid_x"] = grid.X,
                ["grid_y"] = grid.Y,
            };
            var result = Engine.GetSingleton(GardenBakerConverterBridge.BakerSingletonName).Call(ReadExteriorCellRefsMethod, spec).AsGodotDictionary();
            if (!result.TryGetValue("ok", out var ok))
                return NativeCellRead.Failed(LatchOff("the native read returned no status"));
            if (!ok.AsBool())
                return NativeCellRead.Failed(result.TryGetValue("error", out var error) ? error.AsString() : "no error text");
            return new NativeCellRead(Parse(result), null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return NativeCellRead.Failed(LatchOff(ex.Message));
        }
    }

    internal static NativeCellRefs? Parse(GodotDict result)
    {
        if (!result.TryGetValue("found", out var found) || !found.AsBool()) return null;
        var refs = new List<NativeCellRef>();
        foreach (var item in result["refs"].AsGodotArray())
        {
            var d = item.AsGodotDictionary();
            refs.Add(new NativeCellRef(
                d["key"].AsString(), d["base_key"].AsString(), d["record_type"].AsString(), d["model_path"].AsString(),
                d["position"].AsVector3(), d["rotation"].AsVector3(), (float)d["scale"].AsDouble(),
                d["persistent"].AsBool(), d["initially_disabled"].AsBool()));
        }
        return new NativeCellRefs(result["cell_key"].AsString(), refs);
    }

    private static string LatchOff(string reason)
    {
        if (System.Threading.Interlocked.Exchange(ref _latchedOff, 1) == 0)
            GD.PushWarning($"[live-cell] native cell reads switched off for this session: {reason}");
        return reason;
    }
}
