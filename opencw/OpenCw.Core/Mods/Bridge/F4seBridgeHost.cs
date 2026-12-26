using System.Runtime.InteropServices;

namespace OpenCommonwealth.Core.Mods.Bridge;

public enum F4seBridgeLoadOutcome
{
    Loaded = 0,
    Rejected = 1,
    QuarantinedSehFault = 2,
    RefusedByPolicy = 3,
    PlatformNotSupported = 4,
}

public sealed record F4seBridgeLoadResult(
    F4seBridgeLoadOutcome Outcome,
    string DllPath,
    string PluginName,
    uint PluginVersion,
    uint PluginIndex,
    uint SehCode,
    F4seBridgeStatus NativeStatus,
    string Reason,
    F4seDllInspectionResult? Inspection = null,
    string CapturedMessage = "")
{
    public bool IsLoaded => Outcome == F4seBridgeLoadOutcome.Loaded;
    public string SehCodeHex => $"0x{SehCode:X8}";
}

public sealed record F4seLoadedPluginInfo(
    string DllPath,
    string Name,
    uint Version,
    uint PluginIndex,
    uint SerializationUid);

public sealed record F4seQuarantinedPluginInfo(
    string DllPath,
    string Name,
    uint SehCode,
    string Reason)
{
    public string SehCodeHex => $"0x{SehCode:X8}";
}

public sealed record F4seDispatchResult(F4seBridgeStatus Status, uint FaultedCount);

public sealed record F4seTaskFlushResult(F4seBridgeStatus Status, uint Executed, uint Faulted);

public sealed record F4seSaveCallbackResult(F4seBridgeStatus Status, uint RecordCount, uint FaultedCount);

public sealed record F4seSerializationCallbackResult(F4seBridgeStatus Status, uint FaultedCount);

/// <summary>
/// Managed lifecycle host around the native x64 <c>f4se_bridge.dll</c>.
/// Always enforces policy and static PE inspection before invoking native <c>LoadLibrary</c>.
/// </summary>
public sealed class F4seBridgeHost : IDisposable
{
    public const uint DefaultF4seVersion = 0x00060170;     // 0.6.23
    public const uint DefaultRuntimeVersion = 0x010A0A30;  // 1.10.163.0
    public const uint OgF4seVersion = 0x00060170;          // 0.6.23
    public const uint OgRuntimeVersion = 0x010A0A30;       // 1.10.163.0
    public const uint NgF4seVersion = 0x00070020;          // 0.7.2
    public const uint NgRuntimeVersion = 0x010A3D80;       // 1.10.984.0
    public const uint DefaultReleaseIndex = 0;

    private readonly F4seBridgeNative? _native;
    private IntPtr _hostHandle;
    private readonly List<F4seLoadedPluginInfo> _loadedPlugins = new();
    private readonly List<F4seQuarantinedPluginInfo> _quarantinedPlugins = new();
    private bool _disposed;

    public bool IsNativeAvailable => _native is not null && _hostHandle != IntPtr.Zero;
    public string? UnavailableReason { get; }
    public string? BridgeLibraryPath => _native?.LoadedPath;
    public uint AbiVersion => _native?.AbiVersion ?? 0;

    public IReadOnlyList<F4seLoadedPluginInfo> LoadedPlugins => _loadedPlugins;
    public IReadOnlyList<F4seQuarantinedPluginInfo> QuarantinedPlugins => _quarantinedPlugins;

    public F4seBridgeHost(
        string? bridgeLibraryPath = null,
        uint f4seVersion = DefaultF4seVersion,
        uint runtimeVersion = DefaultRuntimeVersion,
        uint releaseIndex = DefaultReleaseIndex)
    {
        if (F4seBridgeNative.TryLoad(out var native, out var error, bridgeLibraryPath) && native is not null)
        {
            var handle = native.CreateHost(f4seVersion, runtimeVersion, releaseIndex);
            if (handle != IntPtr.Zero)
            {
                _native = native;
                _hostHandle = handle;
            }
            else
            {
                native.Dispose();
                UnavailableReason = "f4se_bridge_create returned a null host handle.";
            }
        }
        else
        {
            UnavailableReason = error ?? "Native F4SE bridge is unavailable.";
        }
    }

