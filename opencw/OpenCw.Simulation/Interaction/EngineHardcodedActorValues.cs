namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Globalization;
public static class EngineHardcodedActorValues
{
#pragma warning disable GRD007 // engine-hardcoded AVIF forms, no ESM record (Mutagen.Bethesda.FormKeys Fallout4/ActorValueInformationHardcoded.cs lines 10, 11, 14: https://github.com/Mutagen-Modding/Mutagen.Bethesda.FormKeys/blob/release/Mutagen.Bethesda.FormKeys.Fallout4/Fallout4/ActorValueInformationHardcoded.cs)
    private static readonly (string Name, uint Id)[] Forms = [("Aggression", 0x2BC), ("Confidence", 0x2BD), ("Assistance", 0x2C1)];
#pragma warning restore GRD007

    public static string? KeyOf(string editorId)
    {
        foreach (var (name, id) in Forms)
            if (name.Equals(editorId, StringComparison.OrdinalIgnoreCase)) return $"{id:X6}:{PlayerIdentity.MasterPlugin}";
        return null;
    }

    public static string? NameOf(string formKey)
    {
        var colon = formKey.IndexOf(':');
        if (colon <= 0 || !uint.TryParse(formKey.AsSpan(0, colon), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id)
            || !PlayerIdentity.MasterPlugin.Equals(formKey[(colon + 1)..], StringComparison.OrdinalIgnoreCase)) return null;
        foreach (var (name, known) in Forms)
            if (known == id) return name;
        return null;
    }
}
}
