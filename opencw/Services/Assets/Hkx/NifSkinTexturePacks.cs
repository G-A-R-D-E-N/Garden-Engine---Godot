namespace OpenCommonwealth.Services.Hkx;

using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Materials.OpenPbr;

internal static class NifSkinTexturePacks
{
    internal const string PackPrefix = "skintex_";
    internal const string StampSuffix = ".src";
    private static readonly string[] Kinds = [".stex", ".res"];
    private static readonly ConcurrentDictionary<string, object> PackLocks = new(StringComparer.OrdinalIgnoreCase);

    private static object LockForPack(string packAbs) =>
        PackLocks.GetOrAdd(Path.GetFullPath(packAbs), static _ => new object());

    internal readonly record struct TexturePack(string PackAbs, string Entry, string MountPrefix)
    {
        public string VirtualPath(string ext) => MountPrefix + Entry + ext;
    }

    internal static string PackFileName(string entry) =>
        PackPrefix + GpakArchiveInspector.Fnv1a64(Encoding.UTF8.GetBytes(entry)).ToString("x16", CultureInfo.InvariantCulture) + GpakCacheDiscovery.Extension;

    internal static TexturePack? Locate(string outDirAbs, string key)
    {
        string root = AssetCachePaths.Root;
        string rootAbs = Path.GetFullPath(ProjectSettings.GlobalizePath(root));
        string baseAbs = Path.GetFullPath(Path.Combine(outDirAbs, "textures", key));
        if (!AssetCachePaths.IsInside(rootAbs, baseAbs))
        {
            GD.PushError($"[NifSkinTexturePacks] '{baseAbs}' is not under the asset cache '{root}'.");
            return null;
        }
        string entry = Path.GetRelativePath(rootAbs, baseAbs).Replace('\\', '/').ToLowerInvariant();
        return new TexturePack(Path.Combine(rootAbs, PackFileName(entry)), entry, GpakCacheMounts.NormalizeMountPrefix(root));
    }

    internal static string? ReadStamp(TexturePack pack) =>
        GpakArchiveInspector.LegacyChunkCleared(pack.PackAbs, pack.Entry + Kinds[0], pack.Entry + Kinds[1])
        && GpakArchiveInspector.TryReadRawEntry(pack.PackAbs, pack.Entry + StampSuffix) is { } bytes
            ? Encoding.UTF8.GetString(bytes)
            : null;

    internal static Texture2D? Load(TexturePack pack, bool replace = false)
    {
        if (!GpakCacheMounts.MountPack(pack.PackAbs, pack.MountPrefix))
            return null;
        foreach (string ext in Kinds)
        {
            if (!GpakArchiveInspector.HasEntry(pack.PackAbs, pack.Entry + ext))
                continue;
            var mode = replace ? ResourceLoader.CacheMode.Replace : ResourceLoader.CacheMode.Reuse;
            return ResourceLoader.Load<Texture2D>(pack.VirtualPath(ext), "", mode);
        }
        return null;
    }

    internal static string? SaveImage(TexturePack pack, Image image, string key, string? stamp, out Texture2D? loaded)
    {
        loaded = null;
        if (!StreamedTextureLoader.TrySerializeStex(image, key, out var bytes))
        {
            using var fallbackTex = ImageTexture.CreateFromImage(image);
            return Save(pack, fallbackTex, key, stamp, out loaded);
        }
        Error err;
        lock (LockForPack(pack.PackAbs))
        {
            err = Write(pack, ".stex", bytes, stamp);
        }
        if (err != Error.Ok)
            return err.ToString();
        loaded = Load(pack, replace: true);
        return loaded == null ? "the written pack did not load" : null;
    }

    internal static string? Save(TexturePack pack, Texture2D tex, string key, string? stamp, out Texture2D? loaded)
    {
        loaded = null;
        string ext = ".stex";
        if (!StreamedTextureLoader.TrySerializeStex(tex, key, out var bytes))
        {
            ext = ".res";
            if (SerializeResource(tex, out bytes) is { } why)
                return why;
        }
        Error err;
        lock (LockForPack(pack.PackAbs))
        {
            err = Write(pack, ext, bytes, stamp);
        }
        if (err != Error.Ok)
            return err.ToString();
        loaded = Load(pack, replace: true);
        return loaded == null ? "the written pack did not load" : null;
    }

    private static string? SerializeResource(Texture2D tex, out byte[] bytes)
    {
        bytes = [];
        string scratchDir = Path.Combine(Path.GetTempPath(), "OCSkinTex_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(scratchDir);
            string scratch = Path.Combine(scratchDir, "texture.res");
            Error err = ProcessRunner.WhileNoProcessStarts(() => ResourceSaver.Save(tex, scratch, ResourceSaver.SaverFlags.Compress));
            if (err != Error.Ok)
                return err.ToString();
#pragma warning disable GRD004 // own saved texture resource
            bytes = File.ReadAllBytes(scratch);
#pragma warning restore GRD004
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
        finally
        {
            try { Directory.Delete(scratchDir, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                GD.PushWarning($"[NifSkinTexturePacks] could not remove '{scratchDir}': {ex.Message}");
            }
        }
    }

    private static Error Write(TexturePack pack, string ext, byte[] bytes, string? stamp)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(pack.PackAbs)!);
        using var writer = new GpakWriter();
        Error err = writer.Open(pack.PackAbs, 0L, pack.MountPrefix, isDelta: false);
        if (err != Error.Ok)
            return err;
        err = writer.AddBytes(pack.Entry + ext, bytes, GpakWriter.CompressionMode.Zstd);
        if (err == Error.Ok && stamp != null)
            err = writer.AddBytes(pack.Entry + StampSuffix, Encoding.UTF8.GetBytes(stamp), GpakWriter.CompressionMode.Raw);
        if (err == Error.Ok)
            err = writer.Finish();
        if (err != Error.Ok)
        {
            writer.Abort();
            return err;
        }
        return GpakCacheMounts.RetireLegacyChunk(pack.PackAbs, pack.Entry + Kinds[0], pack.Entry + Kinds[1]);
    }
}
