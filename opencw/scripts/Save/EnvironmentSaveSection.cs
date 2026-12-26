using Godot;
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Lighting.Weather;
using OpenCommonwealth.Services.Papyrus.Save;

namespace OpenCommonwealth;

internal interface IEnvironmentLoadSnapshot
{
    string? CheckAvailability();
    void RegisterTransaction(LoadTransaction transaction, Action resetGameTimerClock);
    void ApplyAfterCommit();
}

internal interface IEnvironmentSaveProvider
{
    void WriteSections(IDictionary<string, byte[]> sections);
    IEnvironmentLoadSnapshot ParseLoad(IReadOnlyDictionary<string, byte[]> sections);
    void ResetForNewGame();
}

internal sealed class EnvironmentSaveSection : IEnvironmentSaveProvider
{
    private sealed class SavedEnvironmentSnapshot(
        SavedWeather? weather,
        (DateOnly Epoch, double Hours, double TimeScale, double DaysPassed)? savedClock) : IEnvironmentLoadSnapshot
    {
        public string? CheckAvailability() =>
            savedClock is not null && Lighting.EnvironmentController.Active?.Clock is null
                ? "game clock is unavailable"
                : null;

        public void RegisterTransaction(LoadTransaction transaction, Action resetGameTimerClock)
        {
            var clock = Lighting.EnvironmentController.Active?.Clock;
            if (savedClock is not { } clockState || clock is null) return;
            var beforeClock = (clock.Epoch, clock.TotalHours, clock.TimeScale, clock.DaysPassed);
            transaction.RegisterRollback(_ =>
            {
                GameClockSave.Restore(clock, beforeClock);
                resetGameTimerClock();
            });
            transaction.Add(LoadStage.State, "game clock", () =>
            {
                GameClockSave.Restore(clock, clockState);
                resetGameTimerClock();
            });
        }

        public void ApplyAfterCommit()
        {
            if (weather is null) return;
            try
            {
                WeatherRun.Resume(weather);
                Lighting.EnvironmentController.Active?.ApplyPendingWeather();
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[Save] Weather was not restored: {ex.Message}");
            }
        }
    }

    public void WriteSections(IDictionary<string, byte[]> sections)
    {
        if (Lighting.EnvironmentController.Active?.Clock is { } clock)
            Copy(GameClockSave.Sections(clock), sections);
        var savedWeather = Lighting.EnvironmentController.Active?.CaptureWeather() ?? WeatherRun.Pending;
        if (savedWeather is not null)
            Copy(WeatherSave.Sections(savedWeather), sections);
    }

    public IEnvironmentLoadSnapshot ParseLoad(IReadOnlyDictionary<string, byte[]> sections) =>
        new SavedEnvironmentSnapshot(WeatherSave.Read(sections), GameClockSave.Read(sections));

    public void ResetForNewGame() => WeatherRun.Start();

    private static void Copy(IReadOnlyDictionary<string, byte[]> source, IDictionary<string, byte[]> target)
    {
        foreach (var (sectionName, payload) in source) target[sectionName] = payload;
    }
}
