namespace OpenCommonwealth.Services.Ui.Records
{
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Furniture;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using LevelReason = Radicle.Interop.Native.LevelReason;
using NpcTemplateReason = Radicle.Interop.Native.NpcTemplateReason;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;

public interface IRecordReader
{
    long FailureCount { get; }

    double? EngineDefault(string settingName) => null;

    static string? EditorIdOrKey(IRecordReader? records, string? id) => records is null || id is null ? id : records.EditorId(id) is { Length: > 0 } editorId ? editorId : id;

    static bool IsPlacedSignature(string? signature) => RecordSignatureTraits.IsPlaced(signature);

    string? Signature(string id);

    string? EditorId(string id);

    string? Name(string id);

    string? Scalar(string id, string path);

    string? DamageTypeActorValue(string damageType) => Scalar(damageType, "DMGT\\ActorValue");

    string? Text(string id, string path);

    string? Description(string id);

    IReadOnlyList<string>? List(string id, string path);

    string? ResolveFormId(string id, uint rawFormId);

    IReadOnlyList<string> FormLinks(string id, string subrecord);

    uint? RecordFlags(string id) => null;

    int? RecordFlagBit(string signature, string name)
    {
        foreach (var flag in Radicle.Interop.RecordFlagTable.For(signature))
            if (flag.Name == name) return flag.Bit;
        return null;
    }

    long? SchemaValue(string signature, string path, string name) => Radicle.Interop.RecordFieldSchemaEx.ValueOf(signature, path, name);

    bool HasFieldPath(string signature, string path) => true;

    IReadOnlyList<RecordSpellEffect>? SpellEffects(string id) => null;

    IReadOnlyList<string> PerkRankSpells(string perkId, int rank) => [];

    IReadOnlyList<(string QuestId, ushort Stage)> PerkQuestStages(string perkId, int rank) => [];

    IReadOnlyList<RecordCondition> SpellEffectConditions(string spellId, int effect) => [];

    IReadOnlyList<RecordCondition>? RecipeConditions(string id);

    IReadOnlyList<RecordCondition>? Conditions(string id);
    IReadOnlyList<RecordCondition>? EffectConditions(string id, int effect) => null;

    int? ConditionCount(string id);

    LockData? Lock(string id);

    IReadOnlyList<string> Winners(string signature);

    string? FindEditorId(string editorId, string? signature = null);

    IReadOnlyList<AliasDisplay> AliasDisplays(string questId);

    IReadOnlyList<string> AliasPackages(string questId, int aliasId) => [];

    IReadOnlyList<QuestAliasRef> QuestAliases(string questId) => [];

    IReadOnlyList<string> WorldspaceMapMarkers(string worldspaceId);

    MapMarkerFacts? MapMarker(string markerId) => null;

    bool? WorldspaceAllowsFastTravel(string worldspaceId) => null;

    WorldspaceLinkFacts? WorldspaceLink(string worldspaceId) => WorldspaceLinkDefaults.Of(this, worldspaceId);

    int? BenchTypeOf(string id);

    bool IsPowerArmorFrame(string id);

    IReadOnlyList<string> KeywordsOf(string id);

    RadioReceiverFacts? RadioReceiver(string transmitterId);

    RadioReceiverFacts? RadioReceiverDiagnostics(string transmitterId) =>
        RadioReceiver(transmitterId);

    RadioStaticFacts? RadioStatic(string transmitterId) => null;

    double? RadioAttenuation(string transmitterId) => null;

    IReadOnlyList<RadioBroadcastFacts>? RadioBroadcasts(string questId);

    IReadOnlyList<MagicEffectRow>? MagicEffectRows(string id) => null;

    EffectRecord? DecodeEffectRecord(string id) => null;

    string? ReferenceDisplayName(string id) => null;

    IReadOnlyList<string> BaseScriptNames(string id) => [];

    string? BaseScriptObject(string id, string property) => null;

    IdleMarkerRecordInfo? IdleMarkerInfoOf(string id) => null;

    FurnitureRecordInfo? FurnitureInfoOf(string id) => null;

    IReadOnlyList<KillIdle> KillIdleRows() => [];

    IReadOnlyList<OmodPropertyEntry>? OmodProperties(string id);

    (string? OwnerKey, bool? NoCrime, int? Rank)? Ownership(string id) => null;

    string? OwnershipGlobal(string id) => null;

    string? TeleportDoor(string id) => null;

    string? CellOf(string id) => null;

    string? EncounterZoneOf(string id) => null;

    (string? OwnerKey, int? Rank)? CellOwner(string cellId) => null;

