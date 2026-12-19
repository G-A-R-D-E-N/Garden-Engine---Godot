namespace OpenCommonwealth.Services.Papyrus.Session
{
public sealed record FragmentFailure(string Quest, int Stage, string Script, string Function, string Reason)
{
    public override string ToString() => $"quest {Quest} stage {Stage} fragment {Script}.{Function} refused: {Reason}";
}
}

namespace OpenCommonwealth.Services.Papyrus.Vmad
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

public static class VmadValueBinder
{
    public static VmadBindReport Bind(PapyrusOwnerId owner, IEnumerable<VmadValueShape> shapes)
    {
        var all = shapes.ToList();
        var refused = all.Where(HasNul).ToList();
        var valid = all.Where(shape => !HasNul(shape)).ToList();
        var aliasHandled = new List<BoundProperty>();
        var aliasUnsupported = new List<string>();
        var forwarded = new List<VmadValueShape>();
        foreach (var shape in valid)
        {
            if (HasConcreteAlias(shape))
            {
                var bound = BindWithAliases(owner, shape);
                aliasHandled.Add(bound);
                if (!bound.IsBound) aliasUnsupported.Add($"{owner.Key} {shape.Name}: {bound.Reason}");
            }
            else
            {
                forwarded.Add(shape);
            }
        }
        var report = Radicle.Interop.VmadBinder.Bind(ToOwner(owner), forwarded.Select(ToShape));
        var properties = report.Properties.Select(property => ToBound(owner, property))
            .Concat(aliasHandled)
            .Concat(refused.Select(shape => new BoundProperty(owner, shape.Name, BoundKind.Unsupported,
                PapyrusValue.None, "the shape carries an embedded NUL")))
            .ToList();
        if (refused.Count > 0 || aliasHandled.Count > 0) properties = properties.OrderBy(property => property.Name, StringComparer.Ordinal).ToList();
        return new VmadBindReport(properties, properties.Count(property => property.IsBound),
            properties.Count(property => !property.IsBound), report.SilentlyDefaulted,
            report.UnsupportedShapes
                .Concat(aliasUnsupported)
                .Concat(refused.Select(shape => $"{owner.Key} {shape.Name}: the shape carries an embedded NUL"))
                .ToList());
    }

    private static bool IsConcreteAlias(VmadValueShape shape) =>
        shape.Type == "Object" && shape.HasAlias && shape.Alias is { } alias && alias != -1;

    private static bool HasConcreteAlias(VmadValueShape shape) =>
        IsConcreteAlias(shape)
        || (shape.Members?.Any(HasConcreteAlias) ?? false)
        || (shape.Elements?.Any(HasConcreteAlias) ?? false);

    private static BoundProperty BindWithAliases(PapyrusOwnerId owner, VmadValueShape shape)
    {
        if (IsConcreteAlias(shape))
        {
            if (TryBindAliasHandle(owner, shape, out var value, out var reason))
                return new BoundProperty(owner, shape.Name, BoundKind.AliasBound, value, null);
            return new BoundProperty(owner, shape.Name, BoundKind.Unsupported, PapyrusValue.None, reason);
        }
        if (shape.Type == "Struct")
        {
            if (TryBindStruct(owner, shape, out var value, out var reason))
                return new BoundProperty(owner, shape.Name, BoundKind.Struct, value, null);
            return new BoundProperty(owner, shape.Name, BoundKind.Unsupported, PapyrusValue.None, reason);
        }
        if (HasMatchingElements(shape, "Struct", out var elements))
            return BindStructArray(owner, shape.Name, elements);
        if (HasMatchingElements(shape, "Object", out var objectElements))
        {
            if (TryBindObjectArray(owner, objectElements, out var arrayValue, out var reason))
                return new BoundProperty(owner, shape.Name, BoundKind.Array, arrayValue, null);
            return new BoundProperty(owner, shape.Name, BoundKind.Unsupported, PapyrusValue.None, reason);
        }
        var fallback = Radicle.Interop.VmadBinder.Bind(ToOwner(owner), new[] { ToShape(shape) });
        return ToBound(owner, fallback.Properties[0]);
    }

    private static bool HasMatchingElements(VmadValueShape shape, string elementType, out IReadOnlyList<VmadValueShape> elements)
    {
        if (shape.Type == "Array" && shape.ElementType == elementType && shape.Elements is { } items
            && (shape.ElementCount is null || shape.ElementCount == items.Count))
        {
            elements = items;
            return true;
        }
        elements = Array.Empty<VmadValueShape>();
        return false;
    }

