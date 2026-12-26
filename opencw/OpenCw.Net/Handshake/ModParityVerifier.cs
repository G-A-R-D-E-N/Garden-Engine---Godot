using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace OpenCommonwealth.Net.Handshake;

public readonly record struct PluginManifestEntry(
    string Name,
    long Size,
    long LastWriteUtcTicks);

public sealed record ServerModManifest(
    ushort ProtocolVersion,
    string RadicleCommit,
    string PluginsHash,
    IReadOnlyList<PluginManifestEntry> Plugins)
{
    public static string ComputePluginsHash(IReadOnlyList<PluginManifestEntry> plugins, bool includeTimestamps = true)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        var builder = new StringBuilder(plugins.Count * 48);
        for (var i = 0; i < plugins.Count; i++)
        {
            var entry = plugins[i];
            builder.Append(i.ToString(CultureInfo.InvariantCulture));
            builder.Append(':');
            builder.Append((entry.Name ?? string.Empty).Trim().ToUpperInvariant());
            builder.Append(':');
            builder.Append(entry.Size.ToString(CultureInfo.InvariantCulture));
            if (includeTimestamps)
            {
                builder.Append(':');
                builder.Append(entry.LastWriteUtcTicks.ToString(CultureInfo.InvariantCulture));
            }
            builder.Append('\n');
        }
        var utf8 = Encoding.UTF8.GetBytes(builder.ToString());
        var hash = SHA256.HashData(utf8);
        return Convert.ToHexString(hash);
    }

    public static ServerModManifest Create(
        ushort protocolVersion,
        string radicleCommit,
        IReadOnlyList<PluginManifestEntry> plugins)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        var hash = ComputePluginsHash(plugins);
        return new ServerModManifest(protocolVersion, radicleCommit ?? string.Empty, hash, plugins);
    }
}

public enum ModParityMismatchKind
{
    ProtocolVersionMismatch,
    RadicleCommitMismatch,
    PluginsHashMismatch,
    MissingPlugin,
    ExtraPlugin,
    PluginOrderMismatch,
    PluginSizeMismatch,
    PluginTimestampMismatch,
}

public sealed record ModParityMismatch(
    ModParityMismatchKind Kind,
    string PluginName,
    string Detail);

public sealed record ModParityResult(
    bool IsMatch,
    IReadOnlyList<ModParityMismatch> Mismatches)
{
    public string FormatSummary()
    {
        if (IsMatch || Mismatches.Count == 0)
        {
            return "Mod parity verified.";
        }
        var sb = new StringBuilder();
        for (var i = 0; i < Mismatches.Count; i++)
        {
            if (i > 0)
            {
                sb.Append("; ");
            }
            var mismatch = Mismatches[i];
            sb.Append(mismatch.Kind);
            if (!string.IsNullOrEmpty(mismatch.PluginName))
            {
                sb.Append('(');
                sb.Append(mismatch.PluginName);
                sb.Append(')');
            }
            sb.Append(": ");
            sb.Append(mismatch.Detail);
        }
        return sb.ToString();
    }
}

public static class ModParityVerifier
{
    public static ModParityResult Verify(
        ServerModManifest local,
        ServerModManifest remote,
        bool checkTimestamps = true)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(remote);

        var mismatches = new List<ModParityMismatch>();

