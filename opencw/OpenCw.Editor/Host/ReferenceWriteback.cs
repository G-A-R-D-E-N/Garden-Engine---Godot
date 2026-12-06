using System;
using System.IO;
using System.Linq;
using OpenCommonwealth.Services.Placement;
using PluginFile = Radicle.Interop.PluginFile;
using PlacedReference = Radicle.Interop.PlacedReference;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using RadicleKey = Radicle.Interop.FormKey;
using RadicleLink = Radicle.Interop.LinkedReference;
using RadicleVector = Radicle.Interop.Vector3;

namespace OpenCommonwealth.Services;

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
        if (!GameLoader.TryParseKey(text.Trim(), out var parsed)) return false;
        key = parsed;
        return true;
    }

    public static WritebackResult Commit(ReferenceEdit edit)
    {
        var changed = edit.ChangedFields();
        if (changed.Count == 0) return new WritebackResult(true, "No changes to save.");

        if (GameLoader.PluginPaths.Count == 0)
            return new WritebackResult(false, "Load an environment in the Cell Viewer first.");
        if (string.IsNullOrWhiteSpace(GameLoader.DataFolder))
            return new WritebackResult(false, "No data folder known - load an environment first.");
        if (!GameLoader.TryParseKey(edit.Original.FormKey, out var refKey))
            return new WritebackResult(false, $"'{edit.Original.FormKey}' is not a FormKey.");

        try { return Save(edit, refKey, changed); }
        catch (Exception ex) { return new WritebackResult(false, $"Could not write {OutputPluginName}: {ex.Message}"); }
    }

    private static WritebackResult Save(ReferenceEdit edit, RadicleKey refKey, IReadOnlyCollection<string> changed)
    {
        var env = GameLoader.Records.Environment;
        if (env.Winner(refKey) is not { } record || !RecordVocabulary.IsPlaced(env.Info(record).Signature))
            return new WritebackResult(false, $"Could not resolve {edit.Original.FormKey} as a placed reference.");

        var espPath = Path.Combine(GameLoader.DataFolder!, OutputPluginName);
        using var plugin = File.Exists(espPath) ? PluginFile.Read(espPath) : PluginFile.Create(OutputPluginName);
        plugin.CopyPlacedOverride(env, record);
        var original = env.PlacedReference(record);

        var error = ApplyCommon(plugin, refKey, edit);
        if (error == null && original.Signature == "REFR") error = ApplyPlacedObject(plugin, env, refKey, original, edit);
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

    private static string? ApplyPlacedObject(PluginFile plugin, RadicleEnvironment env, RadicleKey reference,
                                             PlacedReference original, ReferenceEdit edit)
    {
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

        if (original.Teleport is { } teleport)
        {
            if (!TryParseKey(edit.TeleportDoor, out var door)) return $"Teleport door '{edit.TeleportDoor}' is not a FormKey.";
            if ((door ?? teleport.Door) is { } doorKey &&
                !plugin.SetTeleport(env, reference, doorKey, V(edit.TeleportPosition), V(edit.TeleportRotationRadians)))
                return Failed("teleport");
        }

        if (original.Primitive is { } primitive)
        {
            var type = Array.IndexOf(PrimitiveTypeNames, edit.PrimitiveType) is var index and >= 0 ? (uint)index
                : uint.TryParse(edit.PrimitiveType, out var numeric) ? numeric
                : primitive.Type;
            var b = edit.PrimitiveBounds;
            if (!plugin.SetPrimitive(reference, new RadicleVector(b.X / 2, b.Y / 2, b.Z / 2), type)) return Failed("primitive");
        }

        if (!edit.LinkedReferences.SequenceEqual(edit.Original.LinkedReferences))
        {
            var links = new System.Collections.Generic.List<RadicleLink>();
            foreach (var link in edit.LinkedReferences)
            {
                if (!TryParseKey(link.Reference, out var target) || !TryParseKey(link.Keyword, out var keyword))
                    return "A linked reference is not a FormKey.";
                links.Add(new RadicleLink(keyword, target));
            }
            if (!plugin.SetLinkedReferences(env, reference, links)) return Failed("linked references");
        }

        for (var i = 0; i < original.ActivateParents.Count && i < edit.ActivateParents.Count; i++)
            if (!plugin.SetActivateParentDelay(reference, i, edit.ActivateParents[i].Delay)) return Failed($"activate parent {i}");

        return null;
    }
}
