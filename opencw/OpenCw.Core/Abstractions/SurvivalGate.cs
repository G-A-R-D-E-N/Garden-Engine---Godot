namespace OpenCommonwealth.Core;

public static class SurvivalGate
{
    private static bool _atBed;

    public static bool AtBed => _atBed;

    public static double? LastBedSleepStopDays { get; private set; }

    public static bool Active => GameDifficulty.IsSurvival;

    static SurvivalGate() => GameDifficulty.Changed += _ => { if (!Active) _atBed = false; };

    public static void SetAtBed(bool isSleepFurniture) => _atBed = isSleepFurniture;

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

    public static string? FastTravelRefusal() => Active ? "survival mode disables fast travel" : null;

    public static string? WaitRefusal() => Active ? "survival mode disables waiting; sleep at a bed instead" : null;

    public static void Reset()
    {
        _atBed = false;
        LastBedSleepStopDays = null;
    }
}
