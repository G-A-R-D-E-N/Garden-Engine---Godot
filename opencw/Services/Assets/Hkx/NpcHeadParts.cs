using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth;

public static class NpcHeadParts
{
    // Constraint: record-named textures stay .dds asset paths; the resolver would also read host paths and materials.
    public static string AssetTexturePath(string path)
    {
        var rel = path.Replace('\\', '/').Trim().TrimStart('/');
        if (!rel.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) || !IsSafeEntry(rel)) return "";
        return rel.StartsWith("textures/", StringComparison.OrdinalIgnoreCase) ? rel : "textures/" + rel;
    }

    public static bool IsSafeEntry(string entry) =>
        entry.Length > 0 && !Path.IsPathRooted(entry) && !entry.Contains(':') && !entry.Split('/', '\\').Contains("..");

    public static string NormalizeMeshEntry(string modelPath)
    {
        var normalized = modelPath.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
        if (normalized.Length == 0) return string.Empty;
        return normalized.StartsWith("meshes/", StringComparison.Ordinal) ? normalized : "meshes/" + normalized;
    }

    public static List<string> ResolveEntries(
        RadicleEnvironment env,
        Record npcRecord,
        NpcVisual visual,
        ushort level,
        ulong seed,
        Func<string, bool> entryExists,
        Action<string>? onUnsafeEntry = null)
    {
        var entries = new List<string>();
        var seenEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var part in visual.Parts)
        {
            if (!IsSafeEntry(part.MeshEntry))
            {
                onUnsafeEntry?.Invoke(part.MeshEntry);
                continue;
            }

            if (part.Source != NpcVisualSource.FaceGen || entryExists(part.MeshEntry))
            {
                AddUnique(entries, seenEntries, part.MeshEntry);
                continue;
            }

            foreach (var fallback in ResolveFallbackHeadEntries(env, npcRecord, visual, level, seed))
            {
                if (!IsSafeEntry(fallback))
                {
                    onUnsafeEntry?.Invoke(fallback);
                    continue;
                }
                AddUnique(entries, seenEntries, fallback);
            }
        }

        return entries;
    }

    public static IReadOnlyList<string> ResolveFallbackHeadEntries(
        RadicleEnvironment env,
        Record npcRecord,
        NpcVisual visual,
        ushort level,
        ulong seed)
    {
        NpcFaceGen faceGen;
        try { faceGen = env.NpcFaceGen(npcRecord, level, seed); }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException)
        {
            return Array.Empty<string>();
        }

        var entries = new List<string>();
        var seenEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var part in faceGen.HeadParts)
        {
            var normalized = NormalizeMeshEntry(part.ModelEntry);
            if (normalized.Length > 0) AddUnique(entries, seenEntries, normalized);
        }

        return entries;
    }

    public static string? ResolveDisplayName(RadicleEnvironment env, StringTables? strings, FormKey key)
    {
        if (env.Winner(key) is not { } record) return null;
        if (env.Info(record).Signature == "NPC_")
        {
            var source = env.NpcTemplateSource(record, Radicle.Interop.Native.NpcTemplateSlot.BaseData);
            if (source.Reason is Radicle.Interop.Native.NpcTemplateReason.Own or Radicle.Interop.Native.NpcTemplateReason.TemplateNpc
                && env.Winner(source.Source) is { } owner
                && ReadFullName(env, strings, owner) is { Length: > 0 } ownerName)
            {
                return ownerName;
            }
        }
        return ReadFullName(env, strings, record);
    }

    public static bool IsInternalNodeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var trimmed = name.Trim();
        return trimmed.EndsWith("_esm", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith("_esp", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith("_esl", StringComparison.OrdinalIgnoreCase);
    }

    public static Func<FormKey, TextureSetInfo?> TextureSetReader(RadicleEnvironment env) =>
        key => env.Winner(key) is { } record && env.Info(record).Signature == "TXST" ? env.TextureSet(record) : null;

    public static float[]? ResolveHairTint(ICharGenRecordDoorway doorway, FormKey npcKey) =>
        HairTintFromColorForm(doorway.ReadNpcHairColor(npcKey), doorway.HairRampColour);

    public static float[]? HairTintFromColorForm(ColorForm? color, Func<float, float[]?>? hairRamp)
    {
        if (color == null) return null;
        if (color.IsRemappingIndex) return float.IsFinite(color.RemappingIndex) ? hairRamp?.Invoke(color.RemappingIndex) : null;
        if (color.Rgba is not { Length: >= 3 } rgba) return null;
        if (rgba[0] == 0 && rgba[1] == 0 && rgba[2] == 0) return null;
        return new[] { rgba[0] / 255f, rgba[1] / 255f, rgba[2] / 255f, 1f };
    }

    private static string? ReadFullName(RadicleEnvironment env, StringTables? strings, Record record)
    {
        string? name = strings?.ResolveName(record) is { } bytes ? DecodeNameBytes(bytes) : env.Info(record).NameText;
        if (!string.IsNullOrWhiteSpace(name)) return name.Trim();
        return ReadShortName(env, strings, record);
    }

    private static string? ReadShortName(RadicleEnvironment env, StringTables? strings, Record record)
    {
        var shortName = env.ShortName(record);
        if (shortName.Kind == Radicle.Interop.Native.NameKind.Inline)
            return !string.IsNullOrWhiteSpace(shortName.Text) ? shortName.Text.Trim() : null;
        if (shortName.Kind == Radicle.Interop.Native.NameKind.StringId && strings != null && shortName.StringId != 0)
        {
            var info = env.Info(record);
            return strings.Lookup(info.PluginIndex, StringTables.SourceFor(info.Signature, "SHRT"), shortName.StringId) is { } bytes
                && DecodeNameBytes(bytes).Trim() is { Length: > 0 } localized
                ? localized
                : null;
        }
        return null;
    }

    private static string DecodeNameBytes(byte[] bytes)
    {
        int len = Array.IndexOf(bytes, (byte)0);
        if (len < 0) len = bytes.Length;
        return len == 0 ? string.Empty : Encoding.UTF8.GetString(bytes, 0, len);
    }

    private static void AddUnique(List<string> entries, HashSet<string> seen, string entry)
    {
        if (seen.Add(entry)) entries.Add(entry);
    }
}
