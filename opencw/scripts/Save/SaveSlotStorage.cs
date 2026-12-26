using Godot;
using System;
using System.IO;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Simulation;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.UI.MainMenu;

namespace OpenCommonwealth;

internal interface ISaveSlotStorage
{
    string FilePathFor(string directory, string slot);
    bool IsValidSlot(string slot);
    bool IsLimitedMode();
    GeSaveRead ReadContainer(string filePath);
    bool WriteSlot(string directory, string slot, string playerName, int playerLevel, string location, string hostScene, byte[] bytes);
    void ResetPlayClock();
    Action RestorePlaytime(string directory, string slot);
    TimeSpan? PlayTime();
    void ResetUiPlaythrough();
    double NowSeconds();
    void LogWarning(string message);
    void LogError(string message);
}

internal sealed class SaveSlotStorage : ISaveSlotStorage
{
    private SavePlayClock _clock = new((long)Time.GetTicksMsec());

    [ModuleInitializer]
    internal static void ReadAutosaveAgesFromDisk() =>
        AutosaveCellResetService.DefaultSlotWrittenAt = slot =>
        {
            var path = ProjectSettings.GlobalizePath(SaveSlotConstants.DefaultDirectory + "/" + slot + GeSaveContainer.Extension);
            return File.Exists(path) ? new DateTimeOffset(File.GetLastWriteTimeUtc(path)) : null;
        };

    public string FilePathFor(string directory, string slot) =>
        ProjectSettings.GlobalizePath(directory.TrimEnd('/') + "/" + slot + GeSaveContainer.Extension);

    public bool IsValidSlot(string slot) => SaveInfoFile.IsValidId(slot);

    public bool IsLimitedMode() => RecordEnvironmentStatus.Limited;

    public GeSaveRead ReadContainer(string filePath) => GeSaveContainer.ReadFile(filePath);

    public bool WriteSlot(string directory, string slot, string playerName, int playerLevel, string location, string hostScene, byte[] bytes)
    {
        var source = new DiskSaveSource(directory);
        var playtime = _clock.ResolveForWrite(directory, slot, (long)Time.GetTicksMsec(), () => KnownPlaytime(source.Info(slot)));
        var isAuto = slot == SaveSlotConstants.AutoSlot || slot.StartsWith(SaveSlotConstants.AutoSlot + "_", StringComparison.Ordinal);
        var kind = slot == SaveSlotConstants.QuickSlot ? SaveKind.Quick : isAuto ? SaveKind.Auto : SaveKind.Manual;
        var name = slot == SaveSlotConstants.QuickSlot ? "Quick save" : isAuto ? "Autosave" : slot;
        var info = new SaveSlotInfo(slot, name, playerName, playerLevel, playtime ?? TimeSpan.Zero, location, DateTimeOffset.Now, "", kind, hostScene, playtime is not null)
        {
            Survival = GameDifficulty.IsSurvival,
        };
        return source.WriteSlot(info, bytes);
    }

    public void ResetPlayClock() => _clock.Reset((long)Time.GetTicksMsec());

    public Action RestorePlaytime(string directory, string slot)
    {
        var previous = _clock.Clone();
        var loadedPlaytime = KnownPlaytime(new DiskSaveSource(directory).Info(slot));
        if (!_clock.Restore(directory, slot, loadedPlaytime, (long)Time.GetTicksMsec()))
            LogWarning($"[Save] {slot} has no readable play time; play time is unknown until a new game starts");
        return () => _clock = previous;
    }

    public TimeSpan? PlayTime() => _clock.Elapsed((long)Time.GetTicksMsec());

    private static TimeSpan? KnownPlaytime(SaveSlotInfo? info) => info is { PlaytimeKnown: true } ? info.Playtime : null;

    public void ResetUiPlaythrough() => UiRuntimeHost.Current?.ResetPlaythrough();

    public double NowSeconds() => Time.GetTicksMsec() / 1000.0;

    public void LogWarning(string message) => GD.PushWarning(message);

    public void LogError(string message) => GD.PrintErr(message);
}
