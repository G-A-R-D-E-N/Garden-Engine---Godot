using System.Runtime.InteropServices;

namespace OpenCommonwealth.Services.GameDataConversion;

internal static class GardenBakerNative
{
    public const string LibraryName = "garden_baker";

    private static readonly object LoadLock = new();
    private static bool _resolverInstalled;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate uint AbiVersionFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void AudioProgressFn(
        long done,
        long total,
        long failed,
        long bytesWritten,
        nint userdata);

    [StructLayout(LayoutKind.Sequential)]
    internal struct AudioBatchOptions
    {
        public int Codec;
        public int WavCompressionMode;
        public int WaveSize;
        public int SkipNonGnrl;
        public long Limit;
        public nint FilterUtf8;
        public nint LooseRoots;
        public nuint LooseRootCount;
        public long MaxChunkBytes;
        public nint MountPrefixUtf8;
        public int IsDelta;
        public int ZstdLevel;
        public nint ProgressCb;
        public nint ProgressUserdata;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GpakEntry
    {
        public nint VirtualPathUtf8;
        public nint Bytes;
        public nuint ByteCount;
        public int Compress;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GpakBatchOptions
    {
        public nint MountPrefixUtf8;
        public int IsDelta;
        public int ZstdLevel;
        public int MaxThreads;
    }

    [DllImport(LibraryName, EntryPoint = "garden_baker_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern uint AbiVersion();

    [DllImport(LibraryName, EntryPoint = "garden_baker_free_string", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void FreeString(nint str);

    [DllImport(LibraryName, EntryPoint = "garden_baker_free_bytes", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void FreeBytes(nint bytes);

    [DllImport(LibraryName, EntryPoint = "garden_baker_pack_audio_batch", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PackAudioBatch(
        nint radicleLibPath,
        nint ba2Paths,
        nuint ba2Count,
        nint outputGpakPath,
        ref AudioBatchOptions options,
        out nint resultJson);

    [DllImport(LibraryName, EntryPoint = "garden_baker_pack_resources_batch", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PackResourcesBatch(
        nint entries,
        nuint entryCount,
        nint outputPath,
        ref GpakBatchOptions options,
        out nint outBytes,
        out nuint outSize,
        out nint resultJson);

    [DllImport(LibraryName, EntryPoint = "garden_baker_pack_animations_v1", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PackAnimationsV1(
        nint entriesJsonUtf8,
        nint outputPath,
        ref GpakBatchOptions options,
        out nint outBytes,
        out nuint outSize,
        out nint resultJson);

    [DllImport(LibraryName, EntryPoint = "garden_baker_compile_animations_v1", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int CompileAnimationsV1(
        nint entriesJsonUtf8,
        int maxThreads,
        int compressResource,
        out nint resultJson);

    internal static void EnsureResolver()
    {
        lock (LoadLock)
        {
            if (_resolverInstalled) return;
            NativeLibrary.SetDllImportResolver(typeof(GardenBakerNative).Assembly, ResolveDllImport);
            _resolverInstalled = true;
        }
    }

    internal static GardenBakerProbeResult ProbeAbi(string resolved)
    {
        if (!NativeLibrary.TryLoad(resolved, out nint handle))
            return new GardenBakerProbeResult(false, resolved, 0, $"failed to load {resolved}");
        try
        {
            if (!NativeLibrary.TryGetExport(handle, "garden_baker_abi_version", out nint abiPtr))
                return new GardenBakerProbeResult(false, resolved, 0, $"{resolved} does not export garden_baker_abi_version");
            var fn = Marshal.GetDelegateForFunctionPointer<AbiVersionFn>(abiPtr);
            uint abi = fn();
            if (abi != GardenBakerInterop.ExpectedAbiVersion)
                return new GardenBakerProbeResult(false, resolved, abi, $"ABI mismatch in {resolved}: expected {GardenBakerInterop.ExpectedAbiVersion}, got {abi}");
            return new GardenBakerProbeResult(true, resolved, abi, null);
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    private static nint ResolveDllImport(string libraryName, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, LibraryName, StringComparison.Ordinal))
            return nint.Zero;
        string? resolved = GardenBakerInterop.ResolveLibraryPath();
        return !string.IsNullOrWhiteSpace(resolved) && NativeLibrary.TryLoad(resolved, out nint handle)
            ? handle
            : nint.Zero;
    }
}