    public F4seBridgeLoadResult TryLoadPlugin(string dllPath, ModCompatibilityCatalog? catalog = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var activeCatalog = catalog ?? ModCompatibilityCatalog.Default;
        var fileName = string.IsNullOrWhiteSpace(dllPath) ? string.Empty : Path.GetFileName(dllPath);

        // 1. Policy gate FIRST — refuse redundant, emulated, or preloader DLLs before touching LoadLibrary.
        var matchedRule = FindBlockingPolicyRule(fileName, activeCatalog);
        if (matchedRule is not null)
        {
            var actionLabel = matchedRule.Action == ModCompatibilityAction.EmulateBuiltIn
                ? "emulated natively"
                : "suppressed as redundant";
            return new F4seBridgeLoadResult(
                Outcome: F4seBridgeLoadOutcome.RefusedByPolicy,
                DllPath: dllPath,
                PluginName: fileName,
                PluginVersion: 0,
                PluginIndex: 0,
                SehCode: 0,
                NativeStatus: F4seBridgeStatus.InvalidArg,
                Reason: $"Refused by policy ({matchedRule.DisplayName}, {actionLabel}): {matchedRule.Reason}");
        }

        // 2. Static PE inspection gate — reject non-x64, preloaders, SKSE, or non-F4SE binaries.
        var inspection = F4seDllInspector.InspectFile(dllPath);
        if (!inspection.IsValidPe)
        {
            return new F4seBridgeLoadResult(
                Outcome: F4seBridgeLoadOutcome.RefusedByPolicy,
                DllPath: dllPath,
                PluginName: fileName,
                PluginVersion: 0,
                PluginIndex: 0,
                SehCode: 0,
                NativeStatus: F4seBridgeStatus.InvalidArg,
                Reason: $"Refused invalid PE binary: {inspection.Error ?? "unreadable header"}",
                Inspection: inspection);
        }

        if (inspection.Machine != PeMachineKind.X64 || !inspection.IsPe32Plus)
        {
            return new F4seBridgeLoadResult(
                Outcome: F4seBridgeLoadOutcome.RefusedByPolicy,
                DllPath: dllPath,
                PluginName: fileName,
                PluginVersion: 0,
                PluginIndex: 0,
                SehCode: 0,
                NativeStatus: F4seBridgeStatus.InvalidArg,
                Reason: $"Refused non-x64 binary ({inspection.FormatSummary()}).",
                Inspection: inspection);
        }

        if (inspection.Kind is F4seDllKind.PreloaderOrInjector or F4seDllKind.WrongGameSkse or F4seDllKind.NonF4seDll)
        {
            return new F4seBridgeLoadResult(
                Outcome: F4seBridgeLoadOutcome.RefusedByPolicy,
                DllPath: dllPath,
                PluginName: fileName,
                PluginVersion: 0,
                PluginIndex: 0,
                SehCode: 0,
                NativeStatus: F4seBridgeStatus.NoEntrypoints,
                Reason: $"Refused by static PE policy: {inspection.FormatSummary()}",
                Inspection: inspection);
        }

        // 3. Ensure native bridge host is available on Windows x64.
        if (!IsNativeAvailable)
        {
            return new F4seBridgeLoadResult(
                Outcome: F4seBridgeLoadOutcome.PlatformNotSupported,
                DllPath: dllPath,
                PluginName: fileName,
                PluginVersion: 0,
                PluginIndex: 0,
                SehCode: 0,
                NativeStatus: F4seBridgeStatus.LoadFailed,
                Reason: UnavailableReason ?? "Native F4SE bridge is not available.",
                Inspection: inspection);
        }

        // 4. Load through native SEH-isolated bridge.
        var fullPath = Path.GetFullPath(dllPath);
        var status = _native!.LoadPlugin(_hostHandle, fullPath, out var pluginName, out var pluginVersion, out var sehCode);
        var resolvedName = string.IsNullOrWhiteSpace(pluginName) ? fileName : pluginName;
        var capturedMessage = _native.GetLastPluginMessage(_hostHandle);

        if (status == F4seBridgeStatus.Ok)
        {
            var count = _native.GetPluginCount(_hostHandle);
            var pluginIndex = count > 0 ? count - 1 : 0;
            var serUid = _native.GetSerializationUid(_hostHandle, pluginIndex);
            _loadedPlugins.Add(new F4seLoadedPluginInfo(fullPath, resolvedName, pluginVersion, pluginIndex, serUid));

            return new F4seBridgeLoadResult(
                Outcome: F4seBridgeLoadOutcome.Loaded,
                DllPath: fullPath,
                PluginName: resolvedName,
                PluginVersion: pluginVersion,
                PluginIndex: pluginIndex,
                SehCode: 0,
                NativeStatus: status,
                Reason: $"Loaded '{resolvedName}' v{pluginVersion}.",
                Inspection: inspection,
                CapturedMessage: capturedMessage);
        }

        if (status == F4seBridgeStatus.SehFault)
        {
            var reason = string.IsNullOrWhiteSpace(capturedMessage)
                ? $"Plugin '{resolvedName}' raised SEH exception 0x{sehCode:X8} and was quarantined."
                : $"Plugin '{resolvedName}' raised SEH exception 0x{sehCode:X8} and was quarantined. Message: {capturedMessage}";
            _quarantinedPlugins.Add(new F4seQuarantinedPluginInfo(fullPath, resolvedName, sehCode, reason));

            return new F4seBridgeLoadResult(
                Outcome: F4seBridgeLoadOutcome.QuarantinedSehFault,
                DllPath: fullPath,
                PluginName: resolvedName,
                PluginVersion: pluginVersion,
                PluginIndex: 0,
                SehCode: sehCode,
                NativeStatus: status,
                Reason: reason,
                Inspection: inspection,
                CapturedMessage: capturedMessage);
        }

        var rejectReason = string.IsNullOrWhiteSpace(capturedMessage)
            ? $"Native bridge rejected '{resolvedName}' with status {status}."
            : $"Native bridge rejected '{resolvedName}' with status {status}. Message: {capturedMessage}";

        return new F4seBridgeLoadResult(
            Outcome: F4seBridgeLoadOutcome.Rejected,
            DllPath: fullPath,
            PluginName: resolvedName,
            PluginVersion: pluginVersion,
            PluginIndex: 0,
            SehCode: sehCode,
            NativeStatus: status,
            Reason: rejectReason,
            Inspection: inspection,
            CapturedMessage: capturedMessage);
    }

