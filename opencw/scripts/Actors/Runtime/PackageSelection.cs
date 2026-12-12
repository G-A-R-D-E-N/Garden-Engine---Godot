using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Ui.Workshop;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal sealed class PackageSelection
{
    private readonly PackageRefreshState _refresh = new();
    private PackagePhase _tracedPhase = PackagePhase.None;

    internal static GameClock? DefaultClock() => EnvironmentController.Active?.Clock;

    internal long CurrentMinute => _refresh.CurrentMinute;

    internal void Force() => _refresh.Force();

    internal void ResetOnEnter() => _refresh.ResetOnEnter();

    internal void ResetClock() => _refresh.ResetClock();

    internal void ResetNoted() => _refresh.ResetNoted();

    internal string? ExcludedPackageId { get; set; }

    internal bool TryRefresh(
        Node scope,
        Node treeRoot,
        Vector3? editorLocation,
        ActorIdentity actor,
        IPackageSource source,
        GameClock clock,
        out ActivePackage? next)
    {
        next = null;
        long minute = PackageRefreshState.ClockMinute(clock.TotalHours);
        var runtime = ScriptRuntimeAccess.Of(scope);
        int revision = runtime?.QuestRevision ?? 0;
        int overrides = runtime?.PackageOverrideRevision ?? 0;
        var assignments = SettlerAssignments.Current;
        long assignmentRevision = assignments?.Revision ?? 0;
        if (!_refresh.ShouldRefresh(minute, revision, overrides, assignmentRevision))
            return false;

        try
        {
            var selected = source.Active(actor, clock, ExcludedPackageId);
            var overridden = runtime?.RereadPackageOverride(actor.RefKey);
            if (overridden is not null && string.Equals(overridden.Id, ExcludedPackageId, StringComparison.Ordinal)) overridden = null;
            next = overridden
                ?? (assignments is null
                    ? selected
                    : SettlerAssignmentPolicy.Apply(
                        selected,
                        assignments.WorkObjectOf(actor.RefKey),
                        assignments.BedOf(actor.RefKey),
                        key => PackageAnchorResolver.ResolvePosition(treeRoot, editorLocation, actor.RefKey, new PackageAnchor(RefKey: key), scope) != null));
            _refresh.MarkRefreshed(minute, revision, overrides, assignmentRevision);
            return true;
        }
        catch (Exception ex)
        {
            string signature = $"{ex.GetType().Name}: {ex.Message}";
            if (_refresh.RecordFailure(minute, signature))
                GD.PrintErr($"[Package] {actor.RefKey}: {signature}");
            return false;
        }
    }

    internal static void LogSelection(string actorRefKey, ActivePackage? next) =>
        GD.Print($"[Package] {actorRefKey}: selected " + (next is null
            ? "none (no package applies or the list is undecided)"
            : $"{next.Id} kind={next.Kind} procedure={next.Procedure} anchor={(next.Anchor is null ? "none" : $"ref={next.Anchor.RefKey} pos={next.Anchor.Position} editorLocation={next.Anchor.EditorLocation}")} radius={next.RadiusMeters}"));

    internal void TracePhaseIfChanged(string actorRefKey, PackagePhase phase, string statusLine)
    {
        if (phase == _tracedPhase) return;
        _tracedPhase = phase;
        GD.Print($"[Package] {actorRefKey}: {statusLine}");
    }

    internal void NoteOnce(string actorRefKey, string message)
    {
        if (!_refresh.TryConsumeNote()) return;
        GD.Print($"[Package] {actorRefKey}: {message}");
    }

    internal static string FormatStatus(
        ActivePackage? current,
        PackagePhase phase,
        string blockReason,
        int retries,
        int maxRetries,
        Vector3 home,
        bool moving,
        int seatSlot)
    {
        var anchor = current?.Anchor is { } a ? $"ref={a.RefKey} editorLocation={a.EditorLocation}" : "none";
        string nav;
        if (phase == PackagePhase.Blocked)
            nav = $"blocked retry {retries}/{maxRetries} ({blockReason})";
        else if (phase == PackagePhase.Unreachable)
            nav = $"unreachable after {maxRetries} retries ({blockReason})";
        else if (phase == PackagePhase.Waiting)
            nav = $"waiting ({blockReason})";
        else
            nav = moving ? "walking" : "idle";
        return $"phase={phase} package={current?.Id ?? "none"} kind={current?.Kind} anchor={anchor} home={home} nav={nav} seatSlot={seatSlot}";
    }
}
