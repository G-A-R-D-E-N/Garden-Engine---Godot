using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal sealed class PlayerIdentityService
{
    private readonly Node3D _player;
    public PlayerIdentityService(Node3D player) => _player = player;

    private int _identitySession = -1;
    private int _identityAttempt = -1;

    public void TickIdentity()
    {
        var session = GameLoader.SessionId;
        if (!PlayerIdentity.NeedsResolve(GameLoader.HasLoadOrder, _identityAttempt, session)) return;
        _identityAttempt = session;
        EnsureIdentityMetas();
    }

    // Constraint: main thread; Papyrus TryOwner needs both metas on the activator, so set them before PapyrusRuntime.Activate.
    public void EnsureIdentityMetas()
    {
        if (!GodotObject.IsInstanceValid(_player) || !PlayRecordAccess.HasRecords) return;
        var resolved = PlayRecordAccess.TryReadRecords(
            records => PlayerIdentity.Resolve((_, _) => PlayerOwnership.PlayerBaseKey(records)?.ToString()),
            out var found, ex => GD.PushWarning($"PlayerIdentityService.EnsureIdentityMetas record read failed: {ex.Message}"))
            ? found
            : null;
        var session = PlayRecordAccess.RecordSessionId;
        if (resolved is not { } ready)
        {
            if (_identitySession == session) return;
            _identitySession = session;
            _player.RemoveMeta("fo4_form_key");
            _player.RemoveMeta("fo4_base_form_key");
            return;
        }
        var stale = PlayerIdentity.MetasStale(_identitySession, session, MetaText("fo4_form_key"), MetaText("fo4_base_form_key"), ready.Ref, ready.Base);
        _identitySession = session;
        if (!stale) return;
        _player.SetMeta("fo4_form_key", ready.Ref);
        _player.SetMeta("fo4_base_form_key", ready.Base);
        if (ActorRegistry.Player?.Node == _player) ActorRegistry.Register(_player, ActorKind.Player);
    }

    private string? MetaText(string key)
    {
        if (!_player.HasMeta(key)) return null;
        using var meta = _player.GetMeta(key);
        return meta.AsString();
    }

    private static readonly string[] LinkedGroups = ["activators", "doors", "teleport_doors", "containers", "furniture", "terminals", "actors"];

    public ActivatorOpener LinkedRefOpener() => LinkedRefActivation.Opener(
        target => target.Handle is not Node node || !GodotObject.IsInstanceValid(node) || node.HasMeta(ScriptAttachments.MetadataKey) || node.HasMeta("fo4_script_source_unsupported"),
        target => DefaultLinks(target.RefKey),
        (_, link) => GodotObject.IsInstanceValid(_player) && FindLinked(link) is { } linked
            && ScriptRuntimeAccess.Of(_player)?.Activate(linked, _player) is { Delivered: > 0 });

    private static IReadOnlyList<string> DefaultLinks(string refKey) =>
        PlayRecordAccess.TryReadRecords(records => RecordRows.DefaultLinkedRefs(new RadicleRecordReader(records), refKey), out var links, ex => GD.PushWarning($"PlayerIdentityService.DefaultLinks record read failed: {ex.Message}"))
            ? links
            : [];

    public Node3D? FindLinked(string key)
    {
        if (!GodotObject.IsInstanceValid(_player) || !_player.IsInsideTree() || _player.GetTree() is not { } tree)
            return null;
        foreach (var group in LinkedGroups)
            foreach (var node in tree.GetNodesInGroup(group))
                if (node is Node3D found && GodotObject.IsInstanceValid(found) && found.HasMeta("fo4_form_key"))
                {
                    using var meta = found.GetMeta("fo4_form_key");
                    if (string.Equals(meta.AsString(), key, StringComparison.OrdinalIgnoreCase)) return found;
                }
        return null;
    }
}
