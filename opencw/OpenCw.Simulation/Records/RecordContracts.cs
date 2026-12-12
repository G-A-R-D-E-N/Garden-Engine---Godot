namespace OpenCommonwealth.Services.Ui.Records
{
using System.Collections.Generic;
using OpenCommonwealth.Services.Furniture;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using LevelReason = Radicle.Interop.Native.LevelReason;
using NpcTemplateReason = Radicle.Interop.Native.NpcTemplateReason;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;

public interface IRecordReader
{
    long FailureCount { get; }

    string? Signature(string id);

    string? EditorId(string id);

    string? Name(string id);

    string? Scalar(string id, string path);

    string? Text(string id, string path);

    string? Description(string id);

    IReadOnlyList<string>? List(string id, string path);

    string? ResolveFormId(string id, uint rawFormId);

    IReadOnlyList<string> FormLinks(string id, string subrecord);

    IReadOnlyList<RecordCondition>? RecipeConditions(string id);

    IReadOnlyList<RecordCondition>? Conditions(string id);

    int? ConditionCount(string id);

    LockData? Lock(string id);

    IReadOnlyList<string> Winners(string signature);

    string? FindEditorId(string editorId, string? signature = null);

    IReadOnlyList<AliasDisplay> AliasDisplays(string questId);

    IReadOnlyList<QuestAliasRef> QuestAliases(string questId) => [];

    IReadOnlyList<string> WorldspaceMapMarkers(string worldspaceId);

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

    IdleMarkerRecordInfo? IdleMarkerInfoOf(string id) => null;

    FurnitureRecordInfo? FurnitureInfoOf(string id) => null;

    IReadOnlyList<OmodPropertyEntry>? OmodProperties(string id);

    (string? OwnerKey, bool? NoCrime, int? Rank)? Ownership(string id) => null;

    string? CellOf(string id) => null;

    (string? OwnerKey, int? Rank)? CellOwner(string cellId) => null;

    IReadOnlyList<InventoryStack>? ContainerItems(string id) => null;

    IReadOnlyList<InventoryStack>? LeveledPick(string id, uint level, ulong seed, int count) => null;

    (NpcTemplateReason Reason, string? SourceKey)? NpcTemplateSource(string id) => null;

    (NpcTemplateReason Reason, string? SourceKey)? NpcTemplateSource(string id, NpcTemplateSlot slot) => NpcTemplateSource(id);

    bool? NpcFemale(string id) => null;

    (uint Level, LevelReason Reason)? ActorLevel(string id, uint playerLevel) => null;

    PerkEntryPointsRecord? PerkEntryPoints(FormKey perk) => null;

    IReadOnlyList<HeldPerk>? NpcPerks(string npcBaseKey) => null;

    string? PlacedBase(string id) => null;

    string? NpcTemplateOwner(string id, string slot) => null;

    IReadOnlyList<BodyPartFact>? BodyParts(string bptdId) => null;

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

public sealed record RecordBounds(double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ);

public sealed record PlacementFacts(string? Cell, string? Location, bool Deleted, int LocationRefCount);

public sealed record BodyPartFact(string? Name, string? Node, string? Target, byte PartType, float DamageMult, byte Flags, byte HealthPercent, byte ToHitChance, byte? GeometrySegmentIndex);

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

public sealed record RadioReceiverFacts(string Transmitter, double Frequency, double? MinWeakDistance, double? MaxWeakDistance, bool IgnoresDistance);

public sealed record RadioBroadcastFacts(string Topic, string? Info, string? Sound, string? Text, bool IsMusicTrack, bool IsDjCommentary);

public sealed record RadioStaticFacts(string Transmitter, double? AttenuationPerUnit, double? StaticLevel);
}

namespace OpenCommonwealth.Services.Ui.Workbench
{
using Radicle.Interop;

public interface IRecipeFacts
{
    double? Level { get; }

    bool? HasPerk(FormKey perk);

    bool? HasKeyword(FormKey keyword);

    double? Global(FormKey global);

    int ItemCount(FormKey item);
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
}
}

namespace OpenCommonwealth.Services.Ui.Records
{
public sealed record InventoryStack(string Id, int Count);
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
