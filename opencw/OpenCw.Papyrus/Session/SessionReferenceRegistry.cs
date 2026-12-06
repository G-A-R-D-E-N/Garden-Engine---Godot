namespace OpenCommonwealth.Services.Papyrus.Session;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

internal sealed class SessionReferenceRegistry
{
    private const int MaxAttachIssues = 64;
    private readonly IScriptHost _host;
    private readonly CellScriptSession _cells;
    private readonly PapyrusEventBridge _events;
    private readonly QuestRuntime _quests;
    private readonly QuestStateMachine _questStages;
    private readonly List<AttachIssue> _attachIssues = new();
    private readonly Dictionary<PapyrusOwnerId, (string Cell, string Metadata, ReferenceAttachResult Result)> _references = new();
    private readonly HashSet<string> _persistentRefs = new(FormKeyComparer.Instance);
    private readonly Dictionary<string, (double X, double Y, double Z)> _persistentPositions = new(FormKeyComparer.Instance);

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

    public Func<string, int, string?>? ResolveQuestAlias { get; set; }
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

    public void PromoteHeldValue(PapyrusValue value)
    {
        var pending = new Stack<PapyrusValue>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        pending.Push(value);
        while (pending.TryPop(out var current))
        {
            if (current.Kind == PapyrusValueKind.Object && current.Reference is EngineObjectReference reference)
            {
                var key = reference.Owner is { Kind: PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference } owner
                    ? owner.Discriminator
                    : reference.Owner is null && !string.IsNullOrWhiteSpace(reference.Identity) && reference.Identity.Contains(':')
                        ? reference.Identity
                        : null;
                if (!string.IsNullOrWhiteSpace(key)) PromoteToPersistent(key);
            }
            else if (current.Kind == PapyrusValueKind.Array && current.Elements is { } elements && seen.Add(elements))
                foreach (var element in elements) pending.Push(element);
            else if (current.Kind == PapyrusValueKind.Struct && current.Members is { } members && seen.Add(members))
                foreach (var member in members.Values) pending.Push(member);
        }
    }

    public void PromoteScriptProperties(ScriptInstance instance)
    {
        foreach (var value in instance.Properties.Values) PromoteHeldValue(value);
    }

