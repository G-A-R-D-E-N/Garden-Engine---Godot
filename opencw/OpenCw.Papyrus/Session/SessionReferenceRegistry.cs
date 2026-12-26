namespace OpenCommonwealth.Services.Papyrus.Session;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed record ReferenceScriptSource(PapyrusOwnerId Owner, string Metadata, bool Incomplete);

internal sealed class SessionReferenceRegistry
{
    internal const string NoCell = "unloaded";
    private const int MaxAttachIssues = 64;
    private readonly IScriptHost _host;
    private readonly CellScriptSession _cells;
    private readonly PapyrusEventBridge _events;
    private readonly QuestRuntime _quests;
    private readonly QuestStateMachine _questStages;
    private readonly List<AttachIssue> _attachIssues = new();
    private readonly Dictionary<PapyrusOwnerId, (string Cell, string Metadata, ReferenceAttachResult Result)> _references = new();
    private readonly List<ScriptInstance> _closed = new();
    private readonly HashSet<string> _persistentRefs = new(FormKeyComparer.Instance);
    private readonly HashSet<string> _held = new(FormKeyComparer.Instance);
    private readonly HashSet<string> _waiting = new(FormKeyComparer.Instance);
    private readonly List<(long Token, ReferenceScriptSource Source)> _placed = new();
    private long _placements = 1L << 62;
    private readonly List<(string Event, PapyrusOwnerId Sender)> _announced = new();
    private readonly Dictionary<string, (double X, double Y, double Z, string? CellKey)> _persistentPositions = new(FormKeyComparer.Instance);

    public SessionReferenceRegistry(
        IScriptHost host,
        CellScriptSession cells,
        PapyrusEventBridge events,
        QuestRuntime quests,
        QuestStateMachine questStages)
    {
        _host = host;
        _cells = cells;
        _events = events;
        _quests = quests;
        _questStages = questStages;
    }

    public IReadOnlyDictionary<int, string>? EventFills(string quest, StoryEventData? data) =>
        data is null || QuestHoldsAliases?.Invoke(quest) == true ? null : EventAliasFills?.Invoke(quest, data);

    public void HoldRequiredAliases(string quest)
    {
        if (ResolveQuestAlias is not { } resolve || RequiredQuestAliases?.Invoke(quest) is not { } aliases) return;
        foreach (var probe in aliases.SelectMany(alias => alias.AnyOf ?? [alias.Probe])) resolve(quest, probe);
    }

    public Func<string, int, string?>? ResolveQuestAlias { get; set; }
    public Func<string, int, string?>? ProbeQuestAlias { get; set; }
    public Func<string, IReadOnlyList<RequiredAlias>?>? RequiredQuestAliases { get; set; }
    public Func<string, bool>? QuestHoldsAliases { get; set; }
    public Func<string, StoryEventData, IReadOnlyDictionary<int, string>>? EventAliasFills { get; set; }
    public Action<string, int, string>? ForceQuestAlias { get; set; }
    public Action<string>? ClearQuestAliases { get; set; }
    public Func<string, Action>? HoldQuestPlacements { get; set; }
    public Action<ScriptInstance>? ForgetScriptRegistrations { get; set; }
    public EventRegistrations? RemoteEventRegistrations
    {
        get => _remoteEvents;
        set
        {
            _remoteEvents = value;
            _events.RemoteEventRegistrations = value;
            if (value is not null) ReferenceItemEvents.ResolveAliasesWith(value, (reference, handler) =>
                ResolveQuestAlias is { } resolve ? MatchingAliasOwners(reference, resolve, handler) : []);
        }
    }

    private EventRegistrations? _remoteEvents;
    public IReadOnlyCollection<string> PersistentReferences => _persistentRefs;
    public IReadOnlyList<AttachIssue> AttachIssues => _attachIssues;
    public int RefusedReferences { get; private set; }
    public int PartialReferences { get; private set; }
    public int RefusedScripts { get; private set; }
    public int UnboundProperties { get; private set; }
    public int FailedInitializations { get; private set; }

    public bool IsPersistent(string? refKey) =>
        !string.IsNullOrWhiteSpace(refKey) && _persistentRefs.Contains(refKey.Trim());

