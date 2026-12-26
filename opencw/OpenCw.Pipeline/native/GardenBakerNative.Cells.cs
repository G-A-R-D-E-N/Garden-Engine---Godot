using System.Runtime.InteropServices;

namespace OpenCommonwealth.Services.GameDataConversion;

internal static class GardenBakerNativeCells
{
    public const string CellCompileBatchExport = "garden_baker_cell_compile_batch_v1";
    public const string NavmeshTscnExport = "garden_baker_navmesh_tscn_v1";
    public const string ExteriorStaticTscnExport = "garden_baker_exterior_static_tscn_v1";
    public const string ExteriorCellRefsExport = "garden_baker_exterior_cell_refs_v1";
    public const string AmbientOcclusionExport = "garden_baker_ambient_occlusion_v1";
    public const string FarShadowRasterExport = "garden_baker_far_shadow_raster_v1";

    private static readonly string[] RequiredExports =
    [
        CellCompileBatchExport,
        NavmeshTscnExport,
        ExteriorStaticTscnExport,
        ExteriorCellRefsExport,
        AmbientOcclusionExport,
        FarShadowRasterExport,
    ];

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int JsonBakeFn(nint requestJsonUtf8, out nint resultJson);

    internal readonly record struct NativeJsonOutcome(
        bool Available,
        int ExitCode,
        string? Json,
        string? Error);

    internal static GardenBakerProbeResult ProbeCellsAbi(string resolved)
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

    internal static NativeJsonOutcome InvokeJson(string exportName, string requestJsonUtf8)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportName);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestJsonUtf8);

        string? resolved = GardenBakerInterop.ResolveLibraryPath();
        if (string.IsNullOrWhiteSpace(resolved))
            return new NativeJsonOutcome(false, -1, null, $"{GardenBakerInterop.LibraryFileName} was not found");

        GardenBakerNative.EnsureResolver();
        if (!NativeLibrary.TryLoad(resolved, out nint handle))
            return new NativeJsonOutcome(false, -1, null, $"failed to load {resolved}");
        try
        {
            if (!NativeLibrary.TryGetExport(handle, exportName, out nint fnPtr))
                return new NativeJsonOutcome(false, -1, null, $"{resolved} does not export {exportName}");
            return InvokeExport(fnPtr, requestJsonUtf8);
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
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
                return new GardenBakerProbeResult(false, resolved, abi, $"{resolved} does not export {exportName} (Wave 4 cells symbols missing)");
        }
        return new GardenBakerProbeResult(true, resolved, abi, null);
    }

    private static NativeJsonOutcome InvokeExport(nint fnPtr, string requestJsonUtf8)
    {
        var fn = Marshal.GetDelegateForFunctionPointer<JsonBakeFn>(fnPtr);
        nint reqPtr = Marshal.StringToCoTaskMemUTF8(requestJsonUtf8);
        nint resultPtr = nint.Zero;
        try
        {
            int rc = fn(reqPtr, out resultPtr);
            string? json = resultPtr != nint.Zero ? Marshal.PtrToStringUTF8(resultPtr) : null;
            return new NativeJsonOutcome(true, rc, json, null);
        }
        finally
        {
            if (resultPtr != nint.Zero)
                GardenBakerNative.FreeString(resultPtr);
            Marshal.FreeCoTaskMem(reqPtr);
        }
    }
}
