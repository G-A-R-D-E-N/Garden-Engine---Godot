using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpenCommonwealth.Core.Ba2;

public interface IFlatOutputInventory
{
    string? RecordedOwner(string destination);
    bool DestinationExists(string destination);
}

public sealed class FlatOutputNames
{
    private readonly Dictionary<string, string> _ownerByDestination = new(StringComparer.OrdinalIgnoreCase);
    private readonly IFlatOutputInventory? _inventory;

    public FlatOutputNames(IFlatOutputInventory? inventory = null) => _inventory = inventory;
    public IReadOnlyDictionary<string, string> Owners => _ownerByDestination;

    public static string UnderAbsolute(string targetRes, string targetAbs, string destination)
    {
        string root = targetRes.Replace('\\', '/').TrimEnd('/');
        string normal = destination.Replace('\\', '/');
        if (!normal.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase) || $"/{normal}/".Contains("/../"))
            throw new ArgumentException($"'{destination}' is not under '{targetRes}'", nameof(destination));
        return Path.Combine(targetAbs, normal.Substring(root.Length).TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
    }
    public string Claim(string destination, string source)
    {
        string normSource = source.Replace('\\', '/').ToLowerInvariant();
        string? owner = OwnerOf(destination);
        if (owner == null && _inventory?.DestinationExists(destination) != true)
        {
            _ownerByDestination[destination] = normSource;
            return destination;
        }
        if (owner == normSource) return destination;
        string directory = destination.Substring(0, destination.LastIndexOf('/') + 1);
        string stem = Path.GetFileNameWithoutExtension(destination);
        string extension = Path.GetExtension(destination);
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normSource)).AsSpan(0, 4));
        string candidate = $"{directory}{stem}_{hash}{extension}";
        for (int n = 2; ; n++)
        {
            var other = OwnerOf(candidate);
            if (other == normSource || other is null && _inventory?.DestinationExists(candidate) != true) break;
            candidate = $"{directory}{stem}_{hash}_{n}{extension}";
        }
        _ownerByDestination[candidate] = normSource;
        return candidate;
    }
    private string? OwnerOf(string destination)
    {
        if (_ownerByDestination.TryGetValue(destination, out string? owner)) return owner;
        owner = _inventory?.RecordedOwner(destination)?.Replace('\\', '/').ToLowerInvariant();
        if (owner != null) _ownerByDestination[destination] = owner;
        return owner;
    }
}

public static class FlatOwnerLedger
{
    public static Dictionary<string, string> Load(string path)
    {
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) is { } stored)
                foreach (var (destination, source) in stored) owners[destination] = source;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        return owners;
    }
    public static void Save(string path, IReadOnlyDictionary<string, string> claimed)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var gate = Lock($"{path}.lock");
        var owners = Load(path);
        foreach (var (destination, source) in claimed) owners[destination] = source;
        string staged = $"{path}.{Environment.ProcessId}.tmp";
        File.WriteAllText(staged, JsonSerializer.Serialize(owners));
        File.Move(staged, path, true);
    }
    private static FileStream Lock(string lockPath)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException e) when (attempt < 200 && e is not (DirectoryNotFoundException or PathTooLongException)) { System.Threading.Thread.Sleep(25); }
        }
    }
}
