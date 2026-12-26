using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using OpenCommonwealth.Services.Papyrus.Vm;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Papyrus.Quest;

public static class StoryManagerTreeCache
{
    public const string FileName = "story_manager_tree.bin";
    private const uint Magic = 0x534D5431u;
    private const int FormatVersion = 2;

    public static (string Name, long Size, long LastWriteUtcTicks) StatPlugin(string name, string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Exists) return (name, info.Length, info.LastWriteTimeUtc.Ticks);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        return (name, -1L, 0L);
    }

    public static string Fingerprint(IReadOnlyList<string> plugins, string radicleCommit)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        var sb = new StringBuilder();
        sb.Append(radicleCommit ?? string.Empty).Append('\n');
        for (int i = 0; i < plugins.Count; i++)
            sb.Append(plugins[i]).Append('\n');
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash);
    }

    public static string Fingerprint(IReadOnlyList<(string Name, long Size, long LastWriteUtcTicks)> plugins, string radicleCommit)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        var sb = new StringBuilder();
        sb.Append(radicleCommit ?? string.Empty).Append('\n');
        for (int i = 0; i < plugins.Count; i++)
        {
            var p = plugins[i];
            sb.Append(p.Name).Append('|').Append(p.Size).Append('|').Append(p.LastWriteUtcTicks).Append('\n');
        }
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash);
    }

    public static StoryManagerTree? Resolve(string recordsDir, string fingerprint, Func<StoryManagerTree?> live, Action<string>? warn = null)
    {
        ArgumentNullException.ThrowIfNull(live);
        var path = Path.Combine(recordsDir, FileName);
        if (Read(path, fingerprint) is { } cached) return cached;
        var built = live();
        if (built is not null) WriteAtomic(path, Encode(built, fingerprint), warn);
        return built;
    }

    public static byte[] Encode(StoryManagerTree tree, string fingerprint)
    {
        ArgumentNullException.ThrowIfNull(tree);
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(FormatVersion);
        writer.Write(fingerprint ?? string.Empty);
        WriteIntList(writer, tree.Roots);
        writer.Write(tree.Nodes.Count);
        for (int i = 0; i < tree.Nodes.Count; i++)
            WriteNode(writer, tree.Nodes[i]);
        writer.Flush();
        return ms.ToArray();
    }

    public static StoryManagerTree? Decode(byte[] bytes, string expectedFingerprint)
    {
        if (bytes is null || bytes.Length < 12) return null;
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            using var reader = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);
            if (reader.ReadUInt32() != Magic || reader.ReadInt32() != FormatVersion) return null;
            var fingerprint = reader.ReadString();
            if (!string.Equals(fingerprint, expectedFingerprint ?? string.Empty, StringComparison.Ordinal)) return null;
            var roots = ReadIntList(reader);
            var nodeCount = reader.ReadInt32();
            ValidateCount(reader, nodeCount, 18, "node");
            var nodes = new StoryTreeNode[nodeCount];
            for (int i = 0; i < nodeCount; i++)
                nodes[i] = ReadNode(reader);
            return new StoryManagerTree(nodes, roots);
        }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or FormatException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static StoryManagerTree? Read(string path, string fingerprint)
    {
        try { return File.Exists(path) ? Decode(File.ReadAllBytes(path), fingerprint) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static void WriteAtomic(string path, byte[] bytes, Action<string>? warn)
    {
        string? tmp = null;
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"Story Manager tree cache write failed for {path}: {ex.Message}");
            if (tmp is not null)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); }
                catch (Exception cleanupEx) when (cleanupEx is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static void WriteNode(BinaryWriter writer, StoryTreeNode node)
    {
        writer.Write((byte)node.Header.Kind);
        writer.Write(node.Header.EventType);
        writer.Write((uint)node.Header.Flags);
        writer.Write(node.Header.UnresolvedLinkCount);
        writer.Write(node.Header.Key.Plugin ?? string.Empty);
        writer.Write(node.Header.Key.LocalId);
        WriteIntList(writer, node.Children);
        WriteQuests(writer, node.Quests);
        WriteConditions(writer, node.Conditions);
        WriteNullableUInt(writer, node.Limits.MaxConcurrentQuests);
        WriteNullableUInt(writer, node.Limits.NumQuestsToRun);
        WriteNullableDouble(writer, node.Limits.HoursUntilReset);
    }

    private static StoryTreeNode ReadNode(BinaryReader reader)
    {
        var kind = (StoryTreeNodeKind)reader.ReadByte();
        var eventType = reader.ReadUInt32();
        var flags = (StoryManagerNodeFlags)reader.ReadUInt32();
        var unresolved = reader.ReadInt32();
        var keyPlugin = reader.ReadString();
        var keyId = reader.ReadUInt32();
        var key = keyPlugin.Length == 0 ? default : new FormKey(keyPlugin, keyId);
        var children = ReadIntList(reader);
        var quests = ReadQuests(reader);
        var conditions = ReadConditions(reader);
        var maxConcurrent = ReadNullableUInt(reader);
        var numToRun = ReadNullableUInt(reader);
        var hoursUntilReset = ReadNullableDouble(reader);
        return new StoryTreeNode(
            new StoryNodeHeader(kind, eventType, flags, unresolved, key),
            children,
            quests,
            conditions,
            new StoryNodeLimits(maxConcurrent, numToRun, hoursUntilReset));
    }

    private static void WriteIntList(BinaryWriter writer, IReadOnlyList<int> values)
    {
        writer.Write(values.Count);
        for (int i = 0; i < values.Count; i++) writer.Write(values[i]);
    }

    private static void ValidateCount(BinaryReader reader, int count, int minBytesPerItem, string label)
    {
        if (count < 0) throw new InvalidDataException($"negative {label} count");
        long remaining = reader.BaseStream.Length - reader.BaseStream.Position;
        if ((long)count * minBytesPerItem > remaining)
            throw new InvalidDataException($"{label} count {count} exceeds remaining stream bytes ({remaining})");
    }

    private static int[] ReadIntList(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        ValidateCount(reader, count, sizeof(int), "list");
        var values = new int[count];
        for (int i = 0; i < count; i++) values[i] = reader.ReadInt32();
        return values;
    }

    private static void WriteQuests(BinaryWriter writer, IReadOnlyList<StoryQuestEntry> quests)
    {
        writer.Write(quests.Count);
        for (int i = 0; i < quests.Count; i++)
        {
            writer.Write(quests[i].Quest.Plugin ?? string.Empty);
            writer.Write(quests[i].Quest.LocalId);
            WriteNullableDouble(writer, quests[i].HoursUntilReset);
        }
    }

    private static StoryQuestEntry[] ReadQuests(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        ValidateCount(reader, count, 6, "quest");
        var quests = new StoryQuestEntry[count];
        for (int i = 0; i < count; i++)
        {
            var plugin = reader.ReadString();
            var localId = reader.ReadUInt32();
            quests[i] = new StoryQuestEntry(new FormKey(plugin, localId), ReadNullableDouble(reader));
        }
        return quests;
    }

    private static void WriteConditions(BinaryWriter writer, StoryNodeCondition? condition)
    {
        writer.Write(condition is not null);
        if (condition is null) return;
        writer.Write(condition.Supported);
        writer.Write(condition.Conditions.Count);
        for (int i = 0; i < condition.Conditions.Count; i++)
        {
            var c = condition.Conditions[i];
            writer.Write(c.FlagsByte);
            writer.Write(c.ComparisonRaw);
            writer.Write(c.Function);
            writer.Write(c.Unknown2);
            writer.Write(c.Param1);
            writer.Write(c.Param2);
            writer.Write(c.RunOn);
            writer.Write(c.Reference);
            writer.Write(c.Unknown3);
            WriteNullableBytes(writer, c.Parameter1Bytes);
            WriteNullableBytes(writer, c.Parameter2Bytes);
        }
    }

    private static StoryNodeCondition? ReadConditions(BinaryReader reader)
    {
        if (!reader.ReadBoolean()) return null;
        var supported = reader.ReadBoolean();
        int count = reader.ReadInt32();
        ValidateCount(reader, count, 30, "condition");
        var list = new QuestStoredCondition[count];
        for (int i = 0; i < count; i++)
        {
            list[i] = new QuestStoredCondition(
                reader.ReadByte(),
                reader.ReadUInt32(),
                reader.ReadUInt16(),
                reader.ReadUInt16(),
                reader.ReadInt32(),
                reader.ReadInt32(),
                reader.ReadUInt32(),
                reader.ReadUInt32(),
                reader.ReadInt32(),
                ReadNullableBytes(reader),
                ReadNullableBytes(reader));
        }
        return new StoryNodeCondition(list, supported);
    }

    private static void WriteNullableUInt(BinaryWriter writer, uint? value)
    {
        writer.Write(value.HasValue);
        if (value.HasValue) writer.Write(value.Value);
    }

    private static uint? ReadNullableUInt(BinaryReader reader) => reader.ReadBoolean() ? reader.ReadUInt32() : null;

    private static void WriteNullableDouble(BinaryWriter writer, double? value)
    {
        writer.Write(value.HasValue);
        if (value.HasValue) writer.Write(value.Value);
    }

    private static double? ReadNullableDouble(BinaryReader reader) => reader.ReadBoolean() ? reader.ReadDouble() : null;

    private static void WriteNullableBytes(BinaryWriter writer, byte[]? bytes)
    {
        writer.Write(bytes is null ? -1 : bytes.Length);
        if (bytes is not null) writer.Write(bytes);
    }

    private static byte[]? ReadNullableBytes(BinaryReader reader)
    {
        int len = reader.ReadInt32();
        if (len < -1) throw new InvalidDataException("negative byte length");
        if (len < 0) return null;
        ValidateCount(reader, len, 1, "byte");
        var bytes = reader.ReadBytes(len);
        if (bytes.Length != len) throw new EndOfStreamException("truncated byte payload");
        return bytes;
    }
}

