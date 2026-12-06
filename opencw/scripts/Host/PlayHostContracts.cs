using Godot;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth;

public interface IPlaySaveHost
{
    bool Save(string slot);
    bool Load(string slot);
    void Autosave();
}

public interface IPlaySpawnHost
{
    Vector3 SpawnPoint { get; set; }
}

public interface IPlayHostIdentity
{
    string HostSceneName { get; }
}

public interface IPlayRecordHost
{
    void FinishRecords(Exception? error);
}

public interface IPlayTravelHost
{
    void EnterInterior(TravelStep step, Transform3D landing);
    void ReturnToExterior(Transform3D landing);
}

public interface IPlayStartupHost
{
    void FinishStartup();
    void FailStartup(string reason);
}

public interface IPlayCellSwapHost
{
    void SwapCell(string path, string doorKey, Transform3D landing);
}

public interface IPlayInteriorHost
{
    void AttachInteriorCell(string scenePath, Node cell);
}