    public bool PromoteToPersistent(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        var key = refKey.Trim();
        var added = _persistentRefs.Add(key);
        foreach (var entry in _references)
        {
            if (!FormKeyComparer.Instance.Equals(entry.Key.Discriminator, key)) continue;
            _cells.ReattachReference(entry.Value.Cell, entry.Key.Key);
            _events.Unpark(entry.Key);
        }
        return added;
    }

    public Func<string, ReferenceScriptSource?>? ReadHeldScripts { get; set; }

    public void Hold(string refKey)
    {
        PromoteToPersistent(refKey);
        /* Invariant: every alias lookup holds again, so only a new key may cost a record read. */
        if (!string.IsNullOrWhiteSpace(refKey) && _held.Add(refKey.Trim())) _waiting.Add(refKey.Trim());
    }

    public long? HoldPlaced(string refKey)
    {
        if (ReadHeldScripts?.Invoke(refKey) is not { } source) return null;
        PromoteToPersistent(refKey);
        _held.Add(refKey);
        _placed.Add((++_placements, source));
        return _placements;
    }

    public void Announce(string eventName, PapyrusOwnerId sender) => _announced.Add((eventName, sender));

    public void AttachHeld()
    {
        /* Ordering: OnInit and handlers cannot run inside a native callback, so work made by a script waits for the next step. */
        if (_host is RadicleScriptHost { InNativeCallback: true }) return;
        AttachWaiting();
        var announced = _announced.ToArray();
        _announced.Clear();
        foreach (var (eventName, sender) in announced) SendToRemoteListeners(eventName, sender, []);
    }

    private void AttachWaiting()
    {
        if (_waiting.Count + _placed.Count == 0 || ReadHeldScripts is not { } read) return;
        var waiting = _waiting.ToArray();
        _waiting.Clear();
        foreach (var key in waiting)
            if (read(key) is { } source) AttachReference(NoCell, source.Owner, source.Metadata, source.Incomplete);
        var placed = _placed.ToArray();
        _placed.Clear();
        foreach (var (token, source) in placed)
        {
            AttachReference(NoCell, source.Owner, source.Metadata, source.Incomplete);
            (_host as RadicleScriptHost)?.CompleteLatent(token,
                PapyrusValue.FromObject(new EngineObjectReference(source.Owner) { ScriptType = "Actor" }));
        }
    }

    public void PromoteHeldValue(PapyrusValue value)
    {
        var pending = new Stack<PapyrusValue>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        pending.Push(value);
        while (pending.TryPop(out var current)) VisitHeldValue(current, pending, seen);
    }

    private void VisitHeldValue(PapyrusValue current, Stack<PapyrusValue> pending, HashSet<object> seen)
    {
        if (current.Kind == PapyrusValueKind.Object && current.Reference is EngineObjectReference reference)
        {
            var key = HeldReferenceKey(reference);
            if (!string.IsNullOrWhiteSpace(key)) PromoteToPersistent(key);
            return;
        }
        if (current.Kind == PapyrusValueKind.Array && current.Elements is { } elements && seen.Add(elements))
            foreach (var element in elements) pending.Push(element);
        else if (current.Kind == PapyrusValueKind.Struct && current.Members is { } members && seen.Add(members))
            foreach (var member in members.Values) pending.Push(member);
    }

    private static string? HeldReferenceKey(EngineObjectReference reference)
    {
        if (reference.Owner is { Kind: PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference } owner)
            return owner.Discriminator;
        return reference.Owner is null && !string.IsNullOrWhiteSpace(reference.Identity) && reference.Identity.Contains(':')
            ? reference.Identity
            : null;
    }

    public void PromoteScriptProperties(ScriptInstance instance)
    {
        foreach (var value in instance.Properties.Values) PromoteHeldValue(value);
    }

