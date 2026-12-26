using System;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.PipBoy.Games;

public static class HolotapeGames
{
    public const int Count = 5;

    public static HolotapeGame Create(int index, Random random) => index switch
    {
        0 => new CableCrawler(random),
        1 => new RivetRain(random),
        2 => new BreakerBoard(random),
        3 => new RelayEcho(random),
        _ => new PressureValve(random),
    };

    public static int IndexFor(IRecordReader? records, string? program)
    {
        var wanted = Clean(program);
        if (records is not null)
        {
            var at = records.Winners(PipBoyHolotape.Signature)
                .Where(id => records.Scalar(id, PipBoyHolotape.TypePath)?.Trim() == "2")
                .Select(id => Clean(records.Scalar(id, PipBoyHolotape.ProgramPath)))
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToList()
                .IndexOf(wanted);
            if (at >= 0)
                return at % Count;
        }
        return (int)(Hash(wanted) % Count);
    }

    private static string Clean(string? program) =>
        (program ?? string.Empty).Trim('\0', ' ', '\t', '\r', '\n').ToUpperInvariant();

    private static uint Hash(string text)
    {
        var hash = 2166136261u;
        foreach (var letter in text)
            hash = unchecked((hash ^ letter) * 16777619u);
        return hash;
    }
}
