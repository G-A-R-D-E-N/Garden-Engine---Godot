using System.Runtime.InteropServices;
using System.Text.Json;

namespace OpenCommonwealth.Services.GameDataConversion;

public static class GardenBakerInterop
{
    public const string LibraryName = GardenBakerNative.LibraryName;
    public const string EnvVar = "GARDEN_BAKER_NATIVE_PATH";
    public const uint ExpectedAbiVersion = 1u;

    private static readonly object LoadLock = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static string? _configuredPath;

    public static string LibraryFileName =>
        OperatingSystem.IsWindows() ? "garden_baker.dll"
        : OperatingSystem.IsMacOS() ? "libgarden_baker.dylib"
        : "libgarden_baker.so";

    public static void SetLibraryPath(string? path)
    {
        lock (LoadLock)
        {
            _configuredPath = string.IsNullOrWhiteSpace(path) ? null : path.Trim();
            GardenBakerNative.EnsureResolver();
        }
    }

    public static string? ResolveLibraryPath(
        string? envOverride = null,
        string? baseDir = null,
        string? projectPath = null,
        Func<string, bool>? fileExists = null,
        bool includeParentSearch = true)
    {
        var exists = fileExists ?? File.Exists;
        string? envVal = envOverride ?? Environment.GetEnvironmentVariable(EnvVar);
        if (TryCandidate(envVal, exists) is { } fromEnv)
            return fromEnv;

        lock (LoadLock)
        {
            if (TryCandidate(_configuredPath, exists) is { } configured)
                return configured;
        }

        string fileName = LibraryFileName;
        string effectiveBase = baseDir ?? AppContext.BaseDirectory;
        if (!string.IsNullOrWhiteSpace(effectiveBase))
        {
            string inBase = Path.Combine(effectiveBase, fileName);
            if (exists(inBase)) return inBase;
        }

        if (!string.IsNullOrWhiteSpace(projectPath))
        {
            string inProjectEngine = Path.Combine(projectPath, "engine", fileName);
            if (exists(inProjectEngine)) return inProjectEngine;
        }

        if (!includeParentSearch || string.IsNullOrWhiteSpace(effectiveBase))
            return null;

        string? current;
        try { current = Path.GetFullPath(effectiveBase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }

        for (int depth = 0; depth < 6 && !string.IsNullOrWhiteSpace(current); depth++)
        {
            string inEngine = Path.Combine(current, "engine", fileName);
            if (exists(inEngine)) return inEngine;
            string inOpencwEngine = Path.Combine(current, "opencw", "engine", fileName);
            if (exists(inOpencwEngine)) return inOpencwEngine;
            current = Path.GetDirectoryName(current);
        }
        return null;
    }

    public static GardenBakerProbeResult ProbeAvailability(string? projectPath = null) =>
        ProbeAvailability(projectPath, envOverride: null, baseDir: null, includeParentSearch: true);

    public static GardenBakerProbeResult ProbeAvailability(
        string? projectPath,
        string? envOverride,
        string? baseDir,
        bool includeParentSearch)
    {
        string? resolved = ResolveLibraryPath(
            envOverride: envOverride,
            baseDir: baseDir,
            projectPath: projectPath,
            includeParentSearch: includeParentSearch);
        if (string.IsNullOrWhiteSpace(resolved))
        {
            return new GardenBakerProbeResult(
                false,
                null,
                0,
                $"{LibraryFileName} was not found (checked {EnvVar}, AppContext.BaseDirectory, and <project>/engine/)");
        }
        return GardenBakerNative.ProbeAbi(resolved);
    }

    public static bool IsAvailable(string? projectPath = null) =>
        ProbeAvailability(projectPath).Available;

    public static uint GetAbiVersion()
    {
        GardenBakerNative.EnsureResolver();
        return GardenBakerNative.AbiVersion();
    }

    public static (int ExitCode, GardenBakerAudioResult Result) PackAudioBatch(
        string radicleLibPath,
        IReadOnlyList<string> ba2Paths,
        string outputGpakPath,
        GardenBakerAudioBatchRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(radicleLibPath);
        ArgumentNullException.ThrowIfNull(ba2Paths);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputGpakPath);
        ArgumentNullException.ThrowIfNull(request);
        GardenBakerNative.EnsureResolver();

        var allocated = new List<nint>();
        GardenBakerNative.AudioProgressFn? progressDelegate = null;
        nint resultJsonPtr = nint.Zero;
        try
        {
            nint radiclePtr = AllocUtf8(radicleLibPath, allocated);
            nint outPtr = AllocUtf8(outputGpakPath, allocated);
            nint ba2ArrayPtr = AllocUtf8Array(ba2Paths, allocated);
            nint looseArrayPtr = AllocUtf8Array(request.LooseRoots, allocated);
            nint filterPtr = string.IsNullOrEmpty(request.Filter) ? nint.Zero : AllocUtf8(request.Filter, allocated);
            nint mountPtr = string.IsNullOrEmpty(request.MountPrefix) ? nint.Zero : AllocUtf8(request.MountPrefix, allocated);
            nint progressPtr = nint.Zero;
            Exception? progressFailure = null;
            if (request.OnProgress is { } onProgress)
            {
                progressDelegate = (done, total, failed, bytesWritten, _) =>
                {
                    if (progressFailure is not null)
                        return;
                    try { onProgress(done, total, failed, bytesWritten); }
                    catch (Exception ex) { progressFailure ??= ex; }
                };
                progressPtr = Marshal.GetFunctionPointerForDelegate(progressDelegate);
            }

            var nativeOpts = new GardenBakerNative.AudioBatchOptions
            {
                Codec = request.Codec,
                WavCompressionMode = request.WavCompressionMode,
                WaveSize = request.WaveSize,
                SkipNonGnrl = request.SkipNonGnrl ? 1 : 0,
                Limit = request.Limit,
                FilterUtf8 = filterPtr,
                LooseRoots = looseArrayPtr,
                LooseRootCount = (nuint)request.LooseRoots.Count,
                MaxChunkBytes = request.MaxChunkBytes,
                MountPrefixUtf8 = mountPtr,
                IsDelta = request.IsDelta ? 1 : 0,
                ZstdLevel = request.ZstdLevel,
                ProgressCb = progressPtr,
                ProgressUserdata = nint.Zero,
            };

            int rc = GardenBakerNative.PackAudioBatch(
                radiclePtr,
                ba2ArrayPtr,
                (nuint)ba2Paths.Count,
                outPtr,
                ref nativeOpts,
                out resultJsonPtr);
            GC.KeepAlive(progressDelegate);
            if (progressFailure is not null)
                throw new InvalidOperationException("garden_baker audio progress callback threw an exception.", progressFailure);
            string? json = ReadAndClearJson(ref resultJsonPtr);
            return (rc, ParseAudioResult(json, rc));
        }
        finally
        {
            if (resultJsonPtr != nint.Zero)
                GardenBakerNative.FreeString(resultJsonPtr);
            FreeAllocated(allocated);
        }
    }

