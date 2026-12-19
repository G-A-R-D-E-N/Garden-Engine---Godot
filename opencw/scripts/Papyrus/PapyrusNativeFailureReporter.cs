using Godot;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth;

internal static class PapyrusNativeFailureReporter
{
    internal static void Report(GameSession? session, ref string? reported)
    {
        if (session?.Host is RadicleScriptHost radicle && radicle.LastNativeFailure is { } failure && failure != reported)
        {
            reported = failure;
            GD.Print($"[Papyrus] native failure: {failure}");
        }
    }
}
