using System.Linq;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Save;

public sealed record RestoredStateSnapshot(
    IReadOnlyList<(ScriptInstance Instance, int Id, double Remaining)> Timers,
    IReadOnlyList<(ScriptInstance Instance, int Id, double Remaining)> GameTimers,
    IReadOnlyList<(ScriptInstance Receiver, string Kind, string Filter)> Registrations,
    IReadOnlyList<(ScriptInstance Receiver, string Sender, string Event)> Receivers,
    SceneStateSnapshot Scenes,
    IReadOnlyList<(ScriptInstance Instance, string SourceKey, string EventName, string SenderIdentity)>? Animations = null,
    IReadOnlyList<(ScriptInstance Instance, double Remaining)>? Updates = null,
    IReadOnlyList<(ScriptInstance Instance, double Remaining)>? GameTimeUpdates = null)
{
    public PapyrusVmSnapshot ToVmSnapshot()
    {
        var animations = (Animations ?? Array.Empty<(ScriptInstance, string, string, string)>())
            .Where(entry => entry.Instance.Owner is not null)
            .Select(entry => new SavedAnimationRegistration(entry.Instance.Owner!.Value.Key, entry.Instance.ScriptName, entry.SourceKey, entry.EventName, entry.SenderIdentity))
            .ToArray();
        var updates = (Updates ?? Array.Empty<(ScriptInstance, double)>())
            .Where(entry => entry.Instance.Owner is not null)
            .Select(entry => new SavedSingleUpdate(entry.Instance.Owner!.Value.Key, entry.Instance.ScriptName, false, entry.Remaining))
            .Concat((GameTimeUpdates ?? Array.Empty<(ScriptInstance, double)>())
                .Where(entry => entry.Instance.Owner is not null)
                .Select(entry => new SavedSingleUpdate(entry.Instance.Owner!.Value.Key, entry.Instance.ScriptName, true, entry.Remaining)))
            .ToArray();
        return new PapyrusVmSnapshot(animations, updates);
    }

    public static RestoredStateSnapshot FromVmSnapshot(PapyrusVmSnapshot snapshot, IReadOnlyList<ScriptInstance> live)
    {
        var animations = snapshot.Animations
            .Select(entry => (Find(live, entry.Owner, entry.Script), entry))
            .Where(pair => pair.Item1 is not null)
            .Select(pair => (pair.Item1!, pair.entry.SourceKey, pair.entry.EventName, pair.entry.SenderIdentity))
            .ToArray();
        var updates = snapshot.Updates
            .Where(entry => !entry.GameTime)
            .Select(entry => (Find(live, entry.Owner, entry.Script), entry.Interval))
            .Where(pair => pair.Item1 is not null)
            .Select(pair => (pair.Item1!, pair.Item2))
            .ToArray();
        var gameTimeUpdates = snapshot.Updates
            .Where(entry => entry.GameTime)
            .Select(entry => (Find(live, entry.Owner, entry.Script), entry.Interval))
            .Where(pair => pair.Item1 is not null)
            .Select(pair => (pair.Item1!, pair.Item2))
            .ToArray();
        return new RestoredStateSnapshot(
            Array.Empty<(ScriptInstance, int, double)>(),
            Array.Empty<(ScriptInstance, int, double)>(),
            Array.Empty<(ScriptInstance, string, string)>(),
            Array.Empty<(ScriptInstance, string, string)>(),
            SceneStateSnapshot.Empty,
            animations,
            updates,
            gameTimeUpdates);
    }

    private static ScriptInstance? Find(IReadOnlyList<ScriptInstance> live, string owner, string script) =>
        live.FirstOrDefault(instance => !instance.Detached && instance.ScriptName == script && instance.Owner?.Key == owner);
}
