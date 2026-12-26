namespace OpenCommonwealth.Services.Ui.Swf;

using System.Security.Cryptography;
using System.Text;

public static class SwfConversionCache
{
    public const string ConverterVersion = "v28";

    public static string Path(string entry, string version, string radicleCommit, string stamp, string templateKey) =>
        "user://swf-cache/" + entry.Replace('/', '_').Replace(".swf", "") + "-" + version + "-r" + radicleCommit[..12] + "-" + stamp + templateKey + ".scn";

    public static string LooseKey(IEnumerable<(string Path, ulong Size, DateTime ModifiedUtc)> mods)
    {
        var text = string.Join("|", mods.OrderBy(m => m.Path, StringComparer.OrdinalIgnoreCase).Select(m => $"{m.Path}:{m.Size}:{m.ModifiedUtc.Ticks}"));
        return text.Length == 0 ? "" : "-m" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text)))[..8];
    }
}

public static class SwfIntegrity
{
    public const string FontsMissing = "is missing";

    public static string DecodeFailed(Exception e) => "failed to decode (" + e.GetType().Name + ": " + e.Message + ")";

    public static string? Failure(string entry, string? fontsError) =>
        fontsError is null ? null : $"SWF integrity check failed for {entry}: fonts_en.swf {fontsError}; the menu falls back.";
}

public interface ISwfDecoder<out T> where T : class
{
    T? Decode(byte[] bytes);
}