public sealed record BufferedStoryEvent(bool IsScript, string NameOrKeyword, IReadOnlyList<PapyrusValue> Arguments, long Token);

public sealed class PendingStoryEventBuffer
{
    private const int MaxBuffered = 256;
    private readonly List<BufferedStoryEvent> _items = new();

    public int Count => _items.Count;

    public bool TryEnqueue(bool isScript, string nameOrKeyword, IReadOnlyList<PapyrusValue> arguments, long token = 0)
    {
        if (_items.Count >= MaxBuffered) return false;
        var copy = arguments.Count == 0 ? Array.Empty<PapyrusValue>() : CopyArgs(arguments);
        _items.Add(new BufferedStoryEvent(isScript, nameOrKeyword, copy, token));
        return true;
    }

    public IReadOnlyList<BufferedStoryEvent> TakeAll()
    {
        if (_items.Count == 0) return Array.Empty<BufferedStoryEvent>();
        var result = _items.ToArray();
        _items.Clear();
        return result;
    }

    public IReadOnlyList<long> ClearLatentTokens()
    {
        if (_items.Count == 0) return Array.Empty<long>();
        var tokens = new List<long>();
        for (int i = 0; i < _items.Count; i++)
            if (_items[i].Token != 0) tokens.Add(_items[i].Token);
        _items.Clear();
        return tokens;
    }

    private static PapyrusValue[] CopyArgs(IReadOnlyList<PapyrusValue> arguments)
    {
        var copy = new PapyrusValue[arguments.Count];
        for (int i = 0; i < arguments.Count; i++) copy[i] = arguments[i];
        return copy;
    }
}
