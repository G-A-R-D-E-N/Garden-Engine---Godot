using System.Buffers.Binary;
using System.Text;

namespace OpenCommonwealth.Services.Worldspace;

/// <summary>
/// Evaluates resting node visibility from Gamebryo NIF animation sequences
/// (<c>NiControllerManager</c> / <c>NiControllerSequence</c> / <c>NiVisController</c>)
/// without relying on hardcoded mesh or node names.
/// </summary>
public static class NifVisibilityRestState
{
    private const string BannerPrefix = "Gamebryo File Format";
    private const uint Fo4NifVersion = (20u << 24) | (2u << 16) | 7u;
    private const uint Fo4UserVersion = 12u;
    private const uint Fo4BsVersion = 130u;
    private const byte BoolSentinelInvalid = 2;

    /// <summary>
    /// Returns the names of nodes whose visibility controller settles to hidden
    /// in the NIF's resting animation sequence state.
    /// </summary>
    public static IReadOnlyList<string> HiddenAtRestNodeNames(ReadOnlySpan<byte> nifBytes)
    {
        if (!TryParseHeader(nifBytes, out var strings, out var blocks))
            return Array.Empty<string>();

        var sequenceOrder = ReadManagerSequenceOrder(nifBytes, blocks);
        if (sequenceOrder.Count == 0)
        {
            for (int i = 0; i < blocks.Length; i++)
                if (blocks[i].Type == "NiControllerSequence")
                    sequenceOrder.Add(i);
        }
        if (sequenceOrder.Count == 0)
            return Array.Empty<string>();

        var lastState = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (int seqIndex in sequenceOrder)
        {
            if (seqIndex < 0 || seqIndex >= blocks.Length || blocks[seqIndex].Type != "NiControllerSequence")
                continue;
            CollectSequenceVisibility(nifBytes, blocks, strings, blocks[seqIndex], lastState);
        }

        var hidden = new List<string>();
        foreach (var (nodeName, visible) in lastState)
        {
            if (!visible)
                hidden.Add(nodeName);
        }
        return hidden;
    }

    private readonly record struct BlockSpan(string Type, int Offset, int Size);

