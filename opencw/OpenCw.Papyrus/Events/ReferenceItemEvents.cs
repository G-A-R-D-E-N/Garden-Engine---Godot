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
    public const int Capacity = 1024;

    private readonly EventRegistrations registrations;
    private readonly Func<string, string, bool>? filterHolds;
    private readonly Queue<ReferenceItemEvent> _queue = new();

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

    public void ItemEquipped(string actor, string item) => Enqueue(Equipped, actor, null, Form(item), PapyrusValue.None);

    public void ItemUnequipped(string actor, string item) => Enqueue(Unequipped, actor, null, Form(item), PapyrusValue.None);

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
            if (queued.Item is null && relay?.Invoke(queued) is { } batch) sent += Account(batch);
            else sent += Deliver(host, queued);
        }
        return sent;
    }

    private int Account(EventBatch batch)
    {
        var accepted = batch.Delivered + batch.Pending;
        Delivered += accepted;
        Failed += batch.Refused;
        if (accepted + batch.Refused == 0) Unheard++;
        return accepted + batch.Refused;
    }

    private int Deliver(IScriptHost host, ReferenceItemEvent queued)
    {
        var aliases = AliasOwners.TryGetValue(registrations, out var resolve) ? resolve(queued.Owner, queued.Name) : [];
        var receivers = host.Instances.Where(instance => Hears(instance, queued, aliases)).ToArray();
        if (receivers.Length == 0) Unheard++;
        foreach (var receiver in receivers)
        {
            var result = host.RunEvent(receiver, queued.Name, queued.Arguments.ToArray());
            if (result.Completed || result.Reason == VmStopReason.Waiting) Delivered++;
            else Failed++;
        }
        return receivers.Length;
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

    private bool Hears(ScriptInstance instance, ReferenceItemEvent queued, IReadOnlyList<PapyrusOwnerId> aliases) =>
        !instance.Detached
        && instance.Owner is { } owner
        && (aliases.Contains(owner) || (owner.Kind is PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference
            && string.Equals(owner.Discriminator, queued.Owner, StringComparison.OrdinalIgnoreCase)))
        && instance.DefinesFunction(queued.Name)
        && (queued.Item is not { } item || Passes(instance, item));

    private bool Passes(ScriptInstance instance, string item) =>
        registrations.Of(ScriptEventNativeAdapters.InventoryFilterKind).Any(entry => ReferenceEquals(entry.Receiver, instance)
            && (entry.Filter == "none" || string.Equals(ScriptEventNativeAdapters.InventoryFilterKey(entry.Filter), item, StringComparison.OrdinalIgnoreCase) || filterHolds?.Invoke(ScriptEventNativeAdapters.InventoryFilterKey(entry.Filter), item) == true));

    private static PapyrusValue Form(string key) => PapyrusValue.FromObject(new EngineObjectReference(key));

    private static PapyrusValue Reference(string? key) => key is null ? PapyrusValue.None : Form(key);
}
}
