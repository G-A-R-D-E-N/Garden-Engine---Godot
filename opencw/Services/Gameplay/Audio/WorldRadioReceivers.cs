using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Audio;

public static class WorldRadioReceivers
{
    private static readonly Dictionary<string, WorldRadioReceiver> Receivers = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, RadioPlayback?> Plans = new(StringComparer.OrdinalIgnoreCase);

    public static WorldRadioReceiver GetOrAdd(string refKey, IEnumerable<RadioStationFacts>? stations = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refKey);
        if (Receivers.TryGetValue(refKey, out var existing))
        {
            if (stations is not null)
                foreach (var station in stations) existing.AddStation(station);
            return existing;
        }
        var created = new WorldRadioReceiver(refKey, stations);
        Receivers[refKey] = created;
        return created;
    }

    public static bool Set(string refKey, bool on) =>
        !string.IsNullOrWhiteSpace(refKey) && Receivers.TryGetValue(refKey, out var receiver) && receiver.SetOn(on);

    public static bool Toggle(string refKey) =>
        !string.IsNullOrWhiteSpace(refKey) && Receivers.TryGetValue(refKey, out var receiver) && receiver.Toggle();

    public static bool IsOn(string refKey) =>
        !string.IsNullOrWhiteSpace(refKey) && Receivers.TryGetValue(refKey, out var receiver) && receiver.IsOn;

    public static WorldRadioReceiver? Of(string refKey) =>
        !string.IsNullOrWhiteSpace(refKey) && Receivers.TryGetValue(refKey, out var receiver) ? receiver : null;

    public static void RememberPlan(string refKey, RadioPlayback? plan)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return;
        if (plan is null) Plans.Remove(refKey);
        else Plans[refKey] = plan;
    }

    public static RadioPlayback? PlanOf(string refKey) =>
        !string.IsNullOrWhiteSpace(refKey) && Plans.TryGetValue(refKey, out var plan) ? plan : null;

    public static void Clear()
    {
        Receivers.Clear();
        Plans.Clear();
    }

    public static int Count => Receivers.Count;
}
