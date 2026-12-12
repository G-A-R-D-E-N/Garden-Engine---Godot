using System;
using System.Collections.Generic;
using System.IO;

namespace OpenCommonwealth;

public static class CachePathCase
{
    private sealed record Listing(DateTime Stamp, DateTime ReadAt, Dictionary<string, string> Names)
    {
        public HashSet<string> Assumed { get; } = [];
    }

    public const string UserRoot = "user://garden/cache";

    public const string ProjectRoot = "res://Converted";

    public static int Listed { get; private set; }

    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);

    public static TimeSpan RelistWindow { get; set; } = TimeSpan.FromSeconds(1);

    private static readonly Dictionary<string, Listing> Listings = new(StringComparer.Ordinal);
    private static readonly object Gate = new();

    public static void Reset()
    {
        lock (Gate)
        {
            Listings.Clear();
            Listed = 0;
        }
    }

    public static string Spell(string rootAbs, string relative) =>
        Canonical(rootAbs, relative.Split('/', '\\')[0].Equals("meshes", StringComparison.OrdinalIgnoreCase) ? relative.ToLowerInvariant() : relative);

    public static string Canonical(string rootAbs, string relative)
    {
        var parts = relative.Replace('\\', '/').Split('/');
        string dir = rootAbs;
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0 || parts[i] is "." or "..") continue;
            if (Find(dir, parts[i]) is not { } actual) return string.Join('/', parts);
            parts[i] = actual;
            dir = Path.Combine(dir, actual);
        }
        return string.Join('/', parts);
    }

    private static string? Find(string dir, string name)
    {
        string key = name.ToLowerInvariant();
        lock (Gate)
        {
            if (!Listings.TryGetValue(dir, out var listing))
            {
                if (!Directory.Exists(dir)) return null;
                Listings[dir] = listing = Read(dir);
            }
            else if (!(listing.Names.ContainsKey(key) && !listing.Assumed.Contains(key)) && DateTime.UtcNow - listing.ReadAt >= RelistWindow)
            {
                if (!Directory.Exists(dir)) { Listings.Remove(dir); return null; }
                if (Directory.GetLastWriteTimeUtc(dir) != listing.Stamp || listing.ReadAt - listing.Stamp < Settle) Listings[dir] = listing = Read(dir);
                else Listings[dir] = listing = listing with { ReadAt = DateTime.UtcNow };
            }
            if (listing.Names.TryGetValue(key, out var actual)) return actual;
            listing.Names[key] = name;
            listing.Assumed.Add(key);
            return name;
        }
    }

    private static Listing Read(string dir)
    {
        Listed++;
        DateTime stamp = Directory.GetLastWriteTimeUtc(dir);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
        {
            string actual = Path.GetFileName(entry);
            names.TryAdd(actual.ToLowerInvariant(), actual);
        }
        return new Listing(stamp, DateTime.UtcNow, names);
    }
}
