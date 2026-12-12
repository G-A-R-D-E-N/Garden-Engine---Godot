using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public sealed class ScriptEventNativeAdapters(IScriptHost host, EvidenceGate gate, EventRegistrations registrations)
{
    public const string SystemKey = EventRegistrationNativeAdapters.SystemKey;
    public const string TrackedStatsKind = "TrackedStatsEvent";
    public const string TutorialKind = "TutorialEvent";
    public const string DistanceLessKind = "DistanceLessThanEvent";
    public const string DistanceGreaterKind = "DistanceGreaterThanEvent";
    public const string InventoryFilterKind = "InventoryEventFilter";
    public const string SightGainKind = "LOSGainEvent";
    public const string SightLostKind = "LOSLostEvent";

    private static GameplayNativeFamily Family(string name) => NativeBinding.Family("event-registration", SystemKey, "ScriptObject", name);

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "registrations are kept; Garden has no source for the event yet",
        NativeTargetKind.ScriptInstance, null,
        new NativeBinding.Native(Family("RegisterFor" + TrackedStatsKind), (receiver, arguments) => Change(receiver, arguments, TrackedStatsKind, true)),
        new NativeBinding.Native(Family("UnregisterFor" + TrackedStatsKind), (receiver, arguments) => Unregister(receiver, arguments, TrackedStatsKind)),
        new NativeBinding.Native(Family("RegisterFor" + TutorialKind), (receiver, arguments) => Change(receiver, arguments, TutorialKind, true)),
        new NativeBinding.Native(Family("UnregisterFor" + TutorialKind), (receiver, arguments) => Unregister(receiver, arguments, TutorialKind)),
        new NativeBinding.Native(Family("RegisterForDistanceLessThanEvent"), (receiver, arguments) => Change(receiver, arguments, DistanceLessKind, true)),
        new NativeBinding.Native(Family("RegisterForDistanceGreaterThanEvent"), (receiver, arguments) => Change(receiver, arguments, DistanceGreaterKind, true)),
        new NativeBinding.Native(Family("UnregisterForDistanceEvents"), UnregisterDistance),
        new NativeBinding.Native(Family("AddInventoryEventFilter"), AddInventoryFilter),
        new NativeBinding.Native(Family("RemoveInventoryEventFilter"), RemoveInventoryFilter),
        new NativeBinding.Native(Family("RemoveAllInventoryEventFilters"), RemoveAllInventoryFilters));

    private static ScriptInstance Receiver(PapyrusValue receiver) =>
        receiver.Reference as ScriptInstance ?? throw new InvalidOperationException("an event registration needs an attached script as receiver");

    private PapyrusValue Change(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, string kind, bool add)
    {
        var instance = Receiver(receiver);
        var filter = string.Join("|", arguments.Select(Describe));
        if (add) registrations.Add(instance, kind, filter);
        else registrations.Remove(instance, kind, filter);
        return PapyrusValue.None;
    }

    private PapyrusValue Unregister(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, string kind)
    {
        var instance = Receiver(receiver);
        if (arguments.Count != 1) throw new InvalidOperationException($"UnregisterFor{kind} takes one name argument");
        var name = Describe(arguments[0]);
        RemoveMatching(instance, kind, registrations.Of(kind).Where(entry => ReferenceEquals(entry.Receiver, instance)).Where(entry => entry.Filter.Equals(name, StringComparison.OrdinalIgnoreCase)
            || entry.Filter.StartsWith(name + "|", StringComparison.OrdinalIgnoreCase)).Select(entry => entry.Filter));
        return PapyrusValue.None;
    }

    private PapyrusValue UnregisterDistance(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var instance = Receiver(receiver);
        if (arguments.Count != 2) throw new InvalidOperationException("UnregisterForDistanceEvents takes two object arguments");
        var prefix = $"{Describe(arguments[0])}|{Describe(arguments[1])}|";
        RemoveMatching(instance, DistanceLessKind, registrations.Of(DistanceLessKind).Where(entry => ReferenceEquals(entry.Receiver, instance)).Where(entry => entry.Filter.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(entry => entry.Filter));
        RemoveMatching(instance, DistanceGreaterKind, registrations.Of(DistanceGreaterKind).Where(entry => ReferenceEquals(entry.Receiver, instance)).Where(entry => entry.Filter.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(entry => entry.Filter));
        return PapyrusValue.None;
    }

    private PapyrusValue AddInventoryFilter(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var instance = Receiver(receiver);
        if (arguments.Count != 1) throw new InvalidOperationException("AddInventoryEventFilter takes one form argument");
        var filter = InventoryFilter(arguments[0]);
        if (!registrations.Of(InventoryFilterKind).Any(entry => ReferenceEquals(entry.Receiver, instance)
            && string.Equals(InventoryFilterKey(entry.Filter), filter, StringComparison.OrdinalIgnoreCase)))
            registrations.Add(instance, InventoryFilterKind, filter);
        return PapyrusValue.None;
    }

    private PapyrusValue RemoveInventoryFilter(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var instance = Receiver(receiver);
        if (arguments.Count != 1) throw new InvalidOperationException("RemoveInventoryEventFilter takes one form argument");
        var filter = InventoryFilter(arguments[0]);
        RemoveMatching(instance, InventoryFilterKind, registrations.Of(InventoryFilterKind).Where(entry => ReferenceEquals(entry.Receiver, instance)).Where(entry => string.Equals(InventoryFilterKey(entry.Filter), filter, StringComparison.OrdinalIgnoreCase)).Select(entry => entry.Filter));
        return PapyrusValue.None;
    }

    private PapyrusValue RemoveAllInventoryFilters(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var instance = Receiver(receiver);
        if (arguments.Count != 0) throw new InvalidOperationException("RemoveAllInventoryEventFilters takes no arguments");
        RemoveMatching(instance, InventoryFilterKind, registrations.Of(InventoryFilterKind).Where(entry => ReferenceEquals(entry.Receiver, instance)).Select(entry => entry.Filter));
        return PapyrusValue.None;
    }

    private void RemoveMatching(ScriptInstance instance, string kind, IEnumerable<string> filters)
    {
        foreach (var filter in filters.ToArray()) registrations.Remove(instance, kind, filter);
    }
    internal static string InventoryFilterKey(string filter)
    {
        if (filter.StartsWith("form:", StringComparison.OrdinalIgnoreCase) && filter.EndsWith("#", StringComparison.Ordinal))
            return filter[5..^1];
        if (filter.StartsWith("placed:", StringComparison.OrdinalIgnoreCase) || filter.StartsWith("dynamic:", StringComparison.OrdinalIgnoreCase))
        {
            var separator = filter.IndexOf('#');
            if (separator >= 0 && separator < filter.Length - 1) return filter[(separator + 1)..];
        }
        return filter;
    }

    private static string InventoryFilter(PapyrusValue value)
    {
        var owner = value.Reference switch
        {
            EngineObjectReference engine => engine.Owner,
            ScriptInstance script => script.Owner,
            _ => null,
        };
        return owner switch
        {
            { Kind: PapyrusOwnerKind.Form } form => form.BaseFormKey,
            { Kind: PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference } reference => reference.Discriminator,
            _ => InventoryFilterKey(Describe(value)),
        };
    }

    private static string Describe(PapyrusValue value) => value.Kind switch
    {
        PapyrusValueKind.Object => value.Reference switch { EngineObjectReference engine => engine.Identity, ScriptInstance script => script.Owner?.Key ?? script.ScriptName, _ => "?" },
        PapyrusValueKind.None => "none",
        PapyrusValueKind.Int => value.Integer.ToString(CultureInfo.InvariantCulture),
        PapyrusValueKind.Float => value.Real.ToString("R", CultureInfo.InvariantCulture),
        PapyrusValueKind.Bool => value.Flag ? "true" : "false",
        PapyrusValueKind.String => value.Text ?? "",
        _ => "?",
    };
}
