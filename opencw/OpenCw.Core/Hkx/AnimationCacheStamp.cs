using OpenCommonwealth.Core.Ba2;

namespace OpenCommonwealth.Core.Hkx;

public static class AnimationCacheStamp
{
    public const int ConverterRevision = 2;

    public static string SkeletonKey(byte[] skeletonBytes) => HkxHashes.Of(skeletonBytes, 16);

    public static string For(Ba2ScanIdentity archive, string entryPath, string skeletonKey, byte[] clipBytes)
    {
        string normEntry = entryPath.Replace('\\', '/').ToLowerInvariant();
        string archiveKey = $"{archive.ArchivePath}|{archive.Length}|{archive.LastWriteTicksUtc}|{archive.Digest}";
        return HkxHashes.OfText($"v{ConverterRevision}|{archiveKey}|{normEntry}|{skeletonKey}|{HkxHashes.Of(clipBytes, 16)}", 16);
    }
}
