using System;

namespace OpenCommonwealth.Services;

public static class PlacedLocationRule
{
    public static bool InLocation(bool inCellLocation, string? directLocation, Func<string, bool> isWantedLocation) =>
        string.IsNullOrEmpty(directLocation) ? inCellLocation : isWantedLocation(directLocation);
}
