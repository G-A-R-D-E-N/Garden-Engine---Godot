using System.Runtime.InteropServices;

namespace OpenCommonwealth.Services.GameDataConversion;

internal static class GardenBakerRigsHairNative
{
    public const string HairBakeExport = "garden_baker_hair_bake_v1";
    public const string SkinTintBatchExport = "garden_baker_skin_tint_batch_v1";
    public const string NpcRigBatchExport = "garden_baker_npc_rig_batch_v1";
    public const string HairScalpCapExport = "garden_baker_hair_scalp_cap_v1";
    public const string HairSkinProjectExport = "garden_baker_hair_skin_project_v1";
    public const string SkinScatterExport = "garden_baker_skin_scatter_v1";
    public const string SkinWeldExport = "garden_baker_skin_weld_v1";
    public const string ClothBakeExport = "garden_baker_cloth_bake_v1";
    public const string InjectRigTintsExport = "garden_baker_inject_rig_tints_tscn_v1";
    public const string PackRigGpakExport = "garden_baker_pack_rig_gpak_v1";

    private const string AbiVersionExport = "garden_baker_abi_version";
    private const string FreeStringExport = "garden_baker_free_string";

    private static readonly string[] RequiredExports =
    [
        AbiVersionExport,
        FreeStringExport,
        HairBakeExport,
        SkinTintBatchExport,
        NpcRigBatchExport,
        HairScalpCapExport,
        HairSkinProjectExport,
        SkinScatterExport,
        SkinWeldExport,
        ClothBakeExport,
        InjectRigTintsExport,
        PackRigGpakExport,
    ];

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int JsonCallFn(nint requestJsonUtf8, out nint resultJsonUtf8);

    internal static GardenBakerProbeResult ProbeWave3(string resolved)
    {
        if (!NativeLibrary.TryLoad(resolved, out nint handle))
            return new GardenBakerProbeResult(false, resolved, 0, $"failed to load {resolved}");
        try
        {
            var abiProbe = CheckAbi(handle, resolved);
            if (!abiProbe.Available)
                return abiProbe;
            var missing = FindMissingExports(handle);
            if (missing.Count > 0)
            {
                string joined = string.Join(", ", missing);
                return new GardenBakerProbeResult(
                    false,
                    resolved,
                    abiProbe.AbiVersion,
                    $"{resolved} is missing Wave 3 export(s): {joined}");
            }
            return abiProbe;
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    internal static int InvokeHairBakeV1(string requestJson, out string? resultJson) =>
        InvokeJson(HairBakeExport, requestJson, out resultJson);

    internal static int InvokeSkinTintBatchV1(string requestJson, out string? resultJson) =>
        InvokeJson(SkinTintBatchExport, requestJson, out resultJson);

    internal static int InvokeNpcRigBatchV1(string requestJson, out string? resultJson) =>
        InvokeJson(NpcRigBatchExport, requestJson, out resultJson);

    internal static int InvokeHairScalpCapV1(string requestJson, out string? resultJson) =>
        InvokeJson(HairScalpCapExport, requestJson, out resultJson);

    internal static int InvokeHairSkinProjectV1(string requestJson, out string? resultJson) =>
        InvokeJson(HairSkinProjectExport, requestJson, out resultJson);

    internal static int InvokeSkinScatterV1(string requestJson, out string? resultJson) =>
        InvokeJson(SkinScatterExport, requestJson, out resultJson);

    internal static int InvokeSkinWeldV1(string requestJson, out string? resultJson) =>
        InvokeJson(SkinWeldExport, requestJson, out resultJson);

    internal static int InvokeClothBakeV1(string requestJson, out string? resultJson) =>
        InvokeJson(ClothBakeExport, requestJson, out resultJson);

    internal static int InvokeInjectRigTintsV1(string requestJson, out string? resultJson) =>
        InvokeJson(InjectRigTintsExport, requestJson, out resultJson);

    internal static int InvokePackRigGpakV1(string requestJson, out string? resultJson) =>
        InvokeJson(PackRigGpakExport, requestJson, out resultJson);

    private static GardenBakerProbeResult CheckAbi(nint handle, string resolved)
    {
        if (!NativeLibrary.TryGetExport(handle, AbiVersionExport, out nint abiPtr))
            return new GardenBakerProbeResult(false, resolved, 0, $"{resolved} does not export {AbiVersionExport}");
        var fn = Marshal.GetDelegateForFunctionPointer<GardenBakerNative.AbiVersionFn>(abiPtr);
        uint abi = fn();
        if (abi != GardenBakerInterop.ExpectedAbiVersion)
        {
            return new GardenBakerProbeResult(
                false,
                resolved,
                abi,
                $"ABI mismatch in {resolved}: expected {GardenBakerInterop.ExpectedAbiVersion}, got {abi}");
        }
        return new GardenBakerProbeResult(true, resolved, abi, null);
    }

    private static List<string> FindMissingExports(nint handle)
    {
        var missing = new List<string>();
        foreach (string export in RequiredExports)
        {
            if (!NativeLibrary.TryGetExport(handle, export, out _))
                missing.Add(export);
        }
        return missing;
    }

    private static int InvokeJson(string exportName, string requestJson, out string? resultJson)
    {
        resultJson = null;
        string? resolved = GardenBakerInterop.ResolveLibraryPath();
        if (string.IsNullOrWhiteSpace(resolved))
            throw new DllNotFoundException($"{GardenBakerInterop.LibraryFileName} was not found.");
        if (!NativeLibrary.TryLoad(resolved, out nint handle))
            throw new DllNotFoundException($"Failed to load {resolved}.");

        GardenBakerNative.EnsureResolver();
        nint requestPtr = nint.Zero;
        nint resultPtr = nint.Zero;
        try
        {
            if (!NativeLibrary.TryGetExport(handle, exportName, out nint fnPtr))
                throw new EntryPointNotFoundException($"{resolved} does not export {exportName}.");
            if (!NativeLibrary.TryGetExport(handle, FreeStringExport, out _))
                throw new EntryPointNotFoundException($"{resolved} does not export {FreeStringExport}.");
            var fn = Marshal.GetDelegateForFunctionPointer<JsonCallFn>(fnPtr);
            requestPtr = Marshal.StringToCoTaskMemUTF8(requestJson);
            int rc = fn(requestPtr, out resultPtr);
            resultJson = ReadAndFreeJson(ref resultPtr);
            return rc;
        }
        finally
        {
            if (resultPtr != nint.Zero)
                GardenBakerNative.FreeString(resultPtr);
            if (requestPtr != nint.Zero)
                Marshal.FreeCoTaskMem(requestPtr);
            NativeLibrary.Free(handle);
        }
    }

    private static string? ReadAndFreeJson(ref nint ptr)
    {
        nint local = ptr;
        ptr = nint.Zero;
        if (local == nint.Zero)
            return null;
        try { return Marshal.PtrToStringUTF8(local); }
        finally { GardenBakerNative.FreeString(local); }
    }
}
