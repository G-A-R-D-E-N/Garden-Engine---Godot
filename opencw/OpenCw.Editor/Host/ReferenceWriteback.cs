using System;
using System.Collections.Generic;
using System.IO;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Placement;
using PluginFile = Radicle.Interop.PluginFile;
using PlacedReference = Radicle.Interop.PlacedReference;
using RadicleKey = Radicle.Interop.FormKey;
using RadicleLink = Radicle.Interop.LinkedReference;
using RadicleVector = Radicle.Interop.Vector3;

namespace OpenCommonwealth.Editor;

public sealed record WritebackResult(bool Ok, string Message);

public static class ReferenceWriteback
{
    public const string OutputPluginName = "OpenCommonwealth.esp";

    private static readonly string[] PrimitiveTypeNames = { "None", "Box", "Sphere", "Plane", "Line", "Ellipsoid" };

    private static RadicleVector V(Vec3 v) => new(v.X, v.Y, v.Z);

    private static bool TryParseKey(string? text, out RadicleKey? key)
    {
        key = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!EditorRecordSession.TryParseKey(text.Trim(), out var parsed)) return false;
        key = parsed;
        return true;
    }

    public static WritebackResult Commit(ReferenceEdit edit)
    {
        var changed = edit.ChangedFields();
        if (changed.Count == 0) return new WritebackResult(true, "No changes to save.");

        if (!EditorRecordSession.HasLoadOrder)
            return new WritebackResult(false, "Load an environment in the Cell Viewer first.");
        if (string.IsNullOrWhiteSpace(EditorRecordSession.DataFolder))
            return new WritebackResult(false, "No data folder known - load an environment first.");
        if (!EditorRecordSession.TryParseKey(edit.Original.FormKey, out var refKey))
            return new WritebackResult(false, $"'{edit.Original.FormKey}' is not a FormKey.");

        try { return Save(edit, refKey, changed); }
        catch (Exception ex) { return new WritebackResult(false, $"Could not write {OutputPluginName}: {ex.Message}"); }
    }

    private static WritebackResult Save(ReferenceEdit edit, RadicleKey refKey, IReadOnlyCollection<string> changed)
    {
        var records = EditorRecordSession.CurrentHandle.Records;
        var env = records.Environment;
        if (env.Winner(refKey) is not { } record || !RecordVocabulary.IsPlaced(env.Info(record).Signature))
            return new WritebackResult(false, $"Could not resolve {edit.Original.FormKey} as a placed reference.");

        var espPath = Path.Combine(EditorRecordSession.DataFolder!, OutputPluginName);
        using var plugin = File.Exists(espPath) ? PluginFile.Read(espPath) : PluginFile.Create(OutputPluginName);
        plugin.CopyPlacedOverride(env, record);
        var original = env.PlacedReference(record);

        var error = ApplyCommon(plugin, refKey, edit);
        if (error == null && original.Signature == "REFR") error = ApplyPlacedObject(plugin, records, refKey, original, edit);
        if (error != null) return new WritebackResult(false, error);

        plugin.SortMasters(env);
        plugin.Write(espPath);
        return new WritebackResult(true, $"Saved to {OutputPluginName}: {string.Join(", ", changed)}.");
    }

    private static string? ApplyCommon(PluginFile plugin, RadicleKey reference, ReferenceEdit edit)
    {
        var ok = plugin.SetEditorId(reference, string.IsNullOrWhiteSpace(edit.EditorId) ? null : edit.EditorId)
                 && plugin.SetRecordFlags(reference, edit.Flags)
                 && plugin.SetTransform(reference, V(edit.Position), V(edit.RotationRadians))
                 && plugin.SetScale(reference, edit.Scale);
        return ok ? null : $"Could not edit {reference} in {OutputPluginName}.";
    }

    private static string? ApplyPlacedObject(PluginFile plugin, RecordSource records, RadicleKey reference,
                                             PlacedReference original, ReferenceEdit edit)
    {
        var env = records.Environment;
        string Failed(string field) => $"Could not edit {field} of {reference} in {OutputPluginName}.";

        if (!plugin.SetComments(reference, string.IsNullOrWhiteSpace(edit.Comments) ? null : edit.Comments))
            return Failed("comments");

        if (!TryParseKey(edit.LocationReference, out var location)) return $"Location '{edit.LocationReference}' is not a FormKey.";
        if (!plugin.SetLocationReference(env, reference, location)) return Failed("location reference");

        if (!TryParseKey(edit.Owner, out var owner)) return $"Owner '{edit.Owner}' is not a FormKey.";
        if (!plugin.SetOwnership(env, reference, owner, owner != null && edit.NoCrime, owner != null ? edit.FactionRank : null))
            return Failed("ownership");

        if (!TryParseKey(edit.EnableParentReference, out var parent))
            return $"Enable parent '{edit.EnableParentReference}' is not a FormKey.";
        var parentFlags = original.EnableParent != null ? (byte)((original.EnableParentFlags ?? 0) & ~RecordFlagBits.EnableParentOpposite) : (byte)0;
        if (!plugin.SetEnableParent(env, reference, parent, parent == null ? (byte)0 : (byte)(parentFlags | (edit.EnableParentOpposite ? RecordFlagBits.EnableParentOpposite : 0))))
            return Failed("enable parent");

        if (ApplyTeleportAndPrimitive(plugin, records, reference, original, edit) is { } shapeError)
            return shapeError;

        if (ApplyLinkedReferences(plugin, records, reference, edit) is { } linkError)
            return linkError;

        for (var i = 0; i < original.ActivateParents.Count && i < edit.ActivateParents.Count; i++)
            if (!plugin.SetActivateParentDelay(reference, i, edit.ActivateParents[i].Delay)) return Failed($"activate parent {i}");

        return null;
    }

    private static string? ApplyTeleportAndPrimitive(PluginFile plugin, RecordSource records, RadicleKey reference,
                                                     PlacedReference original, ReferenceEdit edit)
    {
        var env = records.Environment;
        if (original.Teleport is { } teleport)
        {
            if (!TryParseKey(edit.TeleportDoor, out var door)) return $"Teleport door '{edit.TeleportDoor}' is not a FormKey.";
            if ((door ?? teleport.Door) is { } doorKey &&
                !plugin.SetTeleport(env, reference, doorKey, V(edit.TeleportPosition), V(edit.TeleportRotationRadians)))
                return $"Could not edit teleport of {reference} in {OutputPluginName}.";
        }

        if (original.Primitive is { } primitive)
        {
            var type = Array.IndexOf(PrimitiveTypeNames, edit.PrimitiveType) is var index and >= 0 ? (uint)index
                : uint.TryParse(edit.PrimitiveType, out var numeric) ? numeric
                : primitive.Type;
            var b = edit.PrimitiveBounds;
            if (!plugin.SetPrimitive(reference, new RadicleVector(b.X / 2, b.Y / 2, b.Z / 2), type))
                return $"Could not edit primitive of {reference} in {OutputPluginName}.";
        }

        return null;
    }

    private static string? ApplyLinkedReferences(PluginFile plugin, RecordSource records, RadicleKey reference, ReferenceEdit edit)
    {
        var env = records.Environment;
        if (LinksEqual(edit.LinkedReferences, edit.Original.LinkedReferences)) return null;
        var links = new List<RadicleLink>(edit.LinkedReferences.Count);
        for (var i = 0; i < edit.LinkedReferences.Count; i++)
        {
            var link = edit.LinkedReferences[i];
            if (!TryParseKey(link.Reference, out var target) || !TryParseKey(link.Keyword, out var keyword))
                return "A linked reference is not a FormKey.";
            links.Add(new RadicleLink(keyword, target));
        }
        return plugin.SetLinkedReferences(env, reference, links)
            ? null
            : $"Could not edit linked references of {reference} in {OutputPluginName}.";
    }

    private static bool LinksEqual(List<LinkedReference> a, IReadOnlyList<LinkedReference> b)
    {
        if (a.Count != b.Count) return false;
        var comparer = EqualityComparer<LinkedReference>.Default;
        for (var i = 0; i < a.Count; i++)
            if (!comparer.Equals(a[i], b[i])) return false;
        return true;
    }
}
