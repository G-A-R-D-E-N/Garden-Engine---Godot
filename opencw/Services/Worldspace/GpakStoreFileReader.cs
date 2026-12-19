using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Services.Worldspace;

/// <summary>
/// Reads worldspace binary/index stores with loose-file override first and Godot VFS
/// (<see cref="Godot.FileAccess"/>, backed by mounted <c>world_&lt;name&gt;.gpak</c>) fallback.
/// Seekable <c>RAW</c> GPAK entries use O(1) OS seeks via <c>FileAccessGpak::seek()</c>.
/// </summary>
public sealed class GodotStoreFileReader : IStoreFileReader
{
    private readonly string _dirRes;
    private readonly string _dirAbs;

    public GodotStoreFileReader(string dirRes, string dirAbs)
    {
        _dirRes = dirRes.TrimEnd('/');
        _dirAbs = dirAbs;
    }

    public static GodotStoreFileReader FromResDir(string dirRes) =>
        new(dirRes, ProjectSettings.GlobalizePath(dirRes));

    public string DirRes => _dirRes;
    public string DirAbs => _dirAbs;

    public bool Exists(string relativeName) =>
        File.Exists(Abs(relativeName)) || Godot.FileAccess.FileExists(Res(relativeName));

    public long GetLength(string relativeName)
    {
        string abs = Abs(relativeName);
        if (File.Exists(abs))
            return new FileInfo(abs).Length;
        string res = Res(relativeName);
        if (!Godot.FileAccess.FileExists(res))
            return -1;
        using var file = Godot.FileAccess.Open(res, Godot.FileAccess.ModeFlags.Read);
        if (file == null)
        {
            GardenLog.Warn($"[GodotStoreFileReader] FileExists was true for '{res}' but Open failed: {Godot.FileAccess.GetOpenError()}.");
            return -1;
        }
        return (long)file.GetLength();
    }

    public byte[] ReadAllBytes(string relativeName)
    {
        string abs = Abs(relativeName);
        if (File.Exists(abs))
            return File.ReadAllBytes(abs);
        string res = Res(relativeName);
        if (!Godot.FileAccess.FileExists(res))
            throw new FileNotFoundException($"Store file not found: {res}", res);
        byte[] bytes = Godot.FileAccess.GetFileAsBytes(res);
        if (bytes.Length == 0 && Godot.FileAccess.GetOpenError() != Error.Ok)
            throw new IOException($"Could not read '{res}': {Godot.FileAccess.GetOpenError()}");
        return bytes;
    }

    public Stream OpenReadStream(string relativeName)
    {
        string abs = Abs(relativeName);
        if (File.Exists(abs))
            return new FileStream(abs, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
        string res = Res(relativeName);
        var file = Godot.FileAccess.Open(res, Godot.FileAccess.ModeFlags.Read);
        if (file == null)
            throw new FileNotFoundException($"Store file not found: {res} ({Godot.FileAccess.GetOpenError()})", res);
        return new GodotFileReadStream(file);
    }

    public IRandomAccessFile OpenRandomAccess(string relativeName)
    {
        string abs = Abs(relativeName);
        if (File.Exists(abs))
            return new DiskRandomAccessFile(abs);
        string res = Res(relativeName);
        var file = Godot.FileAccess.Open(res, Godot.FileAccess.ModeFlags.Read);
        if (file == null)
            throw new FileNotFoundException($"Store file not found: {res} ({Godot.FileAccess.GetOpenError()})", res);
        return new GodotRandomAccessFile(file);
    }

    public IReadOnlyList<string> ListFiles(string relativeSubdir, string extension)
    {
        string prefix = relativeSubdir.Replace('\\', '/').Trim('/');
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matches = new List<string>();
        CollectDiskFiles(Abs(relativeSubdir), prefix, extension, seen, matches);
        CollectGodotFiles(Res(relativeSubdir), prefix, extension, seen, matches);
        matches.Sort(StringComparer.OrdinalIgnoreCase);
        return matches;
    }

    private static void CollectDiskFiles(string dirAbs, string prefix, string extension, HashSet<string> seen, List<string> target)
    {
        if (!Directory.Exists(dirAbs))
            return;
        foreach (string file in Directory.EnumerateFiles(dirAbs, "*" + extension, SearchOption.TopDirectoryOnly))
        {
            string name = Path.GetFileName(file);
            if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                continue;
            string rel = prefix.Length == 0 ? name : $"{prefix}/{name}";
            if (seen.Add(rel))
                target.Add(rel);
        }
    }

    private static void CollectGodotFiles(string dirRes, string prefix, string extension, HashSet<string> seen, List<string> target)
    {
        if (!DirAccess.DirExistsAbsolute(dirRes))
            return;
        foreach (string name in DirAccess.GetFilesAt(dirRes))
        {
            if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                continue;
            string rel = prefix.Length == 0 ? name : $"{prefix}/{name}";
            if (seen.Add(rel))
                target.Add(rel);
        }
    }

    private string Abs(string relativeName) => Path.Combine(_dirAbs, relativeName);

    private string Res(string relativeName) => $"{_dirRes}/{relativeName.Replace('\\', '/').TrimStart('/')}";
}

internal sealed class GodotRandomAccessFile : IRandomAccessFile
{
    private readonly object _sync = new();
    private readonly Godot.FileAccess _file;
    private bool _disposed;

    public GodotRandomAccessFile(Godot.FileAccess file)
    {
        _file = file;
        Length = (long)file.GetLength();
    }

    public long Length { get; }

    public int Read(Span<byte> buffer, long offset)
    {
        if (buffer.IsEmpty || offset < 0 || offset >= Length)
            return 0;
        int toRead = (int)Math.Min(buffer.Length, Length - offset);
        byte[] chunk;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _file.Seek((ulong)offset);
            chunk = _file.GetBuffer(toRead);
        }
        if (chunk.Length == 0)
            return 0;
        int copied = Math.Min(chunk.Length, buffer.Length);
        chunk.AsSpan(0, copied).CopyTo(buffer);
        return copied;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _file.Dispose();
        }
    }
}

internal sealed class GodotFileReadStream : Stream
{
    private readonly Godot.FileAccess _file;
    private readonly long _length;
    private long _position;
    private bool _disposed;

    public GodotFileReadStream(Godot.FileAccess file)
    {
        _file = file;
        _length = (long)file.GetLength();
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty || _position >= _length)
            return 0;
        int toRead = (int)Math.Min(buffer.Length, _length - _position);
        byte[] chunk = _file.GetBuffer(toRead);
        if (chunk.Length == 0)
            return 0;
        int copied = Math.Min(chunk.Length, buffer.Length);
        chunk.AsSpan(0, copied).CopyTo(buffer);
        _position += copied;
        return copied;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (target < 0)
            throw new IOException("Cannot seek before start of stream.");
        _file.Seek((ulong)target);
        _position = target;
        return _position;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            _disposed = true;
            if (disposing) _file.Dispose();
        }
        base.Dispose(disposing);
    }
}
