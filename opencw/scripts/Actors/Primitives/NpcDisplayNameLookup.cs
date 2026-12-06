using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;

namespace OpenCommonwealth;

public static class NpcDisplayNameLookup
{
    private static readonly Dictionary<string, string?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static int _session = -1;

    public static string? Of(Node3D reference)
    {
        if (!GameLoader.HasLoadOrder) return null;
        string? text = reference.HasMeta(NpcPuppetMeta.ResolvedMeta) ? reference.GetMeta(NpcPuppetMeta.ResolvedMeta).AsString() : null;
        if (string.IsNullOrWhiteSpace(text) && reference.HasMeta(NpcPuppetMeta.BaseKeyMeta))
            text = reference.GetMeta(NpcPuppetMeta.BaseKeyMeta).AsString();
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (_session != GameLoader.SessionId)
        {
            Cache.Clear();
            _session = GameLoader.SessionId;
        }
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
            }
        }
        if (resolved != null) Cache[text] = resolved;
        return resolved;
    }
}
