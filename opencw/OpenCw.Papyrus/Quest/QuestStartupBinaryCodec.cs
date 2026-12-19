namespace OpenCommonwealth.Services.Papyrus.Quest
{
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

public static class QuestStartupBinaryCodec
{
    public const string BinaryFileName = "quest_startup.bin";
    private const uint Magic = 0x31425351u;
    private const int BinaryFormatVersion = 1;
    private const int HashSizeBytes = 32;

    public static byte[] Encode(QuestStartupDatabase database, string sourceFingerprint)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(sourceFingerprint);
        database.Validate();

        using var ms = new MemoryStream(64 * 1024);
        using (var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Magic);
            writer.Write(BinaryFormatVersion);
            writer.Write(sourceFingerprint);
            writer.Write(database.FormatVersion);
            WriteInputs(writer, database.Inputs);
            writer.Flush();
        }

        var payloadLen = (int)ms.Length;
        var payload = ms.GetBuffer();
        var hash = SHA256.HashData(payload.AsSpan(0, payloadLen));
        ms.Write(hash, 0, hash.Length);
        return ms.ToArray();
    }

    public static QuestStartupDatabase? TryDecode(ReadOnlySpan<byte> data, string expectedFingerprint)
    {
        if (expectedFingerprint is null || data.Length < 12 + HashSizeBytes) return null;
        var payloadLen = data.Length - HashSizeBytes;
        Span<byte> actualHash = stackalloc byte[HashSizeBytes];
        SHA256.HashData(data[..payloadLen], actualHash);
        if (!actualHash.SequenceEqual(data[payloadLen..])) return null;

        try
        {
            using var ms = new MemoryStream(data[..payloadLen].ToArray(), writable: false);
            using var reader = new BinaryReader(ms, Encoding.UTF8, leaveOpen: false);
            if (reader.ReadUInt32() != Magic) return null;
            if (reader.ReadInt32() != BinaryFormatVersion) return null;
            if (!string.Equals(reader.ReadString(), expectedFingerprint, StringComparison.Ordinal)) return null;
            var dbVersion = reader.ReadInt32();
            var inputs = ReadInputs(reader);
            if (inputs is null || ms.Position != ms.Length) return null;
            var db = new QuestStartupDatabase(dbVersion, inputs);
            db.Validate();
            return db;
        }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    public static QuestStartupDatabase DecodeOrParse(byte[]? binary, string sourceFingerprint, Func<string> readJson)
    {
        ArgumentNullException.ThrowIfNull(readJson);
        if (binary is not null && TryDecode(binary, sourceFingerprint) is { } cached) return cached;
        return QuestStartupDatabase.FromJson(readJson());
    }

    private static void WriteInputs(BinaryWriter w, IReadOnlyList<QuestStartupInput> inputs)
    {
        w.Write(inputs.Count);
        for (var i = 0; i < inputs.Count; i++) WriteInput(w, inputs[i]);
    }

    private static void WriteInput(BinaryWriter w, QuestStartupInput input)
    {
        w.Write(input.Quest);
        w.Write(input.StartGameEnabled);
        WriteStringList(w, input.Scripts);
        w.Write(input.Fragments);
        w.Write(input.Aliases);
        w.Write(input.Plugin);
        WriteNullableStringList(w, input.Unsupported);
        WriteMetadata(w, input.Metadata);
        WriteStages(w, input.Stages);
    }

    private static void WriteMetadata(BinaryWriter w, QuestStartupMetadata? meta)
    {
        w.Write(meta is not null);
        if (meta is null) return;
        WriteProperties(w, meta.ScriptProperties);
        w.Write(meta.FragmentScript);
        WriteProperties(w, meta.FragmentProperties);
        WriteFragments(w, meta.Fragments);
        WriteIntList(w, meta.Aliases);
        WriteAliasScripts(w, meta.AliasScripts);
        WriteProperties(w, meta.AliasProperties);
    }

    private static void WriteStages(BinaryWriter w, IReadOnlyList<QuestStartupStage>? stages)
    {
        if (stages is null) { w.Write(-1); return; }
        w.Write(stages.Count);
        for (var i = 0; i < stages.Count; i++)
        {
            var stage = stages[i];
            w.Write(stage.Index);
            w.Write(stage.IsStartup);
            w.Write(stage.Fragments);
        }
    }

    private static void WriteProperties(BinaryWriter w, IReadOnlyList<QuestStartupProperty> props)
    {
        w.Write(props.Count);
        for (var i = 0; i < props.Count; i++)
        {
            var p = props[i];
            w.Write(p.Script);
            w.Write(p.Name);
            w.Write(p.Type);
            w.Write(p.Flags);
            w.Write(p.Alias);
            WriteValue(w, p.Value);
        }
    }

    private static void WriteFragments(BinaryWriter w, IReadOnlyList<QuestStartupFragment> frags)
    {
        w.Write(frags.Count);
        for (var i = 0; i < frags.Count; i++)
        {
            var f = frags[i];
            w.Write(f.Stage);
            w.Write(f.StageIndex);
            w.Write(f.Script);
            w.Write(f.Function);
        }
    }

    private static void WriteAliasScripts(BinaryWriter w, IReadOnlyList<QuestStartupAliasScript> scripts)
    {
        w.Write(scripts.Count);
        for (var i = 0; i < scripts.Count; i++)
        {
            w.Write(scripts[i].Alias);
            w.Write(scripts[i].Script);
        }
    }

    private static void WriteValue(BinaryWriter w, QuestStartupValue v)
    {
        w.Write(BuildValueMask(v));
        WriteValueScalars(w, v);
        WriteValueRefsAndCollections(w, v);
    }

    private static ushort BuildValueMask(QuestStartupValue v) =>
        (ushort)(BuildScalarMask(v) | BuildRefAndCollectionMask(v));

    private static ushort BuildScalarMask(QuestStartupValue v)
    {
        ushort mask = 0;
        if (v.Integer.HasValue) mask |= 1 << 0;
        if (v.RealBits.HasValue) mask |= 1 << 1;
        if (v.Boolean.HasValue) mask |= 1 << 2;
        if (v.Text is not null) mask |= 1 << 3;
        return mask;
    }

    private static ushort BuildRefAndCollectionMask(QuestStartupValue v)
    {
        ushort mask = 0;
        if (v.ObjectFormId.HasValue) mask |= 1 << 4;
        if (v.Alias.HasValue) mask |= 1 << 5;
        if (v.ElementCount.HasValue) mask |= 1 << 6;
        if (v.ObjectKey is not null) mask |= 1 << 7;
        if (v.Elements is not null) mask |= 1 << 8;
        if (v.Structs is not null) mask |= 1 << 9;
        return mask;
    }

    private static void WriteValueScalars(BinaryWriter w, QuestStartupValue v)
    {
        if (v.Integer.HasValue) w.Write(v.Integer.Value);
        if (v.RealBits.HasValue) w.Write(v.RealBits.Value);
        if (v.Boolean.HasValue) w.Write(v.Boolean.Value);
        if (v.Text is not null) w.Write(v.Text);
    }

    private static void WriteValueRefsAndCollections(BinaryWriter w, QuestStartupValue v)
    {
        if (v.ObjectFormId.HasValue) w.Write(v.ObjectFormId.Value);
        if (v.Alias.HasValue) w.Write(v.Alias.Value);
        if (v.ElementCount.HasValue) w.Write(v.ElementCount.Value);
        if (v.ObjectKey is not null) w.Write(v.ObjectKey);
        if (v.Elements is not null) WriteValueList(w, v.Elements);
        if (v.Structs is not null) WriteStructList(w, v.Structs);
    }

    private static void WriteValueList(BinaryWriter w, IReadOnlyList<QuestStartupValue> values)
    {
        w.Write(values.Count);
        for (var i = 0; i < values.Count; i++) WriteValue(w, values[i]);
    }

    private static void WriteStructList(BinaryWriter w, IReadOnlyList<QuestStartupStruct> structs)
    {
        w.Write(structs.Count);
        for (var i = 0; i < structs.Count; i++)
        {
            var members = structs[i].Members;
            w.Write(members.Count);
            for (var m = 0; m < members.Count; m++)
            {
                var member = members[m];
                w.Write(member.Name);
                w.Write(member.Type);
                WriteValue(w, member.Value);
            }
        }
    }

    private static void WriteStringList(BinaryWriter w, IReadOnlyList<string> list)
    {
        w.Write(list.Count);
        for (var i = 0; i < list.Count; i++) w.Write(list[i]);
    }

    private static void WriteNullableStringList(BinaryWriter w, IReadOnlyList<string>? list)
    {
        if (list is null) { w.Write(-1); return; }
        WriteStringList(w, list);
    }

    private static void WriteIntList(BinaryWriter w, IReadOnlyList<int> list)
    {
        w.Write(list.Count);
        for (var i = 0; i < list.Count; i++) w.Write(list[i]);
    }

    private static int ReadCount(BinaryReader r, int minBytesPerElement)
    {
        var count = r.ReadInt32();
        var remaining = r.BaseStream.Length - r.BaseStream.Position;
        if (count < 0 || (long)count * minBytesPerElement > remaining)
            throw new InvalidDataException("binary quest startup count exceeds remaining bytes");
        return count;
    }

    private static QuestStartupInput[]? ReadInputs(BinaryReader r)
    {
        var count = ReadCount(r, 12);
        var items = new QuestStartupInput[count];
        for (var i = 0; i < count; i++) items[i] = ReadInput(r);
        return items;
    }

    private static QuestStartupInput ReadInput(BinaryReader r)
    {
        var quest = r.ReadString();
        var enabled = r.ReadBoolean();
        var scripts = ReadStringList(r);
        var fragments = r.ReadInt32();
        var aliases = r.ReadInt32();
        var plugin = r.ReadString();
        var unsupported = ReadNullableStringList(r);
        var metadata = ReadMetadata(r);
        var stages = ReadStages(r);
        return new QuestStartupInput(quest, enabled, scripts, fragments, aliases, plugin, unsupported, metadata, stages);
    }

    private static QuestStartupMetadata? ReadMetadata(BinaryReader r)
    {
        if (!r.ReadBoolean()) return null;
        var scriptProps = ReadProperties(r);
        var fragmentScript = r.ReadString();
        var fragmentProps = ReadProperties(r);
        var fragments = ReadFragments(r);
        var aliases = ReadIntList(r);
        var aliasScripts = ReadAliasScripts(r);
        var aliasProps = ReadProperties(r);
        return new QuestStartupMetadata(scriptProps, fragmentScript, fragmentProps, fragments, aliases, aliasScripts, aliasProps);
    }

    private static QuestStartupStage[]? ReadStages(BinaryReader r)
    {
        var count = r.ReadInt32();
        if (count == -1) return null;
        var remaining = r.BaseStream.Length - r.BaseStream.Position;
        if (count < 0 || (long)count * 9 > remaining) throw new InvalidDataException("invalid stage count");
        var items = new QuestStartupStage[count];
        for (var i = 0; i < count; i++)
            items[i] = new QuestStartupStage(r.ReadInt32(), r.ReadBoolean(), r.ReadInt32());
        return items;
    }

    private static QuestStartupProperty[] ReadProperties(BinaryReader r)
    {
        var count = ReadCount(r, 10);
        var items = new QuestStartupProperty[count];
        for (var i = 0; i < count; i++)
        {
            var script = r.ReadString();
            var name = r.ReadString();
            var type = r.ReadByte();
            var flags = r.ReadByte();
            var alias = r.ReadInt32();
            var value = ReadValue(r);
            items[i] = new QuestStartupProperty(script, name, type, flags, value, alias);
        }
        return items;
    }

    private static QuestStartupFragment[] ReadFragments(BinaryReader r)
    {
        var count = ReadCount(r, 8);
        var items = new QuestStartupFragment[count];
        for (var i = 0; i < count; i++)
            items[i] = new QuestStartupFragment(r.ReadUInt16(), r.ReadInt32(), r.ReadString(), r.ReadString());
        return items;
    }

    private static QuestStartupAliasScript[] ReadAliasScripts(BinaryReader r)
    {
        var count = ReadCount(r, 5);
        var items = new QuestStartupAliasScript[count];
        for (var i = 0; i < count; i++)
            items[i] = new QuestStartupAliasScript(r.ReadInt32(), r.ReadString());
        return items;
    }

    private static QuestStartupValue ReadValue(BinaryReader r)
    {
        var mask = r.ReadUInt16();
        var (integer, realBits, boolean, text) = ReadValueScalars(r, mask);
        uint? objectFormId = (mask & (1 << 4)) != 0 ? r.ReadUInt32() : null;
        short? alias = (mask & (1 << 5)) != 0 ? r.ReadInt16() : null;
        uint? elementCount = (mask & (1 << 6)) != 0 ? r.ReadUInt32() : null;
        string? objectKey = (mask & (1 << 7)) != 0 ? r.ReadString() : null;
        QuestStartupValue[]? elements = (mask & (1 << 8)) != 0 ? ReadValueList(r) : null;
        QuestStartupStruct[]? structs = (mask & (1 << 9)) != 0 ? ReadStructList(r) : null;
        return new QuestStartupValue(integer, realBits, boolean, text, objectFormId, alias, elementCount, objectKey, elements, structs);
    }

    private static (int? Integer, int? RealBits, bool? Boolean, string? Text) ReadValueScalars(BinaryReader r, ushort mask) =>
    (
        (mask & (1 << 0)) != 0 ? r.ReadInt32() : null,
        (mask & (1 << 1)) != 0 ? r.ReadInt32() : null,
        (mask & (1 << 2)) != 0 ? r.ReadBoolean() : null,
        (mask & (1 << 3)) != 0 ? r.ReadString() : null
    );

    private static QuestStartupValue[] ReadValueList(BinaryReader r)
    {
        var count = ReadCount(r, 2);
        var items = new QuestStartupValue[count];
        for (var i = 0; i < count; i++) items[i] = ReadValue(r);
        return items;
    }

    private static QuestStartupStruct[] ReadStructList(BinaryReader r)
    {
        var count = ReadCount(r, 4);
        var items = new QuestStartupStruct[count];
        for (var i = 0; i < count; i++)
        {
            var mCount = ReadCount(r, 4);
            var members = new QuestStartupMember[mCount];
            for (var m = 0; m < mCount; m++)
                members[m] = new QuestStartupMember(r.ReadString(), r.ReadByte(), ReadValue(r));
            items[i] = new QuestStartupStruct(members);
        }
        return items;
    }

    private static string[] ReadStringList(BinaryReader r)
    {
        var count = ReadCount(r, 1);
        var items = new string[count];
        for (var i = 0; i < count; i++) items[i] = r.ReadString();
        return items;
    }

    private static string[]? ReadNullableStringList(BinaryReader r)
    {
        var count = r.ReadInt32();
        if (count == -1) return null;
        var remaining = r.BaseStream.Length - r.BaseStream.Position;
        if (count < 0 || count > remaining) throw new InvalidDataException("invalid string list count");
        var items = new string[count];
        for (var i = 0; i < count; i++) items[i] = r.ReadString();
        return items;
    }

    private static int[] ReadIntList(BinaryReader r)
    {
        var count = ReadCount(r, 4);
        var items = new int[count];
        for (var i = 0; i < count; i++) items[i] = r.ReadInt32();
        return items;
    }
}
}
