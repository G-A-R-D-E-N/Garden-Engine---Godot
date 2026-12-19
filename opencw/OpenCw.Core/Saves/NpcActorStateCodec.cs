using System;
using System.Collections.Generic;
using System.Text;

namespace OpenCommonwealth.Services;

public interface INpcActorStateCodec
{
    string SaveSectionName { get; }
    byte[] EncodeActors(IReadOnlyList<NpcActorState> actors);
    IReadOnlyList<NpcActorState> DecodeActors(byte[] payload);
}

public sealed class JsonNpcActorStateCodec : INpcActorStateCodec
{
    public string SaveSectionName => "npc.actors.json";

    public byte[] EncodeActors(IReadOnlyList<NpcActorState> actors) => Encoding.UTF8.GetBytes(NpcActorStateFile.Serialize(actors));

    public IReadOnlyList<NpcActorState> DecodeActors(byte[] payload) => NpcActorStateFile.Deserialize(Encoding.UTF8.GetString(payload));
}

public sealed record NpcActorLoad(GeSaveStatus Status, IReadOnlyList<NpcActorState> Actors, string Message);

public static class NpcActorSave
{
    public static INpcActorStateCodec Codec { get; } = new JsonNpcActorStateCodec();

    public static byte[] Pack(IEnumerable<NpcActorState> actors, INpcActorStateCodec codec,
        IReadOnlyDictionary<string, byte[]>? extraSections = null)
    {
        var sections = extraSections is null
            ? new Dictionary<string, byte[]>(1)
            : new Dictionary<string, byte[]>(extraSections);
        IReadOnlyList<NpcActorState> list = actors as IReadOnlyList<NpcActorState> ?? new List<NpcActorState>(actors);
        sections[codec.SaveSectionName] = codec.EncodeActors(list);
        return GeSaveContainer.Write(sections);
    }

    public static NpcActorLoad DecodeNpcActors(GeSaveRead read, INpcActorStateCodec codec)
    {
        if (read.Status != GeSaveStatus.Ok) return new NpcActorLoad(read.Status, Array.Empty<NpcActorState>(), read.Message);
        if (!read.Sections.TryGetValue(codec.SaveSectionName, out var payload))
            return new NpcActorLoad(GeSaveStatus.Ok, Array.Empty<NpcActorState>(), "");
        try
        {
            return new NpcActorLoad(GeSaveStatus.Ok, codec.DecodeActors(payload), "");
        }
        catch (Exception ex)
        {
            return new NpcActorLoad(GeSaveStatus.Corrupt, Array.Empty<NpcActorState>(), $"actor section: {ex.Message}");
        }
    }
}
