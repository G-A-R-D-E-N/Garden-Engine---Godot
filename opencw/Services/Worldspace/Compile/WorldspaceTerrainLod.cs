using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Materials.OpenPbr;
using OpenCommonwealth.Services.Terrain;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Services;

public static class WorldspaceTerrainLod
{
    public const string MismatchReport = TerrainLodStoreBake.MismatchReport;

    public static bool BakeLodStore(TerrainLodBakeRequest request) =>
        TerrainLodStoreBake.BakeLodStore(GodotTerrainLodNative.Instance, request);

    public static TerrainLodTextureInput? FindLodTextures(string? worldspaceEditorId,
        Func<IReadOnlyList<LodTextureProvenance.SourcedBlock>, IReadOnlySet<(int X, int Y)>?> findStaleCells, Action<string> log) =>
        TerrainLodStoreBake.FindLodTextures(worldspaceEditorId, findStaleCells, log);

    public static IReadOnlySet<(int X, int Y)>? FindStaleLodCells(FormKey wsFormKey, IReadOnlyList<string> loadOrder,
        IReadOnlyList<LodTextureProvenance.SourcedBlock> sourced, Action<string> log)
    {
        using var scope = new RecordReadScope();
        return TerrainLodStoreBake.FindStaleLodCells(RadicleWorldspaceRecordDoorway.Create(scope.Records.Environment),
            WorldspaceService.LandRows(wsFormKey), loadOrder, sourced, log);
    }

    public static WorldColourfield? ReadColours(FormKey wsFormKey, string wsDirAbs, bool force, Action<string> log)
    {
        using var scope = new RecordReadScope();
        return TerrainLandColours.ReadColours(RadicleWorldspaceRecordDoorway.Create(scope.Records.Environment),
            WorldspaceService.LandRows(wsFormKey), GodotTerrainLodNative.Instance, wsDirAbs, force, log);
    }

    public static LandscapeTextureRow? ReadLandscapeTexture(string ltexFormKey)
    {
        using var scope = new RecordReadScope();
        return RadicleWorldspaceRecordDoorway.Create(scope.Records.Environment).ReadLandscapeTexture(ltexFormKey);
    }
}