        if (local.ProtocolVersion != remote.ProtocolVersion)
        {
            mismatches.Add(new ModParityMismatch(
                ModParityMismatchKind.ProtocolVersionMismatch,
                string.Empty,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"local protocol {local.ProtocolVersion} does not match remote protocol {remote.ProtocolVersion}")));
        }

        if (!string.Equals(local.RadicleCommit ?? string.Empty, remote.RadicleCommit ?? string.Empty, StringComparison.OrdinalIgnoreCase))
        {
            mismatches.Add(new ModParityMismatch(
                ModParityMismatchKind.RadicleCommitMismatch,
                string.Empty,
                $"local Radicle pin '{local.RadicleCommit}' does not match remote '{remote.RadicleCommit}'"));
        }

        var localPlugins = local.Plugins ?? Array.Empty<PluginManifestEntry>();
        var remotePlugins = remote.Plugins ?? Array.Empty<PluginManifestEntry>();

        var localByName = new Dictionary<string, (int Index, PluginManifestEntry Entry)>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < localPlugins.Count; i++)
        {
            var entry = localPlugins[i];
            var normalized = (entry.Name ?? string.Empty).Trim();
            localByName[normalized] = (i, entry);
        }

        var remoteByName = new Dictionary<string, (int Index, PluginManifestEntry Entry)>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < remotePlugins.Count; i++)
        {
            var entry = remotePlugins[i];
            var normalized = (entry.Name ?? string.Empty).Trim();
            remoteByName[normalized] = (i, entry);
        }

        for (var i = 0; i < remotePlugins.Count; i++)
        {
            var remoteEntry = remotePlugins[i];
            var normalized = (remoteEntry.Name ?? string.Empty).Trim();
            if (!localByName.TryGetValue(normalized, out var localInfo))
            {
                mismatches.Add(new ModParityMismatch(
                    ModParityMismatchKind.MissingPlugin,
                    normalized,
                    $"required plugin '{normalized}' is missing locally"));
                continue;
            }

            if (localInfo.Index != i)
            {
                mismatches.Add(new ModParityMismatch(
                    ModParityMismatchKind.PluginOrderMismatch,
                    normalized,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"plugin '{normalized}' load order index is {localInfo.Index} locally vs {i} remotely")));
            }

            if (localInfo.Entry.Size != remoteEntry.Size)
            {
                mismatches.Add(new ModParityMismatch(
                    ModParityMismatchKind.PluginSizeMismatch,
                    normalized,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"plugin '{normalized}' size is {localInfo.Entry.Size} bytes locally vs {remoteEntry.Size} bytes remotely")));
            }

            if (checkTimestamps && localInfo.Entry.LastWriteUtcTicks != remoteEntry.LastWriteUtcTicks)
            {
                mismatches.Add(new ModParityMismatch(
                    ModParityMismatchKind.PluginTimestampMismatch,
                    normalized,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"plugin '{normalized}' timestamp is {localInfo.Entry.LastWriteUtcTicks} locally vs {remoteEntry.LastWriteUtcTicks} remotely")));
            }
        }

        for (var i = 0; i < localPlugins.Count; i++)
        {
            var localEntry = localPlugins[i];
            var normalized = (localEntry.Name ?? string.Empty).Trim();
            if (!remoteByName.ContainsKey(normalized))
            {
                mismatches.Add(new ModParityMismatch(
                    ModParityMismatchKind.ExtraPlugin,
                    normalized,
                    $"local plugin '{normalized}' is not present on remote"));
            }
        }

        var hasHashValues = !string.IsNullOrEmpty(local.PluginsHash) || !string.IsNullOrEmpty(remote.PluginsHash);
        if (checkTimestamps)
        {
            if (hasHashValues && !string.Equals(local.PluginsHash ?? string.Empty, remote.PluginsHash ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            {
                mismatches.Add(new ModParityMismatch(
                    ModParityMismatchKind.PluginsHashMismatch,
                    string.Empty,
                    $"local plugins hash '{local.PluginsHash}' does not match remote '{remote.PluginsHash}'"));
            }
        }
        else if (localPlugins.Count > 0 || remotePlugins.Count > 0)
        {
            var localNoTsHash = ServerModManifest.ComputePluginsHash(localPlugins, includeTimestamps: false);
            var remoteNoTsHash = ServerModManifest.ComputePluginsHash(remotePlugins, includeTimestamps: false);
            if (!string.Equals(localNoTsHash, remoteNoTsHash, StringComparison.OrdinalIgnoreCase))
            {
                mismatches.Add(new ModParityMismatch(
                    ModParityMismatchKind.PluginsHashMismatch,
                    string.Empty,
                    $"local plugins hash '{localNoTsHash}' does not match remote '{remoteNoTsHash}'"));
            }
        }
        else if (hasHashValues && !string.Equals(local.PluginsHash ?? string.Empty, remote.PluginsHash ?? string.Empty, StringComparison.OrdinalIgnoreCase))
        {
            mismatches.Add(new ModParityMismatch(
                ModParityMismatchKind.PluginsHashMismatch,
                string.Empty,
                $"local plugins hash '{local.PluginsHash}' does not match remote '{remote.PluginsHash}'"));
        }

        return new ModParityResult(mismatches.Count == 0, mismatches);
    }
}
