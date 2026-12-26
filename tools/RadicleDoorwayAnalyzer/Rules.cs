using Microsoft.CodeAnalysis;

namespace RadicleDoorway;

internal static class Rules
{
    private const string Help = "https://github.com/G-A-R-D-E-N/Garden-Engine/blob/main/tools/GameDataGuard/README.md#radicle-doorway-analyzer";

    private static DiagnosticDescriptor Make(string id, string what, string use) =>
        new DiagnosticDescriptor(id, what, what + "; use " + use + " (a real exception: pragma warning disable " + id + " with a reason)",
            "Radicle", DiagnosticSeverity.Warning, true, helpLinkUri: Help);

    internal static readonly DiagnosticDescriptor Ba2 = Make("GRD001", "BA2 archive opened directly",
        "Ba2ExtractorService / TextureService archive lookup (load order) or Radicle.Interop");

    internal static readonly DiagnosticDescriptor Environment = Make("GRD002", "RadicleEnvironment opened outside the loader",
        "GameLoader.ActiveRecords / RecordSource (the one loaded environment); the editor session only in EditorRadicleGateway");

    internal static readonly DiagnosticDescriptor Native = Make("GRD003", "native Radicle library loaded outside the one resolver",
        "RadicleNativePath or Radicle.Interop");

    internal static readonly DiagnosticDescriptor RawRead = Make("GRD004", "game data read with raw System.IO",
        "the Radicle asset and record readers (GameLoader / RecordSource / TextureService.Resolve* / Radicle.Interop), not File or FileStream");

    internal static readonly DiagnosticDescriptor Magic = Make("GRD005", "game file magic written by hand",
        "the Radicle typed decoders (BA2, plugin, NIF, audio), not hand-parsed headers");

    internal static readonly DiagnosticDescriptor Subrecord = Make("GRD006", "raw subrecord bytes decoded in C#",
        "the typed Radicle field reader (RecordFieldSchemaEx / typed record APIs)");

    internal static readonly DiagnosticDescriptor FormId = Make("GRD007", "hard-coded form id or plugin name",
        "values read from records through Radicle; game data is never typed in");

    internal static readonly DiagnosticDescriptor Signature = Make("GRD008", "subrecord signature compared by hand (hint of hand parsing)",
        "the typed Radicle field reader (RecordFieldSchemaEx / typed record APIs)");
}
