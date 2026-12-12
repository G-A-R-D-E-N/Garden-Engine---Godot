using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Papyrus.Vmad;
using OpenCommonwealth.Services.Ui.Records;
using FormKey = Radicle.Interop.FormKey;
using PackageFragment = Radicle.Interop.PackageFragment;
using PackageFragmentKind = Radicle.Interop.PackageFragmentKind;

namespace OpenCommonwealth;

internal static class PackageFragmentRunner
{
    public static void Fire(Node puppet, string actor, IEnumerable<(string Package, PackageFragmentKind Kind)> cues)
    {
        foreach (var cue in cues)
            Fire(puppet, actor, cue.Package, cue.Kind);
    }

    public static void Fire(Node puppet, string actor, string package, PackageFragmentKind kind)
    {
        if (RecordKey.TryParse(package, out var plugin, out var local))
            Callable.From(() => Run(puppet, actor, package, kind, new FormKey(plugin, local))).CallDeferred();
    }

    private static void Run(Node puppet, string actor, string package, PackageFragmentKind kind, FormKey form)
    {
        if (!GodotObject.IsInstanceValid(puppet))
            return;
        try
        {
            if (!PlayRecordAccess.TryReadActiveRecords(records =>
            {
                var env = records.Environment;
                if (env.Winner(form) is not { } record)
                    return (Parse: (InfoVmadParse?)null, Row: (PackageFragment?)null, Failure: (string?)null);
                var result = env.PackageFragments(record);
                var parse = InfoVmad.Of(result, raw => env.ResolveFormId(record, raw) is { } key ? RecordKey.Format(key) : null);
                var selected = InfoVmad.PackageRow(result, kind);
                return (Parse: parse, Row: selected.Row, Failure: selected.Failure);
            }, out var decoded, ex => GD.PushWarning($"[Package] {actor}: {package} record read failed: {ex.Message}")))
            {
                GD.PushWarning($"[Package] {actor}: {package} {kind} fragment skipped, active records are unavailable");
                return;
            }
            if (decoded.Failure is { } selectionFailure)
            {
                GD.PushWarning($"[Package] {actor}: {package} {kind} fragment: {selectionFailure}");
                return;
            }
            if (decoded.Row is not { } row || decoded.Parse is not { } parse)
                return;
            if (parse.Failure is { } failure)
            {
                GD.PushWarning($"[Package] {actor}: {package} {kind} fragment: {failure}");
                return;
            }
            if (ScriptRuntimeAccess.Of(puppet)?.Session is not { } session)
            {
                GD.PushWarning($"[Package] {actor}: {package} {kind} fragment skipped, Papyrus session is unavailable");
                return;
            }
            var run = session.RunPackageFragment(package, actor, parse, row.Script, row.Function);
            if (!run.Completed)
                GD.PushWarning($"[Package] {actor}: {package} {kind} fragment: {run.Detail}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"[Package] {actor}: {package} {kind} fragment: {ex.Message}");
        }
    }
}
