namespace OpenCommonwealth.Services.WaterBuild;

public static class WaterBuildMath
{
    private static readonly string[] FantasyWords = { "glowing", "radioactive", "toxic", "acid" };
    private static readonly string[] TidalWords = { "charles", "mystic", "neponset" };
    private const double FetchHeightCoefficient = 0.0016;
    private const double ReferenceWindMps = 6.3245553;

    public static string PresetFor(string? editorId, double flowX, double flowZ)
    {
        var name = editorId ?? "";
        static bool Any(string text, params string[] words) => words.Any(w => HasWord(text, w));
        return Any(name, "ocean", "coast", "harbor", "harbour") ? "coastal"
            : Any(name, "river", "creek", "stream", "brook") || Math.Abs(flowX) + Math.Abs(flowZ) > 0.05 ? "flowing_river"
            : Any(name, "marsh", "swamp", "bog", "scum", "mud", "murk", "pollut", "pond", "glowingsea") ? "murky_pond"
            : "clear_shallow";
    }

    private static bool HasWord(string name, string word)
    {
        for (var i = 0; i + word.Length <= name.Length; i++)
            if ((WordStart(name, i) || InOneCaseWord(name, i)) && string.Compare(name, i, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0) return true;
        return false;
    }

    private static bool InOneCaseWord(string s, int i)
    {
        if (!char.IsLetter(s[i])) return false;
        int start = i, end = i + 1;
        while (!WordStart(s, start)) start--;
        while (end < s.Length && char.IsLetter(s[end]) && !WordStart(s, end)) end++;
        for (var k = start + 1; k < end; k++)
            if (char.IsUpper(s[k]) != char.IsUpper(s[start])) return false;
        return true;
    }

    private static bool WordStart(string s, int i) =>
        char.IsLetter(s[i]) && (i == 0 || !char.IsLetter(s[i - 1]) || char.IsUpper(s[i]) && (char.IsLower(s[i - 1])
            || i + 1 < s.Length && char.IsLower(s[i + 1])));

    public static float SpectrumHeight(string preset) => preset switch
    {
        "coastal" => 0.5f,
        "flowing_river" => 0.12f,
        "murky_pond" => 0.04f,
        _ => 0.1f,
    };

    public static string OpticsClassFor(string? editorId, string preset, bool nearSeaLevel = false, bool openBay = false)
    {
        var name = editorId ?? "";
        if (FantasyWords.Any(w => HasWord(name, w))) return "fo4_original";
        return preset switch
        {
            "coastal" => openBay ? "massachusetts_bay" : "boston_harbor",
            "flowing_river" => nearSeaLevel || TidalWords.Any(w => HasWord(name, w)) ? "charles_mystic_estuary" : "new_england_river",
            "murky_pond" => "new_england_pond",
            _ => "mountain_lake",
        };
    }

    public static double FetchDistance(int wetSamples, double sampleSpacingMeters) => Math.Sqrt(wetSamples) * sampleSpacingMeters;

    public static double FetchHeight(double fetchM) => FetchHeightCoefficient * ReferenceWindMps * Math.Sqrt(Math.Max(fetchM, 0) / 9.81);
}