    IReadOnlyList<InventoryStack>? ContainerItems(string id) => null;

    IReadOnlyList<InventoryStack>? LeveledPick(string id, uint level, ulong seed, int count) => null;

    (NpcTemplateReason Reason, string? SourceKey)? NpcTemplateSource(string id) => null;

    (NpcTemplateReason Reason, string? SourceKey)? NpcTemplateSource(string id, NpcTemplateSlot slot) => NpcTemplateSource(id);

    bool? NpcFemale(string id) => null;

    (uint Level, LevelReason Reason)? ActorLevel(string id, uint playerLevel) => null;

    PerkEntryPointsRecord? PerkEntryPoints(FormKey perk) => null;

    IReadOnlyList<HeldPerk>? NpcPerks(string npcBaseKey) => null;

    string? ResolveCell(string cellId) => RecordKey.TryParse(cellId, out var plugin, out var local) ? RecordKey.Format(plugin, local) : FindEditorId(cellId, "CELL");

    string? CellWorldspace(string cellId) => FormLinks(cellId, "CELL\\Worldspace").FirstOrDefault();

    IReadOnlyList<string>? CellChildren(string cellId) => null;

    string? WorldspaceTopCell(string worldspaceId) => WorldspaceLink(worldspaceId)?.TopCellId;

    bool IsPlaced(string id) => IRecordReader.IsPlacedSignature(Signature(id));

    string? MapMarkerName(int pluginIndex, string recordSignature, string subrecordSignature, uint stringId) => null;

    string? LayerParent(string id) => FormLinks(id, "LAYR\\Parent").FirstOrDefault();

    string? CellName(string id) => Name(id);

    IReadOnlyList<string>? WorldspaceCells(string worldspaceId) => null;

    IReadOnlyList<string> Plugins => [];

    IReadOnlyList<UsedByLink>? ReferencedBy(string id) => null;

    string? PlacedBase(string id) => null;

    string? NpcTemplateOwner(string id, string slot) => null;

    string? NpcTemplateList(string id, string slot) => null;

    IReadOnlyList<BodyPartFact>? BodyParts(string bptdId) => null;

    RaceGoreData? RaceGore(string raceId) => null;

    IReadOnlyList<(int Percentage, string Model)>? DebrisModels(string debrId) => null;

    TerminalRecord? Terminal(string id) => null;

    IReadOnlyList<QuestAliasBulkFact>? QuestAliasBulk() => null;

    RecordBounds? BoundsOf(string id) => null;

    PlacementFacts? PlacementOf(string id) => null;

    IReadOnlyList<string>? CellRefs(string cellId) => null;

    IReadOnlyList<string>? LocationRefs(string locationId) => null;

    string? ParentLocation(string locationId) => null;

    string? TopicQuest(string topicId) => null;

    IReadOnlyList<string> RegionsAt(string worldspaceId, float x, float y) => [];

    IReadOnlyList<RegionWeatherFacts> RegionWeathers(string regionId) => [];

    RecordWeatherFacts? WeatherFactsOf(string weatherId) => null;

    float? WeatherVolatilityMult(string weatherId) => null;

    double? GlobalConstant(string globalId) => null;
}

public sealed record MapMarkerFacts(string MarkerId, bool Visible, bool CanTravelTo, bool ShowAllHidden, int? Type, double? X, double? Y);

public sealed record UsedByLink(string Record, string? Type, int PluginIndex, string Subrecord);

public static class RecordSignatureTraits
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> TrapLikeBySignature = new();

    public static bool IsPlaced(string? signature) =>
        signature is "REFR" or "ACHR"
        || (signature is { Length: 4 } s && (s[0] | s[1] | s[2] | s[3]) <= 0x7F
            && TrapLikeBySignature.GetOrAdd(s, static sig => Vocabulary.Traits(sig).TrapLike));
}
public sealed record RecordBounds(double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ);

public sealed record PlacementFacts(string? Cell, string? Location, bool Deleted, int LocationRefCount);

public sealed record BodyPartFact(string? Name, string? Node, string? Target, byte PartType, float DamageMult, byte Flags, byte HealthPercent, byte ToHitChance, byte? GeometrySegmentIndex,
    byte ExplodableChance = 0, byte DismemberChance = 0, string? ActorValue = null,
    byte NonLethalDismembermentChance = 0, BodyPartGoreData? Gore = null);

public sealed record QuestAliasFact(string Kind, uint? Id, string? Name, bool FillSupported, string? FillTarget, string FillType);

public sealed record QuestAliasBulkFact(string QuestKey, IReadOnlyList<QuestAliasFact> Aliases);

