using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Services;
using Radicle.Interop;
using EffectOutcome = OpenCommonwealth.Services.Dialogue.EffectOutcome;
using RadicleKey = Radicle.Interop.FormKey;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public static class FurnitureClipSource
{
    private const string FurnitureBaseMeta = "fo4_base_form_key";
    private const string TemplateRacePath = @"RACE\SubgraphTemplateRace";
    private const string AdditiveRacePath = @"RACE\SubgraphAdditiveRace";

    public static FurnitureClips? Prepare(Node3D puppet, Node3D furniture, (string Npc, string Ref)? identity = null, int? slot = null)
    {
        try
        {
            return Build(puppet, furniture, identity, slot);
        }
        catch (Exception ex)
        {
            GD.Print($"[Package] stub, no furniture clips for {puppet.Name}: {ex.Message}.");
            return null;
        }
    }

    private static FurnitureClips? Build(Node3D puppet, Node3D furniture, (string Npc, string Ref)? identity, int? slot)
    {
        var records = GameLoader.Records;
        var env = records.Environment;
        string npcText = identity?.Npc ?? (puppet.HasMeta(NpcPuppetMeta.ResolvedMeta)
            ? puppet.GetMeta(NpcPuppetMeta.ResolvedMeta).AsString()
            : puppet.GetMeta(NpcPuppetMeta.BaseKeyMeta).AsString());
        if (!GameLoader.TryParseKey(npcText, out RadicleKey npcKey) || env.Winner(npcKey) is not { } npcRecord)
            return Stub(puppet, "the NPC record does not resolve");
        ulong seed = NpcPuppetMeta.SeedFor(identity?.Ref ?? puppet.GetMeta(NpcPuppetMeta.RefKeyMeta).AsString());
        var visual = env.NpcVisual(npcRecord, NpcSpawnStats.LevelOf(npcText, npcKey).Level, seed);
        if (visual.SkeletonHkxEntry is not { } skeleton || !ActorRigAssembly.IsSafeEntry(skeleton))
            return Stub(puppet, "the NPC has no usable skeleton");
        if (visual.Race is not { } race || records.Winner(race) is not { } raceRecord)
            return Stub(puppet, "the race does not resolve");

        if (!GameLoader.TryParseKey(furniture.GetMeta(FurnitureBaseMeta).AsString(), out RadicleKey furnitureKey) || env.Winner(furnitureKey) is not { } furnitureRecord)
            return Stub(puppet, "the furniture base does not resolve");
        var furnitureKeywords = env.FurnitureKeywords(furnitureRecord);
        var actorKeywords = records.Keywords(raceRecord).Cast<FormKey?>().ToArray();
        var rows = FurnitureClipDirs.RaceChain(key => ReadRace(records, key), race);
        var dirs = FurnitureClipDirs.Directories(rows, furnitureKeywords, actorKeywords);

        var slots = FurnitureLookup.Of(furniture)?.Slots;
        var sides = slot is not null
            ? FurnitureSlots.SidesFor(slots, slot.Value)
            : SidesNearest(furniture, puppet.GlobalPosition, slots);
        var listed = new Dictionary<string, IReadOnlyCollection<string>>();
        IReadOnlyCollection<string> Files(string dir)
        {
            if (!listed.TryGetValue(dir, out var files))
                listed[dir] = files = FurnitureClips.DirectFiles(dir, GameLoader.RadicleArchives.List(dir + "/", ".hkx").Select(l => l.Path));
            return files;
        }
        var clips = FurnitureClips.Pick(dirs, Files, FurnitureClips.SidesOf(sides));
        if (!clips.Entries().Any()) return Stub(puppet, "no clip for the furniture's directories");

        if (ToolPaths.Fallout4Root() is not { } fo4) return Stub(puppet, "the Fallout 4 install was not found");
        string temp = Path.Combine(Path.GetTempPath(), "OCFurn_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            NpcIdle.Ensure(clips.Entries(), skeleton, Path.Combine(fo4, "Data"), temp);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
        return clips;
    }

    private static (IReadOnlyList<RaceSubgraphRow> Rows, FormKey? Template, IReadOnlyList<FormKey> Additive) ReadRace(RecordSource records, FormKey race)
    {
        if (records.Winner(race) is not { } record) return (Array.Empty<RaceSubgraphRow>(), null, Array.Empty<FormKey>());
        var additive = new List<FormKey>();
        if (records.TryListSize(record, AdditiveRacePath, out var count))
            for (var i = 0; i < count; i++)
                if (records.LinkKey(record, AdditiveRacePath, i) is { } added) additive.Add(added);
        return (records.Environment.RaceSubgraphs(record), records.LinkKey(record, TemplateRacePath), additive);
    }

    private static FurnitureMarkerSides SidesNearest(Node3D furniture, Vector3 from, IReadOnlyList<FurnitureSlot>? slots)
    {
        if (slots is not { Count: > 0 }) return FurnitureMarkerSides.None;
        var local = furniture.ToLocal(from);
        var distances = slots.Select(slot =>
        {
            var pose = FurnitureSlots.Local(slot);
            return (double)new Vector3((float)pose.X, (float)pose.Y, (float)pose.Z).DistanceSquaredTo(local);
        }).ToList();
        int best = FurnitureSlots.Nearest(distances);
        return best < 0 ? FurnitureMarkerSides.None : slots[best].Sides;
    }

    private static FurnitureClips? Stub(Node3D puppet, string reason)
    {
        GD.Print($"[Package] stub, no furniture clips for {puppet.Name}: {reason}.");
        return null;
    }
}
