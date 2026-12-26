using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Workshop;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

internal static class RadicleLinkedRefs
{
    public static string? Read(string refKey, string? keywordKey)
    {
        using var hold = LoadSession.Hold();
        try
        {
            if (!GameLoader.HasLoadOrder) return null;
            RadicleKey? wanted = null;
            if (keywordKey is not null)
            {
                if (!GameLoader.TryParseKey(keywordKey, out RadicleKey parsed)) return null;
                wanted = parsed;
            }
            if (refKey.StartsWith(BuiltObjectLedger.TokenPrefix, StringComparison.Ordinal)) return BuiltObjectScripts.LinkedRef(refKey, wanted);
            if (!GameLoader.TryParseKey(refKey, out RadicleKey placedKey)) return null;
            var records = LoadSession.Records;
            if (records.Winner(placedKey) is not { } record) return null;
            if (records.Info(record).Signature is not ("REFR" or "ACHR")) return null;
            foreach (var link in records.Environment.PlacedReference(record).LinkedReferences)
                if (object.Equals(link.Keyword, wanted)) return link.Reference?.ToString();
            return null;
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException) { return null; }
    }

    public static List<(string RefKey, byte? Flags, IReadOnlyList<(string ParentRefKey, float Delay)> Parents)> ReadActivateParentsBatch(
        IEnumerable<string> refKeys)
    {
        var results = new List<(string RefKey, byte? Flags, IReadOnlyList<(string ParentRefKey, float Delay)> Parents)>();
        using var hold = LoadSession.Hold();
        try
        {
            if (!GameLoader.HasLoadOrder) return results;
            var records = LoadSession.Records;
            foreach (var refKey in refKeys)
            {
                if (string.IsNullOrWhiteSpace(refKey) || !GameLoader.TryParseKey(refKey, out RadicleKey placedKey)) continue;
                if (records.Winner(placedKey) is not { } record) continue;
                if (records.Info(record).Signature is not ("REFR" or "ACHR")) continue;
                var placed = records.Environment.PlacedReference(record);
                if (placed.ActivateParentFlags is null && placed.ActivateParents.Count == 0) continue;
                var parents = new List<(string ParentRefKey, float Delay)>(placed.ActivateParents.Count);
                foreach (var parent in placed.ActivateParents)
                {
                    if (parent.Reference is { } parentKey)
                        parents.Add((parentKey.ToString(), parent.Delay));
                }
                results.Add((refKey, placed.ActivateParentFlags, parents));
            }
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException)
        {
            GD.PushWarning($"RadicleLinkedRefs.ReadActivateParentsBatch failed: {ex.Message}");
        }
        return results;
    }
}
