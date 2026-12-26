using System.Runtime.InteropServices;
using System.Text;

namespace OpenCommonwealth.Core.Mods.Bridge;

public enum F4seBridgeStatus
{
    Ok = 0,
    InvalidArg = -1,
    LoadFailed = -2,
    NoEntrypoints = -3,
    QueryRejected = -4,
    LoadRejected = -5,
    SehFault = -6,
    NotFound = -7,
}

public enum F4seLifecycleMessage : uint
{
    PostLoad = 0,
    PostPostLoad = 1,
    PreLoadGame = 2,
    PostLoadGame = 3,
    SaveGame = 4,
    DeleteGame = 5,
    InputLoaded = 6,
    NewGame = 7,
    GameLoaded = 8,
    GameDataReady = 9,
}

/// <summary>
/// Dynamic P/Invoke wrapper for the native x64 <c>f4se_bridge.dll</c> host library.
/// Uses <see cref="NativeLibrary.TryLoad"/> so non-Windows platforms or missing binaries
/// fail gracefully without throwing <see cref="DllNotFoundException"/>.
/// </summary>
public sealed class F4seBridgeNative : IDisposable
{
    public const uint ExpectedAbiVersion = 2;
    public const string DefaultLibraryFileName = "f4se_bridge.dll";
    public const string RepoRelativeBinaryPath = "opencw/native/f4se_bridge/bin/f4se_bridge.dll";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint AbiVersionDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr CreateDelegate(uint f4seVersion, uint runtimeVersion, uint releaseIndex);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void DestroyDelegate(IntPtr host);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int LoadPluginDelegate(
        IntPtr host,
        [MarshalAs(UnmanagedType.LPWStr)] string dllPath,
        [Out] byte[] outName,
        uint nameCap,
        out uint outVersion,
        out uint outSehCode);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DispatchMessageDelegate(
        IntPtr host,
        uint msgType,
        IntPtr data,
        uint dataLen,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? sender,
        out uint outFaultedCount);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int FlushTasksDelegate(
        IntPtr host,
        out uint outExecuted,
        out uint outFaulted);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RegisterRelocationThunkDelegate(
        IntPtr host,
        ulong relId,
        IntPtr thunkPtr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr ResolveRelocationThunkDelegate(
        IntPtr host,
        ulong relId);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint GetPluginCountDelegate(IntPtr host);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint GetPapyrusRegistrationCountDelegate(IntPtr host);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint GetSerializationUidDelegate(IntPtr host, uint pluginIndex);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetGameExePathDelegate(
        IntPtr host,
        [MarshalAs(UnmanagedType.LPWStr)] string exePath);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint GetLastPluginMessageDelegate(
        IntPtr host,
        [Out] byte[] outBuf,
        uint cap);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int InvokeSaveCallbacksDelegate(
        IntPtr host,
        out uint outRecordCount,
        out uint outFaultedCount);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int InvokeLoadCallbacksDelegate(
        IntPtr host,
        out uint outFaultedCount);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int InvokeRevertCallbacksDelegate(
        IntPtr host,
        out uint outFaultedCount);

    private IntPtr _libraryHandle;
    private readonly AbiVersionDelegate _abiVersion;
    private readonly CreateDelegate _create;
    private readonly DestroyDelegate _destroy;
    private readonly LoadPluginDelegate _loadPlugin;
    private readonly DispatchMessageDelegate _dispatchMessage;
    private readonly FlushTasksDelegate _flushTasks;
    private readonly RegisterRelocationThunkDelegate _registerRelocationThunk;
    private readonly ResolveRelocationThunkDelegate _resolveRelocationThunk;
    private readonly GetPluginCountDelegate _getPluginCount;
    private readonly GetPapyrusRegistrationCountDelegate _getPapyrusRegistrationCount;
    private readonly GetSerializationUidDelegate _getSerializationUid;
    private readonly SetGameExePathDelegate _setGameExePath;
    private readonly GetLastPluginMessageDelegate _getLastPluginMessage;
    private readonly InvokeSaveCallbacksDelegate? _invokeSaveCallbacks;
    private readonly InvokeLoadCallbacksDelegate? _invokeLoadCallbacks;
    private readonly InvokeRevertCallbacksDelegate? _invokeRevertCallbacks;
    private bool _disposed;

    public string LoadedPath { get; }
    public uint AbiVersion { get; }

    public static bool IsSupportedPlatform =>
        OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64;

    private F4seBridgeNative(
        IntPtr libraryHandle,
        string loadedPath,
        AbiVersionDelegate abiVersion,
        CreateDelegate create,
        DestroyDelegate destroy,
        LoadPluginDelegate loadPlugin,
        DispatchMessageDelegate dispatchMessage,
        FlushTasksDelegate flushTasks,
        RegisterRelocationThunkDelegate registerRelocationThunk,
        ResolveRelocationThunkDelegate resolveRelocationThunk,
        GetPluginCountDelegate getPluginCount,
        GetPapyrusRegistrationCountDelegate getPapyrusRegistrationCount,
        GetSerializationUidDelegate getSerializationUid,
        SetGameExePathDelegate setGameExePath,
        GetLastPluginMessageDelegate getLastPluginMessage,
        InvokeSaveCallbacksDelegate? invokeSaveCallbacks,
        InvokeLoadCallbacksDelegate? invokeLoadCallbacks,
        InvokeRevertCallbacksDelegate? invokeRevertCallbacks,
        uint resolvedAbiVersion)
    {
        _libraryHandle = libraryHandle;
        LoadedPath = loadedPath;
        _abiVersion = abiVersion;
        _create = create;
        _destroy = destroy;
        _loadPlugin = loadPlugin;
        _dispatchMessage = dispatchMessage;
        _flushTasks = flushTasks;
        _registerRelocationThunk = registerRelocationThunk;
        _resolveRelocationThunk = resolveRelocationThunk;
        _getPluginCount = getPluginCount;
        _getPapyrusRegistrationCount = getPapyrusRegistrationCount;
        _getSerializationUid = getSerializationUid;
        _setGameExePath = setGameExePath;
        _getLastPluginMessage = getLastPluginMessage;
        _invokeSaveCallbacks = invokeSaveCallbacks;
        _invokeLoadCallbacks = invokeLoadCallbacks;
        _invokeRevertCallbacks = invokeRevertCallbacks;
        AbiVersion = resolvedAbiVersion;
    }

    public static bool TryLoad(out F4seBridgeNative? native, out string? error, string? explicitPath = null)
    {
        native = null;
        error = null;

        if (!IsSupportedPlatform)
        {
            error = $"Native F4SE bridge requires Windows x64 (current OS: {RuntimeInformation.OSDescription}, arch: {RuntimeInformation.ProcessArchitecture}).";
            return false;
        }

        var candidates = explicitPath is not null
            ? new[] { explicitPath }
            : CandidateLibraryPaths().ToArray();

        string? lastError = null;
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate) || !File.Exists(candidate))
                continue;

