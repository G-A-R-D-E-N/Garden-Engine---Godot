using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Save;

public sealed record RestoredStateSnapshot(
    IReadOnlyList<(ScriptInstance Instance, int Id, double Remaining)> Timers,
    IReadOnlyList<(ScriptInstance Instance, int Id, double Remaining)> GameTimers,
    IReadOnlyList<(ScriptInstance Receiver, string Kind, string Filter)> Registrations,
    IReadOnlyList<(ScriptInstance Receiver, string Sender, string Event)> Receivers,
    SceneStateSnapshot Scenes);
