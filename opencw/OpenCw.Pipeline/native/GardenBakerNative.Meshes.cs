using System.Runtime.InteropServices;

namespace OpenCommonwealth.Services.GameDataConversion;

internal static class GardenBakerNativeMeshes
{
    public const string DdsBakeBatchExport = "garden_baker_dds_bake_batch_v1";
    public const string NifConvertBatchExport = "garden_baker_nif_convert_batch_v1";
    public const string OpenPbrPackExport = "garden_baker_openpbr_pack_v1";
    public const string DetectHexLatticeBatchExport = "garden_baker_detect_hex_lattice_batch_v1";
    public const string BakeMeshScenesBatchExport = "garden_baker_bake_mesh_scenes_batch_v1";
    public const string BakeVertexOcclusionBatchExport = "garden_baker_bake_vertex_occlusion_batch_v1";
    public const string NifBatchCapabilitiesExport = "garden_baker_nif_batch_capabilities_v1";

    private static readonly string[] RequiredExports =
    [
        DdsBakeBatchExport,
        NifConvertBatchExport,
        OpenPbrPackExport,
        DetectHexLatticeBatchExport,
        BakeMeshScenesBatchExport,
        BakeVertexOcclusionBatchExport,
        NifBatchCapabilitiesExport,
    ];

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int JsonBatchFn(nint requestJsonUtf8, out nint resultJson);

    private sealed class LoadedMeshesModule
    {
        public required nint Handle { get; init; }
        public required Dictionary<string, JsonBatchFn> Exports { get; init; }
    }

    private static readonly object LoadLock = new();
    private static readonly Dictionary<string, LoadedMeshesModule> CachedModules =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    internal readonly record struct NativeJsonBatchOutcome(
        bool Available,
        int ExitCode,
        string? Json,
        string? Error);

    internal static GardenBakerProbeResult ProbeMeshesAbi(string resolved)
    {
        if (!NativeLibrary.TryLoad(resolved, out nint handle))
            return new GardenBakerProbeResult(false, resolved, 0, $"failed to load {resolved}");
        try
        {
            return ProbeLoadedHandle(handle, resolved);
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    internal static NativeJsonBatchOutcome InvokeJsonBatch(string exportName, string requestJsonUtf8)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportName);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestJsonUtf8);

        string? resolved = GardenBakerInterop.ResolveLibraryPath();
        if (string.IsNullOrWhiteSpace(resolved))
            return new NativeJsonBatchOutcome(false, 1, null, $"{GardenBakerInterop.LibraryFileName} was not found");

        if (!TryGetExport(resolved, exportName, out JsonBatchFn? fn, out string? error))
            return new NativeJsonBatchOutcome(false, 1, null, error);

        return InvokeExport(fn!, requestJsonUtf8);
    }

    private static bool TryGetExport(string resolved, string exportName, out JsonBatchFn? fn, out string? error)
    {
        fn = null;
        error = null;
        lock (LoadLock)
        {
            if (!TryEnsureModule(resolved, out LoadedMeshesModule? module))
            {
                error = $"failed to load {resolved}";
                return false;
            }
            if (module!.Exports.TryGetValue(exportName, out fn))
                return true;
            if (!NativeLibrary.TryGetExport(module.Handle, exportName, out nint fnPtr))
            {
                error = $"{resolved} does not export {exportName}";
                return false;
            }
            fn = Marshal.GetDelegateForFunctionPointer<JsonBatchFn>(fnPtr);
            module.Exports[exportName] = fn;
            return true;
        }
    }

    private static bool TryEnsureModule(string resolved, out LoadedMeshesModule? module)
    {
        string key = Path.GetFullPath(resolved);
        if (CachedModules.TryGetValue(key, out module))
            return true;
        GardenBakerNative.EnsureResolver();
        if (!NativeLibrary.TryLoad(key, out nint handle))
            return false;
        var exports = new Dictionary<string, JsonBatchFn>(StringComparer.Ordinal);
        foreach (string name in RequiredExports)
        {
            if (NativeLibrary.TryGetExport(handle, name, out nint ptr))
                exports[name] = Marshal.GetDelegateForFunctionPointer<JsonBatchFn>(ptr);
        }
        module = new LoadedMeshesModule
        {
            Handle = handle,
            Exports = exports,
        };
        CachedModules[key] = module;
        return true;
    }

    private static GardenBakerProbeResult ProbeLoadedHandle(nint handle, string resolved)
    {
        if (!NativeLibrary.TryGetExport(handle, "garden_baker_abi_version", out nint abiPtr))
            return new GardenBakerProbeResult(false, resolved, 0, $"{resolved} does not export garden_baker_abi_version");
        var abiFn = Marshal.GetDelegateForFunctionPointer<GardenBakerNative.AbiVersionFn>(abiPtr);
        uint abi = abiFn();
        if (abi != GardenBakerInterop.ExpectedAbiVersion)
            return new GardenBakerProbeResult(false, resolved, abi, $"ABI mismatch in {resolved}: expected {GardenBakerInterop.ExpectedAbiVersion}, got {abi}");
        foreach (string exportName in RequiredExports)
        {
            if (!NativeLibrary.TryGetExport(handle, exportName, out _))
                return new GardenBakerProbeResult(false, resolved, abi, $"{resolved} does not export {exportName} (Wave 2 symbols missing)");
        }
        return new GardenBakerProbeResult(true, resolved, abi, null);
    }

    private static NativeJsonBatchOutcome InvokeExport(JsonBatchFn fn, string requestJsonUtf8)
    {
        nint reqPtr = Marshal.StringToCoTaskMemUTF8(requestJsonUtf8);
        nint resultPtr = nint.Zero;
        try
        {
            int rc = fn(reqPtr, out resultPtr);
            string? json = resultPtr != nint.Zero ? Marshal.PtrToStringUTF8(resultPtr) : null;
            return new NativeJsonBatchOutcome(true, rc, json, null);
        }
        finally
        {
            if (resultPtr != nint.Zero)
                GardenBakerNative.FreeString(resultPtr);
            Marshal.FreeCoTaskMem(reqPtr);
        }
    }
}