    private static BoundProperty BindStructArray(PapyrusOwnerId owner, string name, IReadOnlyList<VmadValueShape> elements)
    {
        var items = new List<PapyrusValue>(elements.Count);
        for (var i = 0; i < elements.Count; i++)
        {
            if (!TryBindStruct(owner, elements[i], out var item, out var reason))
                return new BoundProperty(owner, name, BoundKind.Unsupported, PapyrusValue.None, $"Array: element {i} {reason}");
            items.Add(item);
        }
        return new BoundProperty(owner, name, BoundKind.Array, PapyrusValue.FromArray(items), null);
    }

    private static bool TryBindObjectArray(PapyrusOwnerId owner, IReadOnlyList<VmadValueShape> elements, out PapyrusValue value, out string? reason)
    {
        var items = new List<PapyrusValue>(elements.Count);
        for (var i = 0; i < elements.Count; i++)
        {
            if (!TryBindObjectElement(owner, elements[i], out var item, out var itemReason))
            {
                value = PapyrusValue.None;
                reason = $"Array: element {i} {itemReason}";
                return false;
            }
            items.Add(item);
        }
        value = PapyrusValue.FromArray(items);
        reason = null;
        return true;
    }

    private static bool TryBindObjectElement(PapyrusOwnerId owner, VmadValueShape element, out PapyrusValue value, out string? reason)
    {
        if (IsConcreteAlias(element))
            return TryBindAliasHandle(owner, element, out value, out reason);
        value = PapyrusValue.None;
        if (element.Type != "Object")
        {
            reason = "Object: array element is not an Object";
            return false;
        }
        if (element.HasAlias)
        {
            reason = "Object: alias-bound element has no concrete alias id";
            return false;
        }
        if (element.Object is null)
        {
            reason = null;
            return true;
        }
        if (string.IsNullOrWhiteSpace(element.Object))
        {
            reason = "Object: an object property carried a blank reference";
            return false;
        }
        value = PapyrusValue.FromObject(new EngineObjectReference(element.Object));
        reason = null;
        return true;
    }

    private static string? OwnerQuest(PapyrusOwnerId owner) =>
        owner.Kind is PapyrusOwnerKind.Form or PapyrusOwnerKind.QuestAlias ? owner.BaseFormKey : null;

