using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace OpenCommonwealth.Launcher;

internal enum RadicleAbiStatus
{
    Ok,
    CanAutoRebuild,
    NeedsRadicleRebuild,
}

internal readonly record struct RadicleAbiVersion(uint Major, uint Minor)
{
    internal const uint MajorScale = 100000u;

    internal uint Packed => Major * MajorScale + Minor;

    internal static RadicleAbiVersion FromPacked(uint packed) => new(packed / MajorScale, packed % MajorScale);

    internal bool IsCompatibleWith(RadicleAbiVersion required) => Major == required.Major && Minor >= required.Minor;

    public override string ToString() => $"{Major}.{Minor}";
}

internal sealed record RadicleAbiCheckResult(
    RadicleAbiStatus Status,
    string Message,
    RadicleAbiVersion? LibraryAbi = null,
    RadicleAbiVersion? InteropAbi = null,
    RadicleAbiVersion? SourceAbi = null,
    bool IsEnvOverride = false);

internal sealed record RadicleFreshnessResult(
    bool IsFresh,
    string Reason,
    string? NewerSourcePath = null);

internal static class RadicleRuntimeCheck
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint AbiVersionDelegate();

    private static readonly Regex HeaderMajorPattern = new(@"#\s*define\s+RADICLE_ABI_MAJOR\s+(\d+)u?", RegexOptions.Compiled);
    private static readonly Regex HeaderMinorPattern = new(@"#\s*define\s+RADICLE_ABI_MINOR\s+(\d+)u?", RegexOptions.Compiled);

    private static readonly HashSet<string> NativeSourceExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".h", ".hpp", ".hh", ".hxx", ".inl", ".c", ".cc", ".cpp", ".cxx", ".cmake",
    };

    private static readonly HashSet<string> IgnoredSourceDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "build", "bin", "obj", "out", "tests", "docs",
    };

    internal static RadicleAbiCheckResult Check(string projectDir)
    {
        if (string.IsNullOrWhiteSpace(projectDir))
            return NeedsRebuild("Project directory is not configured.");

        string binDir = Path.Combine(projectDir, "native", "radicle", "bin");
        string propsPath = Path.Combine(binDir, "Radicle.props");
        string libName = OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so";
        string projectBinPath = Path.Combine(binDir, libName);
        string monoDebugDir = Path.Combine(projectDir, ".godot", "mono", "temp", "bin", "Debug");
        string runtimeLibPath = ResolveRuntimeNativePath(monoDebugDir, libName, projectBinPath, out bool isEnvOverride);
        bool hasProps = File.Exists(propsPath);
        if (!hasProps && !isEnvOverride)
            return NeedsRebuild($"Radicle.props is missing at {propsPath}. Run Setup or rebuild Radicle before launching.");
        RadicleAbiVersion? sourceAbi = hasProps ? TryReadSourceHeaderAbi(propsPath) : null;

        RadicleAbiVersion? projectBinAbi = null;
        string? projectBinError = null;
        if (!isEnvOverride && TryProbeNativeLibraryAbi(projectBinPath, out RadicleAbiVersion binAbi, out projectBinError))
            projectBinAbi = binAbi;

        RadicleAbiVersion runtimeLibAbi;
        if (!isEnvOverride && string.Equals(runtimeLibPath, projectBinPath, StringComparison.OrdinalIgnoreCase))
        {
            if (projectBinAbi is null)
                return NeedsRebuild($"{projectBinError} Run Setup or rebuild Radicle before launching.");
            runtimeLibAbi = projectBinAbi.Value;
        }
        else if (!TryProbeNativeLibraryAbi(runtimeLibPath, out runtimeLibAbi, out string? runtimeError))
        {
            if (!isEnvOverride && projectBinAbi.HasValue && sourceAbi.HasValue && projectBinAbi.Value.IsCompatibleWith(sourceAbi.Value))
                return new RadicleAbiCheckResult(
                    RadicleAbiStatus.CanAutoRebuild,
                    $"Staged runtime library could not be loaded ({runtimeError}), while {projectBinPath} (ABI {projectBinAbi.Value}) matches Radicle.props source c_api.h (ABI {sourceAbi.Value}).",
                    null, null, sourceAbi);
            return NeedsRebuild($"{runtimeError} Run Setup or rebuild Radicle before launching.", isEnvOverride: isEnvOverride);
        }

        string interopPath = Path.Combine(monoDebugDir, "Radicle.Interop.dll");
        string pinPath = Path.Combine(projectDir, "OpenCw.Papyrus", "RadiclePin.cs");
        (RadicleAbiVersion? interopAbi, string interopSource) = ResolveExpectedInteropAbi(interopPath, pinPath);
        string runtimeLabel = isEnvOverride ? $"RADICLE_NATIVE_PATH ({runtimeLibPath})" : runtimeLibPath;
        if (interopAbi is null)
            return NeedsRebuild(
                $"Native {runtimeLabel} reports ABI {runtimeLibAbi}, but neither Radicle.Interop.dll nor RadiclePin.cs provided an expected ABI. Run Setup or rebuild Radicle.",
                runtimeLibAbi, null, sourceAbi, isEnvOverride);

        RadicleAbiCheckResult evaluated = Evaluate(
            runtimeLibAbi,
            interopAbi.Value,
            sourceAbi,
            runtimeLabel,
            interopSource,
            allowAutoRebuild: !isEnvOverride,
            rebuildLibraryAbi: isEnvOverride ? null : projectBinAbi);

        if (isEnvOverride)
            return evaluated with { IsEnvOverride = true };

        return ApplyFreshnessChecks(projectDir, propsPath, projectBinPath, runtimeLibPath, evaluated);
    }

    private static RadicleAbiCheckResult ApplyFreshnessChecks(
        string projectDir,
        string propsPath,
        string projectBinPath,
        string runtimeLibPath,
        RadicleAbiCheckResult evaluated)
    {
        if (evaluated.Status != RadicleAbiStatus.NeedsRadicleRebuild)
        {
            RadicleFreshnessResult freshness = CheckNativeFreshness(projectDir, propsPath, projectBinPath);
            if (!freshness.IsFresh)
                return NeedsRebuild(
                    $"{freshness.Reason} Rebuilding Radicle before launching.",
                    evaluated.LibraryAbi, evaluated.InteropAbi, evaluated.SourceAbi);
        }

        if (evaluated.Status == RadicleAbiStatus.Ok &&
            !string.Equals(runtimeLibPath, projectBinPath, StringComparison.OrdinalIgnoreCase) &&
            IsFileNewer(projectBinPath, runtimeLibPath))
        {
            return new RadicleAbiCheckResult(
                RadicleAbiStatus.CanAutoRebuild,
                $"Staged runtime library ({runtimeLibPath}) is older than {projectBinPath}.",
                evaluated.LibraryAbi, evaluated.InteropAbi, evaluated.SourceAbi);
        }

        return evaluated;
    }

    internal static string ResolveRuntimeNativePath(string monoDebugDir, string libName, string projectBinPath, out bool isEnvOverride)
    {
        string? envPath = Environment.GetEnvironmentVariable("RADICLE_NATIVE_PATH");
        if (!string.IsNullOrEmpty(envPath))
        {
            isEnvOverride = true;
            return envPath;
        }
        isEnvOverride = false;
        string stagedPath = Path.Combine(monoDebugDir, libName);
        return File.Exists(stagedPath) ? stagedPath : projectBinPath;
    }

    internal static RadicleAbiCheckResult Evaluate(
        RadicleAbiVersion? libraryAbi,
        RadicleAbiVersion? interopAbi,
        RadicleAbiVersion? sourceAbi,
        string libraryName = "radicle.dll",
        string interopSource = "Radicle.Interop.dll",
        bool allowAutoRebuild = true,
        RadicleAbiVersion? rebuildLibraryAbi = null)
    {
        if (libraryAbi is null)
            return NeedsRebuild($"Native {libraryName} is missing or could not be loaded. Run Setup or rebuild Radicle before launching.", null, interopAbi, sourceAbi);

        if (interopAbi is null)
            return NeedsRebuild($"Native {libraryName} reports ABI {libraryAbi}, but the expected interop ABI could not be determined.", libraryAbi, null, sourceAbi);

        RadicleAbiVersion lib = libraryAbi.Value;
        RadicleAbiVersion interop = interopAbi.Value;
        if (lib.IsCompatibleWith(interop))
            return new RadicleAbiCheckResult(
                RadicleAbiStatus.Ok,
                $"Radicle ABI verified: {libraryName} {lib} is compatible with {interopSource} {interop}.",
                lib, interop, sourceAbi);

        RadicleAbiVersion candidate = rebuildLibraryAbi ?? lib;
        if (allowAutoRebuild && sourceAbi.HasValue && candidate.IsCompatibleWith(sourceAbi.Value))
            return new RadicleAbiCheckResult(
                RadicleAbiStatus.CanAutoRebuild,
                $"Radicle ABI mismatch: {libraryName} is ABI {lib}, but {interopSource} expects ABI {interop} (Radicle.props source c_api.h is ABI {sourceAbi.Value}).",
                lib, interop, sourceAbi);

        string sourceNote = sourceAbi.HasValue ? $" (Radicle.props source c_api.h is ABI {sourceAbi.Value})" : "";
        return NeedsRebuild(
            $"Radicle ABI mismatch: {libraryName} is ABI {lib}, but {interopSource} expects ABI {interop}{sourceNote}. Run Setup or rebuild Radicle before launching.",
            lib, interop, sourceAbi);
    }

    internal static bool TryProbeNativeLibraryAbi(string libraryPath, out RadicleAbiVersion abi, out string? error)
    {
        abi = default;
        error = null;
        if (!File.Exists(libraryPath))
        {
            error = $"Native Radicle library is missing at {libraryPath}.";
            return false;
        }
        try
        {
            if (!NativeLibrary.TryLoad(libraryPath, out IntPtr handle))
            {
                error = $"Native Radicle library could not be loaded: {libraryPath}.";
                return false;
            }
            try
            {
                if (!NativeLibrary.TryGetExport(handle, "radicle_abi_version", out IntPtr export))
                {
                    error = $"Native Radicle library has no radicle_abi_version export: {libraryPath}.";
                    return false;
                }
                uint packed = Marshal.GetDelegateForFunctionPointer<AbiVersionDelegate>(export)();
                abi = RadicleAbiVersion.FromPacked(packed);
                return true;
            }
            finally
            {
                NativeLibrary.Free(handle);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or BadImageFormatException or DllNotFoundException or EntryPointNotFoundException)
        {
            error = $"Could not probe native Radicle library ({libraryPath}): {ex.Message}";
            return false;
        }
    }

    internal static RadicleAbiVersion? TryReadInteropDllAbi(string interopDllPath)
    {
        if (!File.Exists(interopDllPath)) return null;
        try
        {
            byte[] bytes = File.ReadAllBytes(interopDllPath);
            using var stream = new MemoryStream(bytes, writable: false);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata) return null;
            return ReadCompiledAbiConstants(peReader.GetMetadataReader());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static RadicleAbiVersion? TryReadSourceHeaderAbi(string propsPath)
    {
        string? sourceDir = TryReadRadicleSourceDir(propsPath);
        if (string.IsNullOrWhiteSpace(sourceDir)) return null;

        string[] candidates =
        [
            Path.Combine(sourceDir, "Radicle", "include", "fo4", "c_api.h"),
            Path.Combine(sourceDir, "include", "fo4", "c_api.h"),
        ];
        foreach (string headerPath in candidates)
        {
            if (!File.Exists(headerPath)) continue;
            try
            {
                if (TryParseHeaderAbi(File.ReadAllText(headerPath), out RadicleAbiVersion abi))
                    return abi;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine($"GardenLauncher: could not read {headerPath}: {ex.Message}");
            }
        }
        return null;
    }

    internal static bool TryParseHeaderAbi(string headerText, out RadicleAbiVersion abi)
    {
        abi = default;
        if (string.IsNullOrEmpty(headerText)) return false;
        Match majorMatch = HeaderMajorPattern.Match(headerText);
        Match minorMatch = HeaderMinorPattern.Match(headerText);
        if (!majorMatch.Success || !minorMatch.Success) return false;
        if (!uint.TryParse(majorMatch.Groups[1].Value, out uint major) ||
            !uint.TryParse(minorMatch.Groups[1].Value, out uint minor))
            return false;
        abi = new RadicleAbiVersion(major, minor);
        return true;
    }

    private static (RadicleAbiVersion? Abi, string Source) ResolveExpectedInteropAbi(string interopPath, string pinPath)
    {
        if (File.Exists(interopPath))
        {
            RadicleAbiVersion? compiled = TryReadInteropDllAbi(interopPath);
            if (compiled.HasValue) return (compiled, "Radicle.Interop.dll");
        }
        if (File.Exists(pinPath))
        {
            try
            {
                uint? pinned = LauncherChecks.PinnedAbi(File.ReadAllText(pinPath));
                if (pinned.HasValue) return (RadicleAbiVersion.FromPacked(pinned.Value), "RadiclePin.cs");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine($"GardenLauncher: could not read {pinPath}: {ex.Message}");
            }
        }
        return (null, "Radicle.Interop.dll");
    }

    private static RadicleAbiVersion? ReadCompiledAbiConstants(MetadataReader md)
    {
        foreach (TypeDefinitionHandle typeHandle in md.TypeDefinitions)
        {
            TypeDefinition typeDef = md.GetTypeDefinition(typeHandle);
            if (!md.StringComparer.Equals(typeDef.Name, "RadicleNative")) continue;

            uint? major = null;
            uint? minor = null;
            foreach (FieldDefinitionHandle fieldHandle in typeDef.GetFields())
            {
                FieldDefinition field = md.GetFieldDefinition(fieldHandle);
                if (md.StringComparer.Equals(field.Name, "CompiledAbiMajor"))
                    major = ReadUIntConstant(md, field);
                else if (md.StringComparer.Equals(field.Name, "CompiledAbiMinor"))
                    minor = ReadUIntConstant(md, field);
            }
            if (major.HasValue && minor.HasValue)
                return new RadicleAbiVersion(major.Value, minor.Value);
        }
        return null;
    }

    private static uint? ReadUIntConstant(MetadataReader md, FieldDefinition field)
    {
        ConstantHandle handle = field.GetDefaultValue();
        if (handle.IsNil) return null;
        Constant constant = md.GetConstant(handle);
        BlobReader reader = md.GetBlobReader(constant.Value);
        return constant.TypeCode switch
        {
            ConstantTypeCode.UInt32 => reader.ReadUInt32(),
            ConstantTypeCode.Int32 => reader.ReadInt32() is >= 0 and int v ? (uint)v : null,
            _ => null,
        };
    }

    private static string? TryReadRadicleSourceDir(string propsPath)
    {
        try
        {
            XDocument doc = XDocument.Load(propsPath);
            string? raw = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "RadicleSourceDir")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string? baseDir = Path.GetDirectoryName(propsPath);
            if (baseDir is not null)
                raw = raw.Replace("$(MSBuildThisFileDirectory)", baseDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            if (Path.IsPathRooted(raw)) return raw;
            return baseDir is null ? raw : Path.GetFullPath(Path.Combine(baseDir, raw));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException or ArgumentException)
        {
            return null;
        }
    }

    internal static RadicleFreshnessResult CheckNativeFreshness(
        string projectDir,
        string? propsPath = null,
        string? libraryPath = null)
    {
        if (string.IsNullOrWhiteSpace(projectDir))
            return new RadicleFreshnessResult(false, "Project directory is not configured.");

        string radicleDir = Path.Combine(projectDir, "native", "radicle");
        string binDir = Path.Combine(radicleDir, "bin");
        string resolvedProps = propsPath ?? Path.Combine(binDir, "Radicle.props");
        string libName = OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so";
        string resolvedLib = libraryPath ?? Path.Combine(binDir, libName);

        if (!File.Exists(resolvedLib))
            return new RadicleFreshnessResult(false, $"Native Radicle library is missing at {resolvedLib}.");

        if (!TryGetFileWriteTimeUtc(resolvedLib, out DateTime libraryWriteUtc, out string? timestampError))
            return new RadicleFreshnessResult(false, timestampError!);

        string cmakeListsPath = Path.Combine(radicleDir, "CMakeLists.txt");
        string sourceDir = ResolveRadicleSourceDir(radicleDir, resolvedProps);

        RadicleFreshnessResult? commitMismatch = CheckCommitFreshness(radicleDir, sourceDir, libName, cmakeListsPath, libraryWriteUtc, out bool commitVerified);
        if (commitMismatch is not null)
            return commitMismatch;

        (DateTime newestUtc, string? newestPath) = FindNewestSourceFile(sourceDir, cmakeListsPath, includeCmakeLists: !commitVerified);
        if (newestPath is not null && newestUtc > libraryWriteUtc)
            return new RadicleFreshnessResult(false, $"Native Radicle library ({libName}) is older than {newestPath}.", newestPath);

        return new RadicleFreshnessResult(true, $"Native Radicle library ({libName}) is up to date.");
    }

    private static bool TryGetFileWriteTimeUtc(string path, out DateTime writeUtc, out string? error)
    {
        try
        {
            writeUtc = File.GetLastWriteTimeUtc(path);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine($"GardenLauncher: could not read timestamp of {path}: {ex.Message}");
            writeUtc = DateTime.MinValue;
            error = $"Could not read timestamp of {path}: {ex.Message}";
            return false;
        }
    }

    private static string ResolveRadicleSourceDir(string radicleDir, string resolvedProps)
    {
        string? sourceDir = File.Exists(resolvedProps) ? TryReadRadicleSourceDir(resolvedProps) : null;
        return string.IsNullOrWhiteSpace(sourceDir) || !Directory.Exists(sourceDir)
            ? Path.Combine(radicleDir, "src")
            : sourceDir;
    }

    private static RadicleFreshnessResult? CheckCommitFreshness(
        string radicleDir,
        string sourceDir,
        string libName,
        string cmakeListsPath,
        DateTime libraryWriteUtc,
        out bool commitVerified)
    {
        commitVerified = false;
        string? pinnedCommit = RadiclePrebuiltDownloader.ReadPinnedCommit(radicleDir);
        if (pinnedCommit is null)
            return null;

        string stampPath = RadiclePrebuiltDownloader.CommitStampPath(radicleDir);
        string? stampCommit = RadiclePrebuiltDownloader.ReadCommitStamp(radicleDir);
        if (stampCommit is not null
            && TryGetFileWriteTimeUtc(stampPath, out DateTime stampWriteUtc, out _)
            && stampWriteUtc >= libraryWriteUtc)
        {
            if (!CommitsMatch(stampCommit, pinnedCommit))
            {
                return new RadicleFreshnessResult(
                    false,
                    $"Native Radicle library ({libName}) commit stamp ({ShortSha(stampCommit)}) does not match pinned RADICLE_COMMIT ({ShortSha(pinnedCommit)}).",
                    cmakeListsPath);
            }
            commitVerified = true;
            return null;
        }

        if (TryReadGitHeadCommit(sourceDir) is { } headCommit && CommitsMatch(headCommit, pinnedCommit))
            commitVerified = true;
        return null;
    }

    private static (DateTime NewestUtc, string? NewestPath) FindNewestSourceFile(
        string sourceDir,
        string cmakeListsPath,
        bool includeCmakeLists)
    {
        DateTime newestUtc = DateTime.MinValue;
        string? newestPath = null;

        void ConsiderFile(string path)
        {
            if (!File.Exists(path) || !TryGetFileWriteTimeUtc(path, out DateTime writeUtc, out _))
                return;
            if (writeUtc > newestUtc)
            {
                newestUtc = writeUtc;
                newestPath = path;
            }
        }

        if (includeCmakeLists)
            ConsiderFile(cmakeListsPath);
        if (Directory.Exists(sourceDir))
            ScanNativeSourceDirectory(sourceDir, ConsiderFile);

        return (newestUtc, newestPath);
    }

    private static bool CommitsMatch(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            return true;
        int minLen = Math.Min(a.Length, b.Length);
        return minLen >= 10 && a.AsSpan(0, minLen).Equals(b.AsSpan(0, minLen), StringComparison.OrdinalIgnoreCase);
    }

    private static string ShortSha(string sha) => sha[..Math.Min(10, sha.Length)];

    private static string? TryReadGitHeadCommit(string sourceDir)
    {
        if (!Directory.Exists(sourceDir)) return null;
        try
        {
            if (!LibGit2Sharp.Repository.IsValid(sourceDir)) return null;
            using var repo = new LibGit2Sharp.Repository(sourceDir);
            return repo.Head?.Tip?.Sha?.ToLowerInvariant();
        }
        catch (Exception ex) when (ex is LibGit2Sharp.LibGit2SharpException or IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine($"GardenLauncher: could not read git HEAD in {sourceDir}: {ex.Message}");
            return null;
        }
    }

    private static void ScanNativeSourceDirectory(string rootDir, Action<string> considerFile)
    {
        var pending = new Stack<string>();
        pending.Push(rootDir);

        while (pending.Count > 0)
        {
            string current = pending.Pop();
            try
            {
                foreach (string file in Directory.EnumerateFiles(current))
                {
                    string fileName = Path.GetFileName(file);
                    if (string.Equals(fileName, "CMakeLists.txt", StringComparison.OrdinalIgnoreCase) ||
                        NativeSourceExtensions.Contains(Path.GetExtension(fileName)))
                    {
                        considerFile(file);
                    }
                }

                foreach (string subDir in Directory.EnumerateDirectories(current))
                {
                    string dirName = Path.GetFileName(subDir);
                    if (!IgnoredSourceDirNames.Contains(dirName))
                        pending.Push(subDir);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine($"GardenLauncher: could not scan {current}: {ex.Message}");
            }
        }
    }

    private static bool IsFileNewer(string candidatePath, string referencePath)
    {
        if (!File.Exists(candidatePath) || !File.Exists(referencePath)) return false;
        try
        {
            return File.GetLastWriteTimeUtc(candidatePath) > File.GetLastWriteTimeUtc(referencePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine($"GardenLauncher: could not compare timestamps of {candidatePath} and {referencePath}: {ex.Message}");
            return false;
        }
    }

    private static RadicleAbiCheckResult NeedsRebuild(
        string message,
        RadicleAbiVersion? libraryAbi = null,
        RadicleAbiVersion? interopAbi = null,
        RadicleAbiVersion? sourceAbi = null,
        bool isEnvOverride = false) =>
        new(RadicleAbiStatus.NeedsRadicleRebuild, message, libraryAbi, interopAbi, sourceAbi, isEnvOverride);
}
