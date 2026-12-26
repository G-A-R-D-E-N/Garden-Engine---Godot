using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IScriptQueryHost : IScriptNativeHost
{
    (double X, double Y, double Z)? AnglesOf(string refKey);
    (double X, double Y, double Z)? PositionOf(string refKey);
    bool? MapMarkerVisible(string refKey);
    IReadOnlyList<string> RecordRefTypes(string refKey);
    bool FurnitureInUse(string refKey);
    bool FurnitureMarkerInUse(string refKey, int markerIndex, bool ignoreReserved = false) => false;
    bool IsInMenuMode();
    bool IsAiEnabled(string actorKey);
    string? EquippedWeaponOf(string actorKey);
    string? EquippedWeaponOf(string actorKey, int equipIndex) => equipIndex == 0 ? EquippedWeaponOf(actorKey) : null;
    bool MoveToEditorLocation(string refKey) => false;
    string? AmmoOf(string weaponKey);
    int CombatStateOf(string actorKey);
    int SleepStateOf(string actorKey);
    bool? Detects(string observerKey, string targetKey);
    bool? CellIsInterior(string cellKey);
    bool CellIsAttached(string cellKey);
    string? EncounterZoneOf(string refKey);
    string? EditorLocationOf(string refKey);
    bool IsDeleted(string refKey);
    EngineObjectReference? ContainerOf(string refKey);
    long InventoryValueOf(string refKey);
    string? ActorValueForm(string editorId);
}

