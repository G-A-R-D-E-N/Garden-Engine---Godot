namespace OpenCommonwealth.Services.GameDataConversion;

public enum HairMeshKind
{
    None = 0,
    Scalp = 1,
    Facial = 2,
}

public static class HairMeshClassifier
{
    private const string ShavedAtlas = "hairshaved";
    private static readonly string[] FacialTokens = ["Beard", "Mustache", "Moustache", "FacialHair", "Goatee", "Sideburn", "Stubble"];

    private static bool Has(string name, params string[] tokens) =>
        tokens.Any(t => name.Contains(t, StringComparison.OrdinalIgnoreCase));

    public static bool IsBrow(string meshName) =>
        Has(meshName, "Eyebrow") || System.Text.RegularExpressions.Regex.IsMatch(meshName, "(?i:brow)(?!n(?!(?i:atural)))(?!(?<=W)N(?!(?i:atural)))");

    public static HairMeshKind Classify(string meshName) =>
        Has(meshName, "Lash") || IsBrow(meshName) ? HairMeshKind.None
        : Has(meshName, FacialTokens) ? HairMeshKind.Facial
        : Has(meshName, "Hair") ? HairMeshKind.Scalp
        : HairMeshKind.None;

    public static bool ShavedCardsOnly(IEnumerable<(string Texture, string Material)> texturedCards)
    {
        bool any = false;
        foreach (var (texture, material) in texturedCards)
        {
            if (!IsShavedAtlas(texture) && !IsShavedAtlas(material)) return false;
            any = true;
        }
        return any;
    }

    private static bool IsShavedAtlas(string path) =>
        Path.GetFileName(path.Replace('\\', '/')).Contains(ShavedAtlas, StringComparison.OrdinalIgnoreCase);
}
