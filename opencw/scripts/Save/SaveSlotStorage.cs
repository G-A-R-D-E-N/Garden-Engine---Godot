using Godot;
using System;
using OpenCommonwealth.Services;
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
    void RestorePlaytime(string directory, string slot);
    void ResetUiPlaythrough();
    double NowSeconds();
    void LogWarning(string message);
    void LogError(string message);
}

internal sealed class SaveSlotStorage : ISaveSlotStorage
{
    private readonly SavePlayClock _clock = new((long)Time.GetTicksMsec());

    public string FilePathFor(string directory, string slot) =>
        ProjectSettings.GlobalizePath(directory.TrimEnd('/') + "/" + slot + GeSaveContainer.Extension);

    public bool IsValidSlot(string slot) => SaveInfoFile.IsValidId(slot);

    public bool IsLimitedMode() => RecordEnvironmentStatus.Limited;

    public GeSaveRead ReadContainer(string filePath) => GeSaveContainer.ReadFile(filePath);

    public bool WriteSlot(string directory, string slot, string playerName, int playerLevel, string location, string hostScene, byte[] bytes)
    {
        var source = new DiskSaveSource(directory);
        var playtime = _clock.ResolveForWrite(directory, slot, (long)Time.GetTicksMsec(), () => source.Info(slot)?.Playtime);
        var kind = slot == SaveSlotConstants.QuickSlot ? SaveKind.Quick : slot == SaveSlotConstants.AutoSlot ? SaveKind.Auto : SaveKind.Manual;
        var name = slot == SaveSlotConstants.QuickSlot ? "Quick save" : slot == SaveSlotConstants.AutoSlot ? "Autosave" : slot;
        var info = new SaveSlotInfo(slot, name, playerName, playerLevel, playtime, location, DateTimeOffset.Now, "", kind, hostScene);
        return source.WriteSlot(info, bytes);
    }

    public void ResetPlayClock() => _clock.Reset((long)Time.GetTicksMsec());

    public void RestorePlaytime(string directory, string slot)
    {
        var loadedPlaytime = new DiskSaveSource(directory).Info(slot)?.Playtime;
        if (!_clock.Restore(directory, slot, loadedPlaytime, (long)Time.GetTicksMsec()))
            LogWarning($"[Save] {slot} has no readable play time; play time is unknown until a new game starts");
    }

    public void ResetUiPlaythrough() => UiRuntimeHost.Current?.ResetPlaythrough();

    public double NowSeconds() => Time.GetTicksMsec() / 1000.0;

    public void LogWarning(string message) => GD.PushWarning(message);

    public void LogError(string message) => GD.PrintErr(message);
}
