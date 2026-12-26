using System;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Furniture;
using OpenCommonwealth.Services.Ui.Records;
using IdleMarkerFlags = Radicle.Interop.IdleMarkerFlags;
using IdleMarkerRecord = Radicle.Interop.IdleMarkerRecord;

namespace OpenCommonwealth;

internal readonly record struct MarkerArrival(string? Idle, string? Reason)
{
    internal bool Played => Idle is not null;
}

internal interface IMarkerStage
{
    (IdleMarkerRecord? Marker, Action Face) ReadMarker();
    bool PlayIdle(string idleKey);
    bool IdlePlaying { get; }
    void StopIdle();
    bool Pose(NpcLocoState pose);
    string? AnchorKey => null;
    bool CanPlayIdle(string idleKey) => true;
    bool IsInCombat => false;
    bool IsChild => false;
}

internal sealed class PackageIdleMarker
{
    private readonly IdleMarkerSchedule _schedule = new();
    private IdleMarkerRecord? _marker;
    private string? _heldMarkerKey;
    private string? _heldActor;

    internal bool Started => _schedule.Started;

    internal bool Holding => _heldMarkerKey is not null;

    internal float DwellSeconds => _marker?.IdleTimer is { } timer && float.IsFinite(timer) ? timer : 0f;

    internal string? Settle(IMarkerStage stage, PackageSeatOutcome seat, PackageProcedureKind kind, NpcLocoState pose, string actor, string package)
    {
        if (seat != PackageSeatOutcome.NoFurniture) return null;
        if (kind != PackageProcedureKind.UseIdleMarker)
            return stage.Pose(pose) ? null : IdleMarkerSchedule.FormatMissingAnchorNote(actor, package, pose.ToString());
        if (stage.AnchorKey is { } anchorKey && !FurnitureReservationTable.Shared.IsFree(anchorKey, 0, actor))
            return NoIdleNote(actor, package, "the idle marker is already reserved", pose, stage.Pose(pose));
        var (marker, face) = stage.ReadMarker();
        if (marker is not null)
        {
            var flags = marker.FlagSet;
            if (stage.IsInCombat && (flags & IdleMarkerFlags.Unknown3) == 0)
                return NoIdleNote(actor, package, "the idle marker cannot be used in combat", pose, stage.Pose(pose));
            if (stage.IsChild && (flags & IdleMarkerFlags.Unknown5) == 0)
                return NoIdleNote(actor, package, "the idle marker cannot be used by children", pose, stage.Pose(pose));
        }
        var arrival = Begin(marker, Random.Shared.Next, idleKey => stage.CanPlayIdle(idleKey) && stage.PlayIdle(idleKey));
        if (!arrival.Played) return NoIdleNote(actor, package, arrival.Reason!, pose, stage.Pose(pose));
        ReserveHeld(stage.AnchorKey, actor, marker);
        face();
        return PlayedNote(actor, package, arrival.Idle!);
    }

    internal string? Tick(IMarkerStage stage, float delta, string actor, string package)
    {
        if (!Started || !Due(delta, stage.IdlePlaying)) return null;
        var replay = Next(Random.Shared.Next, stage.PlayIdle);
        return replay.Played ? null : NoIdleNote(actor, package, replay.Reason!, NpcLocoState.Use, stage.Pose(NpcLocoState.Use));
    }

    internal void Stop(IMarkerStage stage)
    {
        ReleaseHeld();
        if (!Started) return;
        Reset();
        stage.StopIdle();
    }

    internal void ReleaseForActor(string actor)
    {
        ReleaseHeld(actor);
    }

    private void ReserveHeld(string? anchorKey, string actor, IdleMarkerRecord? marker)
    {
        if (anchorKey is null || marker is null)
            return;
        ReleaseHeld(actor);
        var info = IdleMarkerRecordInfo.From(marker);
        if (info is null || !FurnitureReservationTable.Shared.ReserveIdleMarker(info, anchorKey, actor))
            return;
        _heldMarkerKey = anchorKey;
        _heldActor = actor;
    }

    private void ReleaseHeld(string? actor = null)
    {
        if (_heldMarkerKey is not { } marker)
        {
            _heldActor = null;
            return;
        }
        var holder = actor ?? _heldActor;
        if (holder is null)
            FurnitureReservationTable.Shared.Release(marker, 0);
        else
            FurnitureReservationTable.Shared.Release(marker, 0, holder);
        _heldMarkerKey = null;
        _heldActor = null;
    }

    internal MarkerArrival Begin(IdleMarkerRecord? marker, Func<int, int> pick, Func<string, bool> play)
    {
        ReleaseHeld();
        _marker = marker;
        var flags = marker?.FlagSet ?? IdleMarkerFlags.None;
        _schedule.Configure(
            hasMarker: marker is not null,
            idleCount: marker?.Idles.Count ?? 0,
            runInSequence: (flags & IdleMarkerFlags.RunInSequence) != 0,
            doOnce: (flags & IdleMarkerFlags.DoOnce) != 0,
            idleTimer: marker?.IdleTimer);
        return Next(pick, play);
    }

    internal MarkerArrival Next(Func<int, int> pick, Func<string, bool> play)
    {
        var attempt = _schedule.SelectNext(pick, i => RecordKey.Format(_marker!.Idles[i]), play);
        return new(attempt.Idle, attempt.Reason);
    }

    internal bool Due(float delta, bool playing) => _schedule.IsReplayDue(delta, playing);

    internal void Reset()
    {
        _marker = null;
        _schedule.Reset();
    }

    internal static string PlayedNote(string actor, string package, string idle) =>
        IdleMarkerSchedule.FormatPlayedNote(actor, package, idle);

    internal static string NoIdleNote(string actor, string package, string reason, NpcLocoState pose, bool posed) =>
        IdleMarkerSchedule.FormatNoIdleNote(actor, package, reason, pose.ToString(), posed);
}
