namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed record ReferenceItemEvent(string Name, string Owner, string? Item, IReadOnlyList<PapyrusValue> Arguments);

public sealed class ReferenceItemEvents
{
    public const string Added = "OnItemAdded";
    public const string Removed = "OnItemRemoved";
    public const string Equipped = "OnItemEquipped";
    public const string Unequipped = "OnItemUnequipped";
    public const string ObjectEquipped = "OnObjectEquipped";
    public const string ObjectUnequipped = "OnObjectUnequipped";
    public const string ItemSelfEquipped = "OnEquipped";
    public const string ItemSelfUnequipped = "OnUnequipped";
    public const string Cripple = "OnCripple";
    public const string PartialCripple = "OnPartialCripple";
    public const string SpellCast = "OnSpellCast";
    public const int Capacity = 1024;

    private readonly EventRegistrations registrations;
    private readonly Func<string, string, bool>? filterHolds;
    private readonly Queue<ReferenceItemEvent> _queue = new();
    private readonly List<(ScriptInstance Receiver, string Kind, string Filter)> _filterScratch = [];
    private readonly List<ScriptInstance> _receiverScratch = [];
    private bool _delivering;

    public ReferenceItemEvents(EventRegistrations registrations, Func<string, string, bool>? filterHolds = null)
    {
        this.registrations = registrations;
        this.filterHolds = filterHolds;
    }

    public int Pending => _queue.Count;
    public int Dropped { get; private set; }
    public int Delivered { get; private set; }
    public int Failed { get; private set; }
    public int Unheard { get; private set; }

    public IReadOnlyList<ReferenceItemEvent> Queued => _queue.ToArray();

    public void ItemAdded(string container, string item, int count, string? source, string? itemReference = null) =>
        Enqueue(Added, container, item, Form(item), PapyrusValue.FromInt(count), Reference(itemReference), Reference(source));

    public void ItemRemoved(string container, string item, int count, string? destination, string? itemReference = null) =>
        Enqueue(Removed, container, item, Form(item), PapyrusValue.FromInt(count), Reference(itemReference), Reference(destination));

    public void ItemMoved(string? from, string? to, string item, int count, string? itemReference = null)
    {
        if (count <= 0) return;
        // A world pickup names the item itself as its source: an item is never its own container.
        if (string.IsNullOrWhiteSpace(from) || string.Equals(from, itemReference, StringComparison.OrdinalIgnoreCase)) from = null;
        if (from is not null) ItemRemoved(from, item, count, to, itemReference);
        if (to is not null) ItemAdded(to, item, count, from, itemReference);
    }

    public void ItemEquipped(string actor, string item) => Enqueue(Equipped, actor, null, Form(item), PapyrusValue.None);

    public void ItemUnequipped(string actor, string item) => Enqueue(Unequipped, actor, null, Form(item), PapyrusValue.None);

    public void LimbCrippled(string actor, string actorValueKey, bool partial, bool crippled) =>
        Enqueue(partial ? PartialCripple : Cripple, actor, null, Form(actorValueKey), PapyrusValue.FromBool(crippled));

    public void SpellCastEvent(string caster, string spellKey) =>
        Enqueue(SpellCast, caster, null, Form(spellKey));

    public void Clear() => _queue.Clear();

    public void Restore(IEnumerable<ReferenceItemEvent> events)
    {
        _queue.Clear();
        foreach (var item in events) _queue.Enqueue(item);
    }

    public int Drain(IScriptHost host, Func<ReferenceItemEvent, EventBatch?>? relay = null)
    {
        var sent = 0;
        for (var left = _queue.Count; left > 0; left--)
        {
            var queued = _queue.Dequeue();
            var primary = queued.Item is null && relay?.Invoke(queued) is { } batch
                ? Account(batch, countUnheard: false)
                : Deliver(host, queued, countUnheard: false);
            var secondary = 0;
            if (queued.Item is null && queued.Name is Equipped or Unequipped && queued.Arguments.Count > 0)
            {
                var objectEvent = queued with { Name = queued.Name == Equipped ? ObjectEquipped : ObjectUnequipped };
                secondary += relay?.Invoke(objectEvent) is { } objBatch
                    ? Account(objBatch, countUnheard: false)
                    : Deliver(host, objectEvent, countUnheard: false);
                if (queued.Arguments[0].Kind == PapyrusValueKind.Object && queued.Arguments[0].Reference is EngineObjectReference itemRef
                    && !string.IsNullOrWhiteSpace(itemRef.Identity))
                {
                    var itemEvent = new ReferenceItemEvent(
                        queued.Name == Equipped ? ItemSelfEquipped : ItemSelfUnequipped,
                        itemRef.Identity, null, [Reference(queued.Owner)]);
                    secondary += Deliver(host, itemEvent, countUnheard: false);
                }
            }
            var eventSent = primary + secondary;
            if (eventSent == 0) Unheard++;
            sent += eventSent;
        }
        return sent;
    }

