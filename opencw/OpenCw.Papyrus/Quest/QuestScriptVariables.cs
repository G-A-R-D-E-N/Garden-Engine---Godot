using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Services.Papyrus.Quest;

public sealed class QuestScriptVariables
{
    private readonly Dictionary<string, double> _values = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<FormKey>? _scripted;

    public static double? Live(IScriptHost? scripts, FormKey quest, string rawName)
    {
        if (scripts is not RadicleScriptHost host) return null;
        var name = Normalize(rawName);
        var scripted = false;
        foreach (var instance in host.Instances)
        {
            if (QuestOf(instance) != quest) continue;
            scripted = true;
            if (host.TryReadScalarProperty(instance, name, out var value)
                || (!string.Equals(name, rawName, StringComparison.OrdinalIgnoreCase) && host.TryReadScalarProperty(instance, rawName, out value)))
                return Number(value);
        }
        return scripted ? null : 0;
    }

    public static double? OnReference(IScriptHost? scripts, string refKey, string rawName)
    {
        if (scripts is not RadicleScriptHost host) return null;
        var name = Normalize(rawName);
        foreach (var instance in host.Instances)
        {
            if (instance.Owner is not { Kind: PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference } owner
                || !string.Equals(owner.Discriminator, refKey, StringComparison.OrdinalIgnoreCase)) continue;
            if (host.TryReadScalarProperty(instance, name, out var value) || host.TryReadScalarProperty(instance, rawName, out value))
                return Number(value);
        }
        return null;
    }

    public static QuestScriptVariables Capture(IScriptHost? scripts)
    {
        var copy = new QuestScriptVariables();
        if (scripts is not RadicleScriptHost host) return copy;
        copy._scripted = [];
        foreach (var instance in host.Instances)
        {
            if (QuestOf(instance) is not { } quest) continue;
            copy._scripted.Add(quest);
            host.ReadEffectiveScalarProperties(instance, (name, raw) =>
            {
                if (Number(raw) is { } value)
                    copy._values.TryAdd(Slot(quest, name), value);
            });
        }
        return copy;
    }

    public static IReadOnlyList<string> Names(IScriptHost? scripts, string questKey) =>
        Capture(scripts).NamesForKey(questKey);
    public static double? ValueFor(IScriptHost? scripts, string questKey, string name) =>
        Capture(scripts).ValueForKey(questKey, name);
    public IReadOnlyList<string> NamesForKey(string questKey)
    {
        if (!FormKeyComparer.TryParseKey(questKey, out var quest)) return Array.Empty<string>();
        var prefix = quest.ToString() + "|";
        return _values.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(k => k[prefix.Length..]).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
    }
    public double? ValueForKey(string questKey, string rawName)
    {
        if (!FormKeyComparer.TryParseKey(questKey, out var quest)) return null;
        return Value(quest, rawName);
    }
    public double? Value(FormKey quest, string rawName) =>
        _values.TryGetValue(Slot(quest, Normalize(rawName)), out var value) || _values.TryGetValue(Slot(quest, rawName), out value) ? value
        : _scripted?.Contains(quest) == false ? 0 : null;

    public static string Normalize(string rawName)
    {
        var s = rawName.Trim();
        if (s.StartsWith("::", StringComparison.Ordinal)) s = s[2..];
        if (s.EndsWith("_var", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        return s;
    }

    private static string Slot(FormKey quest, string name) => $"{quest}|{name}";

    private static FormKey? QuestOf(ScriptInstance instance) =>
        instance.Owner is { Kind: PapyrusOwnerKind.Form } owner && FormKeyComparer.TryParseKey(owner.BaseFormKey, out var form) ? form : null;

    private static double? Number(object? value) => value switch
    {
        int i => i,
        float f => f,
        double d => d,
        bool b => b ? 1.0 : 0.0,
        _ => null,
    };
}
