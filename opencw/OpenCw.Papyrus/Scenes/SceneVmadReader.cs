namespace OpenCommonwealth.Services.Papyrus.Scenes
{
using System;
using System.Collections.Generic;
using System.Text;
using OpenCommonwealth.Services.Papyrus.Vmad;

/// <summary>Decodes the fragment section of a scene VMAD subrecord.</summary>
internal static class SceneVmadReader
{
    internal static SceneFragmentsDef? Read(byte[] vmad, VmadFormIdResolver resolveFormId)
    {
        try
        {
            var reader = new VmadSlice(vmad);
            if (reader.Remaining < 6) throw new InvalidOperationException("truncated VMAD header");
            _ = reader.I16();
            var objectFormat = reader.I16();
            var scriptCount = reader.U16();
            for (var i = 0; i < scriptCount; i++) SkipScript(ref reader, objectFormat);
            if (reader.Remaining == 0) return null;
            if (reader.Remaining < 2) throw new InvalidOperationException("truncated scene fragment header");
            _ = reader.U8();
            var fragFlags = reader.U8();
            var scriptName = reader.WString();
            _ = reader.U8();
            var propCount = reader.U16();
            var properties = new List<SceneFragmentProperty>(propCount);
            for (var i = 0; i < propCount; i++)
                if (ReadProperty(ref reader, objectFormat, resolveFormId, false) is { } prop) properties.Add(prop);
            SceneFragmentCall? onBegin = null;
            SceneFragmentCall? onEnd = null;
            if ((fragFlags & 1) != 0)
            {
                _ = reader.U8();
                onBegin = new SceneFragmentCall(reader.WString(), reader.WString());
            }
            if ((fragFlags & 2) != 0)
            {
                _ = reader.U8();
                onEnd = new SceneFragmentCall(reader.WString(), reader.WString());
            }
            var phases = new List<ScenePhaseFragmentDef>();
            if (reader.Remaining == 1) throw new InvalidOperationException("truncated scene phase count");
            if (reader.Remaining >= 2)
            {
                var phaseCount = reader.U16();
                for (var i = 0; i < phaseCount; i++)
                {
                    var flag = reader.U8();
                    var index = reader.U32();
                    _ = reader.U8();
                    var pScript = reader.WString();
                    var pFunc = reader.WString();
                    phases.Add(new ScenePhaseFragmentDef((int)index, flag == 2, pScript, pFunc));
                }
            }
            if (onBegin is null && onEnd is null && phases.Count == 0 && string.IsNullOrEmpty(scriptName)) return null;
            return new SceneFragmentsDef(string.IsNullOrEmpty(scriptName) ? null : scriptName, properties, onBegin, onEnd, phases);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            throw new InvalidOperationException("Failed to decode scene VMAD fragments", error);
        }
    }

    private struct VmadSlice(byte[] data)
    {
        private int _pos;

        public readonly int Remaining => data.Length - _pos;

        public byte U8()
        {
            if (_pos + 1 > data.Length) throw new InvalidOperationException("truncated VMAD");
            return data[_pos++];
        }

        public ushort U16()
        {
            var lo = U8();
            var hi = U8();
            return (ushort)(lo | (hi << 8));
        }

        public short I16() => unchecked((short)U16());

        public uint U32()
        {
            var b0 = (uint)U8();
            var b1 = (uint)U8();
            var b2 = (uint)U8();
            var b3 = (uint)U8();
            return b0 | (b1 << 8) | (b2 << 16) | (b3 << 24);
        }

        public int Count(int minimumBytes)
        {
            var count = U32();
            if (count > (uint)(Remaining / minimumBytes)) throw new InvalidOperationException("invalid VMAD element count");
            return (int)count;
        }

        public int I32() => unchecked((int)U32());

        public float F32() => BitConverter.Int32BitsToSingle(I32());

        public string WString()
        {
            var len = U16();
            if (_pos + len > data.Length) throw new InvalidOperationException("truncated VMAD string");
            var text = Encoding.Latin1.GetString(data, _pos, len);
            _pos += len;
            return text;
        }

        public void Skip(int count)
        {
            if (count < 0 || _pos + count > data.Length) throw new InvalidOperationException("truncated VMAD");
            _pos += count;
        }
    }

    private static void SkipScript(ref VmadSlice reader, short objectFormat)
    {
        _ = reader.WString();
        _ = reader.U8();
        var count = reader.U16();
        for (var i = 0; i < count; i++) _ = ReadProperty(ref reader, objectFormat, _ => null, false);
    }

    private static (short Alias, string? ObjectKey) ReadObjectRef(ref VmadSlice reader, short objectFormat, VmadFormIdResolver resolveFormId)
    {
        short alias;
        uint rawForm;
        if (objectFormat == 2)
        {
            _ = reader.U16();
            alias = reader.I16();
            rawForm = reader.U32();
        }
        else if (objectFormat == 1)
        {
            rawForm = reader.U32();
            alias = reader.I16();
            _ = reader.U16();
        }
        else
        {
            throw new InvalidOperationException("unknown VMAD object format");
        }
        return (alias, rawForm == 0 ? null : resolveFormId(rawForm));
    }

    private delegate SceneFragmentProperty? PropertyReader(ref VmadSlice reader, short objectFormat, VmadFormIdResolver resolveFormId, bool nested, string name);

    private static readonly IReadOnlyDictionary<byte, PropertyReader> PropertyReaders = new Dictionary<byte, PropertyReader>
    {
        [0] = ReadNoneProperty,
        [1] = ReadObjectProperty,
        [2] = ReadStringProperty,
        [3] = ReadIntProperty,
        [4] = ReadFloatProperty,
        [5] = ReadBoolProperty,
        [7] = ReadStructProperty,
        [11] = ReadObjectArrayProperty,
        [12] = ReadStringArrayProperty,
        [13] = ReadIntArrayProperty,
        [14] = ReadFloatArrayProperty,
        [15] = ReadBoolArrayProperty,
        [17] = ReadStructArrayProperty,
    };

    private static SceneFragmentProperty? ReadProperty(ref VmadSlice reader, short objectFormat, VmadFormIdResolver resolveFormId, bool nested)
    {
        var name = reader.WString();
        var type = reader.U8();
        _ = reader.U8();
        if (!PropertyReaders.TryGetValue(type, out var read))
            throw new InvalidOperationException($"unsupported VMAD property type {type}");
        return read(ref reader, objectFormat, resolveFormId, nested, name);
    }

    private static SceneFragmentProperty? ReadNoneProperty(ref VmadSlice reader, short objectFormat, VmadFormIdResolver resolveFormId, bool nested, string name)
    {
        return null;
    }

    private static SceneFragmentProperty? ReadObjectProperty(ref VmadSlice reader, short objectFormat, VmadFormIdResolver resolveFormId, bool nested, string name)
    {
        var (alias, obj) = ReadObjectRef(ref reader, objectFormat, resolveFormId);
        return new SceneFragmentProperty(new VmadValueShape(name, "Object", HasAlias: alias != -1, Object: obj), alias != -1 ? alias : null);
    }

    private static SceneFragmentProperty? ReadStringProperty(ref VmadSlice reader, short objectFormat, VmadFormIdResolver resolveFormId, bool nested, string name)
    {
        return new SceneFragmentProperty(new VmadValueShape(name, "String", Text: reader.WString()));
    }

    private static SceneFragmentProperty? ReadIntProperty(ref VmadSlice reader, short objectFormat, VmadFormIdResolver resolveFormId, bool nested, string name)
    {
        return new SceneFragmentProperty(new VmadValueShape(name, "Int", Integer: reader.I32()));
    }

    private static SceneFragmentProperty? ReadFloatProperty(ref VmadSlice reader, short objectFormat, VmadFormIdResolver resolveFormId, bool nested, string name)
    {
        return new SceneFragmentProperty(new VmadValueShape(name, "Float", Real: reader.F32()));
    }

    private static SceneFragmentProperty? ReadBoolProperty(ref VmadSlice reader, short objectFormat, VmadFormIdResolver resolveFormId, bool nested, string name)
    {
        return new SceneFragmentProperty(new VmadValueShape(name, "Bool", Boolean: reader.U8() != 0));
    }

    private static SceneFragmentProperty? ReadStructProperty(ref VmadSlice reader, short objectFormat, VmadFormIdResolver resolveFormId, bool nested, string name)
    {
        if (nested) throw new InvalidOperationException("nested VMAD struct");
        var count = reader.Count(4);
        var members = new List<VmadValueShape>(count);
        for (var i = 0; i < count; i++)
            if (ReadProperty(ref reader, objectFormat, resolveFormId, true) is { } member) members.Add(member.Shape);
        return new SceneFragmentProperty(new VmadValueShape(name, "Struct", ElementCount: members.Count, Members: members));
    }

    private static SceneFragmentProperty? ReadObjectArrayProperty(ref VmadSlice reader, short objectFormat, VmadFormIdResolver resolveFormId, bool nested, string name)
    {
        var count = reader.Count(8);
        var elements = new List<VmadValueShape>(count);
        var aliases = new List<(string? ObjectKey, short Alias)>(count);
        var allAliases = count > 0;
        for (var i = 0; i < count; i++)
        {
            var (alias, obj) = ReadObjectRef(ref reader, objectFormat, resolveFormId);
            elements.Add(new VmadValueShape("", "Object", HasAlias: alias != -1, Object: obj));
            aliases.Add((obj, alias));
            if (alias == -1) allAliases = false;
        }
        return new SceneFragmentProperty(
            new VmadValueShape(name, "Array", ElementCount: count, ElementType: "Object", Elements: elements),
            AliasElements: allAliases ? aliases : null);
    }

    private static SceneFragmentProperty? ReadStringArrayProperty(ref VmadSlice reader, short objectFormat, VmadFormIdResolver resolveFormId, bool nested, string name)
    {
        var count = reader.Count(2);
        var elements = new List<VmadValueShape>(count);
        for (var i = 0; i < count; i++) elements.Add(new VmadValueShape("", "String", Text: reader.WString()));
        return new SceneFragmentProperty(new VmadValueShape(name, "Array", ElementCount: count, ElementType: "String", Elements: elements));
    }

    private static SceneFragmentProperty? ReadIntArrayProperty(ref VmadSlice reader, short objectFormat, VmadFormIdResolver resolveFormId, bool nested, string name)
    {
        var count = reader.Count(4);
        var elements = new List<VmadValueShape>(count);
        for (var i = 0; i < count; i++) elements.Add(new VmadValueShape("", "Int", Integer: reader.I32()));
        return new SceneFragmentProperty(new VmadValueShape(name, "Array", ElementCount: count, ElementType: "Int", Elements: elements));
    }

    private static SceneFragmentProperty? ReadFloatArrayProperty(ref VmadSlice reader, short objectFormat, VmadFormIdResolver resolveFormId, bool nested, string name)
    {
        var count = reader.Count(4);
        var elements = new List<VmadValueShape>(count);
        for (var i = 0; i < count; i++) elements.Add(new VmadValueShape("", "Float", Real: reader.F32()));
        return new SceneFragmentProperty(new VmadValueShape(name, "Array", ElementCount: count, ElementType: "Float", Elements: elements));
    }

    private static SceneFragmentProperty? ReadBoolArrayProperty(ref VmadSlice reader, short objectFormat, VmadFormIdResolver resolveFormId, bool nested, string name)
    {
        var count = reader.Count(1);
        var elements = new List<VmadValueShape>(count);
        for (var i = 0; i < count; i++) elements.Add(new VmadValueShape("", "Bool", Boolean: reader.U8() != 0));
        return new SceneFragmentProperty(new VmadValueShape(name, "Array", ElementCount: count, ElementType: "Bool", Elements: elements));
    }

    private static SceneFragmentProperty? ReadStructArrayProperty(ref VmadSlice reader, short objectFormat, VmadFormIdResolver resolveFormId, bool nested, string name)
    {
        if (nested) throw new InvalidOperationException("nested VMAD struct array");
        var count = reader.Count(4);
        var elements = new List<VmadValueShape>(count);
        for (var i = 0; i < count; i++)
        {
            var memberCount = reader.Count(4);
            var members = new List<VmadValueShape>(memberCount);
            for (var m = 0; m < memberCount; m++)
                if (ReadProperty(ref reader, objectFormat, resolveFormId, true) is { } member) members.Add(member.Shape);
            elements.Add(new VmadValueShape("", "Struct", ElementCount: members.Count, Members: members));
        }
        return new SceneFragmentProperty(new VmadValueShape(name, "Array", ElementCount: count, ElementType: "Struct", Elements: elements));
    }

}
}
