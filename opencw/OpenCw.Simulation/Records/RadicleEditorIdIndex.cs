using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Ui.Records;

public static class RadicleEditorIdIndex
{
    private const int MaxBulkWinners = 12000;

    private sealed class KeyComparer : IEqualityComparer<(string EditorId, string Signature)>
    {
        internal static readonly KeyComparer Instance = new();
        public bool Equals((string EditorId, string Signature) x, (string EditorId, string Signature) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.EditorId, y.EditorId)
            && StringComparer.OrdinalIgnoreCase.Equals(x.Signature, y.Signature);
        public int GetHashCode((string EditorId, string Signature) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.EditorId),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Signature));
    }

    private static readonly ConditionalWeakTable<RadicleEnvironment, ConcurrentDictionary<string, Dictionary<string, Record>?>> BySignature = new();
    private static readonly ConditionalWeakTable<RadicleEnvironment, ConcurrentDictionary<(string EditorId, string Signature), Record?>> DirectCache = new();
    private static readonly ConditionalWeakTable<RadicleEnvironment, ConcurrentDictionary<(string EditorId, string Field), string?>> GameSettings = new();

    public static string? GameSetting(RadicleEnvironment env, string editorId, string field) =>
        GameSettings.GetValue(env, static _ => new()).GetOrAdd((editorId, field), static (key, e) =>
            Find(e, key.EditorId, "GMST") is { } record ? e.GetField(record, key.Field) : null, env);

    public static void Warm(RadicleEnvironment env, string signature)
    {
        ArgumentNullException.ThrowIfNull(env);
        if (string.IsNullOrEmpty(signature)) return;
        var perEnv = BySignature.GetValue(env, static _ => new ConcurrentDictionary<string, Dictionary<string, Record>?>(StringComparer.OrdinalIgnoreCase));
        _ = perEnv.GetOrAdd(signature, static (s, e) => Build(e, s), env);
    }

    public static Record? Find(RadicleEnvironment env, string editorId, string? signature = null)
    {
        ArgumentNullException.ThrowIfNull(env);
        if (string.IsNullOrEmpty(editorId)) return null;
        if (signature is { Length: > 0 } sig)
        {
            var perEnv = BySignature.GetValue(env, static _ => new ConcurrentDictionary<string, Dictionary<string, Record>?>(StringComparer.OrdinalIgnoreCase));
            var byEdid = perEnv.GetOrAdd(sig, static (s, e) => Build(e, s), env);
            if (byEdid is not null)
                return byEdid.TryGetValue(editorId, out var hit) ? hit : null;
            var fallback = DirectCache.GetValue(env, static _ => new ConcurrentDictionary<(string EditorId, string Signature), Record?>(KeyComparer.Instance));
            return fallback.GetOrAdd((editorId, sig), static (key, e) => e.FindEditorId(key.EditorId, key.Signature), env);
        }
        var unscoped = DirectCache.GetValue(env, static _ => new ConcurrentDictionary<(string EditorId, string Signature), Record?>(KeyComparer.Instance));
        return unscoped.GetOrAdd((editorId, ""), static (key, e) => e.FindEditorId(key.EditorId, null), env);
    }

    private static Dictionary<string, Record>? Build(RadicleEnvironment env, string signature)
    {
        var winners = env.WinnersOf(signature);
        if (winners.Count > MaxBulkWinners)
            return null;
        var map = new Dictionary<string, Record>(winners.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < winners.Count; i++)
        {
            var rec = winners[i];
            if (env.Info(rec).EditorId is { Length: > 0 } edid)
                map.TryAdd(edid, rec);
        }
        return map;
    }
}
