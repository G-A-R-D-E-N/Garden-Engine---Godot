namespace OpenCommonwealth.Services.Papyrus.Vm
{
using System;
using System.Collections.Generic;
using System.Security.Cryptography;

public static class VanillaScriptOverrideGate
{
    public static string ComputeSha256Hex(ReadOnlySpan<byte> pexBytes) =>
        Convert.ToHexString(SHA256.HashData(pexBytes));

    public static HashSet<string> NormalizeHashes(IEnumerable<string> allowedVanillaHashes)
    {
        ArgumentNullException.ThrowIfNull(allowedVanillaHashes);
        var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in allowedVanillaHashes)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            normalized.Add(raw.Trim());
        }
        if (normalized.Count == 0)
            throw new ArgumentException("a vanilla override requires at least one allowed SHA-256 hash", nameof(allowedVanillaHashes));
        return normalized;
    }

    public static bool IsAllowed(string? activeSha256Hex, IReadOnlySet<string> allowedVanillaHashes)
    {
        if (string.IsNullOrWhiteSpace(activeSha256Hex) || allowedVanillaHashes is null || allowedVanillaHashes.Count == 0)
            return false;
        return allowedVanillaHashes.Contains(activeSha256Hex.Trim());
    }

    public static bool ShouldUseOverride(ReadOnlySpan<byte> pexBytes, IReadOnlySet<string> allowedVanillaHashes)
    {
        if (pexBytes.IsEmpty || allowedVanillaHashes is null || allowedVanillaHashes.Count == 0)
            return false;
        return IsAllowed(ComputeSha256Hex(pexBytes), allowedVanillaHashes);
    }
}
}
