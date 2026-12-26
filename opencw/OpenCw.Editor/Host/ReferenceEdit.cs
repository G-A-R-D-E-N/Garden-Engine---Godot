using System;
using System.Collections.Generic;
using OpenCommonwealth.Services;

namespace OpenCommonwealth.Editor;

public sealed class ReferenceEdit
{
    public ReferenceProperties Original { get; }

    public string? EditorId;
    public uint Flags;
    public Vec3 Position;
    public Vec3 RotationDegrees;
    public float Scale;
    public string? Comments;
    public string? LocationReference;

    private string? _owner;

    public string? Owner
    {
        get => _owner;
        set
        {
            _owner = value;
            if (string.IsNullOrWhiteSpace(value)) FactionRank = null;
        }
    }

    public int? FactionRank;
    public bool NoCrime;

    public string? EnableParentReference;
    public bool EnableParentOpposite;

    public string? TeleportDoor;
    public Vec3 TeleportPosition;
    public Vec3 TeleportRotationDegrees;

    public string? PrimitiveType;
    public Vec3 PrimitiveBounds;

    public readonly List<LinkedReference> LinkedReferences = new();
    public readonly List<ActivateParent> ActivateParents = new();

    public ReferenceEdit(ReferenceProperties original)
    {
        Original = original;
        Reset();
    }

    private static Vec3 ToDegrees(Vec3 radians) => new(
        (float)(radians.X * 180.0 / Math.PI),
        (float)(radians.Y * 180.0 / Math.PI),
        (float)(radians.Z * 180.0 / Math.PI));

    private static Vec3 ToRadians(Vec3 degrees) => new(
        (float)(degrees.X * Math.PI / 180.0),
        (float)(degrees.Y * Math.PI / 180.0),
        (float)(degrees.Z * Math.PI / 180.0));

    public Vec3 RotationRadians => ToRadians(RotationDegrees);
    public Vec3 TeleportRotationRadians => ToRadians(TeleportRotationDegrees);

    public void Reset()
    {
        EditorId = Original.EditorId;
        Flags = Original.Flags;
        Position = Original.Position;
        RotationDegrees = ToDegrees(Original.Rotation);
        Scale = Original.Scale;
        Comments = Original.Comments;
        LocationReference = Original.LocationReference;

        Owner = Original.Ownership?.Owner;
        FactionRank = Original.Ownership?.FactionRank;
        NoCrime = Original.Ownership?.NoCrime ?? false;

        EnableParentReference = Original.EnableParent?.Reference;
        EnableParentOpposite = Original.EnableParent?.Opposite ?? false;

        TeleportDoor = Original.Teleport?.Door;
        TeleportPosition = Original.Teleport?.Position ?? default;
        TeleportRotationDegrees = ToDegrees(Original.Teleport?.Rotation ?? default);

        PrimitiveType = Original.Primitive?.Type;
        PrimitiveBounds = Original.Primitive?.Bounds ?? default;

        LinkedReferences.Clear();
        LinkedReferences.AddRange(Original.LinkedReferences);
        ActivateParents.Clear();
        if (Original.ActivateParents != null) ActivateParents.AddRange(Original.ActivateParents.Parents);
    }

    private int? BitOf(string name)
    {
        var table = Original.FlagTable;
        for (var i = 0; i < table.Count; i++)
            if (table[i].Name == name) return table[i].Bit;
        return null;
    }

    public bool HasFlag(string name) => BitOf(name) is { } bit && (Flags & (1u << bit)) != 0;

    public void SetFlag(string name, bool on)
    {
        if (BitOf(name) is not { } bit) return;
        if (on) Flags |= 1u << bit;
        else Flags &= ~(1u << bit);
    }

    public bool SupportsRespawn => BitOf(PlacedRefFlags.NoRespawn) != null;

    public bool Respawns
    {
        get => !HasFlag(PlacedRefFlags.NoRespawn);
        set => SetFlag(PlacedRefFlags.NoRespawn, !value);
    }

    private static bool Same(Vec3 a, Vec3 b) =>
        Math.Abs(a.X - b.X) < 0.0001f && Math.Abs(a.Y - b.Y) < 0.0001f && Math.Abs(a.Z - b.Z) < 0.0001f;

    public IReadOnlyList<string> ChangedFields()
    {
        var changed = new List<string>();
        if (EditorId != Original.EditorId) changed.Add("Editor ID");
        if (Flags != Original.Flags) changed.Add("Flags");
        if (!Same(Position, Original.Position)) changed.Add("Position");
        if (!Same(RotationRadians, Original.Rotation)) changed.Add("Rotation");
        if (Math.Abs(Scale - Original.Scale) > 0.0001f) changed.Add("Scale");
        if (Comments != Original.Comments) changed.Add("Comments");
        if (LocationReference != Original.LocationReference) changed.Add("Location");
        AddRelationChanges(changed);
        return changed;
    }

    private void AddRelationChanges(List<string> changed)
    {
        if (Owner != Original.Ownership?.Owner
            || FactionRank != Original.Ownership?.FactionRank
            || NoCrime != (Original.Ownership?.NoCrime ?? false)) changed.Add("Ownership");
        if (EnableParentReference != Original.EnableParent?.Reference
            || EnableParentOpposite != (Original.EnableParent?.Opposite ?? false)) changed.Add("Enable Parent");
        if (TeleportDoor != Original.Teleport?.Door
            || !Same(TeleportPosition, Original.Teleport?.Position ?? default)
            || !Same(TeleportRotationRadians, Original.Teleport?.Rotation ?? default)) changed.Add("Teleport");
        if (PrimitiveType != Original.Primitive?.Type
            || !Same(PrimitiveBounds, Original.Primitive?.Bounds ?? default)) changed.Add("Primitive");
        if (!ListsEqual(LinkedReferences, Original.LinkedReferences)) changed.Add("Linked Refs");
        if (!ListsEqual(ActivateParents, Original.ActivateParents?.Parents ?? [])) changed.Add("Activate Parents");
    }

    private static bool ListsEqual<T>(List<T> a, IReadOnlyList<T> b)
    {
        if (a.Count != b.Count) return false;
        var comparer = EqualityComparer<T>.Default;
        for (var i = 0; i < a.Count; i++)
            if (!comparer.Equals(a[i], b[i])) return false;
        return true;
    }

    public bool IsDirty => ChangedFields().Count > 0;
}
