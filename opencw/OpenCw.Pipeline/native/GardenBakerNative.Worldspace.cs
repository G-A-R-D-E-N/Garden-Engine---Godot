using System.Runtime.InteropServices;

namespace OpenCommonwealth.Services.GameDataConversion;

internal static class GardenBakerNativeWorldspace
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int JsonBakeFn(nint requestJsonUtf8, out nint resultJson);

    private sealed class LoadedWorldspaceModule
    {
        public required string LibraryPath { get; init; }
        public required nint Handle { get; init; }
        public required Dictionary<string, JsonBakeFn> Exports { get; init; }
    }

    private static readonly object LoadLock = new();
    private static LoadedWorldspaceModule? _cachedModule;

    internal static GardenBakerProbeResult ProbeWorldspaceExports(string resolved)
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

    internal static bool TryInvoke(
        string resolved,
        string exportName,
        string requestJsonUtf8,
        out (int ExitCode, string? Json) callResult)
    {
        callResult = (-1, null);
        if (!TryGetExport(resolved, exportName, out JsonBakeFn? fn))
            return false;
        nint reqPtr = Marshal.StringToCoTaskMemUTF8(requestJsonUtf8);
        nint resultPtr = nint.Zero;
        try
        {
            int rc = fn!(reqPtr, out resultPtr);
            string? json = resultPtr != nint.Zero ? Marshal.PtrToStringUTF8(resultPtr) : null;
            callResult = (rc, json);
            return true;
        }
        finally
        {
            if (resultPtr != nint.Zero)
                GardenBakerNative.FreeString(resultPtr);
            Marshal.FreeCoTaskMem(reqPtr);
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
        var missing = new List<string>();
        foreach (string exportName in WorldBakerExports.AllWorldBuilderExports)
        {
            if (!NativeLibrary.TryGetExport(handle, exportName, out _))
                missing.Add(exportName);
        }
        if (missing.Count > 0)
            return new GardenBakerProbeResult(false, resolved, abi, $"{resolved} is missing worldspace export(s): {string.Join(", ", missing)}");
        return new GardenBakerProbeResult(true, resolved, abi, null);
    }

    private static bool TryGetExport(string resolved, string exportName, out JsonBakeFn? fn)
    {
        fn = null;
        lock (LoadLock)
        {
            if (!TryEnsureModule(resolved, out LoadedWorldspaceModule? module))
                return false;
            return module!.Exports.TryGetValue(exportName, out fn);
        }
    }

    private static bool TryEnsureModule(string resolved, out LoadedWorldspaceModule? module)
    {
        if (_cachedModule is { } existing && string.Equals(existing.LibraryPath, resolved, StringComparison.OrdinalIgnoreCase))
        {
            module = existing;
            return true;
        }
        module = null;
        if (!NativeLibrary.TryLoad(resolved, out nint handle))
            return false;
        var exports = new Dictionary<string, JsonBakeFn>(StringComparer.Ordinal);
        foreach (string name in WorldBakerExports.AllWorldBuilderExports)
        {
            if (NativeLibrary.TryGetExport(handle, name, out nint ptr))
                exports[name] = Marshal.GetDelegateForFunctionPointer<JsonBakeFn>(ptr);
        }
        if (_cachedModule is { } previous)
            NativeLibrary.Free(previous.Handle);
        module = _cachedModule = new LoadedWorldspaceModule
        {
            LibraryPath = resolved,
            Handle = handle,
            Exports = exports,
        };
        return true;
    }
}
