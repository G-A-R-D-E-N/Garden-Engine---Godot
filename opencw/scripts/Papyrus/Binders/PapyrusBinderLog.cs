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

    internal static void PublishUnboundRefusals(IScriptHost host)
    {
        if (host is RadicleScriptHost radicle)
            GD.Print($"[Papyrus] {radicle.PublishUnboundRefusals()} declared natives without an engine implementation now refuse by name");
    }
}
