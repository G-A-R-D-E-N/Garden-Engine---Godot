using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.MainMenuFlow;

namespace OpenCommonwealth.Services.Ui.MainMenuFlow;

public sealed record LiveSaveState(bool InCombat, bool Airborne, bool SurvivalMode, bool WriterReady, bool Loading);

public sealed class LiveSaveGate : ICanSaveQuery
{
    public const string InCombatText = "You cannot save while in combat.";
    public const string AirborneText = "You cannot save while airborne.";
    public const string SurvivalText = "Saving is restricted in Survival mode.";
    public const string WriterText = "Saving isn't available right now.";
    public const string LoadingText = "Still loading. Try again in a moment.";

    private readonly Func<LiveSaveState> _state;

    public LiveSaveGate(Func<LiveSaveState> state)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
    }

    public bool CanSave(out string reason)
    {
        var reasonFor = ReasonFor(_state());
        reason = reasonFor;
        return reasonFor.Length == 0;
    }

    public static string ReasonFor(LiveSaveState state)
    {
        if (state.Loading) return LoadingText;
        if (state.InCombat) return InCombatText;
        if (state.Airborne) return AirborneText;
        if (state.SurvivalMode) return SurvivalText;
        if (!state.WriterReady) return WriterText;
        return string.Empty;
    }

    public static LiveSaveGate FromFlags(Func<bool> inCombat, Func<bool> airborne, Func<bool> survival, Func<bool> writerReady, Func<bool> loading)
    {
        return new LiveSaveGate(() => new LiveSaveState(inCombat(), airborne(), survival(), writerReady(), loading()));
    }
}

public static class SaveResolution
{
    public static SaveSlotInfo? MostRecentLoadable(ISaveSource saves, IReadOnlyDictionary<string, SaveHealth>? health = null)
    {
        SaveSlotInfo? best = null;
        foreach (var slot in saves.List())
        {
            var state = health is not null && health.TryGetValue(slot.Id, out var found) ? found : saves.Health(slot.Id);
            if (state != SaveHealth.Ok) continue;
            if (best is null || slot.Timestamp > best.Timestamp) best = slot;
        }
        return best;
    }

    public static bool IsLoadable(ISaveSource saves, string id)
    {
        foreach (var slot in saves.List())
        {
            if (slot.Id == id) return saves.Health(id) == SaveHealth.Ok;
        }
        return false;
    }
}
