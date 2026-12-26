using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace OpenCommonwealth.Core.Diagnostics;

public static class GardenDiagnostics
{
    public const string EnvMasterDebug = "GARDEN_DEBUG";
    public const string EnvDiagnostics = "GARDEN_DIAGNOSTICS";
    public const string EnvEnabled = "GARDEN_DIAG";
    public const string EnvCategories = "GARDEN_DIAG_CATEGORIES";
    public const string EnvHitchThresholdMs = "GARDEN_DIAG_HITCH_MS";

    private static long _sequence;
    private static volatile bool _masterDebug = true;
    private static volatile bool _enabled = true;
    private static volatile int _enabledCategories = (int)DiagnosticCategory.All;
    private static volatile bool _logToGardenLog = true;

    public static DiagnosticsRingBuffer Buffer { get; private set; } = new();

    public static FrameHitchDetector FrameHitch { get; private set; } = new();

    public static StuckActorWatchdog StuckActors { get; private set; } = new();

    public static DuplicateSpawnDetector Spawns { get; private set; } = new();

    public static event Action<DiagnosticEvent>? EventRecorded;

    public delegate bool PrivateMemoryBytesReader(out long bytes);

    public static PrivateMemoryBytesReader? WindowsPrivateMemoryReader { get; set; }

    public static bool MasterDebugEnabled => _masterDebug;

    public static bool Enabled => _masterDebug && _enabled;

    public static DiagnosticCategory EnabledCategories => (DiagnosticCategory)_enabledCategories;

    public static bool LogToGardenLog
    {
        get => _logToGardenLog;
        set => _logToGardenLog = value;
    }

    public static void SetMasterDebug(bool enabled)
    {
        _masterDebug = enabled;
        _enabled = enabled;
    }

    public static void SetEnabled(bool enabled) => _enabled = enabled;

    public static void SetCategories(DiagnosticCategory categories) =>
        _enabledCategories = (int)(categories & DiagnosticCategory.All);

    public static void EnableCategory(DiagnosticCategory category)
    {
        int current;
        int updated;
        do
        {
            current = _enabledCategories;
            updated = current | (int)(category & DiagnosticCategory.All);
        }
        while (Interlocked.CompareExchange(ref _enabledCategories, updated, current) != current);
    }

    public static void DisableCategory(DiagnosticCategory category)
    {
        int current;
        int updated;
        do
        {
            current = _enabledCategories;
            updated = current & ~(int)(category & DiagnosticCategory.All);
        }
        while (Interlocked.CompareExchange(ref _enabledCategories, updated, current) != current);
    }

    public static bool IsEnabled(DiagnosticCategory category) =>
        _masterDebug && _enabled && category != DiagnosticCategory.None && ((DiagnosticCategory)_enabledCategories & category) != 0;

    public static bool HasMasterDebugEnvOverride(Func<string, string?>? envReader = null)
    {
        envReader ??= Environment.GetEnvironmentVariable;
        string? rawMaster = envReader(EnvMasterDebug);
        return !string.IsNullOrWhiteSpace(rawMaster) && TryParseBool(rawMaster, out _);
    }

    public static void ConfigureFromEnvironment(Func<string, string?>? envReader = null)
    {
        envReader ??= Environment.GetEnvironmentVariable;

        string? rawMaster = envReader(EnvMasterDebug);
        if (!string.IsNullOrWhiteSpace(rawMaster) && TryParseBool(rawMaster, out bool parsedMaster))
        {
            SetMasterDebug(parsedMaster);
        }
        else
        {
            string? rawDiag = envReader(EnvDiagnostics);
            if (!string.IsNullOrWhiteSpace(rawDiag) && TryParseBool(rawDiag, out bool parsedDiag))
            {
                _enabled = parsedDiag;
            }
            else
            {
                string? rawEnabled = envReader(EnvEnabled);
                if (!string.IsNullOrWhiteSpace(rawEnabled) && TryParseBool(rawEnabled, out bool parsedEnabled))
                    _enabled = parsedEnabled;
            }
        }

        string? rawCategories = envReader(EnvCategories);
        if (!string.IsNullOrWhiteSpace(rawCategories)
            && DiagnosticCategoryNames.TryParse(rawCategories, out DiagnosticCategory parsedCategories))
        {
            SetCategories(parsedCategories);
        }

        string? rawHitchMs = envReader(EnvHitchThresholdMs);
        if (!string.IsNullOrWhiteSpace(rawHitchMs)
            && double.TryParse(rawHitchMs, NumberStyles.Float, CultureInfo.InvariantCulture, out double hitchMs)
            && hitchMs > 0.0
            && !double.IsInfinity(hitchMs))
        {
            FrameHitch.ThresholdMs = hitchMs;
        }
    }

