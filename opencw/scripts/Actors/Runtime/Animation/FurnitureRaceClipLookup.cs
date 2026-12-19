using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Godot;
using OpenCommonwealth.Services;
using FormKey = Radicle.Interop.FormKey;
using FurnitureMarkerSides = Radicle.Interop.FurnitureMarkerSides;
using RaceSubgraphRow = Radicle.Interop.RaceSubgraphRow;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal static class FurnitureRaceClipLookup
{
    private static readonly ConcurrentDictionary<(int Session, string Dir), IReadOnlyCollection<string>> DirectFileCache = new();
    private static int _cacheSession = -1;

    public static FurnitureClips Pick(
        IFurnitureRecords records,
        Node3D puppet,
        Node3D furniture,
        FormKey race,
        IReadOnlyList<FormKey?> furnitureKeywords,
        IReadOnlyCollection<FormKey> actorKeywords,
        int? slot)
    {
        var slots = FurnitureLookup.Of(furniture)?.Slots;
        var selectedSlot = ResolveSlot(furniture, puppet.GlobalPosition, slots, slot);
        var keywords = furnitureKeywords.ToList();
        if (selectedSlot?.Keyword is { } slotKeyword && !keywords.Contains(slotKeyword))
            keywords.Add(slotKeyword);
        var rows = FurnitureClipDirs.RaceChain(key => ReadRace(records, key), race);
        var dirs = FurnitureClipDirs.Directories(rows, keywords, actorKeywords.Cast<FormKey?>().ToArray(), selectedSlot?.Keyword);
        var sides = selectedSlot?.Sides ?? FurnitureMarkerSides.None;
        int session = GameLoader.SessionId;
        if (Interlocked.Exchange(ref _cacheSession, session) != session) DirectFileCache.Clear();
        IReadOnlyCollection<string> Files(string dir) =>
            DirectFileCache.GetOrAdd((session, dir), static key =>
                FurnitureClips.DirectFiles(key.Dir, HkxArchiveIndex.ListUnder(key.Dir)));
        return FurnitureClips.Pick(dirs, Files, FurnitureClips.SidesOf(sides));
    }

    internal static (IReadOnlyList<RaceSubgraphRow> Rows, FormKey? Template, IReadOnlyList<FormKey> Additive) ReadRace(RecordSource records, FormKey race) =>
        ReadRace(RadicleFurnitureRecords.For(records), race);

    internal static (IReadOnlyList<RaceSubgraphRow> Rows, FormKey? Template, IReadOnlyList<FormKey> Additive) ReadRace(IFurnitureRecords records, FormKey race) =>
        records.Race(race);

    private static FurnitureSlot? ResolveSlot(Node3D furniture, Vector3 from, IReadOnlyList<FurnitureSlot>? slots, int? slot)
    {
        if (slots is not { Count: > 0 }) return null;
        if (slot is { } index) return index >= 0 && index < slots.Count ? slots[index] : null;
        var local = furniture.ToLocal(from);
        var distances = slots.Select(s =>
        {
            var pose = FurnitureSlots.Local(s);
            return (double)new Vector3((float)pose.X, (float)pose.Y, (float)pose.Z).DistanceSquaredTo(local);
        }).ToList();
        int best = FurnitureSlots.Nearest(distances);
        return best < 0 ? null : slots[best];
    }
}
