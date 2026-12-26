using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth;

internal static class PapyrusBinderLog
{
    internal static void Print(string message) => GD.Print($"[Papyrus] {message}");

    internal static void Warn(string message) => GD.PushWarning($"[Papyrus] {message}");

    internal static void PrintUnbound(AdapterReport report)
    {
        foreach (var outcome in report.Natives)
            if (outcome.State != AdapterState.Bound)
                GD.Print($"[Papyrus] {outcome.Family.Native} is not bound: {outcome.Reason}");
    }

    internal static void PrintUnbound(IEnumerable<AdapterReport> reports)
    {
        foreach (var report in reports)
            PrintUnbound(report);
    }

    internal static void PrintRadicleDiagnostics(IScriptHost host)
    {
        if (host is not RadicleScriptHost radicle) return;
        var fresh = 0;
        foreach (var native in radicle.UnboundNatives)
        {
            if (native.Reported) continue;
            native.Reported = true;
            fresh++;
            GD.Print($"[Papyrus:Unbound] {native.Script}.{native.Function} hits={native.Hits} first={native.FirstCaller}");
        }
        var events = radicle.UndispatchedEvents();
        if (OS.IsStdOutVerbose())
            foreach (var pending in events)
                GD.Print($"[Papyrus:Undispatched] {pending.Script}.{pending.Event}");
        GD.Print($"[Papyrus] diagnostics: {radicle.UnboundNatives.Count} unbound natives ({fresh} new), {events.Count} undispatched events, {radicle.BuiltInSkips} built-ins left to Radicle");
    }
}
