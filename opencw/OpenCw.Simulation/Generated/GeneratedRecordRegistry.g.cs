#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace OpenCommonwealth.Services.Records;

public enum RecordCategory
{
    Core,
    World,
    Actor,
    Item,
    MagicAndCombat,
    QuestAndDialogue,
    Audio,
    VisualAndLighting,
}

public enum RecordRuntimeStatus
{
    WiredInRuntime,
    TypedInRadicleUnwired,
    ParsedInRadicleOnly,
}

public sealed record EsmRecordMetadata(
    string Signature,
    int XEditLine,
    RecordCategory Category,
    string ParityTier,
    int ScalarRows,
    int StringRows,
    int FormLinkFields,
    int FormLinkLists,
    bool HasTypedModule,
    string? TypedModule,
    RecordRuntimeStatus RuntimeStatus,
    string? SuggestedTargetFile);

public static class GeneratedRecordRegistry
{
    public const int TotalSignatureCount = 147;

    private static readonly EsmRecordMetadata[] AllEntries =
    [
        new("AACT", 6970, RecordCategory.Actor, "L4", 5, 1, 1, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("ACHR", 4483, RecordCategory.World, "L4", 37, 1, 21, 1, true, "plugin/placed_decode, forms/placed_reference_edit", RecordRuntimeStatus.WiredInRuntime, null),
        new("ACTI", 5611, RecordCategory.World, "L4", 29, 4, 14, 0, true, "environment/base_records", RecordRuntimeStatus.TypedInRadicleUnwired, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("ADDN", 7796, RecordCategory.World, "L4", 16, 1, 3, 0, true, "environment/base_records", RecordRuntimeStatus.TypedInRadicleUnwired, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("AECH", 12206, RecordCategory.Audio, "L4", 12, 0, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("ALCH", 5691, RecordCategory.Item, "L4", 32, 5, 13, 0, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("AMDL", 12246, RecordCategory.VisualAndLighting, "L4", 16, 0, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("AMMO", 5741, RecordCategory.Item, "L4", 30, 4, 9, 0, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("ANIO", 5777, RecordCategory.Actor, "L4", 7, 2, 1, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("AORU", 12268, RecordCategory.Actor, "L4", 5, 0, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("ARMA", 5845, RecordCategory.Item, "L4", 16, 4, 12, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Gameplay/Items/RadicleItemCatalog.cs"),
        new("ARMO", 5786, RecordCategory.Item, "L4", 47, 8, 18, 1, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("ARTO", 9362, RecordCategory.VisualAndLighting, "L4", 15, 1, 2, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("ASPC", 7057, RecordCategory.Audio, "L4", 8, 0, 3, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Audio/RadicleAudioCatalog.cs"),
        new("ASTP", 9135, RecordCategory.MagicAndCombat, "L4", 1, 4, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("AVIF", 7826, RecordCategory.Actor, "L4", 3, 0, 0, 0, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("BNDS", 12280, RecordCategory.World, "L4", 14, 0, 1, 0, true, "environment/base_records", RecordRuntimeStatus.WiredInRuntime, null),
        new("BOOK", 5891, RecordCategory.Item, "L4", 30, 5, 11, 0, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("BPTD", 7693, RecordCategory.Actor, "L4", 24, 7, 11, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("CAMS", 7880, RecordCategory.VisualAndLighting, "L4", 23, 1, 2, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("CELL", 5953, RecordCategory.World, "L4", 41, 1, 13, 2, true, "forms/cell, environment/world", RecordRuntimeStatus.WiredInRuntime, null),
        new("CLAS", 6102, RecordCategory.Actor, "L4", 2, 1, 1, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("CLFM", 9572, RecordCategory.VisualAndLighting, "L4", 2, 0, 0, 0, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("CLMT", 6115, RecordCategory.VisualAndLighting, "L4", 14, 3, 2, 0, true, "environment/base_records", RecordRuntimeStatus.WiredInRuntime, null),
        new("CMPO", 12294, RecordCategory.Item, "L4", 7, 0, 3, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("COBJ", 10266, RecordCategory.Item, "L4", 3, 1, 6, 1, true, "forms/components", RecordRuntimeStatus.TypedInRadicleUnwired, "Services/Gameplay/Items/RadicleItemCatalog.cs"),
        new("COLL", 9547, RecordCategory.MagicAndCombat, "L4", 6, 1, 0, 1, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("CONT", 6176, RecordCategory.World, "L4", 31, 3, 14, 0, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("CPTH", 7930, RecordCategory.VisualAndLighting, "L4", 1, 0, 2, 1, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("CSTY", 6233, RecordCategory.Actor, "L4", 49, 0, 0, 0, true, "environment/behavior", RecordRuntimeStatus.TypedInRadicleUnwired, "scripts/Actors/Runtime/PackageRunner.cs"),
        new("DEBR", 7388, RecordCategory.World, "L4", 0, 0, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("DFOB", 12304, RecordCategory.Core, "L4", 0, 0, 0, 1, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("DIAL", 6309, RecordCategory.QuestAndDialogue, "L4", 5, 1, 3, 0, true, "environment/dialogue", RecordRuntimeStatus.WiredInRuntime, null),
        new("DLBR", 8778, RecordCategory.QuestAndDialogue, "L4", 2, 0, 2, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "OpenCw.Papyrus/Scenes/RadicleSceneSource.cs"),
        new("DLVW", 8819, RecordCategory.QuestAndDialogue, "L4", 0, 0, 2, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "OpenCw.Papyrus/Scenes/RadicleSceneSource.cs"),
        new("DMGT", 12310, RecordCategory.Item, "L4", 0, 0, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("DOBJ", 8618, RecordCategory.Core, "L4", 0, 0, 0, 0, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("DOOR", 6477, RecordCategory.World, "L4", 27, 3, 10, 1, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("DUAL", 9452, RecordCategory.MagicAndCombat, "L4", 7, 0, 5, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("ECZN", 8022, RecordCategory.World, "L4", 4, 0, 2, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("EFSH", 6510, RecordCategory.VisualAndLighting, "L4", 54, 6, 1, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Worldspace/Weather/RadicleWeatherCatalog.cs"),
        new("ENCH", 6726, RecordCategory.MagicAndCombat, "L4", 16, 0, 3, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Gameplay/Items/RadicleItemCatalog.cs"),
        new("EQUP", 8835, RecordCategory.Actor, "L4", 1, 0, 1, 1, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("EXPL", 7334, RecordCategory.MagicAndCombat, "L4", 28, 1, 7, 0, true, "forms/proj_expl_hazd", RecordRuntimeStatus.TypedInRadicleUnwired, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("EYES", 6752, RecordCategory.Actor, "L4", 1, 2, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("FACT", 6785, RecordCategory.Actor, "L4", 18, 0, 9, 0, true, "forms/faction", RecordRuntimeStatus.TypedInRadicleUnwired, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("FLOR", 12167, RecordCategory.World, "L4", 33, 3, 9, 0, true, "environment/vegetation", RecordRuntimeStatus.TypedInRadicleUnwired, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("FLST", 7574, RecordCategory.Core, "L4", 0, 0, 0, 1, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("FSTP", 8686, RecordCategory.Audio, "L4", 0, 1, 1, 0, true, "environment/sound", RecordRuntimeStatus.TypedInRadicleUnwired, "Services/Audio/RadicleAudioCatalog.cs"),
        new("FSTS", 8692, RecordCategory.Audio, "L4", 5, 0, 1, 5, true, "environment/sound", RecordRuntimeStatus.WiredInRuntime, null),
        new("FURN", 6848, RecordCategory.World, "L4", 63, 4, 14, 1, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("GDRY", 12322, RecordCategory.VisualAndLighting, "L4", 15, 0, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Worldspace/Weather/RadicleWeatherCatalog.cs"),
        new("GLOB", 6921, RecordCategory.Core, "L4", 2, 0, 0, 0, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("GMST", 6936, RecordCategory.Core, "L4", 3, 1, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("GRAS", 9612, RecordCategory.World, "L4", 23, 1, 1, 0, true, "environment/vegetation", RecordRuntimeStatus.TypedInRadicleUnwired, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("HAZD", 7180, RecordCategory.MagicAndCombat, "L4", 22, 1, 6, 0, true, "forms/proj_expl_hazd", RecordRuntimeStatus.TypedInRadicleUnwired, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("HDPT", 7006, RecordCategory.Actor, "L4", 10, 2, 4, 1, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("IDLE", 9646, RecordCategory.Actor, "L4", 5, 3, 2, 0, true, "environment/behavior", RecordRuntimeStatus.WiredInRuntime, null),
        new("IDLM", 7098, RecordCategory.World, "L4", 17, 1, 3, 0, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("IMAD", 7466, RecordCategory.VisualAndLighting, "L4", 184, 0, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Worldspace/Weather/RadicleWeatherCatalog.cs"),
        new("IMGS", 7393, RecordCategory.VisualAndLighting, "L4", 36, 1, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Worldspace/Weather/RadicleWeatherCatalog.cs"),
        new("INFO", 9672, RecordCategory.QuestAndDialogue, "L4", 15, 7, 13, 0, true, "forms/info_copy, environment/dialogue", RecordRuntimeStatus.WiredInRuntime, null),
        new("INGR", 9788, RecordCategory.Item, "L4", 32, 5, 10, 0, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("INNR", 12337, RecordCategory.Item, "L4", 7, 1, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("IPCT", 7978, RecordCategory.MagicAndCombat, "L4", 27, 1, 7, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("IPDS", 8014, RecordCategory.MagicAndCombat, "L4", 0, 0, 2, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("KEYM", 9823, RecordCategory.Item, "L4", 27, 5, 8, 0, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("KSSM", 12387, RecordCategory.Audio, "L4", 1, 0, 3, 1, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("KYWD", 6947, RecordCategory.Core, "L4", 5, 2, 1, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("LAND", 9846, RecordCategory.World, "L2", 0, 0, 0, 0, true, "environment/terrain", RecordRuntimeStatus.TypedInRadicleUnwired, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("LAYR", 12400, RecordCategory.Core, "L4", 0, 0, 1, 0, true, "environment/base_records", RecordRuntimeStatus.TypedInRadicleUnwired, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("LCRT", 6962, RecordCategory.World, "L4", 5, 0, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("LCTN", 8039, RecordCategory.World, "L4", 16, 0, 30, 0, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("LENS", 12405, RecordCategory.VisualAndLighting, "L4", 12, 2, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("LGTM", 8629, RecordCategory.VisualAndLighting, "L4", 81, 0, 1, 0, true, "environment/world", RecordRuntimeStatus.TypedInRadicleUnwired, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("LIGH", 9871, RecordCategory.VisualAndLighting, "L4", 44, 6, 10, 0, true, "environment/base_records", RecordRuntimeStatus.WiredInRuntime, null),
        new("LSCR", 9946, RecordCategory.QuestAndDialogue, "L4", 4, 1, 2, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("LTEX", 9967, RecordCategory.World, "L4", 3, 0, 2, 1, true, "environment/terrain, environment/vegetation", RecordRuntimeStatus.WiredInRuntime, null),
        new("LVLI", 10009, RecordCategory.Item, "L4", 13, 0, 4, 0, true, "forms/leveled_list", RecordRuntimeStatus.WiredInRuntime, null),
        new("LVLN", 9986, RecordCategory.Actor, "L4", 20, 1, 4, 0, true, "forms/leveled_list", RecordRuntimeStatus.TypedInRadicleUnwired, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("LVSP", 10033, RecordCategory.MagicAndCombat, "L4", 9, 0, 0, 0, true, "forms/leveled_list, forms/leveled_spell", RecordRuntimeStatus.TypedInRadicleUnwired, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("MATO", 9375, RecordCategory.MagicAndCombat, "L4", 19, 1, 1, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("MATT", 7958, RecordCategory.MagicAndCombat, "L4", 12, 2, 2, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("MESG", 8179, RecordCategory.QuestAndDialogue, "L4", 2, 1, 1, 0, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("MGEF", 10052, RecordCategory.MagicAndCombat, "L4", 17, 0, 18, 1, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Gameplay/Items/RadicleItemCatalog.cs"),
        new("MISC", 10212, RecordCategory.Item, "L4", 21, 4, 9, 0, true, "forms/components", RecordRuntimeStatus.WiredInRuntime, null),
        new("MOVT", 9393, RecordCategory.Actor, "L4", 61, 1, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("MSTT", 7067, RecordCategory.World, "L4", 26, 3, 8, 0, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("MSWP", 12437, RecordCategory.World, "L4", 1, 2, 0, 0, true, "environment/material_swap", RecordRuntimeStatus.WiredInRuntime, null),
        new("MUSC", 8665, RecordCategory.Audio, "L4", 4, 0, 0, 1, true, "environment/sound", RecordRuntimeStatus.TypedInRadicleUnwired, "Services/Audio/RadicleAudioCatalog.cs"),
        new("MUST", 8795, RecordCategory.Audio, "L4", 7, 2, 0, 1, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Audio/RadicleAudioCatalog.cs"),
        new("NAVI", 7240, RecordCategory.World, "L4", 4, 0, 1, 0, true, "environment/navmesh", RecordRuntimeStatus.TypedInRadicleUnwired, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("NAVM", 7212, RecordCategory.World, "L4", 0, 0, 0, 0, true, "environment/navmesh", RecordRuntimeStatus.WiredInRuntime, null),
        new("NOCM", 12453, RecordCategory.World, "L4", 1, 1, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("NOTE", 12470, RecordCategory.Item, "L4", 16, 3, 7, 0, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("NPC_", 10286, RecordCategory.Actor, "L4", 112, 4, 57, 3, true, "forms/npc", RecordRuntimeStatus.WiredInRuntime, null),
        new("OMOD", 12501, RecordCategory.Item, "L4", 26, 1, 2, 2, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Gameplay/Items/RadicleItemCatalog.cs"),
        new("OTFT", 9357, RecordCategory.Actor, "L4", 0, 0, 0, 1, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("OVIS", 12546, RecordCategory.Core, "L4", 0, 0, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("PACK", 10526, RecordCategory.Actor, "L4", 26, 0, 12, 0, true, "environment/behavior", RecordRuntimeStatus.WiredInRuntime, null),
        new("PARW", 5944, RecordCategory.MagicAndCombat, "L4", 15, 0, 10, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("PBAR", 5945, RecordCategory.MagicAndCombat, "L4", 15, 0, 10, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("PBEA", 5946, RecordCategory.MagicAndCombat, "L4", 15, 0, 10, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("PCON", 5947, RecordCategory.MagicAndCombat, "L4", 15, 0, 10, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("PERK", 7582, RecordCategory.Actor, "L4", 12, 3, 2, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Gameplay/Items/RadicleItemCatalog.cs"),
        new("PFLA", 5948, RecordCategory.MagicAndCombat, "L4", 15, 0, 10, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("PGRE", 5949, RecordCategory.MagicAndCombat, "L4", 15, 0, 10, 0, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("PHZD", 5950, RecordCategory.MagicAndCombat, "L4", 15, 0, 10, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("PKIN", 12571, RecordCategory.World, "L4", 7, 1, 1, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("PLYR", 12129, RecordCategory.Actor, "L4", 0, 0, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("PMIS", 5951, RecordCategory.MagicAndCombat, "L4", 15, 0, 10, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("PROJ", 7115, RecordCategory.MagicAndCombat, "L4", 40, 4, 15, 0, true, "forms/proj_expl_hazd", RecordRuntimeStatus.TypedInRadicleUnwired, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("QUST", 10684, RecordCategory.QuestAndDialogue, "L4", 18, 6, 6, 1, true, "forms/quest_alias_edit, forms/quest_aliases_decode, forms/quest_objectives, forms/quest_stages", RecordRuntimeStatus.WiredInRuntime, null),
        new("RACE", 11054, RecordCategory.Actor, "L4", 151, 22, 47, 10, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("REFR", 11347, RecordCategory.World, "L4", 104, 0, 37, 1, true, "plugin/placed_decode, forms/placed_reference_edit", RecordRuntimeStatus.WiredInRuntime, null),
        new("REGN", 11870, RecordCategory.World, "L4", 12, 1, 7, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("RELA", 8848, RecordCategory.Actor, "L4", 2, 0, 3, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("REVB", 9593, RecordCategory.Audio, "L4", 13, 0, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Audio/RadicleAudioCatalog.cs"),
        new("RFCT", 6163, RecordCategory.VisualAndLighting, "L4", 1, 0, 2, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("RFGP", 12582, RecordCategory.World, "L4", 0, 1, 2, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("SCCO", 12593, RecordCategory.Audio, "L4", 2, 0, 2, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("SCEN", 8879, RecordCategory.QuestAndDialogue, "L4", 7, 1, 0, 0, true, "environment/dialogue", RecordRuntimeStatus.WiredInRuntime, null),
        new("SCOL", 12627, RecordCategory.World, "L4", 13, 2, 2, 0, true, "forms/static_collection", RecordRuntimeStatus.WiredInRuntime, null),
        new("SCSN", 12650, RecordCategory.Audio, "L4", 2, 0, 1, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("SMBN", 8720, RecordCategory.QuestAndDialogue, "L4", 2, 0, 2, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("SMEN", 8762, RecordCategory.QuestAndDialogue, "L4", 3, 0, 2, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("SMQN", 8735, RecordCategory.QuestAndDialogue, "L4", 4, 0, 2, 1, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("SNCT", 9469, RecordCategory.Audio, "L4", 5, 0, 2, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Audio/RadicleAudioCatalog.cs"),
        new("SNDR", 9406, RecordCategory.Audio, "L4", 11, 3, 5, 0, true, "environment/sound", RecordRuntimeStatus.WiredInRuntime, null),
        new("SOPM", 9489, RecordCategory.Audio, "L4", 24, 0, 1, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Audio/RadicleAudioCatalog.cs"),
        new("SOUN", 11961, RecordCategory.Audio, "L4", 9, 0, 1, 0, true, "environment/sound", RecordRuntimeStatus.WiredInRuntime, null),
        new("SPEL", 12030, RecordCategory.MagicAndCombat, "L4", 17, 0, 3, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Gameplay/Items/RadicleItemCatalog.cs"),
        new("SPGD", 6128, RecordCategory.VisualAndLighting, "L4", 12, 1, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("STAG", 12663, RecordCategory.Core, "L4", 0, 0, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("STAT", 12045, RecordCategory.World, "L4", 19, 5, 5, 0, true, "environment/base_records", RecordRuntimeStatus.WiredInRuntime, null),
        new("TACT", 5672, RecordCategory.World, "L4", 24, 3, 7, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("TERM", 12671, RecordCategory.World, "L4", 29, 7, 7, 0, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("TES4", 12091, RecordCategory.Core, "L0", 0, 0, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("TREE", 12134, RecordCategory.World, "L4", 29, 1, 3, 0, true, "environment/vegetation", RecordRuntimeStatus.WiredInRuntime, null),
        new("TRNS", 12774, RecordCategory.Core, "L4", 9, 0, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("TXST", 6984, RecordCategory.World, "L4", 19, 9, 0, 0, true, "environment/terrain", RecordRuntimeStatus.WiredInRuntime, null),
        new("VTYP", 7950, RecordCategory.Actor, "L4", 1, 0, 0, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
        new("WATR", 12788, RecordCategory.World, "L4", 71, 4, 5, 0, true, "environment/base_records", RecordRuntimeStatus.WiredInRuntime, null),
        new("WEAP", 12877, RecordCategory.Item, "L4", 88, 3, 36, 1, false, null, RecordRuntimeStatus.WiredInRuntime, null),
        new("WRLD", 13110, RecordCategory.World, "L4", 39, 4, 8, 0, true, "environment/world", RecordRuntimeStatus.WiredInRuntime, null),
        new("WTHR", 13034, RecordCategory.VisualAndLighting, "L4", 131, 33, 9, 0, true, "forms/weather, environment/base_records", RecordRuntimeStatus.WiredInRuntime, null),
        new("ZOOM", 13180, RecordCategory.VisualAndLighting, "L4", 5, 0, 1, 0, false, null, RecordRuntimeStatus.ParsedInRadicleOnly, "Services/Records/RadicleRuntimeRecordBridge.cs"),
    ];

    private static readonly Dictionary<string, EsmRecordMetadata> Lookup = BuildLookup();

    public static IReadOnlyList<EsmRecordMetadata> All => AllEntries;

    public static IReadOnlyDictionary<string, EsmRecordMetadata> BySignature => Lookup;

    public static bool TryGet(string? signature, [NotNullWhen(true)] out EsmRecordMetadata? metadata)
    {
        if (string.IsNullOrWhiteSpace(signature))
        {
            metadata = null;
            return false;
        }
        return Lookup.TryGetValue(signature, out metadata);
    }

    public static EsmRecordMetadata? GetOrNull(string? signature) =>
        TryGet(signature, out var metadata) ? metadata : null;

    public static bool IsKnown(string? signature) =>
        !string.IsNullOrWhiteSpace(signature) && Lookup.ContainsKey(signature);

    public static bool HasTypedModule(string? signature) =>
        TryGet(signature, out var metadata) && metadata.HasTypedModule;

    public static bool IsWiredInRuntime(string? signature) =>
        TryGet(signature, out var metadata) && metadata.RuntimeStatus == RecordRuntimeStatus.WiredInRuntime;

    public static IReadOnlyList<EsmRecordMetadata> ByCategory(RecordCategory category)
    {
        var matches = new List<EsmRecordMetadata>();
        foreach (var entry in AllEntries)
        {
            if (entry.Category == category) matches.Add(entry);
        }
        return matches;
    }

    public static IReadOnlyList<EsmRecordMetadata> ByRuntimeStatus(RecordRuntimeStatus status)
    {
        var matches = new List<EsmRecordMetadata>();
        foreach (var entry in AllEntries)
        {
            if (entry.RuntimeStatus == status) matches.Add(entry);
        }
        return matches;
    }

    private static Dictionary<string, EsmRecordMetadata> BuildLookup()
    {
        var map = new Dictionary<string, EsmRecordMetadata>(AllEntries.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in AllEntries)
        {
            map[entry.Signature] = entry;
        }
        return map;
    }
}