    public static (int ExitCode, byte[]? ArchiveBytes, GardenBakerGpakResult Result) PackResourcesBatch(
        IReadOnlyList<GardenBakerGpakEntryData> entries,
        string? outputPath,
        GardenBakerGpakBatchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        GardenBakerNative.EnsureResolver();

        var allocated = new List<nint>();
        nint outBytesPtr = nint.Zero;
        nint resultJsonPtr = nint.Zero;
        try
        {
            nint entriesPtr = AllocNativeGpakEntries(entries, allocated);
            nint outPathPtr = string.IsNullOrEmpty(outputPath) ? nint.Zero : AllocUtf8(outputPath, allocated);
            var nativeOpts = BuildNativeGpakOptions(options, allocated);

            int rc = GardenBakerNative.PackResourcesBatch(
                entriesPtr,
                (nuint)entries.Count,
                outPathPtr,
                ref nativeOpts,
                out outBytesPtr,
                out nuint outSize,
                out resultJsonPtr);
            byte[]? bytes = CopyAndClearBytes(ref outBytesPtr, outSize);
            string? json = ReadAndClearJson(ref resultJsonPtr);
            return (rc, bytes, ParseGpakResult(json, rc));
        }
        finally
        {
            if (outBytesPtr != nint.Zero)
                GardenBakerNative.FreeBytes(outBytesPtr);
            if (resultJsonPtr != nint.Zero)
                GardenBakerNative.FreeString(resultJsonPtr);
            FreeAllocated(allocated);
        }
    }

    public static (int ExitCode, byte[]? ArchiveBytes, GardenBakerGpakResult Result) PackAnimationsV1(
        IReadOnlyList<GardenBakerAnimBatchEntry> entries,
        string? outputPath,
        GardenBakerGpakBatchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return PackAnimationsJsonV1(SerializeAnimationEntriesJson(entries), outputPath, options);
    }

    public static (int ExitCode, byte[]? ArchiveBytes, GardenBakerGpakResult Result) PackAnimationsJsonV1(
        string entriesJsonUtf8,
        string? outputPath,
        GardenBakerGpakBatchOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entriesJsonUtf8);
        GardenBakerNative.EnsureResolver();