    private static bool TryParseHeader(
        ReadOnlySpan<byte> bytes,
        out string[] strings,
        out BlockSpan[] blocks)
    {
        strings = Array.Empty<string>();
        blocks = Array.Empty<BlockSpan>();
        int nl = bytes.Slice(0, Math.Min(bytes.Length, 1025)).IndexOf((byte)'\n');
        if (nl < 0) return false;
        if (!Encoding.ASCII.GetString(bytes.Slice(0, nl)).StartsWith(BannerPrefix, StringComparison.Ordinal))
            return false;

        int pos = nl + 1;
        if (pos + 17 > bytes.Length) return false;
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(pos, 4)); pos += 4;
        byte endian = bytes[pos++];
        uint userVer = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(pos, 4)); pos += 4;
        uint numBlocks = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(pos, 4)); pos += 4;
        uint bsVer = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(pos, 4)); pos += 4;
        if (version != Fo4NifVersion || endian != 1 || userVer != Fo4UserVersion || bsVer != Fo4BsVersion)
            return false;
        if (numBlocks == 0 || numBlocks > 1_000_000) return false;

        for (int i = 0; i < 4; i++)
        {
            if (pos >= bytes.Length) return false;
            int len = bytes[pos++];
            if (pos + len > bytes.Length) return false;
            pos += len;
        }

        if (pos + 2 > bytes.Length) return false;
        int numTypes = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(pos, 2)); pos += 2;
        var types = new string[numTypes];
        for (int i = 0; i < numTypes; i++)
        {
            if (!TryReadSizedString(bytes, ref pos, out types[i])) return false;
        }

        int blockCount = (int)numBlocks;
        if (pos + blockCount * 6L > bytes.Length) return false;
        var typeIndices = new int[blockCount];
        for (int i = 0; i < blockCount; i++)
        {
            int idx = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(pos, 2)); pos += 2;
            if (idx >= numTypes) return false;
            typeIndices[i] = idx;
        }

        var sizes = new int[blockCount];
        for (int i = 0; i < blockCount; i++)
        {
            uint sz = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(pos, 4)); pos += 4;
            if (sz > int.MaxValue) return false;
            sizes[i] = (int)sz;
        }

        if (pos + 8 > bytes.Length) return false;
        uint numStrings = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(pos, 4)); pos += 4;
        pos += 4; // max string length
        if (numStrings > 100_000) return false;
        strings = new string[numStrings];
        for (int i = 0; i < numStrings; i++)
        {
            if (!TryReadSizedString(bytes, ref pos, out strings[i])) return false;
        }

        if (pos + 4 > bytes.Length) return false;
        uint numGroups = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(pos, 4)); pos += 4;
        if (pos + numGroups * 4L > bytes.Length) return false;
        pos += (int)numGroups * 4;

        blocks = new BlockSpan[blockCount];
        for (int i = 0; i < blockCount; i++)
        {
            if (pos + sizes[i] > bytes.Length) return false;
            blocks[i] = new BlockSpan(types[typeIndices[i]], pos, sizes[i]);
            pos += sizes[i];
        }
        return true;
    }

    private static List<int> ReadManagerSequenceOrder(ReadOnlySpan<byte> bytes, BlockSpan[] blocks)
    {
        var order = new List<int>();
        foreach (var b in blocks)
        {
            if (b.Type != "NiControllerManager" || b.Size < 31) continue;
            // NiTimeController (next:4, flags:2, freq:4, phase:4, start:4, stop:4, target:4) = 26 bytes
            // + cumulative (1 byte) + sequence count (4 bytes)
            int pos = b.Offset + 27;
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(pos, 4));
            pos += 4;
            int end = b.Offset + b.Size;
            if (count > (uint)((end - pos) / 4)) continue;
            for (uint i = 0; i < count; i++)
            {
                int seqRef = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(pos, 4));
                pos += 4;
                if (seqRef >= 0 && seqRef < blocks.Length)
                    order.Add(seqRef);
            }
        }
        return order;
    }

    private static bool TryReadSizedString(ReadOnlySpan<byte> bytes, ref int pos, out string value)
    {
        value = string.Empty;
        if (pos + 4 > bytes.Length) return false;
        uint len = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(pos, 4)); pos += 4;
        if (len > bytes.Length - pos) return false;
        value = len == 0 ? string.Empty : Encoding.UTF8.GetString(bytes.Slice(pos, (int)len));
        pos += (int)len;
        return true;
    }

    private static void CollectSequenceVisibility(
        ReadOnlySpan<byte> bytes,
        BlockSpan[] blocks,
        string[] strings,
        BlockSpan seqBlock,
        Dictionary<string, bool> lastState)
    {
        int pos = seqBlock.Offset;
        int end = seqBlock.Offset + seqBlock.Size;
        if (pos + 12 > end) return;
        pos += 4; // sequence name string ref
        uint controlledCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(pos, 4)); pos += 4;
        pos += 4; // array grow by
        if (controlledCount > (uint)((end - pos) / 29)) return;

        for (uint i = 0; i < controlledCount; i++)
        {
            if (pos + 29 > end) return;
            int interpRef = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(pos, 4)); pos += 4;
            pos += 4; // controller ref
            pos += 1; // priority
            int nodeNameRef = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(pos, 4)); pos += 4;
            pos += 4; // property type ref
            int controllerTypeRef = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(pos, 4)); pos += 4;
            pos += 8; // controller id + interpolator id

            string controllerType = StringAt(strings, controllerTypeRef);
            if (!string.Equals(controllerType, "NiVisController", StringComparison.Ordinal))
                continue;
            string nodeName = StringAt(strings, nodeNameRef);
            if (string.IsNullOrWhiteSpace(nodeName))
                continue;
            if (TryReadBoolEndValue(bytes, blocks, interpRef, out bool visible))
                lastState[nodeName] = visible;
        }
    }

    private static bool TryReadBoolEndValue(ReadOnlySpan<byte> bytes, BlockSpan[] blocks, int interpRef, out bool value)
    {
        value = true;
        if (interpRef < 0 || interpRef >= blocks.Length) return false;
        var interp = blocks[interpRef];
        if (interp.Type != "NiBoolInterpolator" && interp.Type != "NiBoolTimelineInterpolator")
            return false;
        if (interp.Size < 5) return false;

        byte pose = bytes[interp.Offset];
        int dataRef = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(interp.Offset + 1, 4));
        if (dataRef >= 0 && dataRef < blocks.Length && blocks[dataRef].Type == "NiBoolData")
        {
            var data = blocks[dataRef];
            if (data.Size >= 8)
            {
                uint keyCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(data.Offset, 4));
                // header (8 bytes) + keyCount * (float time + byte value)
                if (keyCount > 0 && keyCount <= (uint)((data.Size - 8) / 5))
                {
                    int lastKeyOffset = data.Offset + 8 + ((int)keyCount - 1) * 5;
                    value = bytes[lastKeyOffset + 4] != 0;
                    return true;
                }
            }
        }

        if (pose == BoolSentinelInvalid) return false;
        value = pose != 0;
        return true;
    }

    /// <summary>
    /// Returns true when <paramref name="scenePath"/> identifies a placed model scene
    /// under <c>meshes/</c>, as opposed to a cell or persistent container scene whose
    /// children must still be walked.
    /// </summary>
    public static bool IsModelScenePath(string? scenePath)
    {
        if (string.IsNullOrEmpty(scenePath))
            return false;
        string normalized = scenePath.Replace('\\', '/');
        return normalized.Contains("/meshes/", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("meshes/", StringComparison.OrdinalIgnoreCase);
    }

    private static string StringAt(string[] strings, int index) =>
        index >= 0 && index < strings.Length ? strings[index] : string.Empty;
}