            var fullPath = Path.GetFullPath(candidate);
            if (!NativeLibrary.TryLoad(fullPath, out var handle))
            {
                lastError = $"NativeLibrary.TryLoad failed for '{fullPath}'.";
                continue;
            }

            if (TryBindExports(handle, fullPath, out native, out error))
                return true;

            NativeLibrary.Free(handle);
            return false;
        }

        error = lastError ?? $"Could not locate '{DefaultLibraryFileName}'.";
        return false;
    }

    public static IEnumerable<string> CandidateLibraryPaths()
    {
        var yielded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(AppContext.BaseDirectory))
        {
            var besideAsm = Path.Combine(AppContext.BaseDirectory, DefaultLibraryFileName);
            if (yielded.Add(besideAsm))
                yield return besideAsm;
        }

        var starts = new[] { Environment.CurrentDirectory, AppContext.BaseDirectory };
        foreach (var start in starts)
        {
            if (string.IsNullOrWhiteSpace(start)) continue;
            var dir = new DirectoryInfo(start);
            for (var depth = 0; depth < 8 && dir is not null; depth++, dir = dir.Parent)
            {
                var binPath = Path.Combine(dir.FullName, "opencw", "native", "f4se_bridge", "bin", DefaultLibraryFileName);
                if (yielded.Add(binPath))
                    yield return binPath;
            }
        }
    }

    public uint GetAbiVersion() => _abiVersion();

    public IntPtr CreateHost(uint f4seVersion, uint runtimeVersion, uint releaseIndex) =>
        _create(f4seVersion, runtimeVersion, releaseIndex);

    public void DestroyHost(IntPtr host)
    {
        if (host != IntPtr.Zero)
            _destroy(host);
    }

    public F4seBridgeStatus LoadPlugin(
        IntPtr host,
        string dllPath,
        out string pluginName,
        out uint pluginVersion,
        out uint sehCode)
    {
        var nameBuf = new byte[256];
        var status = (F4seBridgeStatus)_loadPlugin(host, dllPath, nameBuf, (uint)nameBuf.Length, out pluginVersion, out sehCode);
        var zeroIdx = Array.IndexOf(nameBuf, (byte)0);
        var len = zeroIdx >= 0 ? zeroIdx : nameBuf.Length;
        pluginName = len > 0 ? Encoding.UTF8.GetString(nameBuf, 0, len) : string.Empty;
        return status;
    }

    public F4seBridgeStatus DispatchMessage(
        IntPtr host,
        F4seLifecycleMessage messageType,
        IntPtr data,
        uint dataLen,
        string? sender,
        out uint faultedCount) =>
        (F4seBridgeStatus)_dispatchMessage(host, (uint)messageType, data, dataLen, sender, out faultedCount);

    public F4seBridgeStatus FlushTasks(IntPtr host, out uint executed, out uint faulted) =>
        (F4seBridgeStatus)_flushTasks(host, out executed, out faulted);

    public F4seBridgeStatus InvokeSaveCallbacks(IntPtr host, out uint recordCount, out uint faultedCount)
    {
        if (_invokeSaveCallbacks is null)
        {
            recordCount = 0;
            faultedCount = 0;
            return F4seBridgeStatus.NotFound;
        }
        return (F4seBridgeStatus)_invokeSaveCallbacks(host, out recordCount, out faultedCount);
    }

    public F4seBridgeStatus InvokeLoadCallbacks(IntPtr host, out uint faultedCount)
    {
        if (_invokeLoadCallbacks is null)
        {
            faultedCount = 0;
            return F4seBridgeStatus.NotFound;
        }
        return (F4seBridgeStatus)_invokeLoadCallbacks(host, out faultedCount);
    }

    public F4seBridgeStatus InvokeRevertCallbacks(IntPtr host, out uint faultedCount)
    {
        if (_invokeRevertCallbacks is null)
        {
            faultedCount = 0;
            return F4seBridgeStatus.NotFound;
        }
        return (F4seBridgeStatus)_invokeRevertCallbacks(host, out faultedCount);
    }

    public F4seBridgeStatus RegisterRelocationThunk(IntPtr host, ulong relId, IntPtr thunkPtr) =>
        (F4seBridgeStatus)_registerRelocationThunk(host, relId, thunkPtr);

    public IntPtr ResolveRelocationThunk(IntPtr host, ulong relId) =>
        _resolveRelocationThunk(host, relId);

    public uint GetPluginCount(IntPtr host) => _getPluginCount(host);

    public uint GetPapyrusRegistrationCount(IntPtr host) => _getPapyrusRegistrationCount(host);

    public uint GetSerializationUid(IntPtr host, uint pluginIndex) => _getSerializationUid(host, pluginIndex);

    public F4seBridgeStatus SetGameExePath(IntPtr host, string exePath) =>
        (F4seBridgeStatus)_setGameExePath(host, exePath);

    public string GetLastPluginMessage(IntPtr host)
    {
        var msgBuf = new byte[2048];
        var written = _getLastPluginMessage(host, msgBuf, (uint)msgBuf.Length);
        if (written == 0)
            return string.Empty;

        var len = (int)Math.Min(written, (uint)msgBuf.Length);
        var zeroIdx = Array.IndexOf(msgBuf, (byte)0, 0, len);
        if (zeroIdx >= 0)
            len = zeroIdx;

        return len > 0 ? Encoding.UTF8.GetString(msgBuf, 0, len) : string.Empty;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_libraryHandle != IntPtr.Zero)
        {
            NativeLibrary.Free(_libraryHandle);
            _libraryHandle = IntPtr.Zero;
        }
    }

    private static bool TryBindExports(
        IntPtr handle,
        string fullPath,
        out F4seBridgeNative? native,
        out string? error)
    {
        native = null;
        error = null;

        if (!TryGetDelegate<AbiVersionDelegate>(handle, "f4se_bridge_abi_version", out var abiVersion, out error) ||
            !TryGetDelegate<CreateDelegate>(handle, "f4se_bridge_create", out var create, out error) ||
            !TryGetDelegate<DestroyDelegate>(handle, "f4se_bridge_destroy", out var destroy, out error) ||
            !TryGetDelegate<LoadPluginDelegate>(handle, "f4se_bridge_load_plugin", out var loadPlugin, out error) ||
            !TryGetDelegate<DispatchMessageDelegate>(handle, "f4se_bridge_dispatch_message", out var dispatchMessage, out error) ||
            !TryGetDelegate<FlushTasksDelegate>(handle, "f4se_bridge_flush_tasks", out var flushTasks, out error) ||
            !TryGetDelegate<RegisterRelocationThunkDelegate>(handle, "f4se_bridge_register_relocation_thunk", out var registerThunk, out error) ||
            !TryGetDelegate<ResolveRelocationThunkDelegate>(handle, "f4se_bridge_resolve_relocation_thunk", out var resolveThunk, out error) ||
            !TryGetDelegate<GetPluginCountDelegate>(handle, "f4se_bridge_get_plugin_count", out var getPluginCount, out error) ||
            !TryGetDelegate<GetPapyrusRegistrationCountDelegate>(handle, "f4se_bridge_get_papyrus_registration_count", out var getPapyrusCount, out error) ||
            !TryGetDelegate<GetSerializationUidDelegate>(handle, "f4se_bridge_get_serialization_uid", out var getSerUid, out error) ||
            !TryGetDelegate<SetGameExePathDelegate>(handle, "f4se_bridge_set_game_exe_path", out var setGameExePath, out error) ||
            !TryGetDelegate<GetLastPluginMessageDelegate>(handle, "f4se_bridge_get_last_plugin_message", out var getLastPluginMessage, out error))
        {
            return false;
        }

        var version = abiVersion!();
        if (version != ExpectedAbiVersion)
        {
            error = $"Incompatible f4se_bridge ABI version {version}; expected {ExpectedAbiVersion}.";
            return false;
        }

        TryGetDelegate<InvokeSaveCallbacksDelegate>(handle, "f4se_bridge_invoke_save_callbacks", out var invokeSave, out _);
        TryGetDelegate<InvokeLoadCallbacksDelegate>(handle, "f4se_bridge_invoke_load_callbacks", out var invokeLoad, out _);
        TryGetDelegate<InvokeRevertCallbacksDelegate>(handle, "f4se_bridge_invoke_revert_callbacks", out var invokeRevert, out _);

        native = new F4seBridgeNative(
            handle, fullPath,
            abiVersion!, create!, destroy!, loadPlugin!,
            dispatchMessage!, flushTasks!, registerThunk!, resolveThunk!,
            getPluginCount!, getPapyrusCount!, getSerUid!,
            setGameExePath!, getLastPluginMessage!,
            invokeSave, invokeLoad, invokeRevert, version);
        return true;
    }

    private static bool TryGetDelegate<TDelegate>(
        IntPtr handle,
        string exportName,
        out TDelegate? result,
        out string? error)
        where TDelegate : Delegate
    {
        if (!NativeLibrary.TryGetExport(handle, exportName, out var symbol))
        {
            result = null;
            error = $"Missing export '{exportName}' in '{DefaultLibraryFileName}'.";
            return false;
        }

        result = Marshal.GetDelegateForFunctionPointer<TDelegate>(symbol);
        error = null;
        return true;
    }
}