    private static bool TryBindAliasHandle(PapyrusOwnerId owner, VmadValueShape shape, out PapyrusValue value, out string? reason)
    {
        if (shape.Object is not null && string.IsNullOrWhiteSpace(shape.Object))
        {
            value = PapyrusValue.None;
            reason = "Object: an object property carried a blank reference";
            return false;
        }
        var questKey = shape.Object ?? OwnerQuest(owner);
        if (string.IsNullOrWhiteSpace(questKey))
        {
            value = PapyrusValue.None;
            reason = "Object: an alias-bound object property has no owning quest key";
            return false;
        }
        value = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(questKey, shape.Alias!.Value)));
        reason = null;
        return true;
    }

    private static bool TryBindStruct(PapyrusOwnerId owner, VmadValueShape shape, out PapyrusValue value, out string? reason)
    {
        value = PapyrusValue.None;
        if (shape.Type != "Struct" || shape.Members is not { Count: > 0 } members
            || (shape.ElementCount is { } count && count != members.Count))
        {
            reason = "Struct: invalid or empty struct shape";
            return false;
        }
        var carried = new Dictionary<string, PapyrusValue>(StringComparer.OrdinalIgnoreCase);
        var plain = new List<VmadValueShape>();
        foreach (var member in members)
        {
            if (IsConcreteAlias(member))
            {
                if (!TryBindAliasHandle(owner, member, out var handle, out var aliasError))
                {
                    reason = $"Struct: member {member.Name}: {aliasError}";
                    return false;
                }
                carried[member.Name] = handle;
            }
            else if (HasConcreteAlias(member))
            {
                var nested = BindWithAliases(owner, member);
                if (!nested.IsBound)
                {
                    reason = $"Struct: member {member.Name}: {nested.Reason}";
                    return false;
                }
                carried[member.Name] = nested.Value;
            }
            else
            {
                plain.Add(member);
            }
        }
        if (plain.Count > 0)
        {
            var report = Radicle.Interop.VmadBinder.Bind(ToOwner(owner), plain.Select(ToShape));
            foreach (var prop in report.Properties)
            {
                var converted = ToBound(owner, prop);
                if (!converted.IsBound)
                {
                    reason = $"Struct: member {prop.Name}: {converted.Reason}";
                    return false;
                }
                carried[converted.Name] = converted.Value;
            }
        }
        value = PapyrusValue.FromStruct(carried);
        reason = null;
        return true;
    }

    private static bool HasNul(VmadValueShape shape) =>
        shape.Name.Contains('\u0000') || shape.Type.Contains('\u0000') || (shape.Text?.Contains('\u0000') ?? false)
        || (shape.Elements?.Any(HasNul) ?? false) || (shape.Members?.Any(HasNul) ?? false) || (shape.Object?.Contains('\u0000') ?? false);

    private static Radicle.Interop.VmadOwner ToOwner(PapyrusOwnerId owner) =>
        new((Radicle.Interop.Native.PapyrusOwnerKind)owner.Kind, owner.BaseFormKey, owner.Discriminator);

    private static Radicle.Interop.VmadShape ToShape(VmadValueShape shape) => new(shape.Name, shape.Type,
        shape.HasAlias, shape.ElementCount, shape.Text, shape.Real, shape.Integer, shape.Boolean, shape.Object,
        shape.ElementType, shape.Elements?.Select(ToShape).ToList(), shape.Members?.Select(ToShape).ToList());

    private static PapyrusValue ObjectValue(string? reference) =>
        reference is null ? PapyrusValue.None : PapyrusValue.FromObject(new EngineObjectReference(reference));

    private static PapyrusValue? ToElement(Radicle.Interop.VmadValue value) => value.Kind switch
    {
        Radicle.Interop.Native.PapyrusValueKind.Int => PapyrusValue.FromInt(value.Integer),
        Radicle.Interop.Native.PapyrusValueKind.Float => PapyrusValue.FromFloat(value.Real),
        Radicle.Interop.Native.PapyrusValueKind.Bool => PapyrusValue.FromBool(value.Boolean),
        Radicle.Interop.Native.PapyrusValueKind.String => PapyrusValue.FromString(value.Text ?? ""),
        Radicle.Interop.Native.PapyrusValueKind.Object => ObjectValue(value.ObjectReference),
        Radicle.Interop.Native.PapyrusValueKind.Array when value.Elements is { } items
            && items.Select(ToElement).ToList() is var list && list.All(item => item is not null) =>
            PapyrusValue.FromArray(list.Select(item => item!.Value).ToList()),
        Radicle.Interop.Native.PapyrusValueKind.Struct => ToMember(value),
        _ => null,
    };

    private static PapyrusValue? ToMember(Radicle.Interop.VmadValue value)
    {
        if (value.Kind != Radicle.Interop.Native.PapyrusValueKind.Struct || value.Members is not { Count: > 0 } members) return null;
        var carried = new Dictionary<string, PapyrusValue>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, member) in members)
        {
            if (ToElement(member) is not { } converted) return null;
            carried[name] = converted;
        }
        return PapyrusValue.FromStruct(carried);
    }

    private static BoundProperty ToBound(PapyrusOwnerId owner, Radicle.Interop.VmadBoundProperty property)
    {
        if (property.Value is not { } value)
            return new BoundProperty(owner, property.Name, BoundKind.Unsupported, PapyrusValue.None, property.Reason);
        return property.Kind switch
        {
            Radicle.Interop.VmadBoundKind.Int => new BoundProperty(owner, property.Name, BoundKind.Int,
                PapyrusValue.FromInt(value.Integer), null),
            Radicle.Interop.VmadBoundKind.Float => new BoundProperty(owner, property.Name, BoundKind.Float,
                PapyrusValue.FromFloat(value.Real), null),
            Radicle.Interop.VmadBoundKind.Bool => new BoundProperty(owner, property.Name, BoundKind.Bool,
                PapyrusValue.FromBool(value.Boolean), null),
            Radicle.Interop.VmadBoundKind.String => new BoundProperty(owner, property.Name, BoundKind.String,
                PapyrusValue.FromString(value.Text ?? ""), null),
            Radicle.Interop.VmadBoundKind.Object => new BoundProperty(owner, property.Name, BoundKind.Object,
                ObjectValue(value.ObjectReference), null),
            Radicle.Interop.VmadBoundKind.Array when ToElement(value) is { } array => new BoundProperty(owner, property.Name,
                BoundKind.Array, array, null),
            Radicle.Interop.VmadBoundKind.Struct when ToMember(value) is { } structure => new BoundProperty(owner, property.Name,
                BoundKind.Struct, structure, null),
            _ => new BoundProperty(owner, property.Name, BoundKind.Unsupported, PapyrusValue.None,
                $"{property.Kind}: Radicle bound a value Garden cannot carry"),
        };
    }
}
}