    public F4seDispatchResult DispatchMessage(
        F4seLifecycleMessage message,
        ReadOnlySpan<byte> data = default,
        string? sender = null,
        IntPtr dataPointer = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsNativeAvailable)
            return new F4seDispatchResult(F4seBridgeStatus.LoadFailed, 0);

        if (data.IsEmpty)
        {
            var effectiveData = dataPointer != IntPtr.Zero
                ? dataPointer
                : (message == F4seLifecycleMessage.GameDataReady ? new IntPtr(1) : IntPtr.Zero);
            var status = _native!.DispatchMessage(_hostHandle, message, effectiveData, 0, sender, out var faulted);
            return new F4seDispatchResult(status, faulted);
        }

        var buffer = Marshal.AllocHGlobal(data.Length);
        try
        {
            Marshal.Copy(data.ToArray(), 0, buffer, data.Length);
            var status = _native!.DispatchMessage(_hostHandle, message, buffer, (uint)data.Length, sender, out var faulted);
            return new F4seDispatchResult(status, faulted);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public F4seTaskFlushResult FlushTasks()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsNativeAvailable)
            return new F4seTaskFlushResult(F4seBridgeStatus.LoadFailed, 0, 0);

        var status = _native!.FlushTasks(_hostHandle, out var executed, out var faulted);
        return new F4seTaskFlushResult(status, executed, faulted);
    }

    public F4seSaveCallbackResult InvokeSaveCallbacks()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsNativeAvailable)
            return new F4seSaveCallbackResult(F4seBridgeStatus.LoadFailed, 0, 0);

        var status = _native!.InvokeSaveCallbacks(_hostHandle, out var recordCount, out var faultedCount);
        return new F4seSaveCallbackResult(status, recordCount, faultedCount);
    }

    public F4seSerializationCallbackResult InvokeLoadCallbacks()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsNativeAvailable)
            return new F4seSerializationCallbackResult(F4seBridgeStatus.LoadFailed, 0);

        var status = _native!.InvokeLoadCallbacks(_hostHandle, out var faultedCount);
        return new F4seSerializationCallbackResult(status, faultedCount);
    }

    public F4seSerializationCallbackResult InvokeRevertCallbacks()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsNativeAvailable)
            return new F4seSerializationCallbackResult(F4seBridgeStatus.LoadFailed, 0);

        var status = _native!.InvokeRevertCallbacks(_hostHandle, out var faultedCount);
        return new F4seSerializationCallbackResult(status, faultedCount);
    }

    public bool RegisterRelocationThunk(ulong relId, IntPtr thunkPtr)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsNativeAvailable) return false;
        return _native!.RegisterRelocationThunk(_hostHandle, relId, thunkPtr) == F4seBridgeStatus.Ok;
    }

    public IntPtr ResolveRelocationThunk(ulong relId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsNativeAvailable) return IntPtr.Zero;
        return _native!.ResolveRelocationThunk(_hostHandle, relId);
    }

    public uint GetPluginCount()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return IsNativeAvailable ? _native!.GetPluginCount(_hostHandle) : 0;
    }

    public uint GetPapyrusRegistrationCount()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return IsNativeAvailable ? _native!.GetPapyrusRegistrationCount(_hostHandle) : 0;
    }

    public uint GetSerializationUid(uint pluginIndex)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return IsNativeAvailable ? _native!.GetSerializationUid(_hostHandle, pluginIndex) : 0;
    }

    public F4seBridgeStatus SetGameExePath(string exePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsNativeAvailable)
            return F4seBridgeStatus.LoadFailed;
        return _native!.SetGameExePath(_hostHandle, exePath);
    }

    public string GetLastPluginMessage()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return IsNativeAvailable ? _native!.GetLastPluginMessage(_hostHandle) : string.Empty;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_native is not null)
        {
            if (_hostHandle != IntPtr.Zero)
            {
                _native.DestroyHost(_hostHandle);
                _hostHandle = IntPtr.Zero;
            }
            _native.Dispose();
        }
    }

    private static ModCompatibilityRule? FindBlockingPolicyRule(string fileName, ModCompatibilityCatalog catalog)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return null;

        var relPath = $"F4SE/Plugins/{fileName}";
        foreach (var rule in catalog.Rules)
        {
            if (rule.Action is not (ModCompatibilityAction.SuppressRedundant or ModCompatibilityAction.EmulateBuiltIn))
                continue;

            if (rule.DllNames.Any(d => d.Equals(fileName, StringComparison.OrdinalIgnoreCase)))
                return rule;

            if (rule.FileGlobs.Any(g =>
                    ModCompatibilityCatalog.MatchesGlob(relPath, g) ||
                    ModCompatibilityCatalog.MatchesGlob(fileName, g)))
            {
                return rule;
            }
        }

        return null;
    }
}
