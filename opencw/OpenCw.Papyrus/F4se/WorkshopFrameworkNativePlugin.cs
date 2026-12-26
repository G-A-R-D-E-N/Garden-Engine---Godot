using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.F4se;

/// <summary>
/// Runtime bridge backing Garden Engine's native Workshop Framework &amp; PowerGridTools replacements.
/// </summary>
public interface IWorkshopFrameworkBridge
{
    bool RepairPowerGrid(string? workshopKey);
    bool ResetPowerGrid(string? workshopKey);
    string ScanPowerGrid(string? workshopKey);
    bool ForcePowerTransmission(string? workshopKey);
    bool StartWorkshop(string? workshopKey, bool start);
}

/// <summary>
/// Thread-safe static host for wiring Garden Engine's live workshop runtime into
/// emulated <c>PowerGridTools</c>, <c>wsfw_identifier</c>, and <c>ObjectReference.StartWorkshop</c> natives.
/// </summary>
public static class F4seWorkshopFrameworkBridge
{
    private static readonly object Sync = new();
    private static IWorkshopFrameworkBridge? _current;

    public static IWorkshopFrameworkBridge? Current
    {
        get { lock (Sync) return _current; }
        set { lock (Sync) _current = value; }
    }
}

/// <summary>
/// Native F4SE plugin emulation for <c>PowerGridTools</c>, replacing <c>PowerGridTools.dll</c>.
/// </summary>
public sealed class PowerGridToolsNativePlugin : IF4seEmulatedPlugin
{
    public const string ScriptName = "PowerGridTools";

    public string PluginName => "PowerGridTools";

    public int EmulatedVersion => 1;

    public void RegisterPapyrusNatives(RadicleScriptHost host, IEngineServices services) =>
        Bind(host, onlyIfScriptLoaded: false);

    public static int Bind(RadicleScriptHost host, bool onlyIfScriptLoaded = false)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (onlyIfScriptLoaded && !host.HasScript(ScriptName))
            return 0;

        var count = 0;
        if (host.TryRegisterNative(new NativeId(ScriptName, "GetVersion"),
            _ => PapyrusValue.FromInt(1), NativeTargetKind.Static)) count++;

        if (host.TryRegisterNative(new NativeId(ScriptName, "RepairPowerGrid"), args =>
        {
            var workshopKey = HandleArg(args, 0);
            var ok = F4seWorkshopFrameworkBridge.Current?.RepairPowerGrid(workshopKey) ?? true;
            return PapyrusValue.FromBool(ok);
        }, NativeTargetKind.Static)) count++;

        if (host.TryRegisterNative(new NativeId(ScriptName, "ResetPowerGrid"), args =>
        {
            var workshopKey = HandleArg(args, 0);
            var ok = F4seWorkshopFrameworkBridge.Current?.ResetPowerGrid(workshopKey) ?? true;
            return PapyrusValue.FromBool(ok);
        }, NativeTargetKind.Static)) count++;

        if (host.TryRegisterNative(new NativeId(ScriptName, "ScanPowerGrid"), args =>
        {
            var workshopKey = HandleArg(args, 0);
            var report = F4seWorkshopFrameworkBridge.Current?.ScanPowerGrid(workshopKey) ?? "ok";
            return PapyrusValue.FromString(report);
        }, NativeTargetKind.Static)) count++;

        if (host.TryRegisterNative(new NativeId(ScriptName, "ForcePowerTransmission"), args =>
        {
            var workshopKey = HandleArg(args, 0);
            var ok = F4seWorkshopFrameworkBridge.Current?.ForcePowerTransmission(workshopKey) ?? true;
            return PapyrusValue.FromBool(ok);
        }, NativeTargetKind.Static)) count++;

        if (host.TryRegisterNative(new NativeId("ObjectReference", "StartWorkshop"), args =>
        {
            var workshopKey = HandleArg(args, 0);
            var start = args.Count <= 1 || (args[1].Kind == PapyrusValueKind.Bool && args[1].Flag);
            var ok = F4seWorkshopFrameworkBridge.Current?.StartWorkshop(workshopKey, start) ?? false;
            return PapyrusValue.FromBool(ok);
        }, NativeTargetKind.EngineObject)) count++;

        return count;
    }

    private static string? HandleArg(IReadOnlyList<PapyrusValue> args, int index)
    {
        if (index < 0 || index >= args.Count) return null;
        var val = args[index];
        return val.Kind == PapyrusValueKind.String ? val.Text
            : val.Kind == PapyrusValueKind.Object ? val.Reference?.ToString()
            : null;
    }
}

/// <summary>
/// Native F4SE plugin emulation for <c>wsfw_identifier</c>, replacing <c>wsfw_identifier.dll</c>
/// so mods that detect Workshop Framework's F4SE helper succeed natively.
/// </summary>
public sealed class WsfwIdentifierNativePlugin : IF4seEmulatedPlugin
{
    public const string ScriptName = "wsfw_identifier";

    public string PluginName => "wsfw_identifier";

    public int EmulatedVersion => 1;

    public void RegisterPapyrusNatives(RadicleScriptHost host, IEngineServices services) =>
        Bind(host, onlyIfScriptLoaded: false);

    public static int Bind(RadicleScriptHost host, bool onlyIfScriptLoaded = false)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (onlyIfScriptLoaded && !host.HasScript(ScriptName))
            return 0;

        var count = 0;
        if (host.TryRegisterNative(new NativeId(ScriptName, "GetVersion"),
            _ => PapyrusValue.FromInt(1), NativeTargetKind.Static)) count++;

        if (host.TryRegisterNative(new NativeId(ScriptName, "IsInstalled"),
            _ => PapyrusValue.FromBool(true), NativeTargetKind.Static)) count++;

        return count;
    }
}
