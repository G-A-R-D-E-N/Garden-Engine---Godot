using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
namespace OpenCommonwealth;

internal interface IPapyrusCellHostRuntime
{
    GameSession? Session { get; }
    StartupOutcome Initialization { get; }
    string? LoadFailure { get; }
    string? Refusal { get; set; }
    int RefusedActivations { get; set; }
    int RefusedMetadata { get; set; }
    ActivateParentGraph ActivateParents { get; }
    bool IsExited { get; }
    bool IsHostObjectValid { get; }
    bool IsPlayerReference(string refKey);
    bool IsCurrentCellsHost(Node context);
    void ResumeParkedScenes(string cell);
    void SuspendScenesIn(Node root, string cell);
    void QueueStoryLocationChange(string oldLocation, string newLocation, string playerKey);
    int NotifyCell3DLoaded(Node cellRoot);
    void NotifyCell3DUnloaded(Node cellRoot);
}

internal sealed class PapyrusCellHost
{
    private sealed class PendingCellState
    {
        public PendingCellState(string cell, IReadOnlySet<string> aliasLoads)
        {
            Cell = cell;
            AliasLoads = aliasLoads;
        }

        public string Cell { get; }
        public IReadOnlySet<string> AliasLoads { get; }
        public HashSet<PapyrusOwnerId> Admitted { get; } = new();
        public List<(Node Node, PapyrusOwnerId Owner)> Attached { get; } = new();
    }

    private readonly IPapyrusCellHostRuntime _runtime;
    private readonly Dictionary<Node, string> _cells = new();
    private readonly BudgetedCellAttachQueue<Node, Node> _pendingAttach = new();
    private readonly Dictionary<Node, PendingCellState> _pendingState = new();
    private readonly PapyrusCellTriggerHost _triggers;
    private readonly Action<int> _onDifficultyChanged;
    private readonly PlayerLocationEvents _playerLocation = new(PlayerCellLocation.CellKey, PlayerCellLocation.LocationOf);
    private readonly PlayerRemoteEvents _playerEvents = new(
        () => GameDifficulty.ScriptValue,
        () => ActorRegistry.Player?.Node is PlayerController { IsSwimming: true },
        SurvivalRuleGlobals.Apply);

    public PapyrusCellHost(IPapyrusCellHostRuntime runtime)
    {
        _runtime = runtime;
        _onDifficultyChanged = _ => _playerEvents.DifficultyChanged(GameDifficulty.ScriptValue);
        GameDifficulty.Changed += _onDifficultyChanged;
        _triggers = new PapyrusCellTriggerHost(
            () => _runtime.Session,
            _runtime.ActivateParents,
            owner => ActorTypeOf(owner, _runtime),
            () => !_runtime.IsExited && _runtime.IsHostObjectValid,
            _runtime.IsCurrentCellsHost);
    }

    private GameSession? Session => _runtime.Session;

    internal int Count => _cells.Count;

    internal int PendingAttachmentCount => _pendingAttach.PendingItemCount;

    internal void AttachCell(string cell, Node root)
    {
        if (_cells.ContainsKey(root)) return;
        _cells.Add(root, cell);
        _triggers.RegisterActivateParents(root);
        if (Session is null || _runtime.Initialization.State != StartupState.Ready)
        {
            GD.Print($"[Papyrus] cell {cell} waits for the script session ({(_runtime.LoadFailure is null ? "still loading" : "load failed: " + _runtime.LoadFailure)}); no owner is attached yet.");
            return;
        }
        _runtime.ResumeParkedScenes(cell);
        QueueAttachReferences(cell, root);
        PumpPendingCellAttachments(PapyrusFrameBudget.DefaultCellAttachBudget);
    }

    internal void QueueAttachReferences(string cell, Node root)
    {
        if (Session is null) return;
        var aliasLoads = Session.AliasReferencesHandling("OnLoad");
        var candidates = new List<Node>();
        var metaSn = _scriptAttachmentsMetaSn ??= new(ScriptAttachments.MetadataKey);
        var triggerSn = _triggerVolumesGroupSn ??= new("trigger_volumes");
        var formKeySn = _formKeyMetaSn ??= new("fo4_form_key");
        CollectAttachCandidates(root, candidates, aliasLoads, metaSn, triggerSn, formKeySn);
        if (candidates.Count == 0)
        {
            CompleteCellAttachment(cell, root, new HashSet<PapyrusOwnerId>(), new List<(Node Node, PapyrusOwnerId Owner)>());
            return;
        }
        var state = new PendingCellState(cell, aliasLoads);
        _pendingState[root] = state;
        _pendingAttach.Enqueue(root, cell, candidates, () => CompletePendingCell(root));
    }

