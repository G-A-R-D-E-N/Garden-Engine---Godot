namespace OpenCommonwealth.Services.Papyrus.Session;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.Vmad;

internal static class SessionReferenceBinder
{
    public static bool HasValidMetadataShape(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array) return false;
        foreach (var entry in root.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) return false;
            if (!entry.TryGetProperty("name", out var name)
                || name.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(name.GetString()))
                return false;
            if (!entry.TryGetProperty("properties", out var properties)
                || properties.ValueKind != JsonValueKind.Array)
                return false;
            foreach (var value in properties.EnumerateArray())
                if (value.ValueKind != JsonValueKind.Object) return false;
        }
        return true;
    }

    public static Dictionary<string, PapyrusValue>? PrepareScript(
        IScriptHost host,
        PapyrusOwnerId owner,
        ScriptAttachment attachment,
        List<AttachIssue> issues)
    {
        AttachIssue Issue(string reason, string? property = null) => new(owner.Key, attachment.Name, property, reason);
        if (!host.HasScript(attachment.Name))
        {
            issues.Add(Issue($"the cache has no script named {attachment.Name}"));
            return null;
        }
        if (host.HasInvalidParentChain(attachment.Name))
        {
            issues.Add(Issue($"{attachment.Name}: missing or cyclic parent chain"));
            return null;
        }
        var duplicate = attachment.Values
            .GroupBy(value => value.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            issues.Add(Issue("duplicate property names are unsupported", duplicate.Key));
            return null;
        }
        var supported = new List<ScriptValue>();
        foreach (var value in attachment.Values)
        {
            if (value.IsSupported) supported.Add(value);
            else issues.Add(Issue($"an attachment carries an unsupported property value: {value.Reason}", value.Name));
        }
        VmadBindReport bound;
        try { bound = VmadValueBinder.Bind(owner, supported.Select(Shape)); }
        catch (ArgumentException error)
        {
            issues.Add(Issue(error.Message));
            return null;
        }
        var properties = new Dictionary<string, PapyrusValue>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in bound.Properties)
        {
            if (!property.IsBound) issues.Add(Issue(property.Reason ?? "the value could not be bound", property.Name));
            else properties[property.Name] = property.Value;
        }
        return properties;
    }

    public static VmadValueShape Shape(ScriptValue value) => value.Kind switch
    {
        ScriptValueKind.Int => new(value.Name, "Int", Integer: long.Parse(value.Value!, CultureInfo.InvariantCulture)),
        ScriptValueKind.Float => new(value.Name, "Float", Real: float.Parse(value.Value!, CultureInfo.InvariantCulture)),
        ScriptValueKind.Bool => new(value.Name, "Bool", Boolean: bool.Parse(value.Value!)),
        ScriptValueKind.String => new(value.Name, "String", Text: value.Value),
        ScriptValueKind.Object => new(value.Name, "Object", Object: value.Value),
        ScriptValueKind.Array => new(value.Name, "Array", ElementCount: value.Elements!.Count, ElementType: value.ElementType,
            Elements: value.Elements.Select(Shape).ToList()),
        ScriptValueKind.Struct => new(value.Name, "Struct", ElementCount: value.Members!.Count, Members: value.Members.Select(Shape).ToList()),
        _ => new(value.Name, "Unsupported"),
    };

    public static Dictionary<string, PapyrusValue> BindSceneProperties(
        PapyrusOwnerId owner,
        string quest,
        SceneFragmentsDef fragments,
        string script)
    {
        var values = new Dictionary<string, PapyrusValue>(StringComparer.OrdinalIgnoreCase);
        if (!string.Equals(fragments.Script, script, StringComparison.OrdinalIgnoreCase) || fragments.Properties.Count == 0)
            return values;
        var shapes = new List<VmadValueShape>();
        foreach (var prop in fragments.Properties)
        {
            if (prop.Alias is { } alias && alias != -1)
            {
                var aliasQuest = prop.Shape.Object ?? quest;
                if (!string.IsNullOrWhiteSpace(prop.Shape.Name) && !string.IsNullOrWhiteSpace(aliasQuest))
                    values.TryAdd(prop.Shape.Name, PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(aliasQuest, alias))));
            }
            else if (prop.AliasElements is { Count: > 0 } aliasElements)
            {
                if (!string.IsNullOrWhiteSpace(prop.Shape.Name))
                    values.TryAdd(prop.Shape.Name, PapyrusValue.FromArray(aliasElements
                        .Select(element => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(element.ObjectKey ?? quest, element.Alias))))
                        .ToList()));
            }
            else shapes.Add(prop.Shape);
        }
        var bound = VmadValueBinder.Bind(owner, shapes);
        foreach (var property in bound.Properties)
            if (property.IsBound && !string.IsNullOrWhiteSpace(property.Name))
                values.TryAdd(property.Name, property.Value);
        return values;
    }

    public static string? BindInfoProperties(
        PapyrusOwnerId owner,
        InfoVmadParse parse,
        string script,
        out Dictionary<string, PapyrusValue> values)
    {
        values = new Dictionary<string, PapyrusValue>(StringComparer.OrdinalIgnoreCase);
        var bound = VmadValueBinder.Bind(owner,
            string.Equals(parse.Script, script, StringComparison.OrdinalIgnoreCase) ? parse.Properties : Array.Empty<VmadValueShape>());
        if (bound.Unsupported != 0) return "fragment properties cannot be bound: " + string.Join("; ", bound.UnsupportedShapes);
        foreach (var property in bound.Properties)
            if (string.IsNullOrWhiteSpace(property.Name) || !values.TryAdd(property.Name, property.Value))
                return "duplicate or empty fragment property names are unsupported";
        return null;
    }
}
