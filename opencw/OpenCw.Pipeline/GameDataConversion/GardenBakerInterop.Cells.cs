using OpenCommonwealth.Services.GameDataConversion.Cells;

namespace OpenCommonwealth.Services.GameDataConversion;

public static class GardenBakerCellsInterop
{
    public const string CellCompileBatchExport = GardenBakerNativeCells.CellCompileBatchExport;
    public const string NavmeshTscnExport = GardenBakerNativeCells.NavmeshTscnExport;
    public const string ExteriorStaticTscnExport = GardenBakerNativeCells.ExteriorStaticTscnExport;
    public const string ExteriorCellRefsExport = GardenBakerNativeCells.ExteriorCellRefsExport;
    public const string AmbientOcclusionExport = GardenBakerNativeCells.AmbientOcclusionExport;
    public const string FarShadowRasterExport = GardenBakerNativeCells.FarShadowRasterExport;

    public static GardenBakerProbeResult ProbeCellsAvailability(string? projectPath = null)
    {
        string? resolved = GardenBakerInterop.ResolveLibraryPath(projectPath: projectPath);
        if (string.IsNullOrWhiteSpace(resolved))
        {
            return new GardenBakerProbeResult(
                false,
                null,
                0,
                $"{GardenBakerInterop.LibraryFileName} was not found (checked {GardenBakerInterop.EnvVar}, AppContext.BaseDirectory, and <project>/engine/)");
        }
        return GardenBakerNativeCells.ProbeCellsAbi(resolved);
    }

    public static bool IsCellsAvailable(string? projectPath = null) =>
        ProbeCellsAvailability(projectPath).Available;

    public static IGardenBakerCellsClient CreateClient(string? libraryPath = null) =>
        new NativeGardenBakerCellsClient(libraryPath);

    public static CellBakerCallResult CompileCellsBatchJson(string requestJson, string? libraryPath = null) =>
        Invoke(CellCompileBatchExport, requestJson, libraryPath);

    public static CellBakerCallResult EmitNavmeshTscnJson(string requestJson, string? libraryPath = null) =>
        Invoke(NavmeshTscnExport, requestJson, libraryPath);

    public static CellBakerCallResult EmitExteriorStaticTscnJson(string requestJson, string? libraryPath = null) =>
        Invoke(ExteriorStaticTscnExport, requestJson, libraryPath);

    public static CellBakerCallResult ReadExteriorCellRefsJson(string requestJson, string? libraryPath = null) =>
        Invoke(ExteriorCellRefsExport, requestJson, libraryPath);

    public static CellBakerCallResult SampleAmbientOcclusionJson(string requestJson, string? libraryPath = null) =>
        Invoke(AmbientOcclusionExport, requestJson, libraryPath);

    public static CellBakerCallResult RasterFarShadowJson(string requestJson, string? libraryPath = null) =>
        Invoke(FarShadowRasterExport, requestJson, libraryPath);

    private static CellBakerCallResult Invoke(string exportName, string requestJson, string? libraryPath)
    {
        if (!string.IsNullOrWhiteSpace(libraryPath))
            GardenBakerInterop.SetLibraryPath(libraryPath);
        var outcome = GardenBakerNativeCells.InvokeJson(exportName, requestJson);
        if (!outcome.Available)
            return new CellBakerCallResult(outcome.ExitCode, false, "", outcome.Error ?? $"{exportName} unavailable");
        bool ok = outcome.ExitCode == 0 && !string.IsNullOrWhiteSpace(outcome.Json);
        string err = ok ? "" : (outcome.Error ?? $"{exportName} exited with code {outcome.ExitCode}");
        return new CellBakerCallResult(outcome.ExitCode, ok, outcome.Json ?? "", err);
    }

    private sealed class NativeGardenBakerCellsClient(string? libraryPath) : IGardenBakerCellsClient
    {
        public CellBakerCallResult CompileCellBatch(string requestJson) => CompileCellsBatchJson(requestJson, libraryPath);
        public CellBakerCallResult EmitNavmeshTscn(string requestJson) => EmitNavmeshTscnJson(requestJson, libraryPath);
        public CellBakerCallResult EmitExteriorStaticTscn(string requestJson) => EmitExteriorStaticTscnJson(requestJson, libraryPath);
        public CellBakerCallResult ReadExteriorCellRefs(string requestJson) => ReadExteriorCellRefsJson(requestJson, libraryPath);
        public CellBakerCallResult SampleAmbientOcclusion(string requestJson) => SampleAmbientOcclusionJson(requestJson, libraryPath);
        public CellBakerCallResult RasterFarShadow(string requestJson) => RasterFarShadowJson(requestJson, libraryPath);
    }
}