    internal int PumpPendingCellAttachments(TimeSpan budget)
    {
        _triggers.DrainPendingActivateParents();
        if (Session is null || _runtime.Initialization.State != StartupState.Ready || _pendingAttach.PendingItemCount == 0)
            return 0;
        return _pendingAttach.Pump(budget, ProcessPendingNode);
    }

    private void ProcessPendingNode(Node cellRoot, string cell, Node node)
    {
        if (!_cells.ContainsKey(cellRoot) || !GodotObject.IsInstanceValid(cellRoot)
            || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
            return;
        if (!_pendingState.TryGetValue(cellRoot, out var state)) return;
        AttachSingleNode(cell, node, state.Admitted, state.Attached, state.AliasLoads);
    }

    private void CompletePendingCell(Node cellRoot)
    {
        if (!_pendingState.Remove(cellRoot, out var state)) return;
        if (!_cells.ContainsKey(cellRoot) || !GodotObject.IsInstanceValid(cellRoot) || Session is null) return;
        CompleteCellAttachment(state.Cell, cellRoot, state.Admitted, state.Attached);
    }

    private void CompleteCellAttachment(string cell, Node root, HashSet<PapyrusOwnerId> admitted, List<(Node Node, PapyrusOwnerId Owner)> attached)
    {
        Session!.ReattachCell(cell, admitted);
        Announce(attached);
        _runtime.NotifyCell3DLoaded(root);
        if (Session.SceneWorld is SceneWorld sceneWorld)
            RetryAliasCreatesForRoot(sceneWorld, root, cell);
    }

    private static StringName? _scriptAttachmentsMetaSn;
    private static StringName? _triggerVolumesGroupSn;
    private static StringName? _sourceUnsupportedMetaSn;
    private static StringName? _formKeyMetaSn;

    private static void CollectAttachCandidates(Node node, List<Node> candidates, IReadOnlySet<string> aliasLoads, StringName metaSn, StringName triggerSn, StringName formKeySn)
    {
        if (ReferenceEnableApplier.IsNonFormKeyLeaf(node, formKeySn)) return;
        bool scripted = node.HasMeta(metaSn);
        bool trigger = node is Area3D area && area.IsInGroup(triggerSn);
        bool aliasLoad = !scripted && aliasLoads.Count > 0 && TryOwner(node, out var owner) && aliasLoads.Contains(owner.Discriminator);
        if (scripted || trigger || aliasLoad)
            candidates.Add(node);
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            CollectAttachCandidates(node.GetChild(i), candidates, aliasLoads, metaSn, triggerSn, formKeySn);
    }

    private void AttachSingleNode(string cell, Node node, HashSet<PapyrusOwnerId>? admitted,
        List<(Node Node, PapyrusOwnerId Owner)>? attached, IReadOnlySet<string> aliasLoads)
    {
        CollectAliasFilled(node, attached, aliasLoads);
        if (node.HasMeta(_scriptAttachmentsMetaSn ??= new(ScriptAttachments.MetadataKey))) AttachScriptedNode(cell, node, admitted, attached);
        _triggers.WireIfTriggerVolume(node);
    }

    internal void DetachCell(Node root)
    {
        _pendingAttach.Cancel(root);
        _pendingState.Remove(root);
        if (!_cells.Remove(root, out var cell)) return;
        _triggers.UnregisterActivateParents(root);
        _triggers.UnwireTriggerHandlers(root);
        if (_cells.ContainsValue(cell)) return;
        _runtime.SuspendScenesIn(root, cell);
        if (Session is not null) Unannounce(root);
        _runtime.NotifyCell3DUnloaded(root);
        Session?.DetachCell(cell);
    }

    internal void AttachAll()
    {
        _pendingAttach.Clear();
        _pendingState.Clear();
        foreach (var entry in _cells)
        {
            if (!GodotObject.IsInstanceValid(entry.Key) || !entry.Key.IsInsideTree()) continue;
            var attached = new List<(Node Node, PapyrusOwnerId Owner)>();
            AttachReferences(entry.Value, entry.Key, null, attached);
            Announce(attached);
        }
        if (Session?.SceneWorld is SceneWorld sceneWorld)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in _cells)
            {
                if (!GodotObject.IsInstanceValid(entry.Key) || !entry.Key.IsInsideTree()) continue;
                foreach (var key in RecordCellKeysFor(entry.Key, entry.Value))
                    if (seen.Add(key)) sceneWorld.RetryAliasCreatesForCell(key);
            }
        }
    }

    private static void RetryAliasCreatesForRoot(SceneWorld sceneWorld, Node root, string fallbackCell)
    {
        foreach (var key in RecordCellKeysFor(root, fallbackCell))
            sceneWorld.RetryAliasCreatesForCell(key);
    }

    private static IEnumerable<string> RecordCellKeysFor(Node root, string fallbackCell)
    {
        var emitted = false;
        if (PlayCellSceneSession.CellFormKeyOf(root as Node3D) is { Length: > 0 } rootKey)
        {
            emitted = true;
            yield return rootKey;
        }
        for (int i = 0, count = root.GetChildCount(); i < count; i++)
        {
            if (PlayCellSceneSession.CellFormKeyOf(root.GetChild(i) as Node3D) is { Length: > 0 } childKey)
            {
                emitted = true;
                yield return childKey;
            }
        }
        if (!emitted && !string.IsNullOrWhiteSpace(fallbackCell))
            yield return fallbackCell;
    }

    internal void Retire()
    {
        GameDifficulty.Changed -= _onDifficultyChanged;
        _playerEvents.Retire();
    }

    internal void DetachAll()
    {
        _pendingAttach.Clear();
        _pendingState.Clear();
        var session = Session;
        foreach (var (cellRoot, cell) in _cells.ToArray())
        {
            if (GodotObject.IsInstanceValid(cellRoot))
            {
                DetachCell(cellRoot);
                continue;
            }
            _cells.Remove(cellRoot);
            if (!_cells.ContainsValue(cell)) session?.DetachCell(cell);
        }
        _triggers.UnwireAll();
    }

    internal void FlushPendingActivateParents(string? refKey = null) => _triggers.FlushPendingActivateParents(refKey);

    internal void DrainPendingActivateParents() => _triggers.DrainPendingActivateParents();

    internal EventBatch? Activate(Node3D reference, Node3D activator)
    {
        if (Session is null || !TryOwner(reference, out var owner) || !TryOwner(activator, out var source))
        {
            _runtime.RefusedActivations++;
            _runtime.Refusal = "activation requires a ready Papyrus session and explicit reference/activator identities";
            GD.Print($"[Papyrus] OnActivate {reference.Name} not sent: {_runtime.Refusal}");
            return null;
        }
        _triggers.FlushPendingActivateParents(owner.Discriminator);
        var batch = Session.Activate(owner, source, ActorTypeOf(source, _runtime));
        GD.Print($"[Papyrus] OnActivate {owner.Discriminator} by {source.Discriminator}: {Recipients(batch)}");
        return batch;
    }

    private static string Recipients(EventBatch batch) =>
        batch.Outcomes.Count == 0 ? "no recipients" : string.Join(", ", batch.Outcomes.Select(o => $"{o.Owner.Key}={o.Result}{(o.Reason is null ? "" : $" ({o.Reason})")}"));

    internal void OpenStateChanged(Node3D reference, bool open, Node3D? actor)
    {
        var name = open ? "OnOpen" : "OnClose";
        if (Session is not { } session || !TryOwner(reference, out var owner))
        {
            GD.Print($"[Papyrus] {name} {reference.Name} not sent: no Papyrus session or no reference identity");
            return;
        }
        PapyrusOwnerId? source = actor is not null && TryOwner(actor, out var found) ? found : null;
        var type = source is { } by ? ActorTypeOf(by, _runtime) : null;
        Callable.From(() =>
        {
            if (!ReferenceEquals(Session, session)) return;
            var batch = session.OpenStateChanged(owner, open, source, type);
            GD.Print($"[Papyrus] {name} {owner.Discriminator} by {source?.Discriminator ?? "None"}: {Recipients(batch)}");
        }).CallDeferred();
    }

    internal void GrabStateChanged(Node3D reference, bool grabbed)
    {
        var name = grabbed ? "OnGrab" : "OnRelease";
        if (Session is not { } session || !TryOwner(reference, out var owner))
        {
            GD.Print($"[Papyrus] {name} {reference.Name} not sent: no Papyrus session or no reference identity");
            return;
        }
        Callable.From(() =>
        {
            if (!ReferenceEquals(Session, session)) return;
            var batch = session.GrabStateChanged(owner, grabbed);
            GD.Print($"[Papyrus] {name} {owner.Discriminator}: {Recipients(batch)}");
        }).CallDeferred();
    }

    internal void ContainerChanged(Node3D reference, Node3D? newContainer)
    {
        if (Session is not { } session || !TryOwner(reference, out var owner))
        {
            GD.Print($"[Papyrus] OnContainerChanged {reference.Name} not sent: no Papyrus session or no reference identity");
            return;
        }
        PapyrusOwnerId? to = newContainer is not null && TryOwner(newContainer, out var found) ? found : null;
        var type = to is { } holder ? ActorTypeOf(holder, _runtime) : null;
        Callable.From(() =>
        {
            if (!ReferenceEquals(Session, session)) return;
            var batch = session.ContainerChanged(owner, to, null, type);
            GD.Print($"[Papyrus] OnContainerChanged {owner.Discriminator} to {to?.Discriminator ?? "None"}: delivered={batch.Delivered} refused={batch.Refused} noHandler={batch.NoHandler} unknownOwner={batch.UnknownOwner}");
        }).CallDeferred();
    }

    internal void PlayerLoadedGame() => _playerEvents.GameLoaded();

    internal void TickPlayerLocation()
    {
        if (Session is not { } session || ActorRegistry.Player is not { } playerIdentity || !GodotObject.IsInstanceValid(playerIdentity.Node)) return;
        PapyrusOwnerId owner;
        if (playerIdentity.Owner is { } cachedOwner) owner = cachedOwner;
        else if (!TryOwner(playerIdentity.Node, out owner)) return;
        _playerEvents.Deliver(session, owner);
        if (_playerLocation.Deliver(session, owner) is { } batch)
        {
            GD.Print($"[Papyrus] OnLocationChange delivered={batch.Delivered} refused={batch.Refused} noHandler={batch.NoHandler}");
            _runtime.QueueStoryLocationChange(_playerLocation.PreviousLocation, _playerLocation.CurrentLocation, owner.Key);
        }
    }

    internal void SatDown(Node3D actor, Node3D furniture, ReferenceAnimations animations)
    {
        if (Session is not { } session || !TryOwner(actor, out var sitter) || !TryOwner(furniture, out var seat)) return;
        void Seated() => session.Sit(sitter, seat);
        if (!animations.PlayThen(seat.Discriminator, "sitStartFromStand", "enterStop", Seated)) Seated();
    }

    internal void StoodUp(Node3D actor, Node3D furniture, ReferenceAnimations animations)
    {
        if (Session is not { } session) return;
        if (!TryOwner(actor, out var sitter) || !TryOwner(furniture, out var seat))
        {
            GD.Print($"[Papyrus] OnGetUp {actor.Name} from {furniture.Name}: not sent, no script owner for the {(TryOwner(actor, out _) ? "furniture" : "actor")}");
            return;
        }
        animations.Play(seat.Discriminator, "standStart");
        var batch = session.LeftFurniture(sitter, seat, ActorTypeOf(sitter, _runtime));
        GD.Print($"[Papyrus] OnGetUp {sitter.Key} from {seat.Key}: delivered={batch.Delivered} refused={batch.Refused} no-handler={batch.NoHandler}");
    }

    private static string? ActorTypeOf(PapyrusOwnerId owner, IPapyrusCellHostRuntime runtime) =>
        runtime.IsPlayerReference(owner.Discriminator) ? "Actor" : null;

    internal void TickAttachRetries(double delta)
    {
        if (Session is null) return;
        var abandoned = Session.AttachRetries.Abandoned;
        Session.AttachRetries.Tick(delta);
        if (Session.AttachRetries.Abandoned != abandoned)
            GD.PrintErr($"[Papyrus] attach retry abandoned {Session.AttachRetries.Abandoned - abandoned} reference(s), last: {Session.AttachRetries.LastAbandonReason}");
    }

    internal static void AttachExistingStreams(Node node)
    {
        if (node is IStreamedWorldspace streamer) streamer.ReattachPapyrusCells();
        for (int i = 0, count = node.GetChildCount(); i < count; i++) AttachExistingStreams(node.GetChild(i));
    }

    internal static bool TryOwner(Node node, out PapyrusOwnerId owner) => PapyrusReferenceLookup.TryOwner(node, out owner);

    private void AttachReferences(string cell, Node node, HashSet<PapyrusOwnerId>? admitted = null,
        List<(Node Node, PapyrusOwnerId Owner)>? attached = null, bool children = true, IReadOnlySet<string>? aliasLoads = null)
    {
        if (ReferenceEnableApplier.IsNonFormKeyLeaf(node, _formKeyMetaSn ??= new("fo4_form_key"))) return;
        aliasLoads ??= Session!.AliasReferencesHandling("OnLoad");
        CollectAliasFilled(node, attached, aliasLoads);
        if (node.HasMeta(_scriptAttachmentsMetaSn ??= new(ScriptAttachments.MetadataKey))) AttachScriptedNode(cell, node, admitted, attached);
        _triggers.WireIfTriggerVolume(node);
        if (children) AttachChildren(cell, node, admitted, attached, aliasLoads);
    }

    private void AttachChildren(string cell, Node node, HashSet<PapyrusOwnerId>? admitted,
        List<(Node Node, PapyrusOwnerId Owner)>? attached, IReadOnlySet<string> aliasLoads)
    {
        for (int i = 0, count = node.GetChildCount(); i < count; i++) AttachReferences(cell, node.GetChild(i), admitted, attached, aliasLoads: aliasLoads);
    }

    private static void CollectAliasFilled(Node node, List<(Node Node, PapyrusOwnerId Owner)>? attached, IReadOnlySet<string> aliasLoads)
    {
        if (aliasLoads.Count == 0 || node.HasMeta(_scriptAttachmentsMetaSn ??= new(ScriptAttachments.MetadataKey))) return;
        if (TryOwner(node, out var filled) && aliasLoads.Contains(filled.Discriminator)) attached?.Add((node, filled));
    }

    private void AttachScriptedNode(string cell, Node node, HashSet<PapyrusOwnerId>? admitted,
        List<(Node Node, PapyrusOwnerId Owner)>? attached)
    {
        if (!HasValidSourceStatus(node)) return;
        if (TryOwner(node, out var owner)) AttachOwnedNode(cell, node, owner, admitted, attached);
        else EnqueueAttachRetry(cell, node);
    }

    private bool HasValidSourceStatus(Node node)
    {
        var unsupportedMeta = _sourceUnsupportedMetaSn ??= new("fo4_script_source_unsupported");
        if (!node.HasMeta(unsupportedMeta)) return true;
        using var meta = node.GetMeta(unsupportedMeta);
        if (meta.VariantType == Variant.Type.Bool) return true;
        _runtime.RefusedMetadata++;
        _runtime.Refusal = "script source status must be boolean metadata";
        return false;
    }

    private void AttachOwnedNode(string cell, Node node, PapyrusOwnerId owner, HashSet<PapyrusOwnerId>? admitted,
        List<(Node Node, PapyrusOwnerId Owner)>? attached)
    {
        using var meta = node.GetMeta(_scriptAttachmentsMetaSn ??= new(ScriptAttachments.MetadataKey));
        var metadata = meta.AsString();
        var result = Session!.AttachReference(cell, owner, metadata, SourceUnsupported(node));
        TraceAttach(node, owner, metadata, result);
        RecordAttachRefusal(result);
        if (!result.Ready) return;
        admitted?.Add(owner);
        attached?.Add((node, owner));
    }

    private static bool SourceUnsupported(Node node)
    {
        var unsupportedMeta = _sourceUnsupportedMetaSn ??= new("fo4_script_source_unsupported");
        if (!node.HasMeta(unsupportedMeta)) return false;
        using var meta = node.GetMeta(unsupportedMeta);
        return meta.AsBool();
    }

    private void RecordAttachRefusal(ReferenceAttachResult result)
    {
        if (result.Refusal is not null)
        {
            _runtime.Refusal = result.Refusal;
            return;
        }
        foreach (var initialization in result.Initialization)
            if (!initialization.Completed && initialization.Reason != VmStopReason.Waiting)
                _runtime.Refusal = initialization.Message ?? initialization.Reason.ToString();
    }

    private void EnqueueAttachRetry(string cell, Node node)
    {
        _runtime.RefusedMetadata++;
        _runtime.Refusal = "script metadata has no explicit placed-reference and base-form identities";
        var waiting = node;
        Session!.AttachRetries.Enqueue(waiting.GetInstanceId().ToString(), () => RetryAttach(cell, waiting));
    }

    private string? RetryAttach(string cell, Node node)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) return null;
        if (!TryOwner(node, out _)) return "no explicit placed-reference and base-form identities yet";
        var attached = new List<(Node Node, PapyrusOwnerId Owner)>();
        AttachReferences(cell, node, new HashSet<PapyrusOwnerId>(), attached, false);
        Announce(attached);
        return null;
    }

    private static void TraceAttach(Node node, PapyrusOwnerId owner, string metadata, ReferenceAttachResult result)
    {
        string scripts;
        try { scripts = string.Join(",", ScriptAttachments.Parse(metadata).Select(attachment => attachment.Name)); }
        catch (Exception error) { scripts = $"unparsed({error.Message})"; }
        string outcome = result.Refusal is not null ? $"refused reason=\"{result.Refusal}\" {result.Detail}"
            : !result.Ready
                ? "init-failed " + string.Join("; ", result.Initialization.Select((init, i) => $"{result.Instances[i].ScriptName}:{init.Reason}{(init.Message is null ? "" : " " + init.Message)} failure=\"{result.Instances[i].Failure ?? "none"}\" key={init.Key ?? "none"}").Where((_, i) => !result.Initialization[i].Completed && result.Initialization[i].Reason != VmStopReason.Waiting))
                : $"attached instances={result.Instances.Count}";
        var issues = result.Issues.Count == 0 ? "" : " issues=[" + string.Join("; ", result.Issues) + "]";
        GD.Print($"[Papyrus] attach owner={owner.Key} node={node.Name} scripts=[{scripts}] {outcome}{issues}");
    }

    private void Announce(List<(Node Node, PapyrusOwnerId Owner)> attached)
    {
        if (attached.Count == 0) return;
        foreach (var (node, owner) in attached)
            if (node is Area3D area && area.IsInGroup("trigger_volumes"))
                _triggers.WireTriggerHandler(area, owner);
        foreach (var outcome in Session!.Lifecycle.TransitionLoad(attached.Select(entry => entry.Owner)))
            GD.Print($"[Papyrus] {outcome.EventName} {outcome.Owner.Key} delivered={outcome.Delivered} {outcome.Reason}");
    }

    private void Unannounce(Node node)
    {
        var owners = new List<PapyrusOwnerId>();
        CollectAnnouncedOwners(node, owners, Session!.AliasReferencesHandling("OnUnload"));
        if (owners.Count == 0) return;
        foreach (var outcome in Session!.Lifecycle.TransitionUnload(owners))
            GD.Print($"[Papyrus] {outcome.EventName} {outcome.Owner.Key} delivered={outcome.Delivered} {outcome.Reason}");
    }

    private void CollectAnnouncedOwners(Node node, List<PapyrusOwnerId> owners, IReadOnlySet<string> aliasUnloads)
    {
        if (ReferenceEnableApplier.IsNonFormKeyLeaf(node, _formKeyMetaSn ??= new("fo4_form_key"))) return;
        if (TryOwner(node, out var owner) && (Session!.Events.IsRegistered(owner) || aliasUnloads.Contains(owner.Discriminator)))
            owners.Add(owner);
        for (int i = 0, count = node.GetChildCount(); i < count; i++) CollectAnnouncedOwners(node.GetChild(i), owners, aliasUnloads);
    }
}
