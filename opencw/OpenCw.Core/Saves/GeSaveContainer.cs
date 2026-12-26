using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Services;

public enum GeSaveStatus { Ok, Missing, Corrupt, UnsupportedVersion, Unreadable }

public sealed record GeSaveRead(GeSaveStatus Status, IReadOnlyDictionary<string, byte[]> Sections, string Message);

public static class GeSaveContainer
{
    public const int CurrentVersion = 1;
    public const int MaxFileBytes = 64 * 1024 * 1024;
    public const int MaxSections = 512;
    public const int MaxNameBytes = 64;
    public const string Extension = ".sav";

    private const int HeaderBytes = 8;
    private const int HashBytes = 32;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("GESV");
    private static readonly IReadOnlyDictionary<string, byte[]> EmptySections = new Dictionary<string, byte[]>(0);
    private static readonly IComparer<KeyValuePair<string, byte[]>> SectionNameComparer =
        Comparer<KeyValuePair<string, byte[]>>.Create(static (a, b) => StringComparer.Ordinal.Compare(a.Key, b.Key));

    public static byte[] Write(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (sections.Count > MaxSections) throw new ArgumentException("too many sections");
        int count = sections.Count;
        var ordered = count > 0 ? ArrayPool<KeyValuePair<string, byte[]>>.Shared.Rent(count) : Array.Empty<KeyValuePair<string, byte[]>>();
        try
        {
            int idx = 0;
            foreach (var pair in sections) ordered[idx++] = pair;
            Array.Sort(ordered, 0, count, SectionNameComparer);
            long bodyBytes = MeasureBodyBytes(ordered, count);
            return SerializeBody(ordered, count, (int)bodyBytes);
        }
        finally
        {
            if (count > 0) ArrayPool<KeyValuePair<string, byte[]>>.Shared.Return(ordered, clearArray: true);
        }
    }

    private static long MeasureBodyBytes(KeyValuePair<string, byte[]>[] ordered, int count)
    {
        long bodyBytes = HeaderBytes;
        for (int i = 0; i < count; i++)
        {
            var (name, payload) = ordered[i];
            if (!ValidName(name)) throw new ArgumentException($"bad section name '{name}'");
            bodyBytes += 2L + name.Length + 4L + payload.Length;
            if (bodyBytes + HashBytes > MaxFileBytes) throw new ArgumentException("the save is too large");
        }
        return bodyBytes;
    }