        var allocated = new List<nint>();
        nint outBytesPtr = nint.Zero;
        nint resultJsonPtr = nint.Zero;
        try
        {
            nint jsonPtr = AllocUtf8(entriesJsonUtf8, allocated);
            nint outPathPtr = string.IsNullOrEmpty(outputPath) ? nint.Zero : AllocUtf8(outputPath, allocated);
            var nativeOpts = BuildNativeGpakOptions(options, allocated);

            int rc = GardenBakerNative.PackAnimationsV1(
                jsonPtr,
                outPathPtr,
                ref nativeOpts,
                out outBytesPtr,
                out nuint outSize,
                out resultJsonPtr);
            byte[]? bytes = CopyAndClearBytes(ref outBytesPtr, outSize);
            string? json = ReadAndClearJson(ref resultJsonPtr);
            return (rc, bytes, ParseGpakResult(json, rc));
        }
        finally
        {
            if (outBytesPtr != nint.Zero)
                GardenBakerNative.FreeBytes(outBytesPtr);
            if (resultJsonPtr != nint.Zero)
                GardenBakerNative.FreeString(resultJsonPtr);
            FreeAllocated(allocated);
        }
    }

    public static (int ExitCode, GardenBakerCompileAnimationsResult Result) CompileAnimationsV1(
        IReadOnlyList<GardenBakerAnimBatchEntry> entries,
        int maxThreads = 0,
        bool compressResource = false)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return CompileAnimationsJsonV1(SerializeAnimationEntriesJson(entries), maxThreads, compressResource);
    }

    public static (int ExitCode, GardenBakerCompileAnimationsResult Result) CompileAnimationsJsonV1(
        string entriesJsonUtf8,
        int maxThreads = 0,
        bool compressResource = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entriesJsonUtf8);
        GardenBakerNative.EnsureResolver();

        var allocated = new List<nint>();
        nint resultJsonPtr = nint.Zero;
        try
        {
            nint jsonPtr = AllocUtf8(entriesJsonUtf8, allocated);
            int rc = GardenBakerNative.CompileAnimationsV1(
                jsonPtr,
                maxThreads,
                compressResource ? 1 : 0,
                out resultJsonPtr);
            string? json = ReadAndClearJson(ref resultJsonPtr);
            return (rc, ParseCompileAnimationsResult(json, rc));
        }
        finally
        {
            if (resultJsonPtr != nint.Zero)
                GardenBakerNative.FreeString(resultJsonPtr);
            FreeAllocated(allocated);
        }
    }

    public static string SerializeAnimationEntriesJson(IReadOnlyList<GardenBakerAnimBatchEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return JsonSerializer.Serialize(entries, JsonOptions);
    }

    public static GardenBakerAudioResult ParseAudioResult(string? json, int exitCode) =>
        DeserializeOrError<GardenBakerAudioResult>(json, exitCode, msg => new GardenBakerAudioResult { Ok = exitCode == 0 && msg.Length == 0, FirstError = msg });

    public static GardenBakerGpakResult ParseGpakResult(string? json, int exitCode) =>
        NormalizeGpakResult(DeserializeOrError<GardenBakerGpakResult>(
            json,
            exitCode,
            msg => new GardenBakerGpakResult { Ok = exitCode == 0 && msg.Length == 0, FirstError = msg }));

    private static GardenBakerGpakResult NormalizeGpakResult(GardenBakerGpakResult parsed)
    {
        bool copyChunks = parsed.WrittenChunks.Length == 0 && !string.IsNullOrEmpty(parsed.OutputPath);
        bool copyBlobs = parsed.UniqueBlobCount == 0 && parsed.BlobCount != 0;
        bool copyRaw = parsed.TotalUncompressedBytes == 0 && parsed.UncompressedBytes != 0;
        bool copyComp = parsed.TotalCompressedBytes == 0 && parsed.CompressedBytes != 0;
        if (!copyChunks && !copyBlobs && !copyRaw && !copyComp)
            return parsed;
        return new GardenBakerGpakResult
        {
            Ok = parsed.Ok,
            FirstError = parsed.FirstError,
            ErrorMessage = parsed.ErrorMessage,
            WrittenChunks = copyChunks ? [parsed.OutputPath] : parsed.WrittenChunks,
            EntryCount = parsed.EntryCount,
            UniqueBlobCount = copyBlobs ? parsed.BlobCount : parsed.UniqueBlobCount,
            DedupBytesSaved = parsed.DedupBytesSaved,
            TotalUncompressedBytes = copyRaw ? parsed.UncompressedBytes : parsed.TotalUncompressedBytes,
            TotalCompressedBytes = copyComp ? parsed.CompressedBytes : parsed.TotalCompressedBytes,
            BlobCount = parsed.BlobCount,
            UncompressedBytes = parsed.UncompressedBytes,
            CompressedBytes = parsed.CompressedBytes,
            ArchiveBytes = parsed.ArchiveBytes,
            OutputPath = parsed.OutputPath,
            ThreadCountUsed = parsed.ThreadCountUsed,
        };
    }

    public static GardenBakerCompileAnimationsResult ParseCompileAnimationsResult(string? json, int exitCode) =>
        DeserializeOrError<GardenBakerCompileAnimationsResult>(json, exitCode, msg => new GardenBakerCompileAnimationsResult { Ok = exitCode == 0 && msg.Length == 0, FirstError = msg });

    private static T DeserializeOrError<T>(string? json, int exitCode, Func<string, T> fallback) where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
            return fallback(exitCode == 0 ? "" : $"garden_baker exited with code {exitCode}");
        return JsonSerializer.Deserialize<T>(json, JsonOptions)
            ?? fallback($"Failed to deserialize garden_baker {typeof(T).Name} JSON response.");
    }

    private static string? TryCandidate(string? value, Func<string, bool> exists)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string trimmed = value.Trim().Trim('"');
        if (exists(trimmed)) return trimmed;
        string inDir = Path.Combine(trimmed, LibraryFileName);
        return exists(inDir) ? inDir : null;
    }

    private static GardenBakerNative.GpakBatchOptions BuildNativeGpakOptions(GardenBakerGpakBatchOptions? options, List<nint> allocated)
    {
        if (options is null)
            return new GardenBakerNative.GpakBatchOptions { ZstdLevel = 3 };
        return new GardenBakerNative.GpakBatchOptions
        {
            MountPrefixUtf8 = string.IsNullOrEmpty(options.MountPrefix) ? nint.Zero : AllocUtf8(options.MountPrefix, allocated),
            IsDelta = options.IsDelta ? 1 : 0,
            ZstdLevel = options.ZstdLevel,
            MaxThreads = options.MaxThreads,
        };
    }

    private static nint AllocUtf8(string value, List<nint> allocated)
    {
        nint ptr = Marshal.StringToCoTaskMemUTF8(value);
        allocated.Add(ptr);
        return ptr;
    }

    private static nint AllocUtf8Array(IReadOnlyList<string> values, List<nint> allocated)
    {
        if (values.Count == 0) return nint.Zero;
        nint table = Marshal.AllocCoTaskMem(values.Count * IntPtr.Size);
        allocated.Add(table);
        for (int i = 0; i < values.Count; i++)
            Marshal.WriteIntPtr(table, i * IntPtr.Size, AllocUtf8(values[i], allocated));
        return table;
    }

    private static nint AllocNativeGpakEntries(IReadOnlyList<GardenBakerGpakEntryData> entries, List<nint> allocated)
    {
        if (entries.Count == 0) return nint.Zero;
        int stride = Marshal.SizeOf<GardenBakerNative.GpakEntry>();
        nint table = Marshal.AllocCoTaskMem(entries.Count * stride);
        allocated.Add(table);
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            nint dataPtr = nint.Zero;
            if (entry.Bytes.Length > 0)
            {
                dataPtr = Marshal.AllocCoTaskMem(entry.Bytes.Length);
                allocated.Add(dataPtr);
                Marshal.Copy(entry.Bytes, 0, dataPtr, entry.Bytes.Length);
            }
            var native = new GardenBakerNative.GpakEntry
            {
                VirtualPathUtf8 = AllocUtf8(entry.VirtualPath, allocated),
                Bytes = dataPtr,
                ByteCount = (nuint)entry.Bytes.Length,
                Compress = entry.Compress ? 1 : 0,
            };
            Marshal.StructureToPtr(native, table + (i * stride), false);
        }
        return table;
    }

    private static void FreeAllocated(List<nint> allocated)
    {
        for (int i = allocated.Count - 1; i >= 0; i--)
            Marshal.FreeCoTaskMem(allocated[i]);
    }

    private static string? ReadAndClearJson(ref nint ptr)
    {
        nint local = ptr;
        ptr = nint.Zero;
        if (local == nint.Zero) return null;
        try { return Marshal.PtrToStringUTF8(local); }
        finally { GardenBakerNative.FreeString(local); }
    }

    private static byte[]? CopyAndClearBytes(ref nint ptr, nuint size)
    {
        nint local = ptr;
        ptr = nint.Zero;
        if (local == nint.Zero) return null;
        try
        {
            if (size == 0) return null;
            int len = checked((int)size);
            var bytes = new byte[len];
            Marshal.Copy(local, bytes, 0, len);
            return bytes;
        }
        finally
        {
            GardenBakerNative.FreeBytes(local);
        }
    }
}