    private int Account(EventBatch batch, bool countUnheard = true)
    {
        var accepted = batch.Delivered + batch.Pending;
        Delivered += accepted;
        Failed += batch.Refused;
        if (countUnheard && accepted + batch.Refused == 0) Unheard++;
        return accepted + batch.Refused;
    }

    private int Deliver(IScriptHost host, ReferenceItemEvent queued, bool countUnheard = true)
    {
        bool useShared = !_delivering;
        var filters = useShared ? _filterScratch : [];
        var receivers = useShared ? _receiverScratch : [];
        if (useShared) _delivering = true;
        try
        {
            receivers.Clear();
            if (queued.Item is { } item)
            {
                registrations.CopyOf(ScriptEventNativeAdapters.InventoryFilterKind, filters);
                if (filters.Count == 0)
                {
                    if (countUnheard) Unheard++;
                    return 0;
                }
                var aliases = AliasOwners.TryGetValue(registrations, out var resolve) ? resolve(queued.Owner, queued.Name) : [];
                CollectFilteredReceivers(host, queued, item, aliases, filters, receivers);
            }
            else
            {
                var aliases = AliasOwners.TryGetValue(registrations, out var resolve) ? resolve(queued.Owner, queued.Name) : [];
                foreach (var instance in host.Instances)
                    if (HearsOwnerAndHandler(instance, queued, aliases)) receivers.Add(instance);
            }
            if (receivers.Count == 0)
            {
                if (countUnheard) Unheard++;
                return 0;
            }
            var args = queued.Arguments as PapyrusValue[] ?? queued.Arguments.ToArray();
            for (int i = 0; i < receivers.Count; i++)
            {
                var result = host.RunEvent(receivers[i], queued.Name, args);
                if (result.Completed || result.Reason == VmStopReason.Waiting) Delivered++;
                else Failed++;
            }
            return receivers.Count;
        }
        finally
        {
            if (useShared)
            {
                filters.Clear();
                receivers.Clear();
                _delivering = false;
            }
        }
    }

    private void CollectFilteredReceivers(
        IScriptHost host,
        ReferenceItemEvent queued,
        string item,
        IReadOnlyList<PapyrusOwnerId> aliases,
        List<(ScriptInstance Receiver, string Kind, string Filter)> filters,
        List<ScriptInstance> receivers)
    {
        for (int i = 0; i < filters.Count; i++)
        {
            var (receiver, _, filter) = filters[i];
            if (!host.HasInstance(receiver) || !HearsOwnerAndHandler(receiver, queued, aliases) || !FilterMatches(filter, item)) continue;
            if (!ContainsReference(receivers, receiver)) receivers.Add(receiver);
        }
    }

    private bool FilterMatches(string filter, string item) =>
        filter == "none"
        || string.Equals(ScriptEventNativeAdapters.InventoryFilterKey(filter), item, StringComparison.OrdinalIgnoreCase)
        || filterHolds?.Invoke(ScriptEventNativeAdapters.InventoryFilterKey(filter), item) == true;

    private static bool ContainsReference(List<ScriptInstance> list, ScriptInstance target)
    {
        for (int i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], target)) return true;
        return false;
    }

    private void Enqueue(string name, string owner, string? item, params PapyrusValue[] arguments)
    {
        if (_queue.Count >= Capacity)
        {
            Dropped++;
            return;
        }
        _queue.Enqueue(new ReferenceItemEvent(name, owner, item, arguments));
    }

    private static readonly ConditionalWeakTable<EventRegistrations, Func<string, string, IReadOnlyList<PapyrusOwnerId>>> AliasOwners = new();

    internal static void ResolveAliasesWith(EventRegistrations registrations, Func<string, string, IReadOnlyList<PapyrusOwnerId>> ownersOf) =>
        AliasOwners.AddOrUpdate(registrations, ownersOf);

    private static bool HearsOwnerAndHandler(ScriptInstance instance, ReferenceItemEvent queued, IReadOnlyList<PapyrusOwnerId> aliases) =>
        !instance.Detached
        && instance.Owner is { } owner
        && (ContainsOwner(aliases, owner)
            || (owner.Kind is PapyrusOwnerKind.Form
                && string.Equals(owner.BaseFormKey, queued.Owner, StringComparison.OrdinalIgnoreCase))
            || (owner.Kind is PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference
                && string.Equals(owner.Discriminator, queued.Owner, StringComparison.OrdinalIgnoreCase)))
        && instance.DefinesFunction(queued.Name);

    private static bool ContainsOwner(IReadOnlyList<PapyrusOwnerId> aliases, PapyrusOwnerId owner)
    {
        for (int i = 0; i < aliases.Count; i++)
            if (aliases[i].Equals(owner)) return true;
        return false;
    }

    private static PapyrusValue Form(string key) => PapyrusValue.FromObject(new EngineObjectReference(key));

    private static PapyrusValue Reference(string? key) => key is null ? PapyrusValue.None : Form(key);
}
}
