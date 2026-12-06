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
        if (!PlayHost.HasRecords || _identitySession == PlayHost.RecordSessionId) return;
        _identitySession = PlayHost.RecordSessionId;
        var keys = PlayHost.TryReadRecords(
            records => PlayerIdentity.Resolve((_, _) => PlayerOwnership.PlayerBaseKey(records.Environment)?.ToString()),
            out var resolvedKeys, ex => GD.PushWarning($"PlayerIdentityService.EnsureIdentityMetas record read failed: {ex.Message}"))
            ? resolvedKeys
            : null;
        if (keys is not { } resolved)
        {
            _player.RemoveMeta("fo4_form_key");
            _player.RemoveMeta("fo4_base_form_key");
            return;
        }
        _player.SetMeta("fo4_form_key", resolved.Ref);
        _player.SetMeta("fo4_base_form_key", resolved.Base);
    }

    private static readonly string[] LinkedGroups = ["activators", "doors", "teleport_doors", "containers", "furniture", "terminals", "actors"];

    public ActivatorOpener LinkedRefOpener() => LinkedRefActivation.Opener(
        target => target.Handle is not Node node || node.HasMeta(ScriptAttachments.MetadataKey) || node.HasMeta("fo4_script_source_unsupported"),
        target => DefaultLinks(target.RefKey),
        (_, link) => FindLinked(link) is { } linked
            && PlayHost.RuntimeOf(_player)?.Activate(linked, _player) is { Delivered: > 0 });

    private static IReadOnlyList<string> DefaultLinks(string refKey) =>
        PlayHost.TryReadRecords(records => RecordRows.DefaultLinkedRefs(new RadicleRecordReader(records), refKey), out var links, ex => GD.PushWarning($"PlayerIdentityService.DefaultLinks record read failed: {ex.Message}"))
            ? links
            : [];

    public Node3D? FindLinked(string key)
    {
        foreach (var group in LinkedGroups)
            foreach (var node in _player.GetTree().GetNodesInGroup(group))
                if (node is Node3D found && found.HasMeta("fo4_form_key")
                    && string.Equals(found.GetMeta("fo4_form_key").AsString(), key, StringComparison.OrdinalIgnoreCase)) return found;
        return null;
    }
}
