using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace OpenCommonwealth.Services;

public interface INpcActorStateCodec
{
    string SectionName { get; }
    byte[] Encode(IReadOnlyList<NpcActorState> actors);
    IReadOnlyList<NpcActorState> Decode(byte[] payload);
}

public sealed class JsonNpcActorStateCodec : INpcActorStateCodec
{
    public string SectionName => "npc.actors.json";

    public byte[] Encode(IReadOnlyList<NpcActorState> actors) => Encoding.UTF8.GetBytes(NpcActorStateFile.Serialize(actors));

    public IReadOnlyList<NpcActorState> Decode(byte[] payload) => NpcActorStateFile.Deserialize(Encoding.UTF8.GetString(payload));
}

public sealed record NpcActorLoad(GeSaveStatus Status, IReadOnlyList<NpcActorState> Actors, string Message);

public static class NpcActorSave
{
    public static INpcActorStateCodec Codec { get; } = new JsonNpcActorStateCodec();

    public static byte[] Pack(IEnumerable<NpcActorState> actors, INpcActorStateCodec codec,
        IReadOnlyDictionary<string, byte[]>? extraSections = null)
    {
        var sections = new Dictionary<string, byte[]>(extraSections ?? new Dictionary<string, byte[]>()) { [codec.SectionName] = codec.Encode(actors.ToList()) };
        return GeSaveContainer.Write(sections);
    }

    public static NpcActorLoad Decode(GeSaveRead read, INpcActorStateCodec codec)
    {
        if (read.Status != GeSaveStatus.Ok) return new NpcActorLoad(read.Status, Array.Empty<NpcActorState>(), read.Message);
        if (!read.Sections.TryGetValue(codec.SectionName, out var payload))
            return new NpcActorLoad(GeSaveStatus.Ok, Array.Empty<NpcActorState>(), "");
        try
        {
            return new NpcActorLoad(GeSaveStatus.Ok, codec.Decode(payload), "");
        }
        catch (Exception ex)
        {
            return new NpcActorLoad(GeSaveStatus.Corrupt, Array.Empty<NpcActorState>(), $"actor section: {ex.Message}");
        }
    }
}
