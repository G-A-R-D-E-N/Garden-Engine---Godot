using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.TextTags;

namespace OpenCommonwealth;

public static class ActivationPromptLookup
{
    private static readonly IReadOnlyList<string> PromptGroups = ActivationPrompt.OfferedGroups;

    public static ActivationPromptText? PromptFor(Node3D reference, ActivationPromptContext context, Func<Node3D, string?> actorName) =>
        PromptSetFor(reference, context, actorName).Primary;

    public static (ActivationPromptText? Primary, IReadOnlyList<ActivationPromptText> Extras) PromptSetFor(
        Node3D reference, ActivationPromptContext context, Func<Node3D, string?> actorName)
    {
        if (!GodotObject.IsInstanceValid(reference)) return (null, []);
        var groups = new List<string>();
        foreach (var group in PromptGroups)
            if (reference.IsInGroup(group)) groups.Add(group);
        string? baseName = null;
        if (reference.HasMeta("fo4_base_name"))
        {
            using var baseNameMeta = reference.GetMeta("fo4_base_name");
            baseName = baseNameMeta.AsString();
        }
        if (string.IsNullOrWhiteSpace(baseName) || NpcHeadParts.IsInternalNodeName(baseName) || groups.Contains("actors"))
            baseName = actorName(reference) ?? baseName;
        var use = groups.Contains("furniture") ? FurnitureLookup.Of(reference)?.Use ?? FurnitureUse.None : FurnitureUse.None;
        if ((groups.Contains("doors") || groups.Contains("teleport_doors")) && DoorBaseLookup.Of(reference) is { } door)
            context = context with { DoorOpenText = door.OpenText, DoorCloseText = door.CloseText };
        if (context.BaseType == ActivationTexts.BaseType && ActivateTextLookup.Of(reference) is { } activate)
            context = context with { ActivateText = ExpandTags(reference, activate) };
        var primary = ActivationPrompt.For(groups, baseName, reference.Name, use, context);
        var extras = primary is { } shown && context.ExtraChoices is { Count: > 0 }
            ? ActivationPrompt.ExtraPromptsFor(shown.Target, context)
            : [];
        return (primary, extras);
    }

    // Invariant: the per-base text cache keeps the raw text; tags are expanded per reference here and only when the text holds a tag opener.
    private static string ExpandTags(Node3D reference, string text)
    {
        if (!text.Contains('<') || !reference.HasMeta("fo4_form_key")) return text;
        using var keyMeta = reference.GetMeta("fo4_form_key");
        return TagExpander.Expand(text, PlayerUi.TagResolverFor?.Invoke(keyMeta.AsString()));
    }
}

public static class ActivateTextLookup
{
    // Constraint: main thread only; the cache is dropped when GameLoader starts a new load session.
    private static readonly Dictionary<string, string?> ActivateTextCache = new();
    private static int _session = -1;

    public static string? Of(Node3D reference)
    {
        if (!GodotObject.IsInstanceValid(reference) || !reference.HasMeta("fo4_base_form_key") || !GameLoader.HasLoadOrder) return null;
        if (_session != GameLoader.SessionId)
        {
            ActivateTextCache.Clear();
            _session = GameLoader.SessionId;
        }
        string text;
        using (var baseMeta = reference.GetMeta("fo4_base_form_key"))
            text = baseMeta.AsString();
        if (ActivateTextCache.TryGetValue(text, out var cached)) return cached;
        var records = LoadSession.Records;
        return ActivateTextCache[text] = GameLoader.TryParseKey(text, out var key) && records.Winner(key) is not null
            ? ActivationTexts.Read(new RadicleRecordReader(records), text)
            : null;
    }
}
