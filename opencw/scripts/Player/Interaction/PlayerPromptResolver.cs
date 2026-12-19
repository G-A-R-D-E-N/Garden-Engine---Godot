using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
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

    /* Main thread only: the cache is dropped when GameLoader starts a new load session. */
    private static readonly System.Collections.Generic.Dictionary<string, FloraProduce?> Produce = new(StringComparer.OrdinalIgnoreCase);
    private static int _produceSession = -1;

    public static FloraProduce? ProduceOf(string baseKey)
    {
        if (_produceSession != GameLoader.SessionId)
        {
            Produce.Clear();
            _produceSession = GameLoader.SessionId;
        }
        if (Produce.TryGetValue(baseKey, out var cached)) return cached;
        if (baseKey.Length == 0 || UiRecordSources.Current() is not { } sources) return null;
        return Produce[baseKey] = FloraProduce.Read(sources.Records, baseKey);
    }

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
        bool plant = FloraProduce.IsPlant(baseType, _groups);
        _groups.Clear();
        if (silent || plant && NothingToHarvest(node)) return true;
        if (!GodotObject.IsInstanceValid(player) || !node.HasMeta("fo4_form_key") || ScriptRuntimeAccess.Of(player) is not { } runtime) return false;
        using var keyMeta = node.GetMeta("fo4_form_key");
        var key = keyMeta.AsString();
        return runtime.Blocks.HidesText(key) || runtime.IsParentActivateOnlyNonBlocking(key);
    }

    private static bool NothingToHarvest(Node3D node)
    {
        var target = ActivationTargets.From(node);
        return HarvestedPlants.Current.Has(target.RefKey) || ProduceOf(target.BaseKey) is null;
    }

    private ActivationPromptContext PromptContext(Node3D node)
    {
        var target = ActivationTargets.From(node);
        var isDoor = DoorInteraction.IsDoor(node);
        var door = isDoor ? peekDoor(node) : (Lock: PromptLock.None, Locked: false);
        if (target.Groups.Contains("containers")) door.Lock = ContainerLock(target.RefKey, target.BaseKey);
        var plant = FloraProduce.IsPlant(target.BaseType, target.Groups);
        var container = target.Groups.Contains("containers") ? ContainerState(target.RefKey, target.BaseKey) : default;
        var words = UiRecordSources.Current()?.Records;
        return new ActivationPromptContext(
            target.BaseType,
            target.Count,
            door.Lock,
            isDoor ? door.Locked : null,
            target.Groups.Contains("furniture") && FurnitureLookup.Of(node)?.IsPowerArmorFrame == true,
            container.Owned || (plant || ItemPickup.ItemBaseTypes.Contains(target.BaseType)) && target.Owner is { Length: > 0 } && !target.OwnerNoCrime && !PlayerOwnership.Allows(target),
            ActivateText: plant ? ProduceOf(target.BaseKey)?.ActivateText ?? Setting(words, "sHarvest") : null,
            Empty: container.Empty,
            EmptyText: Setting(words, "sEmpty"),
            StealText: Setting(words, "sSteal"),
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

    private static string? Setting(IRecordReader? records, string editorId) =>
        records is null ? null : GmstSettings.Text(records, editorId);

    private static (bool Owned, bool Empty) ContainerState(string refKey, string baseKey)
    {
        if (refKey.Length == 0 || baseKey.Length == 0) return default;
        PlayRecordAccess.TryReadRecords(
            records => new RadicleContainerRecords(records, PlayerLevelSource.Current, PlayerOwnership.AllowsHeld).Read(refKey, baseKey),
            out ContainerSetup? setup,
            ex => GD.PushWarning($"[PlayCell] prompt of container {refKey}: {ex.Message}"));
        return (setup?.Owned == true, !WorkshopScrapRules.HoldsItems(ContainerLedger.Current.Find(refKey), false, () => setup?.Stacks));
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