    public static void Reset(int bufferCapacity = DiagnosticsRingBuffer.DefaultCapacity)
    {
        Interlocked.Exchange(ref _sequence, 0);
        _masterDebug = true;
        _enabled = true;
        _enabledCategories = (int)DiagnosticCategory.All;
        _logToGardenLog = true;
        Buffer = new DiagnosticsRingBuffer(bufferCapacity);
        FrameHitch = new FrameHitchDetector();
        StuckActors = new StuckActorWatchdog();
        Spawns = new DuplicateSpawnDetector();
    }

    public static DiagnosticEvent? Record(
        DiagnosticCategory category,
        DiagnosticSeverity severity,
        string code,
        string message,
        params DiagnosticField[] fields)
    {
        if (!IsEnabled(category))
            return null;

        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentNullException.ThrowIfNull(message);

        IReadOnlyList<DiagnosticField> capturedFields = fields is { Length: > 0 }
            ? fields
            : Array.Empty<DiagnosticField>();

        var entry = new DiagnosticEvent(
            Interlocked.Increment(ref _sequence),
            DateTimeOffset.UtcNow,
            category,
            severity,
            code,
            message,
            capturedFields);

        Buffer.Add(entry);

        if (_logToGardenLog)
            EmitToGardenLog(entry);

        EventRecorded?.Invoke(entry);
        return entry;
    }

    public static IReadOnlyList<string> DumpRecent(DiagnosticCategory filter = DiagnosticCategory.All, int maxCount = 50)
    {
        var events = Buffer.Snapshot(filter, maxCount);
        if (events.Count == 0)
            return Array.Empty<string>();

        var lines = new string[events.Count];
        for (int i = 0; i < events.Count; i++)
            lines[i] = DiagnosticFormatter.Format(events[i]);
        return lines;
    }

    public static FrameHitchReport? CheckFrameHitch(
        double deltaMs,
        string? sceneName,
        int activeNodeCount,
        string? activeNodeName = null,
        Func<IEnumerable<DiagnosticField>>? breakdown = null)
    {
        if (!IsEnabled(DiagnosticCategory.FrameHitch))
            return null;

        var report = FrameHitch.CheckFrame(deltaMs, sceneName, activeNodeCount, activeNodeName);
        if (report is not null)
            ReportFrameHitch(report, breakdown?.Invoke());
        return report;
    }

    public static void ReportFrameHitch(FrameHitchReport report, IEnumerable<DiagnosticField>? breakdown = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        var fields = new List<DiagnosticField>(16)
        {
            new("deltaMs", DiagnosticFormatter.FormatDouble(report.DeltaMs)),
            new("thresholdMs", DiagnosticFormatter.FormatDouble(report.ThresholdMs)),
            new("scene", report.SceneName),
            new("nodes", DiagnosticFormatter.FormatInt(report.ActiveNodeCount)),
            new("hitchCount", DiagnosticFormatter.FormatInt(report.HitchCount)),
        };
        if (report.ActiveNodeName is not null)
            fields.Add(new("activeNode", report.ActiveNodeName));
        if (breakdown is not null)
            fields.AddRange(breakdown);

        Record(
            DiagnosticCategory.FrameHitch,
            DiagnosticSeverity.Warn,
            "FrameStall",
            $"Main-thread frame stall {DiagnosticFormatter.FormatDouble(report.DeltaMs)}ms in {report.SceneName}",
            [.. fields]);
    }

    public static void ReportPackageTransition(
        string actorId,
        string? fromPackage,
        string toPackage,
        string? procedure = null,
        string? reason = null)
    {
        if (string.IsNullOrWhiteSpace(actorId)) actorId = "?";
        if (string.IsNullOrWhiteSpace(toPackage)) toPackage = "?";

        var fields = new List<DiagnosticField>(5)
        {
            new("actor", actorId),
            new("from", string.IsNullOrWhiteSpace(fromPackage) ? "none" : fromPackage),
            new("to", toPackage),
        };
        if (!string.IsNullOrWhiteSpace(procedure))
            fields.Add(new("procedure", procedure));
        if (!string.IsNullOrWhiteSpace(reason))
            fields.Add(new("reason", reason));

        Record(
            DiagnosticCategory.AiNav,
            DiagnosticSeverity.Info,
            "PackageTransition",
            $"{actorId} package {(string.IsNullOrWhiteSpace(fromPackage) ? "none" : fromPackage)} -> {toPackage}",
            [.. fields]);
    }