    public bool TrySetPersistentPosition(string refKey, double x, double y, double z)
    {
        if (!IsPersistent(refKey) || !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)) return false;
        _persistentPositions[refKey.Trim()] = (x, y, z);
        return true;
    }

    public (double X, double Y, double Z)? PersistentPositionOf(string? refKey) =>
        !string.IsNullOrWhiteSpace(refKey) && _persistentPositions.TryGetValue(refKey.Trim(), out var pos) ? pos : null;

    public IReadOnlyList<string> CapturePersistentReferences() =>
        _persistentRefs.OrderBy(key => key, StringComparer.Ordinal).ToArray();

    public IReadOnlyList<PersistentRefPosition> CapturePersistentPositions() =>
        _persistentPositions
            .Where(pair => _persistentRefs.Contains(pair.Key))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new PersistentRefPosition(pair.Key, pair.Value.X, pair.Value.Y, pair.Value.Z))
            .ToArray();

    public void RestorePersistentReferences(IEnumerable<string> refs, IEnumerable<PersistentRefPosition>? positions = null)
    {
        _persistentRefs.Clear();
        _persistentPositions.Clear();
        foreach (var key in refs) PromoteToPersistent(key);
        if (positions is null) return;
        foreach (var pos in positions)
            TrySetPersistentPosition(pos.RefKey, pos.X, pos.Y, pos.Z);
    }

    public ReferenceAttachResult AttachReference(string cell, PapyrusOwnerId owner, string metadata,
        bool sourceUnsupported = false)
    {
        ReferenceAttachResult Refuse(string reason, string? detail = null, IReadOnlyList<AttachIssue>? issues = null)
        {
            RefusedReferences++;
            issues ??= new[] { new AttachIssue(owner.Key, "", null, reason) };
            RecordIssues(issues);
            return new ReferenceAttachResult(Array.Empty<ScriptInstance>(), Array.Empty<VmResult>(), reason, detail) { Issues = issues };
        }
        var alreadyBound = _references.TryGetValue(owner, out var existing);
        if (alreadyBound && existing.Cell != cell) return Refuse("the owner is already bound to a different cell");
        if (owner.Kind != PapyrusOwnerKind.PlacedReference)
            return Refuse("compiled reference attachments require a placed-reference owner");
        if (sourceUnsupported) return Refuse("Radicle reported a partial reference VMAD decode");
        var boundInstances = new List<ScriptInstance>();
        try
        {
            using var document = JsonDocument.Parse(metadata);
            if (!SessionReferenceBinder.HasValidMetadataShape(document.RootElement))
                return Refuse("compiled script metadata has an invalid attachment or property shape");
            var attachments = ScriptAttachments.Parse(metadata);
            var normalized = ScriptAttachments.ToMetadataJson(attachments);
            if (alreadyBound)
                return existing.Metadata == normalized ? existing.Result
                    : Refuse("the owner is already bound to different compiled script metadata");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var prepared = new List<(string Name, Dictionary<string, PapyrusValue> Properties)>();
            var issues = new List<AttachIssue>();
            var refusedScripts = 0;
            var unbound = 0;
            foreach (var attachment in attachments)
            {
                if (!names.Add(attachment.Name)) return Refuse("duplicate script attachments are unsupported", $"script={attachment.Name}");
                var before = issues.Count;
                if (SessionReferenceBinder.PrepareScript(_host, owner, attachment, issues) is { } properties)
                {
                    unbound += issues.Count - before;
                    prepared.Add((attachment.Name, properties));
                }
                else refusedScripts++;
            }
            RefusedScripts += refusedScripts;
            if (prepared.Count == 0 && attachments.Count > 0)
            {
                var first = issues[0];
                return Refuse(first.Reason, $"script={first.Script}{(first.Property is null ? "" : " property=" + first.Property)}", issues);
            }
            foreach (var script in prepared)
                boundInstances.Add(_cells.Bind(cell, owner.Key, script.Name, script.Properties, owner));
            var instances = boundInstances.ToArray();
            foreach (var instance in instances) _events.Register(owner, instance);
            var results = instances.Select(_host.Initialize).ToArray();
            FailedInitializations += results.Count(result => !result.Completed && result.Reason != VmStopReason.Waiting);
            var result = new ReferenceAttachResult(instances, results, null) { Issues = issues };
            if (issues.Count > 0)
            {
                PartialReferences++;
                UnboundProperties += unbound;
                RecordIssues(issues);
            }
            _references.Add(owner, (cell, normalized, result));
            foreach (var instance in instances) PromoteScriptProperties(instance);
            return result;
        }
        catch (Exception error) when (error is FormatException or ArgumentException or JsonException or InvalidOperationException)
        {
            foreach (var instance in boundInstances)
            {
                _events.Unregister(owner, instance);
                _cells.Unbind(owner.Key, instance);
            }
            return Refuse(error.Message);
        }
    }

    public void DetachCell(string cell)
    {
        var persistentOwners = _references
            .Where(entry => entry.Value.Cell == cell && IsPersistent(entry.Key.Discriminator))
            .Select(entry => entry.Key)
            .ToHashSet();
        var keepKeys = persistentOwners.Select(owner => owner.Key).ToHashSet(StringComparer.Ordinal);
        _cells.DetachCell(cell, keepKeys.Count > 0 ? keepKeys.Contains : null);
        foreach (var entry in _references.Where(entry => entry.Value.Cell == cell && !persistentOwners.Contains(entry.Key)))
            _events.Park(entry.Key);
    }

    public void ReattachCell(string cell, IReadOnlySet<PapyrusOwnerId>? admitted = null)
    {
        _cells.ReattachCell(cell, admitted?.Select(owner => owner.Key).ToHashSet(StringComparer.Ordinal));
        foreach (var entry in _references.Where(entry => entry.Value.Cell == cell
                     && (admitted is null || admitted.Contains(entry.Key)))) _events.Unpark(entry.Key);
    }

    public EventBatch SendToReferenceAndAliases(string eventName, PapyrusOwnerId reference, PapyrusValue[] arguments)
    {
        var primary = _events.Send(new EngineEvent(eventName, arguments, reference));
        if (ResolveQuestAlias is not { } resolve
            || reference.Kind is not (PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference)
            || string.IsNullOrEmpty(reference.Discriminator))
            return primary;
        var aliasTargets = MatchingAliasOwners(reference.Discriminator, resolve);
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

    private List<PapyrusOwnerId> MatchingAliasOwners(string refKey, Func<string, int, string?> resolve)
    {
        var matched = new List<PapyrusOwnerId>();
        var seen = new HashSet<PapyrusOwnerId>();
        foreach (var quest in _quests.Started)
        {
            if (_questStages.StateOf(quest) != QuestState.Running) continue;
            foreach (var instance in _quests.InstancesFor(quest))
            {
                if (instance.Detached || instance.Owner is not { Kind: PapyrusOwnerKind.QuestAlias } aliasOwner) continue;
                if (!seen.Add(aliasOwner)) continue;
                if (!int.TryParse(aliasOwner.Discriminator, NumberStyles.Integer, CultureInfo.InvariantCulture, out var aliasId)) continue;
                var resolved = resolve(aliasOwner.BaseFormKey, aliasId);
                if (resolved is not null && FormKeyComparer.Instance.Equals(resolved, refKey))
                    matched.Add(aliasOwner);
            }
        }
        return matched;
    }
}
