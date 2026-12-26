using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Hkx;

namespace OpenCommonwealth;

internal static class PlayerRigClipBaker
{
    internal static bool ClipsCurrent(string clipDir, string firstPersonClipDir, string? stamp) =>
        MarkerIsCurrent(ProjectSettings.GlobalizePath(clipDir + ConvertCacheProbe.ClipsMarker), stamp)
        && (clipDir != firstPersonClipDir || MarkerIsCurrent(WeaponMarkerPath(clipDir), stamp));

    internal static string WeaponMarkerPath(string clipDir) =>
        ProjectSettings.GlobalizePath(PlayerWeaponClipResolver.ResolveClipDir(clipDir, "") + ConvertCacheProbe.WeaponsMarker);

    internal static bool BakeWeaponFolders(byte[] skeletonFile, string h2hPrefix, string h2hClipDir, string? stamp)
    {
        CleanStaleWeaponClips(h2hClipDir, null);
        string weaponMarker = WeaponMarkerPath(h2hClipDir);
        string root = h2hPrefix[..(h2hPrefix.Length - "h2h/".Length)];
        var folders = PlayerWeaponClipResolver.WeaponFolderNames(TextureService.ListSessionFiles(root, ".hkx"), root);
        bool clean = true;
        foreach (string folder in folders)
        {
            string dir = PlayerWeaponClipResolver.ResolveClipDir(h2hClipDir, folder);
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(dir));
            try { BakeClips(skeletonFile, root + folder + "/", dir, [], false, stamp); }
            catch (InvalidDataException ex) { GD.PrintErr($"[PlayerRigBaker] weapon folder {folder}: {ex.Message}"); clean = false; }
            clean &= MarkerIsCurrent(ProjectSettings.GlobalizePath(dir + ConvertCacheProbe.ClipsMarker), stamp);
        }
        GD.Print($"[PlayerRigBaker] Baked {folders.Count} first-person weapon clip folders: {string.Join(", ", folders)}.");
        if (!clean || stamp == null) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(weaponMarker)!);
        File.WriteAllText(weaponMarker, stamp);
        return true;
    }

    // Keeps folders already baked for keepStamp; a null stamp removes every weapon folder.
    internal static void CleanStaleWeaponClips(string h2hClipDir, string? keepStamp)
    {
        string weaponMarker = WeaponMarkerPath(h2hClipDir);
        if (File.Exists(weaponMarker) && !MarkerIsCurrent(weaponMarker, keepStamp)) File.Delete(weaponMarker);
        string h2hAbs = ProjectSettings.GlobalizePath(PlayerWeaponClipResolver.ResolveClipDir(h2hClipDir, "")).TrimEnd('/', '\\');
        string? animRoot = Path.GetDirectoryName(h2hAbs);
        if (string.IsNullOrEmpty(animRoot) || !Directory.Exists(animRoot)) return;
        foreach (string subDir in Directory.EnumerateDirectories(animRoot))
        {
            if (string.Equals(Path.GetFileName(subDir), "h2h", StringComparison.OrdinalIgnoreCase)) continue;
            string marker = Path.Combine(subDir, ConvertCacheProbe.ClipsMarker);
            if (MarkerIsCurrent(marker, keepStamp)) continue;
            foreach (string res in Directory.EnumerateFiles(subDir, "*.res")) File.Delete(res);
            if (File.Exists(marker)) File.Delete(marker);
        }
    }

    internal static string? ClipResName(string entry, string prefix) =>
        entry.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && entry.IndexOf('/', prefix.Length) < 0
            ? Path.GetFileNameWithoutExtension(entry).ToLowerInvariant() + ".res" : null;

    internal static bool MarkerIsCurrent(string marker, string? stamp)
    {
        try { return stamp != null && File.Exists(marker) && File.ReadAllText(marker) == stamp; }
        catch (IOException) { return false; }
    }

    internal static string? ClipFailure(IEnumerable<string> core, bool allRequired, ICollection<string> saved, IReadOnlyCollection<string> failed)
    {
        var missing = core.Where(c => !saved.Contains(c)).ToList();
        if (missing.Count > 0) return $"core clip(s) {string.Join(", ", missing)} did not convert; the player would not animate.";
        return allRequired && failed.Count > 0 ? $"{failed.Count} clip(s) did not convert and every clip here is required: {string.Join(", ", failed)}" : null;
    }

    internal static void BakeClips(byte[] skeletonFile, string prefix, string clipDir, string[] core, bool allRequired, string? stamp)
    {
        string marker = ProjectSettings.GlobalizePath(clipDir + ConvertCacheProbe.ClipsMarker);
        if (File.Exists(marker)) File.Delete(marker);
        string[] boneNames = RadicleHkxPlain.Skeleton(skeletonFile).BoneNames;
        var saved = new HashSet<string>(StringComparer.Ordinal);
        var failed = new List<string>();
        var pending = new List<(NativeClipFiles.ClipFile File, string Rel, string Name)>();
        long pendingBytes = 0;
        void Flush()
        {
            if (pending.Count == 0) return;
            string?[] errors;
            try { errors = NativeClipFiles.Save(pending.Select(p => p.File).ToList()); }
            catch (Exception e) when (e is InvalidDataException or IOException) { errors = Enumerable.Repeat<string?>(e.Message, pending.Count).ToArray(); }
            for (int i = 0; i < pending.Count; i++)
            {
                if (errors[i] is { } error) { GD.PrintErr($"[PlayerRigBaker] {pending[i].Rel}: {error}"); failed.Add(pending[i].Rel); }
                else saved.Add(pending[i].Name);
            }
            pending.Clear();
            pendingBytes = 0;
        }
        foreach (var rel in TextureService.ListSessionFiles(prefix, ".hkx").Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (ClipResName(rel, prefix) is not { } name) continue;
            try
            {
                var plain = RadicleHkxPlain.Clip(skeletonFile, Ba2ExtractorService.ReadEntry(rel), false);
                pending.Add((new NativeClipFiles.ClipFile(ProjectSettings.GlobalizePath(clipDir + name), plain, boneNames), rel, name));
                pendingBytes += NativeClipFiles.EstimateBytes(plain);
            }
            catch (Exception ex) { GD.PrintErr($"[PlayerRigBaker] {rel}: {ex.Message}"); failed.Add(rel); }
            if (pendingBytes > NativeClipFiles.BatchBudgetBytes) Flush();
        }
        Flush();
        if (failed.Count > 0) GD.PrintErr($"[PlayerRigBaker] {failed.Count} clip(s) under {prefix} failed to convert: {string.Join(", ", failed)}");
        if (ClipFailure(core, allRequired, saved, failed) is { } why) throw new InvalidDataException($"{prefix}: {why}");
        if (failed.Count > 0) return;
        if (stamp == null) { GD.PrintErr($"[PlayerRigBaker] The load-order stamp could not be computed; {clipDir} gets no {ConvertCacheProbe.ClipsMarker} marker."); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        File.WriteAllText(marker, stamp);
        GD.Print($"[PlayerRigBaker] Saved {saved.Count} clips from {prefix} to {clipDir}.");
    }
}