    public static void ReportUnsupportedProcedure(
        string actorId,
        string packageId,
        string procedureName,
        string? detail = null)
    {
        if (string.IsNullOrWhiteSpace(actorId)) actorId = "?";
        if (string.IsNullOrWhiteSpace(packageId)) packageId = "?";
        if (string.IsNullOrWhiteSpace(procedureName)) procedureName = "?";

        var fields = new List<DiagnosticField>(4)
        {
            new("actor", actorId),
            new("package", packageId),
            new("procedure", procedureName),
        };
        if (!string.IsNullOrWhiteSpace(detail))
            fields.Add(new("detail", detail));

        Record(
            DiagnosticCategory.AiNav,
            DiagnosticSeverity.Warn,
            "UnsupportedProcedure",
            $"{actorId} hit unsupported procedure {procedureName} in {packageId}",
            [.. fields]);
    }

    public static void ReportPathQueryFailure(
        string actorId,
        string reason,
        double distanceMeters = -1.0,
        string? targetLabel = null)
    {
        if (string.IsNullOrWhiteSpace(actorId)) actorId = "?";
        if (string.IsNullOrWhiteSpace(reason)) reason = "?";

        var fields = new List<DiagnosticField>(4)
        {
            new("actor", actorId),
            new("reason", reason),
        };
        if (distanceMeters >= 0.0)
            fields.Add(new("distanceM", DiagnosticFormatter.FormatDouble(distanceMeters)));
        if (!string.IsNullOrWhiteSpace(targetLabel))
            fields.Add(new("target", targetLabel));

        Record(
            DiagnosticCategory.AiNav,
            DiagnosticSeverity.Warn,
            "PathQueryFailed",
            $"{actorId} nav path query failed: {reason}",
            [.. fields]);
    }

    public static void ReportDoorBlock(string actorId, string doorId, string reason)
    {
        if (string.IsNullOrWhiteSpace(actorId)) actorId = "?";
        if (string.IsNullOrWhiteSpace(doorId)) doorId = "?";
        if (string.IsNullOrWhiteSpace(reason)) reason = "?";

        Record(
            DiagnosticCategory.AiNav,
            DiagnosticSeverity.Warn,
            "DoorBlocked",
            $"{actorId} blocked by door {doorId}: {reason}",
            new DiagnosticField("actor", actorId),
            new DiagnosticField("door", doorId),
            new DiagnosticField("reason", reason));
    }

    public static StuckActorReport? UpdateActorMovement(
        string actorId,
        DiagVector3 position,
        DiagVector3? targetPosition,
        double elapsedSeconds,
        string? state = null,
        bool blockedByDoor = false)
    {
        if (!IsEnabled(DiagnosticCategory.AiNav))
            return null;

        var report = StuckActors.UpdateActor(actorId, position, targetPosition, elapsedSeconds, state, blockedByDoor);
        if (report is not null)
            ReportStuckActor(report);
        return report;
    }

    public static void ReportStuckActor(StuckActorReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var fields = new List<DiagnosticField>(6)
        {
            new("actor", report.ActorId),
            new("targetDistM", DiagnosticFormatter.FormatDouble(report.DistanceToTargetMeters)),
            new("movedM", DiagnosticFormatter.FormatDouble(report.DisplacementMeters, "F3")),
            new("stuckS", DiagnosticFormatter.FormatDouble(report.StuckSeconds)),
            new("doorBlocked", report.BlockedByDoor ? "true" : "false"),
        };
        if (report.State is not null)
            fields.Add(new("state", report.State));

        Record(
            DiagnosticCategory.AiNav,
            DiagnosticSeverity.Warn,
            "ActorStuck",
            $"{report.ActorId} moved {DiagnosticFormatter.FormatDouble(report.DisplacementMeters, "F3")}m over {DiagnosticFormatter.FormatDouble(report.StuckSeconds)}s with target {DiagnosticFormatter.FormatDouble(report.DistanceToTargetMeters)}m away",
            [.. fields]);
    }

