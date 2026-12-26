using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services;

public sealed record NpcActorState(
    string RefKey, string BaseKey,
    double X, double Y, double Z,
    double Qx, double Qy, double Qz, double Qw,
    bool Enabled, bool Alive, float? Health = null, string Life = "")
{
    public string Life { get; init; } = Life.Length == 0 ? (Alive ? NpcLife.Alive : NpcLife.Dead) : Life;

    public bool CellLocal { get; init; }

    public float PlayerDamage { get; init; }

    public bool Unconscious { get; init; }

    public int Knock { get; init; }

    public float Stagger { get; init; }

    public string? Killer { get; init; }

    public bool NoBleedoutRecovery { get; init; }

    public bool CanSpeakWhenDown { get; init; }

    public bool HasMutated { get; init; }

    public IReadOnlyList<byte>? SeveredParts { get; init; }

    public double? DeathTime { get; init; }

    public float? Scale { get; init; }

    public int? ActorLevel { get; init; }

    public bool Looted { get; init; }

    public string? PackageId { get; init; }

    public int? PackageProcedure { get; init; }

    public double? PackageElapsed { get; init; }
}

// Invariant: the values are the ActorLife member names; NpcActorStates parses them back with Enum.TryParse.
public static class NpcLife
{
    public const string Alive = "Alive";
    public const string EssentialDown = "EssentialDown";
    public const string Dead = "Dead";

    public static bool IsKnown(string life) => life is Alive or EssentialDown or Dead;
}

public static class NpcActorStateFile
{
    public const int CurrentVersion = 3;
    public const string CellSpace = "cell";
    public const string WorldSpace = "world";

    private static readonly JsonSerializerOptions IndentedOptions = new() { WriteIndented = true };

    private static readonly IReadOnlyDictionary<int, Func<JsonObject, JsonObject>> Upgrades = new Dictionary<int, Func<JsonObject, JsonObject>>
    {
        [1] = AddLife,
        [2] = AddWorldSpace,
    };

    private static JsonObject AddWorldSpace(JsonObject root)
    {
        if (root["actors"] is JsonArray entries)
            foreach (var node in entries)
                if (node is JsonObject entry)
                    entry["space"] ??= WorldSpace;
        return root;
    }

    private static JsonObject AddLife(JsonObject root)
    {
        if (root["actors"] is JsonArray entries)
            foreach (var node in entries)
                if (node is JsonObject entry)
                    entry["life"] = entry["alive"] is JsonValue alive && alive.TryGetValue<bool>(out var flag) && !flag ? NpcLife.Dead : NpcLife.Alive;
        return root;
    }

