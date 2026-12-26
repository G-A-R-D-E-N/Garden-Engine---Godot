using Godot;

namespace OpenCommonwealth;

public interface IPlaySpawnHost
{
    Vector3 SpawnPoint { get; set; }
}

public interface IPlayHostIdentity
{
    string HostSceneName { get; }
}

internal static class SaveSlotConstants
{
    public const string DefaultDirectory = "user://saves";
    public const string QuickSlot = OpenCommonwealth.Core.SaveSlotNames.QuickSlot;
    public const string AutoSlot = "autosave";
}
