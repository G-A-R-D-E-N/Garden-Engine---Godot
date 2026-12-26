namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::System.Text;
using global::System.Text.Json;
using global::System.Text.Json.Nodes;
using global::OpenCommonwealth.Services.Ui.PipBoy;
public sealed record VitalsSave(VitalsSnapshot? Vitals, IReadOnlyDictionary<LimbKind, LimbCondition> Limbs);

public static class PlayerVitalsSave
{
    public const string SectionName = "player.vitals.json";
    public const int CurrentVersion = 3;

    public static IReadOnlyDictionary<string, byte[]> Sections(VitalsSnapshot? vitals, PlayerLimbs limbs)
    {
        if (vitals is null && limbs.All.Count == 0) return new Dictionary<string, byte[]>();
        var root = new JsonObject { ["version"] = CurrentVersion };
        if (vitals is { } snapshot)
        {
            root["baseMaxHealth"] = snapshot.BaseMaxHealth;
            root["baseMaxActionPoints"] = snapshot.BaseMaxActionPoints;
            root["health"] = snapshot.Health;
            root["actionPoints"] = snapshot.ActionPoints;
            root["rads"] = snapshot.Rads;
            root["fatigue"] = snapshot.Fatigue;
            root["resistExposure"] = snapshot.ResistExposure;
            root["resistIngestion"] = snapshot.ResistIngestion;
            root["healthSpent"] = snapshot.HealthSpent;
            root["actionPointsSpent"] = snapshot.ActionPointsSpent;
            root["heals"] = new JsonArray(snapshot.Heals.Select(heal => (JsonNode)new JsonObject { ["rate"] = heal.Rate, ["left"] = heal.Left, ["target"] = heal.Target.ToString(), ["source"] = heal.Source ?? "", ["effect"] = heal.Effect ?? "" }).ToArray());
            root["damages"] = new JsonArray((snapshot.Damages ?? []).Select(damage => (JsonNode)new JsonObject { ["rate"] = damage.Rate, ["left"] = damage.Left, ["source"] = damage.Source ?? "", ["effect"] = damage.Effect ?? "" }).ToArray());
            root["buffs"] = new JsonArray(snapshot.Buffs.Select(buff =>
            {
                var row = new JsonObject { ["value"] = buff.ActorValue, ["amount"] = buff.Amount, ["left"] = buff.Left, ["source"] = buff.Source ?? "", ["effect"] = buff.Effect ?? "" };
                if (HasChemTag(buff)) row["chem"] = ((JsonNode)new JsonObject { ["id"] = ChemIdOf(buff)!, ["group"] = GroupTag(buff) });
                if (buff.Peak is not null) row["peak"] = buff.Peak;
                return (JsonNode)row;
            }).ToArray());
            root["addictions"] = new JsonArray((snapshot.Addictions ?? []).Select(state => (JsonNode)new JsonObject
            {
                ["chem"] = state.ChemId, ["group"] = state.GroupKey ?? state.ChemId, ["phase"] = state.Phase.ToString(),
            }).ToArray());
            root["usageMonitors"] = new JsonArray((snapshot.Monitors ?? []).Select(monitor => (JsonNode)new JsonObject
            {
                ["chem"] = monitor.ChemId, ["magnitude"] = monitor.Magnitude, ["left"] = monitor.Left,
            }).ToArray());
            root["withdrawal"] = new JsonArray((snapshot.WithdrawalDebuffs ?? []).Select(row => (JsonNode)new JsonObject
            {
                ["group"] = row.GroupKey, ["value"] = row.ActorValue, ["amount"] = row.Amount,
            }).ToArray());
            root["trackedEffects"] = new JsonArray((snapshot.TrackedEffects ?? []).Select(effect =>
            {
                var row = new JsonObject
                {
                    ["source"] = effect.Source ?? "",
                    ["effect"] = effect.Effect,
                    ["magnitude"] = effect.Magnitude,
                    ["hostile"] = effect.Hostile,
                    ["isDisease"] = effect.IsDisease,
                };
                if (double.IsPositiveInfinity(effect.Left)) row["infinite"] = true;
                else row["left"] = effect.Left;
                return (JsonNode)row;
            }).ToArray());
        }
        root["limbs"] = new JsonArray(limbs.All.OrderBy(pair => pair.Key)
            .Select(pair => (JsonNode)new JsonObject { ["limb"] = pair.Key.ToString(), ["fraction"] = pair.Value.Fraction, ["crippled"] = pair.Value.Crippled }).ToArray());
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public static VitalsSave? Read(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) return null;
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("player vitals are not an object");
            if (root["version"]?.GetValue<int>() is not (2 or 3)) throw new FormatException("player vitals have an unknown version");
            VitalsSnapshot? vitals = null;
            var hasVitals = new[] { "baseMaxHealth", "baseMaxActionPoints", "health", "actionPoints", "rads", "heals", "buffs" }.Any(root.ContainsKey);
            if (hasVitals)
                vitals = ReadVitals(root);
            var limbs = new Dictionary<LimbKind, LimbCondition>();
            foreach (var node in root["limbs"] as JsonArray ?? throw new FormatException("player vitals need a limbs list"))
            {
                if (!Enum.TryParse<LimbKind>(node?["limb"]?.GetValue<string>(), out var limb) || !Enum.IsDefined(limb)) throw new FormatException("a limb is unknown");
                limbs[limb] = new LimbCondition(Number(node, "fraction"), node?["crippled"]?.GetValue<bool>() ?? false);
            }
            return new VitalsSave(vitals, limbs);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NullReferenceException or ArgumentException)
        {
            throw new FormatException("player vitals are malformed", ex);
        }
    }

    private static VitalsSnapshot ReadVitals(JsonObject root)
    {
        var heals = ReadHeals(root);
        var damages = ReadDamages(root);
        damages.AddRange(heals.Where(heal => heal.Target == Vital.Health && heal.Rate < 0).Select(heal => new PendingDamage(heal.Rate, heal.Left, heal.Source, heal.Effect)));
        return new(NonNegative(root, "baseMaxHealth"), NonNegative(root, "baseMaxActionPoints"),
            Number(root, "health"), Number(root, "actionPoints"), Number(root, "rads"),
            heals.Where(heal => !(heal.Target == Vital.Health && heal.Rate < 0)).ToList(), ReadBuffs(root), ReadAddictions(root), ReadWithdrawal(root), Optional(root, "resistExposure"), Optional(root, "resistIngestion"), damages, Optional(root, "healthSpent"), Optional(root, "actionPointsSpent"), ReadMonitors(root), ReadTrackedEffects(root), Optional(root, "fatigue"));
    }

    private static IReadOnlyList<PendingHeal> ReadHeals(JsonObject root) =>
        RequiredList(root, "heals", "player vitals need a heals list").Select(ReadHeal).ToList();

    private static PendingHeal ReadHeal(JsonNode? node) =>
        new(Number(node, "rate"), Number(node, "left"), ReadVital(node), HealText(node, "source"), HealText(node, "effect"));

    private static List<PendingDamage> ReadDamages(JsonObject root) =>
        (OptionalList(root, "damages")?.Select(ReadDamage).ToList() ?? []);

    private static PendingDamage ReadDamage(JsonNode? node) =>
        new(Number(node, "rate"), Number(node, "left"), HealText(node, "source"), HealText(node, "effect"));

    private static Vital ReadVital(JsonNode? node) =>
        Enum.TryParse<Vital>(node?["target"]?.GetValue<string>(), out var target) && Enum.IsDefined(target)
            ? target
            : throw new FormatException("a heal has an unknown target");

    private static IReadOnlyList<ActiveBuff> ReadBuffs(JsonObject root) =>
        RequiredList(root, "buffs", "player vitals need a buffs list").Select(ReadBuff).ToList();

    private static ActiveBuff ReadBuff(JsonNode? node)
    {
        var chemId = ChemOf(node, out var group);
        var source = HealText(node, "source");
        if (string.IsNullOrWhiteSpace(source) && !string.IsNullOrWhiteSpace(chemId)) source = chemId;
        return new(Text(node, "value", "a buff has no actor value"), Number(node, "amount"), Number(node, "left"), source, HealText(node, "effect"), chemId, group, node?["peak"]?.GetValue<string>());
    }

    private static string? ChemOf(JsonNode? node, out string? groupKey)
    {
        groupKey = null;
        if (node?["chem"] is not JsonObject chem) return null;
        var chemId = chem["id"]?.GetValue<string>() ?? throw new FormatException("a buff chem has no id");
        groupKey = chem["group"]?.GetValue<string>() ?? chemId;
        if (string.IsNullOrWhiteSpace(groupKey)) groupKey = chemId;
        return chemId;
    }

    private static IReadOnlyList<AddictionState> ReadAddictions(JsonObject root) =>
        OptionalList(root, "addictions")?.Select(ReadAddiction).ToList() ?? [];

    private static IReadOnlyList<UsageMonitor> ReadMonitors(JsonObject root) =>
        OptionalList(root, "usageMonitors")?.Select(node =>
            new UsageMonitor(Text(node, "chem", "a usage monitor has no chem"), Number(node, "magnitude"), Number(node, "left"))).ToList() ?? [];

    private static AddictionState ReadAddiction(JsonNode? node)
    {
        var chem = Text(node, "chem", "an addiction has no chem");
        var phase = ReadPhase(node);
        return new AddictionState(chem, node?["group"]?.GetValue<string>() ?? chem, phase);
    }

    private static AddictionPhase ReadPhase(JsonNode? node)
    {
        var phaseText = Text(node, "phase", "an addiction has no phase");
        if (!Enum.TryParse<AddictionPhase>(phaseText, out var phase) || !Enum.IsDefined(phase) || phase == AddictionPhase.None)
            throw new FormatException("an addiction has an unknown phase");
        return phase;
    }

    private static IReadOnlyList<ChemWithdrawal> ReadWithdrawal(JsonObject root) =>
        OptionalList(root, "withdrawal")?.Select(ReadWithdrawalRow).ToList() ?? [];

    private static ChemWithdrawal ReadWithdrawalRow(JsonNode? node) => new(
        Text(node, "group", "a withdrawal row has no group"),
        Text(node, "value", "a withdrawal row has no actor value"),
        Number(node, "amount"));

    private static IReadOnlyList<PendingTrackedEffect> ReadTrackedEffects(JsonObject root) =>
        OptionalList(root, "trackedEffects")?.Select(ReadTrackedEffect).ToList() ?? [];

    private static PendingTrackedEffect ReadTrackedEffect(JsonNode? node)
    {
        var infinite = node?["infinite"]?.GetValue<bool>() == true;
        var left = infinite ? double.PositiveInfinity : Number(node, "left");
        return new(
            HealText(node, "source"),
            Text(node, "effect", "a tracked effect has no effect id"),
            Number(node, "magnitude"),
            left,
            node?["hostile"]?.GetValue<bool>() ?? false,
            node?["isDisease"]?.GetValue<bool>() ?? false);
    }

    private static JsonArray RequiredList(JsonObject root, string name, string error) =>
        root[name] as JsonArray ?? throw new FormatException(error);

    private static JsonArray? OptionalList(JsonObject root, string name) => root[name] as JsonArray;

    private static string Text(JsonNode? node, string name, string error) =>
        node?[name]?.GetValue<string>() ?? throw new FormatException(error);

    private static string HealText(JsonNode? node, string name) => node?[name]?.GetValue<string>() ?? "";

    private static bool HasChemTag(ActiveBuff buff) => !string.IsNullOrWhiteSpace(buff.SourceChemId ?? buff.SourceGroupKey);

    private static string? ChemIdOf(ActiveBuff buff) => !string.IsNullOrWhiteSpace(buff.SourceChemId) ? buff.SourceChemId : !string.IsNullOrWhiteSpace(buff.SourceGroupKey) ? buff.SourceGroupKey : null;

    private static string GroupTag(ActiveBuff buff) => buff.SourceGroupKey ?? buff.SourceChemId ?? "";

    public static void Apply(VitalsSave? save, PlayerVitals? vitals, PlayerLimbs limbs)
    {
        if (save is null)
        {
            vitals?.ResetToFull();
            limbs.Clear();
            return;
        }
        if (save.Vitals is { } snapshot) vitals?.Restore(snapshot);
        else vitals?.ResetToFull();
        limbs.ReplaceAll(save.Limbs);
    }

    private static double NonNegative(JsonNode? node, string name) =>
        Number(node, name) is var value && value >= 0 ? value : throw new FormatException($"player vitals need a non-negative number '{name}'");

    private static double Number(JsonNode? node, string name) =>
        node?[name]?.GetValue<double>() is { } value && double.IsFinite(value) ? value : throw new FormatException($"player vitals need a finite number '{name}'");

    private static double Optional(JsonNode? node, string name) =>
        node?[name]?.GetValue<double>() is { } value && double.IsFinite(value) ? value : 0;

    private static string Text(JsonNode? node, string name) => node?[name]?.GetValue<string>() ?? "";
}
}
