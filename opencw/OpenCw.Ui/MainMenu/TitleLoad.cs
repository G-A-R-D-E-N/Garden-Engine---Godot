using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.MainMenuFlow;

public enum ScriptWait
{
    Ready,
    Waiting,
    TimedOut,
}

// Requires: main thread only; the title menu sets it before a scene change and the game scene reads it after.
public sealed class TitleLoad
{
    public static TitleLoad Current { get; } = new();

    private string? _notice;

    public string? Pending { get; private set; }

    public static IReadOnlyList<SaveSlotInfo> Newest(ISaveSource source) =>
        source.List().OrderByDescending(slot => slot.Timestamp).ThenBy(slot => slot.Id, System.StringComparer.Ordinal).ToList();

    public static string Refusal(string name, string reason) => $"Could not load {name}: {reason}.";

    public static ScriptWait WaitForScripts(bool loading, double waited, double giveUpSeconds) =>
        !loading ? ScriptWait.Ready
        : waited >= giveUpSeconds ? ScriptWait.TimedOut
        : ScriptWait.Waiting;

    public void Request(string slot)
    {
        Pending = slot;
        _notice = null;
    }

    public string? Take()
    {
        var slot = Pending;
        Pending = null;
        return slot;
    }

    public void Refuse(string name, string reason)
    {
        Pending = null;
        _notice = Refusal(name, reason);
    }

    public string? Arrive()
    {
        var notice = _notice;
        Pending = null;
        _notice = null;
        return notice;
    }
}