public sealed record RegionWeatherFacts(string Weather, long Chance, string? Global);

public sealed record RecordWeatherFacts(
    string FormKey,
    string EditorId,
    RecordWeatherParameters? Parameters,
    IReadOnlyList<float> FogDistances,
    IReadOnlyList<RecordColor?> Colors,
    IReadOnlyList<float> CloudAlphas,
    int CloudColorLayers,
    int CloudColorTimes,
    IReadOnlyList<byte> CloudColors,
    IReadOnlyList<byte>? CloudSpeedX,
    IReadOnlyList<byte>? CloudSpeedY,
    IReadOnlyList<string?> CloudTextures,
    uint? DisabledCloudLayers,
    IReadOnlyList<RecordWeatherAmbient> Ambient,
    string Precipitation,
    float? VolatilityMult);

public sealed record RecordWeatherParameters(
    byte WindSpeed,
    byte TransitionDelta,
    byte PrecipitationBegin,
    byte PrecipitationEnd,
    byte LightningBegin,
    byte LightningEnd,
    byte LightningFrequency,
    byte Flags,
    RecordColor LightningColor,
    byte WindDirection,
    byte WindDirectionRange,
    byte? WindTurbulence);

public readonly record struct RecordColor(byte Red, byte Green, byte Blue);

public sealed record RecordWeatherAmbient(
    IReadOnlyList<RecordColor> Directional,
    RecordColor? Specular,
    RecordColor? AmbientUnused);

public static class RecordDoorwayLookups
{
    public const string DialSignature = "DIAL";
    public const string TopicQuestLink = "QNAM";
    public const string TopicQuestPath = "DIAL\\Quest";

    public static string? TopicId(IRecordReader reader, string topic)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return string.Equals(reader.Signature(topic), DialSignature, StringComparison.Ordinal) ? topic : null;
    }

    public static string? TopicQuest(IRecordReader reader, string topicId)
    {
        ArgumentNullException.ThrowIfNull(reader);
        foreach (var link in reader.FormLinks(topicId, TopicQuestLink))
            if (RecordKey.FormatNonZero(link) is { } quest)
                return quest;
        if (RecordKey.FormatNonZero(reader.Scalar(topicId, TopicQuestPath)) is { } scalar)
            return scalar;
        return RecordKey.FormatNonZero(reader.TopicQuest(topicId));
    }
}

public sealed record RecordSpellEffect(string EffectId, double Magnitude, int Duration, bool Conditional = false);

public sealed record RadioReceiverFacts(string Transmitter, double Frequency, double? MinWeakDistance, double? MaxWeakDistance, bool IgnoresDistance);

public sealed record RadioBroadcastFacts(string Topic, string? Info, string? Sound, string? Text, bool IsMusicTrack, bool IsDjCommentary);

public sealed record MagicEffectRow(string EffectId, float Magnitude, uint Duration, bool Conditional);

public sealed record RadioStaticFacts(string Transmitter, double? AttenuationPerUnit, double? StaticLevel);
}

namespace OpenCommonwealth.Services.Ui.Workbench
{
using OpenCommonwealth.Services.Papyrus.LiveState;
using Radicle.Interop;

public interface IRecipeFacts : IConditionFacts
{
    int ItemCount(FormKey item);

    int? IConditionFacts.ItemsHeld(FormKey item) => ItemCount(item);
}
}

namespace OpenCommonwealth.Services.Ui.Trade
{
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;

public enum BarterActor
{
    Player,
    Vendor,
}

public sealed record HeldPerk(FormKey Perk, int Rank);

public interface IBarterPerkSource
{
    IReadOnlyList<HeldPerk> Held(BarterActor actor);

    PerkEntryPointsRecord? EntryPoints(FormKey perk);

    IRecipeFacts? Facts(BarterActor actor);

    long ReadFailures => 0;
}
}

namespace OpenCommonwealth.Services.Ui.Records
{
public sealed record InventoryStack(
    string Id,
    int Count,
    string? Owner = null,
    int Rank = 0,
    double Condition = 1.0,
    string? FilterKeyword = null,
    IReadOnlyList<string>? FilterKeywords = null,
    string? OverrideName = null);
}

namespace OpenCommonwealth.Services.Ui.Records
{
    using global::Radicle.Interop;

public interface IRecordSource
{
    RadicleEnvironment Environment { get; }

    StringTables Strings { get; }
}
}

namespace OpenCommonwealth.Services.Ui.Records
{
public interface IItemStock
{
    int CountOf(string itemId);
}
}