public sealed class QueryNativeAdapters(IScriptHost host, IScriptQueryHost queries, NativeWorldState world)
    : ScriptNativeBinding(host, queries)
{
    public static double HeadingTo(double east, double north, double facing)
    {
        if (east == 0 && north == 0) return 0;
        var turn = (double.RadiansToDegrees(Math.Atan2(east, north)) - facing) % 360;
        return turn > 180 ? turn - 360 : turn < -180 ? turn + 360 : turn;
    }

    // Constraint: replaces the log-only chargen answers, so this binds after them.
    public void Bind()
    {
        var no = PapyrusValue.FromBool(false);
        var zero = PapyrusValue.FromFloat(0);
        Member("ObjectReference", "GetAngleX", zero, (self, _) => PapyrusValue.FromFloat(Angles(self).X));
        Member("ObjectReference", "GetAngleY", zero, (self, _) => PapyrusValue.FromFloat(Angles(self).Y));
        Member("ObjectReference", "GetAngleZ", zero, (self, _) => PapyrusValue.FromFloat(Angles(self).Z));
        Member("ObjectReference", "GetHeadingAngle", zero, HeadingAngle);
        Member("ObjectReference", "IsFurnitureInUse", no, (self, _) => PapyrusValue.FromBool(queries.FurnitureInUse(Ref(self))));
        Member("ObjectReference", "IsFurnitureMarkerInUse", no, IsFurnitureMarkerInUse);
        Member("ObjectReference", "IsMapMarkerVisible", no, (self, _) => PapyrusValue.FromBool(queries.MapMarkerVisible(Ref(self))
            ?? throw new InvalidOperationException($"{Ref(self)} has no map marker")));
        Member("ObjectReference", "HasLocRefType", no, HasLocRefType);
        Member("Actor", "IsAIEnabled", no, (self, _) => PapyrusValue.FromBool(queries.IsAiEnabled(Ref(self))));
        Member("Location", "GetKeywordData", zero, (self, args) =>
            PapyrusValue.FromFloat(world.KeywordData(Form(self), Form(Argument(args, 0)))));
        Member("Location", "SetKeywordData", PapyrusValue.None, SetKeywordData);
        Member("ActorBase", "GetDeadCount", PapyrusValue.FromInt(0), (self, _) => PapyrusValue.FromInt(world.DeadCount(Form(self))));
        Register("Utility", "IsInMenuMode", NativeTargetKind.Static, no, (_, _) => PapyrusValue.FromBool(queries.IsInMenuMode()));

        var none = PapyrusValue.None;
        var nothing = PapyrusValue.FromInt(0);
        Member("Actor", "GetEquippedWeapon", none, (self, args) =>
        {
            var index = args.Count > 0 ? (int)Math.Truncate(Number(args[0])) : 0;
            return index is 0 or 2 ? Object(queries.EquippedWeaponOf(Ref(self), index), "Weapon") : none;
        });
        Member("ObjectReference", "MoveToMyEditorLocation", none, (self, _) =>
        {
            queries.MoveToEditorLocation(Ref(self));
            return none;
        });
        Member("Weapon", "GetAmmo", none, (self, _) => Object(queries.AmmoOf(Form(self)), "Ammo"));
        Member("Actor", "GetCombatState", nothing, (self, _) => PapyrusValue.FromInt(queries.CombatStateOf(Ref(self))));
        Member("Actor", "GetSleepState", nothing, (self, _) => PapyrusValue.FromInt(queries.SleepStateOf(Ref(self))));
        Member("Actor", "IsDetectedBy", no, IsDetectedBy);
        Member("Cell", "IsInterior", no, (self, _) => PapyrusValue.FromBool(queries.CellIsInterior(Form(self))
            ?? throw new InvalidOperationException($"{Form(self)} is not a cell record")));
        Member("Cell", "IsAttached", no, (self, _) => PapyrusValue.FromBool(queries.CellIsAttached(Form(self))));
        Member("ObjectReference", "GetEncounterZone", none, (self, _) => Object(queries.EncounterZoneOf(Ref(self)), "EncounterZone"));
        Member("ObjectReference", "GetEditorLocation", none, (self, _) => Object(queries.EditorLocationOf(Ref(self)), "Location"));
        Member("ObjectReference", "IsDeleted", no, (self, _) => PapyrusValue.FromBool(queries.IsDeleted(Ref(self))));
        Member("ObjectReference", "GetContainer", none, (self, _) =>
            queries.ContainerOf(Ref(self)) is { } holder ? PapyrusValue.FromObject(holder) : none);
        Member("ObjectReference", "GetInventoryValue", nothing, (self, _) => PapyrusValue.FromInt(queries.InventoryValueOf(Ref(self))));
        foreach (var (function, value) in ActorValueGetters)
            Register("Game", function, NativeTargetKind.Static, none, (_, _) => Object(queries.ActorValueForm(value)
                ?? throw new InvalidOperationException($"no AVIF record named {value} is loaded"), "ActorValue"));
    }

    public static readonly IReadOnlyList<(string Function, string EditorId)> ActorValueGetters = new[]
    {
        ("GetConfidenceAV", "Confidence"),
        ("GetSuspiciousAV", "Suspicious"),
        ("GetStrengthAV", "Strength"),
        ("GetPerceptionAV", "Perception"),
        ("GetEnduranceAV", "Endurance"),
        ("GetCharismaAV", "Charisma"),
        ("GetIntelligenceAV", "Intelligence"),
        ("GetAgilityAV", "Agility"),
        ("GetActionPointsAV", "ActionPoints"),
        ("GetCarryWeightAV", "CarryWeight"),
        ("GetExperienceAV", "Experience"),
        ("GetRadsAV", "Rads"),
        ("GetAggressionAV", "Aggression"),
        ("GetAssistanceAV", "Assistance"),
        ("GetMoralityAV", "Morality"),
        ("GetSpeedMultAV", "SpeedMult"),
        ("GetDamageResistAV", "DamageResist"),
        ("GetEnergyResistAV", "EnergyResist"),
        ("GetRadResistExposureAV", "RadResistExposure"),
        ("GetRadResistIngestionAV", "RadResistIngestion"),
        ("GetPoisonResistAV", "PoisonResist"),
        ("GetHealRateAV", "HealRate"),
        ("GetPerceptionConditionAV", "PerceptionCondition"),
        ("GetEnduranceConditionAV", "EnduranceCondition"),
        ("GetLeftAttackConditionAV", "LeftAttackCondition"),
        ("GetRightAttackConditionAV", "RightAttackCondition"),
        ("GetLeftMobilityConditionAV", "LeftMobilityCondition"),
        ("GetRightMobilityConditionAV", "RightMobilityCondition"),
        ("GetBrainConditionAV", "BrainCondition"),
        ("GetAttackDamageMultAV", "AttackDamageMult"),
        ("GetCritChanceAV", "CritChance"),
        ("GetMeleeDamageAV", "MeleeDamage"),
        ("GetUnarmedDamageAV", "UnarmedDamage"),
        ("GetVoicePointsAV", "VoicePoints"),
    };

    private PapyrusValue IsFurnitureMarkerInUse(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var self = Ref(receiver);
        var markerIndex = (int)Math.Truncate(Number(Argument(arguments, 0)));
        if (markerIndex < 0) return PapyrusValue.FromBool(false);
        var ignoreReserved = arguments.Count > 1 && arguments[1].Kind switch
        {
            PapyrusValueKind.Bool => arguments[1].Flag,
            PapyrusValueKind.Int => arguments[1].Integer != 0,
            PapyrusValueKind.Float => arguments[1].Real != 0,
            _ => false,
        };
        return PapyrusValue.FromBool(queries.FurnitureMarkerInUse(self, markerIndex, ignoreReserved));
    }

    private PapyrusValue IsDetectedBy(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var self = Ref(receiver);
        var other = Ref(Argument(arguments, 0));
        return PapyrusValue.FromBool(queries.Detects(other, self)
            ?? throw new InvalidOperationException($"{self} and {other} must both be loaded actors"));
    }

    private static PapyrusValue Object(string? key, string scriptType) =>
        key is null ? PapyrusValue.None : PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = scriptType });

    private (double X, double Y, double Z) Angles(PapyrusValue receiver)
    {
        var key = Ref(receiver);
        return queries.AnglesOf(key) ?? throw new InvalidOperationException($"{key} has no rotation");
    }

    private PapyrusValue HeadingAngle(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var self = Ref(receiver);
        var other = Ref(Argument(arguments, 0));
        var from = queries.PositionOf(self) ?? throw new InvalidOperationException($"{self} has no position");
        var to = queries.PositionOf(other) ?? throw new InvalidOperationException($"{other} has no position");
        return PapyrusValue.FromFloat(HeadingTo(to.X - from.X, to.Y - from.Y, Angles(receiver).Z));
    }

    private PapyrusValue HasLocRefType(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var self = Ref(receiver);
        var type = Normalize(Form(Argument(arguments, 0)));
        return PapyrusValue.FromBool(queries.RecordRefTypes(self).Concat(world.LocationRefs.LocationsOf(self).Values)
            .Any(held => string.Equals(Normalize(held), type, StringComparison.OrdinalIgnoreCase)));
    }

    private PapyrusValue SetKeywordData(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var location = Form(receiver);
        var keyword = Form(Argument(arguments, 0));
        world.SetKeywordData(location, keyword, Number(Argument(arguments, 1)));
        return PapyrusValue.None;
    }

    private static string Normalize(string key) => RuntimeFormKey.Normalize(key) ?? key;
}