    public static string Serialize(IEnumerable<NpcActorState> actors)
    {
        var list = new List<NpcActorState>(actors);
        list.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.RefKey, b.RefKey));
        for (int i = 1; i < list.Count; i++)
            if (string.Equals(list[i - 1].RefKey, list[i].RefKey, StringComparison.Ordinal))
                throw new FormatException("two actor states name the same reference");
        var array = new JsonArray();
        for (int i = 0; i < list.Count; i++)
        {
            var actor = list[i];
            if (actor.RefKey.Length == 0 || actor.BaseKey.Length == 0) throw new FormatException("an actor state needs a reference key and a base key");
            if (!AllFinite(actor)) throw new FormatException($"actor {actor.RefKey} has a non-finite position or rotation");
            Validate(actor.Life, actor.Alive, actor.Health, actor.RefKey);
            var item = new JsonObject
            {
                ["ref"] = actor.RefKey,
                ["base"] = actor.BaseKey,
                ["position"] = new JsonArray(actor.X, actor.Y, actor.Z),
                ["rotation"] = new JsonArray(actor.Qx, actor.Qy, actor.Qz, actor.Qw),
                ["enabled"] = actor.Enabled,
                ["alive"] = actor.Alive,
                ["life"] = actor.Life,
                ["space"] = actor.CellLocal ? CellSpace : WorldSpace,
            };
            if (actor.Health is { } health) item["health"] = health;
            if (float.IsFinite(actor.PlayerDamage) && actor.PlayerDamage > 0f) item["playerDamage"] = actor.PlayerDamage;
            if (actor.Unconscious) item["unconscious"] = true;
            if (actor.Knock < 0) throw new FormatException($"actor {actor.RefKey} has a negative knock state");
            if (actor.Knock > 0) item["knock"] = actor.Knock;
            if (!float.IsFinite(actor.Stagger) || actor.Stagger < 0f) throw new FormatException($"actor {actor.RefKey} has a non-finite or negative stagger");
            if (actor.Stagger > 0f) item["stagger"] = actor.Stagger;
            if (!string.IsNullOrEmpty(actor.Killer)) item["killer"] = actor.Killer;
            if (actor.NoBleedoutRecovery) item["noBleedoutRecovery"] = true;
            if (actor.CanSpeakWhenDown) item["canSpeakWhenDown"] = true;
            if (actor.HasMutated) item["hasMutated"] = true;
            if (actor.SeveredParts is { Count: > 0 } severedParts)
            {
                var partsArray = new JsonArray();
                var unique = new SortedSet<byte>(severedParts);
                foreach (var part in unique) partsArray.Add(part);
                item["severedParts"] = partsArray;
            }
            if (actor.DeathTime is { } deathTime)
            {
                if (!double.IsFinite(deathTime) || deathTime < 0.0) throw new FormatException($"actor {actor.RefKey} has an invalid death time");
                item["deathTime"] = deathTime;
            }
            if (actor.Scale is { } scale)
            {
                if (!float.IsFinite(scale) || scale <= 0f) throw new FormatException($"actor {actor.RefKey} has an invalid scale");
                item["scale"] = scale;
            }
            if (actor.ActorLevel is { } actorLevel)
            {
                if (actorLevel < 1) throw new FormatException($"actor {actor.RefKey} has an invalid actor level");
                item["actorLevel"] = actorLevel;
            }
            if (actor.Looted) item["looted"] = true;
            if (!string.IsNullOrEmpty(actor.PackageId)) item["packageId"] = actor.PackageId;
            if (actor.PackageProcedure is { } pkgProc && pkgProc >= 0) item["packageProcedure"] = pkgProc;
            if (actor.PackageElapsed is { } pkgElapsed && double.IsFinite(pkgElapsed) && pkgElapsed >= 0.0) item["packageElapsed"] = pkgElapsed;
            array.Add(item);
        }
        var root = new JsonObject { ["version"] = CurrentVersion, ["actors"] = array };
        return root.ToJsonString(IndentedOptions);
    }

    private static bool AllFinite(NpcActorState actor) =>
        double.IsFinite(actor.X) && double.IsFinite(actor.Y) && double.IsFinite(actor.Z)
        && double.IsFinite(actor.Qx) && double.IsFinite(actor.Qy) && double.IsFinite(actor.Qz) && double.IsFinite(actor.Qw);

    public static IReadOnlyList<NpcActorState> Deserialize(string json) => Deserialize(json, CurrentVersion, Upgrades);

    public static IReadOnlyList<NpcActorState> Deserialize(string json, int current, IReadOnlyDictionary<int, Func<JsonObject, JsonObject>> upgrades)
    {
        JsonObject root;
        var options = new JsonDocumentOptions { AllowDuplicateProperties = false };
        try
        {
            using (JsonDocument.Parse(json, options)) { }
            root = JsonNode.Parse(json, documentOptions: options) as JsonObject ?? throw new FormatException("the actor state must be a JSON object");
        }
        catch (Exception error) when (error is JsonException or ArgumentException) { throw new FormatException("the actor state is not valid JSON", error); }

        int version = root["version"] is JsonValue v && v.TryGetValue<int>(out var number) ? number : throw new FormatException("the actor state needs an integer version");
        if (version < 1 || version > current) throw new FormatException($"unsupported actor state version {version}");
        for (; version < current; version++)
            root = upgrades.TryGetValue(version, out var step) ? step(root) : throw new FormatException($"no upgrade from actor state version {version}");

        if (root["actors"] is not JsonArray entries) throw new FormatException("the actor state needs an actors array");
        var actors = new List<NpcActorState>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in entries)
        {
            if (node is not JsonObject entry) throw new FormatException("an actor state must be an object");
            var position = Numbers(entry, "position", 3);
            var rotation = Numbers(entry, "rotation", 4);
            var alive = Flag(entry, "alive");
            var life = Text(entry, "life");
            var health = Health(entry);
            Validate(life, alive, health, Text(entry, "ref"));
            var actor = new NpcActorState(Text(entry, "ref"), Text(entry, "base"), position[0], position[1], position[2],
                rotation[0], rotation[1], rotation[2], rotation[3], Flag(entry, "enabled"), alive, health, life)
            {
                CellLocal = IsCellSpace(entry),
                PlayerDamage = entry["playerDamage"] is JsonValue dealt && dealt.TryGetValue<float>(out var damage) && damage > 0f ? damage : 0f,
                Unconscious = OptionalFlag(entry, "unconscious"),
                Knock = OptionalNonNegativeInt(entry, "knock"),
                Stagger = OptionalNonNegativeFloat(entry, "stagger"),
                Killer = OptionalText(entry, "killer"),
                NoBleedoutRecovery = OptionalFlag(entry, "noBleedoutRecovery"),
                CanSpeakWhenDown = OptionalFlag(entry, "canSpeakWhenDown"),
                HasMutated = OptionalFlag(entry, "hasMutated"),
                SeveredParts = OptionalByteList(entry, "severedParts"),
                DeathTime = OptionalNonNegativeDouble(entry, "deathTime"),
                Scale = OptionalPositiveFloat(entry, "scale"),
                ActorLevel = OptionalPositiveInt(entry, "actorLevel"),
                Looted = OptionalFlag(entry, "looted"),
                PackageId = OptionalText(entry, "packageId"),
                PackageProcedure = entry["packageProcedure"] is null ? null : OptionalNonNegativeInt(entry, "packageProcedure"),
                PackageElapsed = OptionalNonNegativeDouble(entry, "packageElapsed"),
            };
            if (!seen.Add(actor.RefKey)) throw new FormatException($"actor {actor.RefKey} appears twice");
            actors.Add(actor);
        }
        return actors;
    }

    private static void Validate(string life, bool alive, float? health, string refKey)
    {
        if (!NpcLife.IsKnown(life)) throw new FormatException($"actor {refKey} has an unknown life '{life}'");
        if (alive != (life != NpcLife.Dead)) throw new FormatException($"actor {refKey} has alive={alive} but life '{life}'");
        if (health is { } value && (!float.IsFinite(value) || value < 0f || (value == 0f && life != NpcLife.Dead))) throw new FormatException($"actor {refKey} has a health that is not a finite number above zero (zero only when dead)");
    }

    private static float? Health(JsonObject entry)
    {
        if (entry["health"] is null) return null;
        return entry["health"] is JsonValue value && value.TryGetValue<float>(out var health) ? health : throw new FormatException("an actor's 'health' must be a number");
    }

    private static bool IsCellSpace(JsonObject entry)
    {
        if (entry["space"] is null) return false;
        if (entry["space"] is JsonValue value && value.TryGetValue<string>(out var space) && space is CellSpace or WorldSpace)
            return space == CellSpace;
        throw new FormatException($"an actor's 'space' must be '{CellSpace}' or '{WorldSpace}'");
    }

    private static string Text(JsonObject entry, string name) =>
        entry[name] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : throw new FormatException($"an actor needs a non-empty text '{name}'");

    private static bool Flag(JsonObject entry, string name) =>
        entry[name] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : throw new FormatException($"an actor needs a true or false '{name}'");

    private static bool OptionalFlag(JsonObject entry, string name)
    {
        if (entry[name] is null) return false;
        return entry[name] is JsonValue value && value.TryGetValue<bool>(out var flag)
            ? flag : throw new FormatException($"an actor's '{name}' must be true or false");
    }

    private static int OptionalNonNegativeInt(JsonObject entry, string name)
    {
        if (entry[name] is null) return 0;
        return entry[name] is JsonValue value && value.TryGetValue<int>(out var number) && number >= 0
            ? number : throw new FormatException($"an actor's '{name}' must be a non-negative integer");
    }

    private static float OptionalNonNegativeFloat(JsonObject entry, string name)
    {
        if (entry[name] is null) return 0f;
        return entry[name] is JsonValue value && value.TryGetValue<float>(out var number) && float.IsFinite(number) && number >= 0f
            ? number : throw new FormatException($"an actor's '{name}' must be a finite non-negative number");
    }

    private static string? OptionalText(JsonObject entry, string name)
    {
        if (entry[name] is null) return null;
        return entry[name] is JsonValue value && value.TryGetValue<string>(out var text)
            ? (text.Length > 0 ? text : null)
            : throw new FormatException($"an actor's '{name}' must be text");
    }

    private static double? OptionalNonNegativeDouble(JsonObject entry, string name)
    {
        if (entry[name] is null) return null;
        return entry[name] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number) && number >= 0.0
            ? number : throw new FormatException($"an actor's '{name}' must be a finite non-negative number");
    }

    private static float? OptionalPositiveFloat(JsonObject entry, string name)
    {
        if (entry[name] is null) return null;
        return entry[name] is JsonValue value && value.TryGetValue<float>(out var number) && float.IsFinite(number) && number > 0f
            ? number : throw new FormatException($"an actor's '{name}' must be a finite positive number");
    }

    private static int? OptionalPositiveInt(JsonObject entry, string name)
    {
        if (entry[name] is null) return null;
        return entry[name] is JsonValue value && value.TryGetValue<int>(out var number) && number >= 1
            ? number : throw new FormatException($"an actor's '{name}' must be a positive integer");
    }

    private static IReadOnlyList<byte>? OptionalByteList(JsonObject entry, string name)
    {
        if (entry[name] is null) return null;
        if (entry[name] is not JsonArray array)
            throw new FormatException($"an actor's '{name}' must be an array of bytes");
        if (array.Count == 0) return null;
        var seen = new SortedSet<byte>();
        for (int i = 0; i < array.Count; i++)
        {
            if (array[i] is not JsonValue value || !value.TryGetValue<int>(out var part) || part < byte.MinValue || part > byte.MaxValue)
                throw new FormatException($"an actor's '{name}' entries must be integers in 0..255");
            seen.Add((byte)part);
        }
        return [.. seen];
    }

    private static double[] Numbers(JsonObject entry, string name, int count)
    {
        if (entry[name] is not JsonArray array || array.Count != count) throw new FormatException($"an actor needs {count} numbers in '{name}'");
        var values = new double[count];
        for (int i = 0; i < count; i++)
            values[i] = array[i] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number)
                ? number : throw new FormatException($"'{name}' must hold finite numbers");
        return values;
    }
}