    private static byte[] SerializeBody(KeyValuePair<string, byte[]>[] ordered, int count, int bodyLen)
    {
        byte[] result = new byte[bodyLen + HashBytes];
        Span<byte> dst = result;
        Magic.AsSpan().CopyTo(dst);
        BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(4, 2), (ushort)CurrentVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(6, 2), (ushort)count);
        int at = HeaderBytes;
        for (int i = 0; i < count; i++)
        {
            var (name, payload) = ordered[i];
            BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(at, 2), (ushort)name.Length);
            at += 2;
            at += Encoding.ASCII.GetBytes(name, dst.Slice(at, name.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(at, 4), (uint)payload.Length);
            at += 4;
            payload.AsSpan().CopyTo(dst.Slice(at, payload.Length));
            at += payload.Length;
        }
        SHA256.HashData(dst[..bodyLen], dst.Slice(bodyLen, HashBytes));
        return result;
    }

    public static GeSaveRead Read(byte[] file)
    {
        if (file.Length > MaxFileBytes) return Fail(GeSaveStatus.Corrupt, "the save is larger than the reader accepts");
        if (file.Length < HeaderBytes + HashBytes) return Fail(GeSaveStatus.Corrupt, "the save is too short");
        if (!file.AsSpan(0, Magic.Length).SequenceEqual(Magic.AsSpan())) return Fail(GeSaveStatus.Corrupt, "not a Garden save");
        int version = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(4));
        if (version > CurrentVersion)
            return Fail(GeSaveStatus.UnsupportedVersion, $"save version {version} is newer than this build reads ({CurrentVersion})");
        if (version != CurrentVersion) return Fail(GeSaveStatus.Corrupt, $"unknown save version {version}");

        int bodyEnd = file.Length - HashBytes;
        Span<byte> expectedHash = stackalloc byte[HashBytes];
        SHA256.HashData(file.AsSpan(0, bodyEnd), expectedHash);
        if (!expectedHash.SequenceEqual(file.AsSpan(bodyEnd))) return Fail(GeSaveStatus.Corrupt, "checksum mismatch");

        int count = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(6));
        if (count > MaxSections) return Fail(GeSaveStatus.Corrupt, "too many sections");
        return ReadSections(file.AsSpan(0, bodyEnd), count);
    }

    private static GeSaveRead ReadSections(ReadOnlySpan<byte> body, int count)
    {
        var sections = new Dictionary<string, byte[]>(count, StringComparer.Ordinal);
        var cursor = new Cursor(body);
        for (int i = 0; i < count; i++)
        {
            if (!cursor.Number(2, out var nameLength) || nameLength == 0 || nameLength > MaxNameBytes || !cursor.Slice(nameLength, out var nameBytes))
                return Fail(GeSaveStatus.Corrupt, "a section name is cut short");
            var name = Encoding.ASCII.GetString(nameBytes);
            if (!ValidName(name)) return Fail(GeSaveStatus.Corrupt, "a section name is not valid");
            if (!cursor.Number(4, out var length) || !cursor.Slice(length, out var payloadSpan))
                return Fail(GeSaveStatus.Corrupt, $"section {name} is cut short");
            if (!sections.TryAdd(name, payloadSpan.ToArray())) return Fail(GeSaveStatus.Corrupt, $"section {name} appears twice");
        }
        if (!cursor.Done) return Fail(GeSaveStatus.Corrupt, "bytes after the last section");
        return new GeSaveRead(GeSaveStatus.Ok, sections, "");
    }

    public static GeSaveRead ReadFile(string path)
    {
        if (!File.Exists(path)) return Fail(GeSaveStatus.Missing, "no save file");
        try
        {
            if (new FileInfo(path).Length > MaxFileBytes) return Fail(GeSaveStatus.Corrupt, "the save is larger than the reader accepts");
            return Read(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(GeSaveStatus.Unreadable, ex.Message);
        }
    }

    public static GeSaveStatus ProbeHeader(ReadOnlySpan<byte> head, long length)
    {
        if (length > MaxFileBytes || length < HeaderBytes + HashBytes || head.Length < HeaderBytes || !head[..Magic.Length].SequenceEqual(Magic.AsSpan())) return GeSaveStatus.Corrupt;
        int version = BinaryPrimitives.ReadUInt16LittleEndian(head[4..]);
        return version > CurrentVersion ? GeSaveStatus.UnsupportedVersion : version == CurrentVersion ? GeSaveStatus.Ok : GeSaveStatus.Corrupt;
    }

    public static GeSaveStatus ProbeFile(string path)
    {
        if (!File.Exists(path)) return GeSaveStatus.Missing;
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> head = stackalloc byte[HeaderBytes];
            return ProbeHeader(head[..stream.Read(head)], stream.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return GeSaveStatus.Unreadable;
        }
    }

    public static string? WriteFile(string path, byte[] bytes)
    {
        string temp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            File.Move(temp, path, overwrite: true);
            return null;
        }
        catch (Exception ex)
        {
            TryDelete(temp);
            return ex.Message;
        }
    }

    public static bool ValidName(string name)
    {
        if (name.Length is <= 0 or > MaxNameBytes) return false;
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')) return false;
        }
        return true;
    }

    private static GeSaveRead Fail(GeSaveStatus status, string message) =>
        new(status, EmptySections, message);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GardenLog.Warn($"[Save] failed to delete temp save '{path}': {ex.Message}");
        }
    }

    private ref struct Cursor(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _at = HeaderBytes;

        public readonly bool Done => _at == _data.Length;

        public bool Number(int width, out uint value)
        {
            value = 0;
            if (width > _data.Length - _at) return false;
            value = width == 2
                ? BinaryPrimitives.ReadUInt16LittleEndian(_data.Slice(_at))
                : BinaryPrimitives.ReadUInt32LittleEndian(_data.Slice(_at));
            _at += width;
            return true;
        }

        public bool Slice(uint count, out ReadOnlySpan<byte> bytes)
        {
            bytes = default;
            if (count > (uint)(_data.Length - _at)) return false;
            bytes = _data.Slice(_at, (int)count);
            _at += (int)count;
            return true;
        }
    }
}