    public static void ReportAnimEventDispatch(string actorId, string eventName, bool handled, string? source = null)
    {
        if (string.IsNullOrWhiteSpace(actorId)) actorId = "?";
        if (string.IsNullOrWhiteSpace(eventName)) eventName = "?";

        var fields = new List<DiagnosticField>(4)
        {
            new("actor", actorId),
            new("event", eventName),
            new("handled", handled ? "true" : "false"),
        };
        if (!string.IsNullOrWhiteSpace(source))
            fields.Add(new("source", source));

        Record(
            DiagnosticCategory.Anim,
            handled ? DiagnosticSeverity.Info : DiagnosticSeverity.Warn,
            handled ? "AnimEventDispatched" : "AnimEventUnhandled",
            $"{actorId} anim event '{eventName}' {(handled ? "handled" : "unhandled")}",
            [.. fields]);
    }

    public static void ReportAnimEventMissing(string actorId, string eventName, string? context = null)
    {
        if (string.IsNullOrWhiteSpace(actorId)) actorId = "?";
        if (string.IsNullOrWhiteSpace(eventName)) eventName = "?";

        var fields = new List<DiagnosticField>(3)
        {
            new("actor", actorId),
            new("event", eventName),
        };
        if (!string.IsNullOrWhiteSpace(context))
            fields.Add(new("context", context));

        Record(
            DiagnosticCategory.Anim,
            DiagnosticSeverity.Warn,
            "AnimEventMissing",
            $"{actorId} missing/unmapped anim event '{eventName}'",
            [.. fields]);
    }

    public static void ReportAnimNoOp(string actorId, string actionKind, string targetName, string reason)
    {
        if (string.IsNullOrWhiteSpace(actorId)) actorId = "?";
        if (string.IsNullOrWhiteSpace(actionKind)) actionKind = "?";
        if (string.IsNullOrWhiteSpace(targetName)) targetName = "?";
        if (string.IsNullOrWhiteSpace(reason)) reason = "?";

        Record(
            DiagnosticCategory.Anim,
            DiagnosticSeverity.Warn,
            "AnimNoOp",
            $"{actorId} {actionKind}('{targetName}') no-op: {reason}",
            new DiagnosticField("actor", actorId),
            new DiagnosticField("action", actionKind),
            new DiagnosticField("target", targetName),
            new DiagnosticField("reason", reason));
    }

    public static void ReportInteractHit(
        string targetName,
        string? formKey,
        string? recordType,
        double distanceMeters,
        bool accepted,
        InteractRejectReason rejectReason = InteractRejectReason.None,
        string? detail = null)
    {
        if (string.IsNullOrWhiteSpace(targetName)) targetName = "?";

        if (!accepted)
        {
            ReportInteractRejected(
                targetName,
                formKey,
                recordType,
                rejectReason == InteractRejectReason.None ? InteractRejectReason.Other : rejectReason,
                distanceMeters,
                detail);
            return;
        }

        var fields = new List<DiagnosticField>(5)
        {
            new("target", targetName),
            new("formKey", string.IsNullOrWhiteSpace(formKey) ? "none" : formKey),
            new("type", string.IsNullOrWhiteSpace(recordType) ? "unknown" : recordType),
            new("distanceM", DiagnosticFormatter.FormatDouble(distanceMeters)),
        };
        if (!string.IsNullOrWhiteSpace(detail))
            fields.Add(new("detail", detail));

        Record(
            DiagnosticCategory.Interact,
            DiagnosticSeverity.Info,
            "InteractHit",
            $"Raycast hit interactable {targetName}",
            [.. fields]);
    }

    public static void ReportInteractRejected(
        string targetName,
        string? formKey,
        string? recordType,
        InteractRejectReason reason,
        double distanceMeters = -1.0,
        string? detail = null)
    {
        if (string.IsNullOrWhiteSpace(targetName)) targetName = "?";

        var fields = new List<DiagnosticField>(6)
        {
            new("target", targetName),
            new("formKey", string.IsNullOrWhiteSpace(formKey) ? "none" : formKey),
            new("type", string.IsNullOrWhiteSpace(recordType) ? "unknown" : recordType),
            new("reason", reason.ToString()),
        };
        if (distanceMeters >= 0.0)
            fields.Add(new("distanceM", DiagnosticFormatter.FormatDouble(distanceMeters)));
        if (!string.IsNullOrWhiteSpace(detail))
            fields.Add(new("detail", detail));

        Record(
            DiagnosticCategory.Interact,
            DiagnosticSeverity.Warn,
            "InteractRejected",
            $"Interaction rejected for {targetName}: {reason}",
            [.. fields]);
    }

