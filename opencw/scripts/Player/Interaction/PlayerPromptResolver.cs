using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal sealed class PlayerPromptResolver(
    Node3D player,
    Func<Node3D?> aimedNode,
    Func<bool> sneaking,
    Func<ILootPort?> lootMenu,
    Func<Node3D, (PromptLock Lock, bool Locked)> peekDoor)
{
    private readonly System.Collections.Generic.List<string> _groups = new();
    private Node3D? _promptNode;
    private ActivationPromptText? _prompt;
    private ulong _promptAtMs;

    public static bool IsPlayerSneaking(bool crouching, bool swimming, bool powerArmor) =>
        NpcStates.IsSneaking(crouching ? NpcStates.SneakingStance : 0, swimming, powerArmor);

    public void Invalidate() => _promptNode = null;

    public ActivationPromptText? AimedPrompt()
    {
        if (aimedNode() is not { } aimed || !GodotObject.IsInstanceValid(aimed) || HidesPrompt(aimed))
        {
            _promptNode = null;
            return null;
        }
        if (_promptNode != aimed || Time.GetTicksMsec() - _promptAtMs > 250)
        {
            _promptNode = aimed;
            _promptAtMs = Time.GetTicksMsec();
            _prompt = WithTextOverride(aimed, ActivationPromptLookup.PromptFor(aimed, PromptContext(aimed), NpcDisplayNameLookup.Of));
        }
        return _prompt;
    }

    private ActivationPromptText? WithTextOverride(Node3D node, ActivationPromptText? prompt)
    {
        if (prompt is not { } shown || !GodotObject.IsInstanceValid(player) || !GodotObject.IsInstanceValid(node) || !node.HasMeta("fo4_form_key"))
            return prompt;
        using var keyMeta = node.GetMeta("fo4_form_key");
        return ScriptRuntimeAccess.Of(player)?.Blocks.TextOverride(keyMeta.AsString()) is { } message
            && RadicleFormLookup.MessageText(message) is { Length: > 0 } verb
            ? shown with { Verb = verb }
            : prompt;
    }

    public NpcRoute NpcRouteOf(Node3D node) =>
        GodotObject.IsInstanceValid(node)
            ? NpcInteraction.Route(NpcSnapshots.Read(node, sneaking()), sneaking())
            : NpcRoute.Talk;

    public bool HidesPrompt(Node3D node)
    {
        if (!GodotObject.IsInstanceValid(node)) return true;
        _groups.Clear();
        foreach (var group in node.GetGroups()) _groups.Add(group.ToString());
        string? baseType = null;
        if (node.HasMeta("fo4_base_type"))
        {
            using var baseTypeMeta = node.GetMeta("fo4_base_type");
            baseType = baseTypeMeta.AsString();
        }
        string? baseName = null;
        if (node.HasMeta("fo4_base_name"))
        {
            using var baseNameMeta = node.GetMeta("fo4_base_name");
            baseName = baseNameMeta.AsString();
        }
        var activateText = baseType == ActivationTexts.BaseType ? ActivateTextLookup.Of(node) : null;
        bool silent = InteractionPickPolicy.IsSilentUnnamed(_groups, baseType, baseName, activateText);
        _groups.Clear();
        if (silent) return true;
        if (!GodotObject.IsInstanceValid(player) || !node.HasMeta("fo4_form_key") || ScriptRuntimeAccess.Of(player) is not { } runtime) return false;
        using var keyMeta = node.GetMeta("fo4_form_key");
        var key = keyMeta.AsString();
        return runtime.Blocks.HidesText(key) || runtime.ActivateParents.IsParentActivateOnly(key);
    }

    private ActivationPromptContext PromptContext(Node3D node)
    {
        var target = ActivationTargets.From(node);
        var isDoor = DoorInteraction.IsDoor(node);
        var door = isDoor ? peekDoor(node) : (Lock: PromptLock.None, Locked: false);
        if (target.Groups.Contains("containers")) door.Lock = ContainerLock(target.RefKey, target.BaseKey);
        return new ActivationPromptContext(
            target.BaseType,
            target.Count,
            door.Lock,
            isDoor ? door.Locked : null,
            target.Groups.Contains("furniture") && FurnitureLookup.Of(node)?.IsPowerArmorFrame == true,
            ItemPickup.ItemBaseTypes.Contains(target.BaseType) && target.Owner is { Length: > 0 } && !target.OwnerNoCrime && !PlayerOwnership.Allows(target),
            Vendor: node.IsInGroup("actors") && NpcDialogue.CanEngage(node) && NpcDialogue.VendorChests.ChestKey(target.RefKey, NpcSnapshots.BaseKeyOf(node)) != null,
            NpcPrompt: node.IsInGroup("actors") ? NpcPromptOf(node) : NpcPromptKind.Talk);
    }

    private NpcPromptKind NpcPromptOf(Node3D node)
    {
        var loot = lootMenu();
        var kind = NpcInteraction.Prompt(NpcSnapshots.Read(node, sneaking()), sneaking());
        return kind switch
        {
            NpcPromptKind.Search or NpcPromptKind.SearchEmpty when loot == null || !NpcDialogue.CanLoot(node) => NpcPromptKind.None,
            NpcPromptKind.Pickpocket when loot == null => NpcPromptKind.None,
            _ => kind,
        };
    }

    private static PromptLock ContainerLock(string refKey, string baseKey)
    {
        if (refKey.Length == 0 || baseKey.Length == 0 || UiRecordSources.Current() is not { } sources) return PromptLock.None;
        var facts = new RadicleLockFacts(sources.Records, key => PlayerItems.Current.CountOf(key) > 0);
        return LockGate.Decide(facts, refKey, ContainerLedger.Current).Access switch
        {
            LockAccess.Open => PromptLock.None,
            LockAccess.KeyUnlock => PromptLock.HasKey,
            LockAccess.Pick => PromptLock.Pickable,
            _ => PromptLock.Locked,
        };
    }
}
