namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Linq;

public sealed record ResourceObject(IReadOnlyDictionary<string, double> Amounts, Func<string, double> Damage, bool Produces);

public sealed record ResourceTotals(IReadOnlyDictionary<string, double> Installed, IReadOnlyDictionary<string, double> Lost)
{
    public static bool Listed(double option, bool broken, IEnumerable<string> values, Func<string, double> damage) =>
        option == 0 || (broken || values.Any(value => damage(value) > 0)) == (option == 1);

    public static ResourceTotals Of(IEnumerable<ResourceObject> objects)
    {
        var installed = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var lost = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in objects)
            foreach (var (value, amount) in item.Amounts)
            {
                if (amount == 0) continue;
                installed[value] = installed.GetValueOrDefault(value) + amount;
                lost[value] = lost.GetValueOrDefault(value)
                    + (item.Produces ? Math.Clamp(item.Damage(value), 0, Math.Max(0, amount)) : amount);
            }
        return new ResourceTotals(installed, lost);
    }
}
}
