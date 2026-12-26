using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core;

public static class SurvivalGate
{
    private static bool _atBed;
    private static readonly HashSet<string> _fastTravelWhitelist = new(StringComparer.OrdinalIgnoreCase);

    public static bool AtBed => _atBed;

    public static double? LastBedSleepStopDays { get; private set; }

    public static bool Active => GameDifficulty.IsSurvival;

    static SurvivalGate() => GameDifficulty.Changed += _ => { if (!Active) _atBed = false; };

    public static void SetAtBed(bool isSleepFurniture) => _atBed = isSleepFurniture;

    public static void AllowFastTravelDestination(string markerRefKey)
    {
        if (!string.IsNullOrWhiteSpace(markerRefKey)) _fastTravelWhitelist.Add(markerRefKey);
    }

    public static void DisallowFastTravelDestination(string markerRefKey)
    {
        if (!string.IsNullOrWhiteSpace(markerRefKey)) _fastTravelWhitelist.Remove(markerRefKey);
    }

    public static void ClearFastTravelWhitelist() => _fastTravelWhitelist.Clear();

    public static bool IsFastTravelWhitelisted(string? markerRefKey) =>
        !string.IsNullOrWhiteSpace(markerRefKey) && _fastTravelWhitelist.Contains(markerRefKey);

    public static void NoteBedSleepCompleted(double gameDays)
    {
        if (!double.IsFinite(gameDays)) return;
        LastBedSleepStopDays = gameDays;
        _atBed = false;
    }

    public static string? SaveRefusal(bool bedSave)
    {
        if (!Active) return null;
        return bedSave || _atBed ? null : "survival mode only allows saving at a bed";
    }

    public static string? AutosaveRefusal() => Active ? "survival mode disables autosave; save at a bed" : null;

    public static string? FastTravelRefusal(string? destinationRefKey = null) =>
        Active && !IsFastTravelWhitelisted(destinationRefKey) ? "survival mode disables fast travel" : null;

    public static void Reset()
    {
        _atBed = false;
        LastBedSleepStopDays = null;
        _fastTravelWhitelist.Clear();
    }
}
