using System.IO;

namespace OpenCommonwealth.Services;

public static class WorldspaceCellReadFailure
{
    public static void Record(string wsDirAbs, int gx, int gy, string error)
    {
        var cellsDir = Path.Combine(wsDirAbs, WorldspaceCellRetry.CellsFolder);
        Directory.CreateDirectory(cellsDir);
        File.WriteAllText(WorldspaceCellRetry.FailureMarkerPath(wsDirAbs, gx, gy), error);
    }
}