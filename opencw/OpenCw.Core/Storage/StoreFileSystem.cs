using System;
using System.IO;
using Microsoft.Win32.SafeHandles;

namespace OpenCommonwealth.Core;

public interface IRandomAccessFile : IDisposable
{
    long Length { get; }
    int Read(Span<byte> buffer, long offset);
}

public interface IStoreFileReader
{
    bool Exists(string relativeName);
    long GetLength(string relativeName);
    byte[] ReadAllBytes(string relativeName);
    Stream OpenReadStream(string relativeName);
    IRandomAccessFile OpenRandomAccess(string relativeName);
    IReadOnlyList<string> ListFiles(string relativeSubdir, string extension);
}

public static class RandomAccessFileExtensions
{
    public static void ReadExactlyAt(this IRandomAccessFile file, long offset, Span<byte> buffer, string what)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = file.Read(buffer[total..], offset + total);
            if (read <= 0)
                throw new EndOfStreamException($"{what}: read {total} of {buffer.Length} bytes");
            total += read;
        }
    }
}

public sealed class DiskRandomAccessFile : IRandomAccessFile
{
    private readonly SafeFileHandle _handle;

    public DiskRandomAccessFile(string path, FileOptions options = FileOptions.RandomAccess)
    {
        _handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, options);
        Length = RandomAccess.GetLength(_handle);
    }

    public long Length { get; }

    public int Read(Span<byte> buffer, long offset) => RandomAccess.Read(_handle, buffer, offset);

    public void Dispose() => _handle.Dispose();
}

public sealed class DiskStoreFileReader : IStoreFileReader
{
    public DiskStoreFileReader(string dir)
    {
        Directory = dir;
    }

    public string Directory { get; }

    public bool Exists(string relativeName) => File.Exists(Resolve(relativeName));

    public long GetLength(string relativeName)
    {
        string path = Resolve(relativeName);
        return File.Exists(path) ? new FileInfo(path).Length : -1;
    }

    public byte[] ReadAllBytes(string relativeName) => File.ReadAllBytes(Resolve(relativeName));

    public Stream OpenReadStream(string relativeName) =>
        new FileStream(Resolve(relativeName), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);

    public IRandomAccessFile OpenRandomAccess(string relativeName) => new DiskRandomAccessFile(Resolve(relativeName));

    public IReadOnlyList<string> ListFiles(string relativeSubdir, string extension)
    {
        string sub = Path.Combine(Directory, relativeSubdir);
        if (!System.IO.Directory.Exists(sub))
            return [];
        var matches = new List<string>();
        string prefix = relativeSubdir.Replace('\\', '/').TrimEnd('/');
        foreach (string file in System.IO.Directory.EnumerateFiles(sub, "*" + extension, SearchOption.TopDirectoryOnly))
        {
            string name = Path.GetFileName(file);
            if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                continue;
            matches.Add(prefix.Length == 0 ? name : $"{prefix}/{name}");
        }
        matches.Sort(StringComparer.OrdinalIgnoreCase);
        return matches;
    }

    private string Resolve(string relativeName) => Path.Combine(Directory, relativeName);
}
