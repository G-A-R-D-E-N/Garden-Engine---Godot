using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.TextTags;

namespace OpenCommonwealth;

public static class ActivationPromptLookup
{
    private static readonly IReadOnlyList<string> PromptGroups = ActivationPrompt.OfferedGroups;

    public static ActivationPromptText? PromptFor(Node3D reference, ActivationPromptContext context, Func<Node3D, string?> actorName)
    {
        var groups = new List<string>();
        foreach (var group in PromptGroups)
            if (reference.IsInGroup(group)) groups.Add(group);
        var baseName = reference.HasMeta("fo4_base_name") ? reference.GetMeta("fo4_base_name").AsString() : null;
        if (string.IsNullOrWhiteSpace(baseName) || NpcHeadParts.IsInternalNodeName(baseName))
            baseName = actorName(reference) ?? baseName;
        var use = groups.Contains("furniture") ? FurnitureLookup.Of(reference)?.Use ?? FurnitureUse.None : FurnitureUse.None;
        if ((groups.Contains("doors") || groups.Contains("teleport_doors")) && DoorBaseLookup.Of(reference) is { } door)
            context = context with { DoorOpenText = door.OpenText, DoorCloseText = door.CloseText };
        if (context.BaseType == ActivationTexts.BaseType && ActivateTextLookup.Of(reference) is { } activate)
            context = context with { ActivateText = ExpandTags(reference, activate) };
        return ActivationPrompt.For(groups, baseName, reference.Name, use, context);
    }

    // Invariant: the per-base text cache keeps the raw text; tags are expanded per reference here and only when the text holds a tag opener.
    private static string ExpandTags(Node3D reference, string text) =>
        text.Contains('<') && reference.HasMeta("fo4_form_key")
            ? TagExpander.Expand(text, UiRuntimeHost.AliasFor(reference.GetMeta("fo4_form_key").AsString()))
            : text;
}

public static class ActivateTextLookup
{
    // Constraint: main thread only; the cache is dropped when GameLoader starts a new load session.
    private static readonly Dictionary<string, string?> Cache = new();
    private static int _session = -1;

    public static string? Of(Node3D reference)
    {
        if (!reference.HasMeta("fo4_base_form_key") || !GameLoader.HasLoadOrder) return null;
        if (_session != GameLoader.SessionId)
        {
            Cache.Clear();
            _session = GameLoader.SessionId;
        }
        var text = reference.GetMeta("fo4_base_form_key").AsString();
        if (Cache.TryGetValue(text, out var cached)) return cached;
        var records = LoadSession.Records;
        return Cache[text] = GameLoader.TryParseKey(text, out var key) && records.Winner(key) is { } record
            ? ActivationTexts.Read(records.Environment, records.Strings, record)
            : null;
    }
}
