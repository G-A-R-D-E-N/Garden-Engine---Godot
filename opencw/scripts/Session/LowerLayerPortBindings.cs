using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth;

internal static class LowerLayerPortBindings
{
    [ModuleInitializer]
    internal static void BindLowerLayerPorts()
    {
        CombatSounds.SurfaceAlong = CellAudio.ImpactSurfaceAt;
        NifAnimationClipSource.ActorNodeOf = static refKey => ActorRegistry.Find(refKey)?.Node;
        MovingPartRig.NpcNodes = static () => ActorRegistry.Npcs().Select(actor => actor.Node);
        DoorOpenAccess.DoorOpenChangedPort = static (node, open) => ScriptRuntimeAccess.Of(node)?.OpenStateChanged(node, open, null);
        PowerNodeClassifier.GameScripts = PlayScriptObjects.Instance;
        WorkshopPowerGrid.Current.WireMaxLength = static () => RadicleFormLookup.GameSettingFloat(WorkshopPowerGrid.WireMaxLengthSetting);
    }

    internal static void BindLockEvents()
    {
        ContainerLedger.Current.LockStateChanged -= SendLockStateChanged;
        ContainerLedger.Current.LockStateChanged += SendLockStateChanged;
    }

    private static void SendLockStateChanged(string refKey)
    {
        if (ReferenceEnable.Find(refKey) is not { } node)
        {
            GD.Print($"[Papyrus] OnLockStateChanged {refKey} not sent: reference not loaded");
            return;
        }
        if (ScriptRuntimeAccess.Of(node) is not { Session: { } session } runtime
            || ScriptRuntimeAccess.OwnerOf?.Invoke(node, out var owner) != true)
        {
            GD.PushWarning($"[Papyrus] OnLockStateChanged {refKey} not sent: no Papyrus session or no reference identity");
            return;
        }
        Callable.From(() =>
        {
            if (ReferenceEquals(runtime.Session, session)) session.SendToReferenceAndAliases("OnLockStateChanged", owner, []);
        }).CallDeferred();
    }
}

internal sealed class PlayScriptObjects : IScriptObjectSource
{
    public static PlayScriptObjects Instance { get; } = new();

    private const int EarlyCallerWaitMs = 10000;

    private static readonly ConcurrentDictionary<(int Session, string Key), Lazy<Task<IReadOnlyList<ScriptObjectHit>?>>> Scans = new();

    private static readonly string[] PowerProperties = [PowerNodeClassifier.PowerGeneratedProperty, PowerNodeClassifier.PowerRequiredProperty, PowerNodeClassifier.PowerRadiationProperty];

    public static void WarmOnRecordsAccepted()
    {
        foreach (var property in PowerProperties) _ = Start("QUST", property).Scan.Value;
    }

    public static bool WarmSettled => PowerProperties.All(property => Start("QUST", property).Scan.Value.IsCompleted);

    public static bool Scanned => PowerProperties.All(property =>
        Start("QUST", property).Scan is { IsValueCreated: true } scan && scan.Value is { IsCompletedSuccessfully: true } task && task.Result is not null);

    public IReadOnlyList<ScriptObjectHit> ScriptObjects(string signature, string property)
    {
        var (key, scan) = Start(signature, property);
        if (!scan.Value.IsCompleted && !WaitedFor(scan.Value, signature, property)) return ScanHere(key, signature, property);
        if (scan.Value.IsCompletedSuccessfully && scan.Value.Result is { } hits) return hits;
        if (scan.Value.Exception is { } fault)
            GD.PushWarning($"[Records] {signature} {property} scan failed, scanning again on the calling thread: {fault.GetBaseException().Message}");
        Scans.TryRemove(new KeyValuePair<(int Session, string Key), Lazy<Task<IReadOnlyList<ScriptObjectHit>?>>>(key, scan));
        return ScanHere(key, signature, property);
    }

    private static IReadOnlyList<ScriptObjectHit> ScanHere((int Session, string Key) key, string signature, string property)
    {
        if (Scan(signature, property) is not { } hits)
        {
            Scans.TryRemove(key, out _);
            return [];
        }
        Scans[key] = new Lazy<Task<IReadOnlyList<ScriptObjectHit>?>>(Task.FromResult<IReadOnlyList<ScriptObjectHit>?>(hits));
        return hits;
    }

    private static ((int Session, string Key) Key, Lazy<Task<IReadOnlyList<ScriptObjectHit>?>> Scan) Start(string signature, string property)
    {
        var key = (PlayRecordAccess.RecordSessionId, signature + "|" + property);
        return (key, Scans.GetOrAdd(key, _ => new Lazy<Task<IReadOnlyList<ScriptObjectHit>?>>(() => Task.Run(() => Scan(signature, property)))));
    }

    private static bool WaitedFor(Task<IReadOnlyList<ScriptObjectHit>?> scan, string signature, string property)
    {
        var clock = Stopwatch.StartNew();
        var done = ((IAsyncResult)scan).AsyncWaitHandle.WaitOne(EarlyCallerWaitMs);
        if (done) GD.Print($"[Records] {signature} {property} was asked for before its scan finished; waited {clock.ElapsedMilliseconds} ms");
        else GD.PushWarning($"[Records] {signature} {property} scan still running after {EarlyCallerWaitMs} ms; scanning on the calling thread instead");
        return done;
    }

    private static IReadOnlyList<ScriptObjectHit>? Scan(string signature, string property)
    {
        var clock = Stopwatch.StartNew();
        if (!PlayRecordAccess.TryReadRecords(records => ObjectsOf(records, signature, property), out var found,
                ex => GD.PushWarning($"PlayScriptObjects {signature} {property} read failed, retried on the next lookup: {ex.Message}")) || found.Hits is null) return null;
        GD.Print($"[Records] {signature} scripts with {property}: {found.Hits.Count} hit(s), value(s) {string.Join(", ", found.Hits.Select(hit => hit.Value).Distinct(StringComparer.OrdinalIgnoreCase))} in {clock.ElapsedMilliseconds} ms on {(System.Threading.Thread.CurrentThread.IsThreadPoolThread ? "a background pool thread" : "the calling thread")}");
        var values = found.EngineHits.Select(hit => hit.Value).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if (values > 1)
            GD.PushWarning($"[Records] {signature} scripts name {property} with {values} different engine values ({string.Join("; ", found.EngineHits.Select(hit => $"{hit.Record} in plugin {hit.RecordPluginOrder} = {hit.Value}"))}); the one from the earliest plugin is taken.");
        var ignored = found.Hits.Except(found.EngineHits).ToList();
        if (ignored.Count > 0)
            GD.PushWarning($"[Records] {signature} scripts name {property} with {ignored.Count} value(s) that are not engine actor values; ignored: {string.Join("; ", ignored.Select(hit => $"{hit.Record} = {hit.Value}"))}");
        return found.Hits;
    }

    private static (List<ScriptObjectHit> Hits, List<ScriptObjectHit> EngineHits) ObjectsOf(RecordSource records, string signature, string property)
    {
        var (hits, skipped) = records.ScriptObjectHits(signature, property);
        if (skipped.Count > 0)
            GD.PushWarning($"[Records] {signature} {property} scan skipped {skipped.Count} record(s) whose scripts could not be read; first: {skipped[0]}");
        var reader = new RadicleRecordReader(records);
        return (hits, hits.Where(hit => PowerNodeClassifier.IsEngineActorValue(reader, hit)).ToList());
    }
}