    public bool TrySetPersistentPosition(string refKey, double x, double y, double z, string? cellKey = null)
    {
        if (!IsPersistent(refKey) || !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)) return false;
        var cell = PersistentReferencesSave.NormalizeCellKey(cellKey);
        _persistentPositions[refKey.Trim()] = (x, y, z, cell);
        return true;
    }

    public (double X, double Y, double Z)? PersistentPositionOf(string? refKey) =>
        !string.IsNullOrWhiteSpace(refKey) && _persistentPositions.TryGetValue(refKey.Trim(), out var pos)
            ? (pos.X, pos.Y, pos.Z)
            : null;

    public string? PersistentCellOf(string? refKey) =>
        !string.IsNullOrWhiteSpace(refKey) && _persistentPositions.TryGetValue(refKey.Trim(), out var pos)
            ? pos.CellKey
            : null;

    public string? UnloadedCellOf(string? refKey, Func<string, string?> authoredCellOf)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return null;
        var key = refKey.Trim();
        return _persistentPositions.TryGetValue(key, out var pos) ? pos.CellKey : authoredCellOf(key);
    }

    public IReadOnlyList<string> CapturePersistentReferences() =>
        _persistentRefs.OrderBy(key => key, StringComparer.Ordinal).ToArray();

    public IReadOnlyList<PersistentRefPosition> CapturePersistentPositions() =>
        _persistentPositions
            .Where(pair => _persistentRefs.Contains(pair.Key))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new PersistentRefPosition(pair.Key, pair.Value.X, pair.Value.Y, pair.Value.Z, pair.Value.CellKey))
            .ToArray();

    public void RestorePersistentReferences(IEnumerable<string> refs, IEnumerable<PersistentRefPosition>? positions = null)
    {
        _persistentRefs.Clear();
        _persistentPositions.Clear();
        _held.Clear();
        _waiting.Clear();
        _placed.Clear();
        _announced.Clear();
        foreach (var key in refs) PromoteToPersistent(key);
        if (positions is null) return;
        foreach (var pos in positions)
            TrySetPersistentPosition(pos.RefKey, pos.X, pos.Y, pos.Z, pos.CellKey);
    }

    public ReferenceAttachResult AttachReference(string cell, PapyrusOwnerId owner, string metadata,
        bool sourceUnsupported = false)
    {
        var alreadyBound = _references.TryGetValue(owner, out var existing);
        if (alreadyBound && SameCell(cell, NoCell)) return existing.Result;
        if (alreadyBound && SameCell(existing.Cell, NoCell))
        {
            _cells.Rebind(owner.Key, cell);
            _references[owner] = existing with { Cell = cell };
            return existing.Result;
        }
        if (alreadyBound && !SameCell(existing.Cell, cell)) return Refuse(owner, "the owner is already bound to a different cell");
        if (owner.Kind is not (PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference))
            return Refuse(owner, "compiled reference attachments require a placed or dynamic reference owner");
        if (sourceUnsupported) return Refuse(owner, "Radicle reported a partial reference VMAD decode");
        var boundInstances = new List<ScriptInstance>();
        try
        {
            return AttachParsed(cell, owner, metadata, alreadyBound, existing, boundInstances);
        }
        catch (Exception error) when (error is FormatException or ArgumentException or JsonException or InvalidOperationException)
        {
            UnbindAll(owner, boundInstances);
            return Refuse(owner, error.Message);
        }
    }

    private ReferenceAttachResult AttachParsed(string cell, PapyrusOwnerId owner, string metadata, bool alreadyBound,
        (string Cell, string Metadata, ReferenceAttachResult Result) existing, List<ScriptInstance> boundInstances)
    {
        using var document = JsonDocument.Parse(metadata);
        if (!SessionReferenceBinder.HasValidMetadataShape(document.RootElement))
            return Refuse(owner, "compiled script metadata has an invalid attachment or property shape");
        var attachments = ScriptAttachments.Parse(metadata);
        var normalized = ScriptAttachments.ToMetadataJson(attachments);
        if (alreadyBound) return ExistingBound(owner, existing, normalized);
        var prepared = PrepareAttachments(owner, attachments, out var issues, out var unbound);
        if (prepared is null) return RefuseFirstIssue(owner, issues);
        return BindPrepared(cell, owner, prepared, issues, unbound, normalized, boundInstances);
    }

    private ReferenceAttachResult ExistingBound(PapyrusOwnerId owner,
        (string Cell, string Metadata, ReferenceAttachResult Result) existing, string normalized) =>
        existing.Metadata == normalized ? existing.Result
            : Refuse(owner, "the owner is already bound to different compiled script metadata");

    private List<(string Name, Dictionary<string, PapyrusValue> Properties)>? PrepareAttachments(
        PapyrusOwnerId owner, IReadOnlyList<ScriptAttachment> attachments, out List<AttachIssue> issues, out int unbound)
    {
        issues = new List<AttachIssue>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var prepared = new List<(string Name, Dictionary<string, PapyrusValue> Properties)>();
        var refusedScripts = 0;
        unbound = 0;
        foreach (var attachment in attachments)
        {
            if (!names.Add(attachment.Name))
            {
                issues.Add(new AttachIssue(owner.Key, attachment.Name, null, "duplicate script attachments are unsupported"));
                return null;
            }
            var before = issues.Count;
            if (SessionReferenceBinder.PrepareScript(_host, owner, attachment, issues) is { } properties)
            {
                unbound += issues.Count - before;
                prepared.Add((attachment.Name, properties));
            }
            else refusedScripts++;
        }
        RefusedScripts += refusedScripts;
        return prepared.Count == 0 && attachments.Count > 0 ? null : prepared;
    }

    private ReferenceAttachResult RefuseFirstIssue(PapyrusOwnerId owner, List<AttachIssue> issues)
    {
        var duplicate = issues.FirstOrDefault(issue => issue.Reason == "duplicate script attachments are unsupported");
        if (duplicate is not null) return Refuse(owner, duplicate.Reason, $"script={duplicate.Script}");
        var first = issues[0];
        return Refuse(owner, first.Reason, $"script={first.Script}{(first.Property is null ? "" : " property=" + first.Property)}", issues);
    }

    private ReferenceAttachResult BindPrepared(string cell, PapyrusOwnerId owner,
        List<(string Name, Dictionary<string, PapyrusValue> Properties)> prepared, List<AttachIssue> issues,
        int unbound, string normalized, List<ScriptInstance> boundInstances)
    {
        foreach (var script in prepared)
            boundInstances.Add(_cells.Bind(cell, owner.Key, script.Name, script.Properties, owner));
        var instances = boundInstances.ToArray();
        foreach (var instance in instances) _events.Register(owner, instance);
        var results = instances.Select(_host.Initialize).ToArray();
        FailedInitializations += results.Count(result => !result.Completed && result.Reason != VmStopReason.Waiting);
        var result = new ReferenceAttachResult(instances, results, null) { Issues = issues };
        RecordPartial(issues, unbound);
        _references.Add(owner, (cell, normalized, result));
        foreach (var instance in instances) PromoteScriptProperties(instance);
        return result;
    }

    private void RecordPartial(List<AttachIssue> issues, int unbound)
    {
        if (issues.Count == 0) return;
        PartialReferences++;
        UnboundProperties += unbound;
        RecordIssues(issues);
    }

    public void Retire(PapyrusOwnerId owner)
    {
        if (_references.Remove(owner, out var bound)) UnbindAll(owner, bound.Result.Instances);
    }

    public void Close(PapyrusOwnerId owner, string keptEvent)
    {
        if (!_references.Remove(owner, out var bound)) return;
        foreach (var instance in bound.Result.Instances)
        {
            _events.Unregister(owner, instance);
            _cells.Close(owner.Key, instance);
            if (_host is RadicleScriptHost radicle) radicle.KeepHeld(instance, keptEvent);
            _closed.Add(instance);
        }
    }

    public void DiscardClosed()
    {
        foreach (var instance in _closed.ToArray())
        {
            if (_host is RadicleScriptHost radicle && radicle.IsRunning(instance)) continue;
            _host.Discard(instance);
            _closed.Remove(instance);
        }
    }

    private void UnbindAll(PapyrusOwnerId owner, IReadOnlyList<ScriptInstance> boundInstances)
    {
        foreach (var instance in boundInstances)
        {
            _events.Unregister(owner, instance);
            _cells.Unbind(owner.Key, instance);
        }
    }

    private ReferenceAttachResult Refuse(PapyrusOwnerId owner, string reason, string? detail = null,
        IReadOnlyList<AttachIssue>? issues = null)
    {
        RefusedReferences++;
        issues ??= new[] { new AttachIssue(owner.Key, "", null, reason) };
        RecordIssues(issues);
        return new ReferenceAttachResult(Array.Empty<ScriptInstance>(), Array.Empty<VmResult>(), reason, detail) { Issues = issues };
    }

    private static bool SameCell(string bound, string cell) => FormKeyComparer.Instance.Equals(bound, cell);

    public void DetachCell(string cell)
    {
        var persistentOwners = _references
            .Where(entry => SameCell(entry.Value.Cell, cell) && IsPersistent(entry.Key.Discriminator))
            .Select(entry => entry.Key)
            .ToHashSet();
        var keepKeys = persistentOwners.Select(owner => owner.Key).ToHashSet(StringComparer.Ordinal);
        _cells.DetachCell(cell, keepKeys.Count > 0 ? keepKeys.Contains : null);
        foreach (var entry in _references.Where(entry => SameCell(entry.Value.Cell, cell) && !persistentOwners.Contains(entry.Key)))
            _events.Park(entry.Key);
    }

    public void Park(PapyrusOwnerId owner) => _events.Park(owner);

    public void ReattachCell(string cell, IReadOnlySet<PapyrusOwnerId>? admitted = null)
    {
        var admittedKeys = admitted?.Select(owner => owner.Key).ToHashSet(StringComparer.Ordinal);
        _cells.ReattachCell(cell, admittedKeys);
        foreach (var entry in _references.Where(entry => SameCell(entry.Value.Cell, cell)
                     && (admitted is null || admitted.Contains(entry.Key)))) _events.Unpark(entry.Key);
    }

    public EventBatch SendToReferenceAndAliases(string eventName, PapyrusOwnerId reference, PapyrusValue[] arguments) =>
        SendDirect(eventName, reference, arguments);

    internal List<EventOutcome> SendToRemoteListeners(string eventName, PapyrusOwnerId sender, PapyrusValue[] arguments) =>
        _events.DeliverRemote(eventName, sender, arguments);

    private EventBatch SendDirect(string eventName, PapyrusOwnerId reference, PapyrusValue[] arguments)
    {
        var primary = _events.Send(new EngineEvent(eventName, arguments, reference));
        if (ResolveQuestAlias is not { } resolve
            || reference.Kind is not (PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference)
            || string.IsNullOrEmpty(reference.Discriminator))
            return primary;
        var aliasTargets = MatchingAliasOwners(reference.Discriminator, resolve, PapyrusEventContract.HandlerName(eventName));
        if (aliasTargets.Count == 0) return primary;
        var outcomes = new List<EventOutcome>(primary.Outcomes);
        var delivered = primary.Delivered;
        var refused = primary.Refused;
        var skippedParked = primary.SkippedParked;
        var noHandler = primary.NoHandler;
        var unknownOwner = primary.UnknownOwner;
        var pending = primary.Pending;
        foreach (var target in aliasTargets)
        {
            var batch = _events.Send(new EngineEvent(eventName, arguments, target));
            outcomes.AddRange(batch.Outcomes);
            delivered += batch.Delivered;
            refused += batch.Refused;
            skippedParked += batch.SkippedParked;
            noHandler += batch.NoHandler;
            unknownOwner += batch.UnknownOwner;
            pending += batch.Pending;
        }
        return new EventBatch(eventName, outcomes, delivered, refused, skippedParked, noHandler, unknownOwner, pending);
    }

    private void RecordIssues(IReadOnlyList<AttachIssue> issues)
    {
        foreach (var issue in issues)
        {
            if (_attachIssues.Count == MaxAttachIssues) _attachIssues.RemoveAt(0);
            _attachIssues.Add(issue);
        }
    }

    public IReadOnlySet<string> AliasReferencesHandling(string eventName)
    {
        var heard = RemoteSenders(eventName).ToHashSet(FormKeyComparer.Instance);
        if (ResolveQuestAlias is { } resolve)
            heard.UnionWith(FilledAliases(resolve, PapyrusEventContract.HandlerName(eventName)).Select(alias => alias.Reference));
        return heard;
    }

    private IEnumerable<string> RemoteSenders(string eventName)
    {
        foreach (var (_, _, filter) in RemoteEventRegistrations?.Of("RemoteEvent") ?? [])
        {
            var bar = filter.LastIndexOf('|');
            if (bar >= 0 && string.Equals(filter[(bar + 1)..], eventName, StringComparison.OrdinalIgnoreCase))
                yield return ScriptEventNativeAdapters.InventoryFilterKey(filter[..bar]);
        }
    }

    public bool HasReferenceOwner(PapyrusOwnerId owner) => _references.ContainsKey(owner);

    private IReadOnlyList<PapyrusOwnerId> MatchingAliasOwners(string refKey, Func<string, int, string?> resolve, string handler)
    {
        if (_quests.Started.Count == 0) return Array.Empty<PapyrusOwnerId>();
        List<PapyrusOwnerId>? matches = null;
        HashSet<PapyrusOwnerId>? seen = null;
        foreach (var quest in _quests.Started)
        {
            if (_questStages.StateOf(quest) != QuestState.Running) continue;
            foreach (var instance in _quests.InstancesFor(quest))
            {
                if (instance.Detached || instance.Owner is not { Kind: PapyrusOwnerKind.QuestAlias } aliasOwner) continue;
                if (!instance.DefinesFunction(handler)) continue;
                seen ??= new HashSet<PapyrusOwnerId>();
                if (!seen.Add(aliasOwner)) continue;
                if (!int.TryParse(aliasOwner.Discriminator, NumberStyles.Integer, CultureInfo.InvariantCulture, out var aliasId)) continue;
                if (resolve(aliasOwner.BaseFormKey, aliasId) is { } resolved && FormKeyComparer.Instance.Equals(resolved, refKey))
                    (matches ??= new List<PapyrusOwnerId>()).Add(aliasOwner);
            }
        }
        return matches is null ? Array.Empty<PapyrusOwnerId>() : matches;
    }

    private IEnumerable<(PapyrusOwnerId Owner, string Reference)> FilledAliases(Func<string, int, string?> resolve, string handler)
    {
        var seen = new HashSet<PapyrusOwnerId>();
        foreach (var quest in _quests.Started.ToArray())
        {
            if (_questStages.StateOf(quest) != QuestState.Running) continue;
            foreach (var instance in _quests.InstancesFor(quest))
            {
                if (instance.Detached || instance.Owner is not { Kind: PapyrusOwnerKind.QuestAlias } aliasOwner) continue;
                if (!instance.DefinesFunction(handler) || !seen.Add(aliasOwner)) continue;
                if (!int.TryParse(aliasOwner.Discriminator, NumberStyles.Integer, CultureInfo.InvariantCulture, out var aliasId)) continue;
                if (resolve(aliasOwner.BaseFormKey, aliasId) is { } resolved) yield return (aliasOwner, resolved);
            }
        }
    }

    public EventBatch SendTrigger(PapyrusOwnerId area, PapyrusOwnerId actor, bool entering, string? scriptType = null) =>
        SendToReferenceAndAliases(entering ? "OnTriggerEnter" : "OnTriggerLeave", area,
            new[] { PapyrusValue.FromObject(new EngineObjectReference(actor) { ScriptType = scriptType }) });

    public EventBatch SendActivate(PapyrusOwnerId reference, PapyrusOwnerId activator, string? scriptType = null) =>
        SendToReferenceAndAliases("OnActivate", reference,
            new[] { PapyrusValue.FromObject(new EngineObjectReference(activator) { ScriptType = scriptType }) });

    public EventBatch SendOpenState(PapyrusOwnerId reference, bool open, PapyrusOwnerId? actor, string? scriptType = null) =>
        SendToReferenceAndAliases(open ? "OnOpen" : "OnClose", reference,
            new[] { actor is { } by ? PapyrusValue.FromObject(new EngineObjectReference(by) { ScriptType = scriptType }) : PapyrusValue.None });

    public EventBatch SendGrabState(PapyrusOwnerId reference, bool grabbed) =>
        SendToReferenceAndAliases(grabbed ? "OnGrab" : "OnRelease", reference, Array.Empty<PapyrusValue>());

    public EventBatch SendContainerChanged(PapyrusOwnerId reference, PapyrusOwnerId? newContainer, PapyrusOwnerId? oldContainer, string? newContainerType = null) =>
        SendToReferenceAndAliases("OnContainerChanged", reference, new[]
        {
            newContainer is { } to ? PapyrusValue.FromObject(new EngineObjectReference(to) { ScriptType = newContainerType }) : PapyrusValue.None,
            oldContainer is { } from ? PapyrusValue.FromObject(new EngineObjectReference(from)) : PapyrusValue.None,
        });

    public EventBatch SendLocationChange(PapyrusOwnerId actor, string oldLocation, string newLocation)
    {
        return SendToReferenceAndAliases("OnLocationChange", actor, new[] { Location(oldLocation), Location(newLocation) });

        static PapyrusValue Location(string? key) => string.IsNullOrWhiteSpace(key)
            ? PapyrusValue.None
            : PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(key)) { ScriptType = "Location" });
    }

    public void SendPackageChanged(PapyrusOwnerId actor, string? ended, string? started)
    {
        if (RuntimeFormKey.Normalize(ended) is { } old)
        {
            SendToReferenceAndAliases("OnPackageEnd", actor, new[] { PackageForm(old) });
            SendToReferenceAndAliases("OnPackageChange", actor, new[] { PackageForm(old) });
        }
        if (RuntimeFormKey.Normalize(started) is { } next) SendToReferenceAndAliases("OnPackageStart", actor, new[] { PackageForm(next) });
    }

    private static PapyrusValue PackageForm(string key) =>
        PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(key)) { ScriptType = "Package" });

    public EventBatch SendSit(PapyrusOwnerId actor, PapyrusOwnerId furniture) =>
        SendToReferenceAndAliases("OnSit", actor,
            new[] { PapyrusValue.FromObject(new EngineObjectReference(furniture)) });

    public EventBatch SendLeftFurniture(PapyrusOwnerId actor, PapyrusOwnerId furniture, string? actorType = null)
    {
        var getUp = SendToReferenceAndAliases("OnGetUp", actor,
            new[] { PapyrusValue.FromObject(new EngineObjectReference(furniture)) });
        SendExitFurniture(actor, furniture, actorType);
        return getUp;
    }

    public EventBatch SendExitFurniture(PapyrusOwnerId actor, PapyrusOwnerId furniture, string? actorType = null) =>
        SendToReferenceAndAliases("OnExitFurniture", furniture,
            new[] { PapyrusValue.FromObject(new EngineObjectReference(actor) { ScriptType = actorType }) });

    public EventBatch SendTranslationComplete(PapyrusOwnerId reference) =>
        SendToReferenceAndAliases("OnTranslationComplete", reference, Array.Empty<PapyrusValue>());

    public EventBatch SendTranslationAlmostComplete(PapyrusOwnerId reference) =>
        SendToReferenceAndAliases("OnTranslationAlmostComplete", reference, Array.Empty<PapyrusValue>());

    public EventBatch SendTranslationFailed(PapyrusOwnerId reference) =>
        SendToReferenceAndAliases("OnTranslationFailed", reference, Array.Empty<PapyrusValue>());

    public EventBatch SendHolotapePlay(PapyrusOwnerId receiver, PapyrusOwnerId? terminal) =>
        SendToReferenceAndAliases("OnHolotapePlay", receiver,
            new[] { terminal is { } owner ? PapyrusValue.FromObject(new EngineObjectReference(owner)) : PapyrusValue.None });

    public EventBatch SendHolotapeChatter(PapyrusOwnerId receiver, string chatter, double numericData)
    {
        ArgumentNullException.ThrowIfNull(chatter);
        return SendToReferenceAndAliases("OnHolotapeChatter", receiver,
            new[] { PapyrusValue.FromString(chatter), PapyrusValue.FromFloat(numericData) });
    }
}