    public static void ReportSpeakerResolutionFailure(string sourceName, string? formKey, string reason)
    {
        if (string.IsNullOrWhiteSpace(sourceName)) sourceName = "?";
        if (string.IsNullOrWhiteSpace(reason)) reason = "?";

        Record(
            DiagnosticCategory.Media,
            DiagnosticSeverity.Warn,
            "SpeakerUnresolved",
            $"Media speaker resolution failed for {sourceName}: {reason}",
            new DiagnosticField("source", sourceName),
            new DiagnosticField("formKey", string.IsNullOrWhiteSpace(formKey) ? "none" : formKey),
            new DiagnosticField("reason", reason));
    }

    public static void ReportUntunedStationWarning(
        string receiverName,
        string? stationId,
        double frequencyMhz = -1.0,
        string? detail = null)
    {
        if (string.IsNullOrWhiteSpace(receiverName)) receiverName = "?";

        var fields = new List<DiagnosticField>(4)
        {
            new("receiver", receiverName),
            new("station", string.IsNullOrWhiteSpace(stationId) ? "none" : stationId),
        };
        if (frequencyMhz >= 0.0)
            fields.Add(new("freqMhz", DiagnosticFormatter.FormatDouble(frequencyMhz, "F1")));
        if (!string.IsNullOrWhiteSpace(detail))
            fields.Add(new("detail", detail));

        Record(
            DiagnosticCategory.Media,
            DiagnosticSeverity.Warn,
            "StationUntuned",
            $"Receiver {receiverName} station {(string.IsNullOrWhiteSpace(stationId) ? "none" : stationId)} is not tuned",
            [.. fields]);
    }

    public static void ReportMediaEvent(
        string sourceName,
        string code,
        string message,
        DiagnosticSeverity severity = DiagnosticSeverity.Info,
        string? formKey = null)
    {
        if (string.IsNullOrWhiteSpace(sourceName)) sourceName = "?";
        if (string.IsNullOrWhiteSpace(code)) code = "?";
        ArgumentNullException.ThrowIfNull(message);

        Record(
            DiagnosticCategory.Media,
            severity,
            code,
            message,
            new DiagnosticField("source", sourceName),
            new DiagnosticField("formKey", string.IsNullOrWhiteSpace(formKey) ? "none" : formKey));
    }

    public static IReadOnlyList<DuplicateSpawnReport> TrackPuppetSpawn(
        string instanceId,
        string? refFormKey,
        string? baseActorFormKey,
        string displayName,
        bool isUniqueActor = false)
    {
        var duplicates = Spawns.RegisterSpawn(instanceId, refFormKey, baseActorFormKey, displayName, isUniqueActor);
        if (IsEnabled(DiagnosticCategory.Spawn))
        {
            for (int i = 0; i < duplicates.Count; i++)
                ReportDuplicateSpawn(duplicates[i]);
        }

        return duplicates;
    }

    public static bool UntrackPuppetSpawn(string instanceId) => Spawns.UnregisterSpawn(instanceId);

    public static void ReportDuplicateSpawn(DuplicateSpawnReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        Record(
            DiagnosticCategory.Spawn,
            DiagnosticSeverity.Error,
            "DuplicateSpawn",
            $"Duplicate {report.Kind} '{report.Key}' for {report.DisplayName} (active={report.ActiveCountForKey})",
            new DiagnosticField("kind", report.Kind.ToString()),
            new DiagnosticField("key", report.Key),
            new DiagnosticField("newInstance", report.NewInstanceId),
            new DiagnosticField("existing", string.Join(',', report.ExistingInstanceIds)),
            new DiagnosticField("name", report.DisplayName),
            new DiagnosticField("activeCount", DiagnosticFormatter.FormatInt(report.ActiveCountForKey)));
    }

    private static void EmitToGardenLog(DiagnosticEvent entry)
    {
        string formatted = DiagnosticFormatter.Format(entry);
        switch (entry.Severity)
        {
            case DiagnosticSeverity.Error:
                GardenLog.Error(formatted);
                break;
            case DiagnosticSeverity.Warn:
                GardenLog.Warn(formatted);
                break;
            default:
                GardenLog.Info(formatted);
                break;
        }
    }

    private static bool TryParseBool(string raw, out bool value)
    {
        string trimmed = raw.Trim();
        if (trimmed.Equals("1", StringComparison.Ordinal)
            || trimmed.Equals("true", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("on", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("yes", StringComparison.OrdinalIgnoreCase))
        {
            value = true;
            return true;
        }

        if (trimmed.Equals("0", StringComparison.Ordinal)
            || trimmed.Equals("false", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("off", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("no", StringComparison.OrdinalIgnoreCase))
        {
            value = false;
            return true;
        }

        value = false;
        return false;
    }
}
