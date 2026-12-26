using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;

namespace OpenCommonwealth;

public static class NpcDisplayNameLookup
{
    private static readonly Dictionary<string, string?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> WarnedFailures = new(StringComparer.OrdinalIgnoreCase);
    private static int _session = -1;

    public static string? Of(Node3D reference)
    {
        if (!GodotObject.IsInstanceValid(reference)) return null;
        if (reference.HasMeta(NpcPuppetMeta.DisplayNameMeta))
        {
            using var displayMeta = reference.GetMeta(NpcPuppetMeta.DisplayNameMeta);
            var overrideName = displayMeta.AsString()?.Trim();
            if (!string.IsNullOrEmpty(overrideName)) return overrideName;
        }
        if (!GameLoader.HasLoadOrder) return null;
        if (_session != GameLoader.SessionId)
        {
            Cache.Clear();
            WarnedFailures.Clear();
            _session = GameLoader.SessionId;
        }
        if (ResolveAliasName(reference) is { Length: > 0 } aliasName) return aliasName;
        string? text = null;
        if (reference.HasMeta(NpcPuppetMeta.ResolvedMeta))
        {
            using var resolvedMeta = reference.GetMeta(NpcPuppetMeta.ResolvedMeta);
            text = resolvedMeta.AsString();
        }
        if (string.IsNullOrWhiteSpace(text) && reference.HasMeta(NpcPuppetMeta.BaseKeyMeta))
        {
            using var baseMeta = reference.GetMeta(NpcPuppetMeta.BaseKeyMeta);
            text = baseMeta.AsString();
        }
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (Cache.TryGetValue(text, out var cached)) return cached;
        string? resolved = null;
        using (LoadSession.Hold())
        {
            try
            {
                if (!GameLoader.HasLoadOrder) return null;
                if (GameLoader.TryParseKey(text, out var key))
                    resolved = NpcHeadParts.ResolveDisplayName(LoadSession.Records.Environment, LoadSession.Records.Strings, key);
            }
            catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException)
            {
                if (WarnedFailures.Add(text))
                    GD.PushWarning($"[NpcDisplayNameLookup] {text}: display name lookup failed: {ex.Message}");
            }
        }
        if (resolved != null) Cache[text] = resolved;
        return resolved;
    }

    private static string? ResolveAliasName(Node3D reference)
    {
        if (!reference.HasMeta(NpcPuppetMeta.RefKeyMeta)) return null;
        using var refMeta = reference.GetMeta(NpcPuppetMeta.RefKeyMeta);
        var refKey = refMeta.AsString();
        if (string.IsNullOrWhiteSpace(refKey)) return null;
        if (ScriptRuntimeAccess.Of(reference) is not { QuestAliases: { } aliases, Session: { } session }) return null;
        using (LoadSession.Hold())
        {
            try
            {
                if (!GameLoader.HasLoadOrder) return null;
                return SceneActorLookup.ResolveAliasDisplayName(aliases, session, LoadSession.Records, LoadSession.Records.Strings, refKey);
            }
            catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException)
            {
                if (WarnedFailures.Add(refKey))
                    GD.PushWarning($"[NpcDisplayNameLookup] {refKey}: alias display name lookup failed: {ex.Message}");
                return null;
            }
        }
    }
}
