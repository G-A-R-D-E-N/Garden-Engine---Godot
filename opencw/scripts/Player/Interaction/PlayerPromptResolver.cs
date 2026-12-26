using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Mods;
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
    private static readonly StringName FormKeyMeta = new("fo4_form_key");
    private static readonly StringName BaseTypeMeta = new("fo4_base_type");
    private static readonly StringName BaseNameMeta = new("fo4_base_name");
    private static readonly StringName ActorsGroup = new("actors");

    private readonly System.Collections.Generic.List<string> _groups = new();
    private readonly ContainerPromptCache _containerStateCache = new();
    private Node3D? _promptNode;
    private ActivationPromptText? _prompt;
    private System.Collections.Generic.IReadOnlyList<ActivationPromptText> _extraPrompts = [];
    private System.Collections.Generic.IReadOnlyList<PerkActivateChoice> _extraChoices = [];
    private ulong _promptAtMs;
    private Node3D? _highlightedNode;
    private readonly System.Collections.Generic.List<(MeshInstance3D Mesh, Material? Original)> _highlightMeshes = new();
    private static StandardMaterial3D? _scrapperHighlightMaterial;

    public static bool IsPlayerSneaking(bool crouching, bool swimming, bool powerArmor) =>
        NpcStates.IsSneaking(crouching ? NpcStates.SneakingStance : 0, swimming, powerArmor);

    public void Invalidate()
    {
        _promptNode = null;
        _containerStateCache.Clear();
        ClearScrapperHighlight();
    }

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
        if (aimedNode() is not { } aimed || !GodotObject.IsInstanceValid(aimed))
        {
            ClearScrapperHighlight();
            _promptNode = null;
            _prompt = null;
            _extraPrompts = [];
            _extraChoices = [];
            if (player is PlayerController pc && GodotObject.IsInstanceValid(pc) && pc._rig is { } rig
                && PlayerInteraction.TryProbeWater(pc, rig, out var waterKey) && !string.IsNullOrWhiteSpace(waterKey))
            {
                var label = WaterDrinkRules.PromptLabel(PlayerInteraction.HasEmptyBottleInSurvival());
                return new ActivationPromptText("Water", label, "use");
            }
            return null;
        }
        ulong now = Time.GetTicksMsec();
        if (VehicleModSettings.Enabled && (aimed is IDriveableVehicle || VehicleCatalog.TryMatch(aimed, out _)))
        {
            if (_promptNode != aimed || now - _promptAtMs > 250)
            {
                _promptNode = aimed;
                _promptAtMs = now;
                ClearScrapperHighlight();
                VehicleCatalog.TryMatch(aimed, out var vehicleSpec);
                string verb = vehicleSpec.Domain switch
                {
                    VehicleDomain.Plane or VehicleDomain.Vtol or VehicleDomain.Airship => "Fly",
                    VehicleDomain.Boat => "Pilot",
                    _ => "Drive",
                };
                _prompt = new ActivationPromptText(vehicleSpec.DisplayName, verb, "use");
                _extraPrompts = [];
                _extraChoices = [];
            }
            return _prompt;
        }
        if (_promptNode != aimed || now - _promptAtMs > 250)
        {
            _promptNode = aimed;
            _promptAtMs = now;
            if (HidesPrompt(aimed))
            {
                ClearScrapperHighlight();
                _prompt = null;
                _extraPrompts = [];
                _extraChoices = [];
            }
            else
            {
                var context = PromptContext(aimed);
                var (primary, extras) = ActivationPromptLookup.PromptSetFor(aimed, context, NpcDisplayNameLookup.Of);
                _prompt = WithTextOverride(aimed, WithDetail(aimed, primary));
                _extraPrompts = extras;
                _extraChoices = context.ExtraChoices ?? [];
                UpdateScrapperHighlight(aimed);
            }
        }
        return _prompt;
    }

    public System.Collections.Generic.IReadOnlyList<ActivationPromptText> ExtraPrompts() => _extraPrompts;

    public bool TryActivateExtraChoice(int index, Node3D target)
    {
        if (index < 0 || index >= _extraChoices.Count || !GodotObject.IsInstanceValid(target)) return false;
        if (_extraChoices[index].Spell is not { } spell || ActorCombat.Of(target) is not { } combat) return false;
        WeaponHitEffectsHost.ApplySpell(PlayerIdentity.PlayerRefKey, RecordKey.Format(spell), combat);
        return true;
    }

    private static ActivationPromptText? WithDetail(Node3D node, ActivationPromptText? prompt)
    {
        if (prompt is not { } shown) return prompt;
        var target = ActivationTargets.From(node);
        if (!ItemPickup.ItemBaseTypes.Contains(target.BaseType) || target.BaseKey.Length == 0) return prompt;
        var record = UiRecordSources.Current()?.Items.Find(target.BaseKey);
        var state = target.RefKey.StartsWith(DroppedItemStates.TokenPrefix, StringComparison.Ordinal)
            ? DroppedItemStates.Current.StateOf(target.RefKey)
            : null;
        var detail = ActivationPromptDetail.ForRecord(record, state, state is { IsPlain: false } ? PlayerWeaponRecords.ModRecords() : null);
        var tagged = OpenCommonwealth.Services.Ui.PipBoy.ComponentSearchTags.ItemContainsTaggedComponent(target.BaseKey);
        if (tagged)
            detail = detail.Length > 0 ? detail + OpenCommonwealth.Services.Ui.PipBoy.ComponentSearchTags.TagGlyph : OpenCommonwealth.Services.Ui.PipBoy.ComponentSearchTags.TagGlyph.TrimStart();
        return detail.Length > 0 ? shown with { Detail = detail } : prompt;
    }

    private ActivationPromptText? WithTextOverride(Node3D node, ActivationPromptText? prompt)
    {
        if (prompt is not { } shown || !GodotObject.IsInstanceValid(player) || !GodotObject.IsInstanceValid(node) || !node.HasMeta(FormKeyMeta))
            return prompt;
        using var keyMeta = node.GetMeta(FormKeyMeta);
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
        var groups = node.GetGroups();
        for (int i = 0; i < groups.Count; i++) _groups.Add(groups[i].ToString());
        string? baseType = null;
        if (node.HasMeta(BaseTypeMeta))
        {
            using var baseTypeMeta = node.GetMeta(BaseTypeMeta);
            baseType = baseTypeMeta.AsString();
        }
        string? baseName = null;
        if (node.HasMeta(BaseNameMeta))
        {
            using var baseNameMeta = node.GetMeta(BaseNameMeta);
            baseName = baseNameMeta.AsString();
        }
        var activateText = baseType == ActivationTexts.BaseType ? ActivateTextLookup.Of(node) : null;
        bool silent = InteractionPickPolicy.IsSilentUnnamed(_groups, baseType, baseName, activateText);
        bool plant = FloraProduce.IsPlant(baseType, _groups);
        _groups.Clear();
        if (silent || plant && NothingToHarvest(node)) return true;
        if (!GodotObject.IsInstanceValid(player) || !node.HasMeta(FormKeyMeta) || ScriptRuntimeAccess.Of(player) is not { } runtime) return false;
        using var keyMeta = node.GetMeta(FormKeyMeta);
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
        var containerEmpty = target.Groups.Contains("containers") && ContainerEmpty(target.RefKey, target.BaseKey);
        var containerOwned = target.Groups.Contains("containers") && ContainerOwned(target.RefKey);
        var words = UiRecordSources.Current()?.Records;
        var isCrime = containerOwned
            || ((plant || ItemPickup.ItemBaseTypes.Contains(target.BaseType) || isDoor || target.Groups.Contains("terminals") || target.Groups.Contains("furniture"))
                && PlayerOwnership.IsCrimeToActivate(node, target, sneaking()));
        return new ActivationPromptContext(
            target.BaseType,
            target.Count,
            door.Lock,
            isDoor ? door.Locked : null,
            target.Groups.Contains("furniture") && FurnitureLookup.Of(node)?.IsPowerArmorFrame == true,
            isCrime,
            ActivateText: plant ? ProduceOf(target.BaseKey)?.ActivateText ?? Setting(words, "sHarvest") : null,
            Empty: containerEmpty,
            EmptyText: Setting(words, "sEmpty"),
            StealText: Setting(words, "sSteal"),
            FurnitureNoSit: target.Groups.Contains("furniture") && FurnitureLookup.Of(node)?.NoSitKeyword == true,
            Vendor: node.IsInGroup(ActorsGroup) && NpcDialogue.CanEngage(node) && NpcDialogue.VendorChests.ChestKey(target.RefKey, NpcSnapshots.BaseKeyOf(node)) != null,
            NpcPrompt: node.IsInGroup(ActorsGroup) ? NpcPromptOf(node) : NpcPromptKind.Talk,
            ExtraChoices: target.RefKey.Length > 0 ? WeaponHitEffectsHost.Perks?.CollectActivateChoices("Player", target.RefKey) : null);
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

    private static bool ContainerOwned(string refKey)
    {
        if (refKey.Length == 0) return false;
        return PlayRecordAccess.TryReadRecords(
            records => new RadicleContainerRecords(records, PlayerLevelSource.Current, PlayerOwnership.AllowsHeld).IsOwned(refKey),
            out bool? owned,
            ex => GD.PushWarning($"[PlayCell] ownership of container {refKey}: {ex.Message}")) && owned == true;
    }

    private bool ContainerEmpty(string refKey, string baseKey)
    {
        if (refKey.Length == 0 || baseKey.Length == 0) return false;
        var ledger = ContainerLedger.Current;
        var held = ledger.Find(refKey);
        if (held is not null)
            return !WorkshopScrapRules.HoldsItems(held, false, () => null);
        var key = new ContainerPromptKey(
            PlayRecordAccess.RecordSessionId,
            refKey,
            baseKey,
            ledger.IsUnlocked(refKey),
            ledger.IsLocked(refKey),
            PlayerLevelSource.Current);
        if (_containerStateCache.TryGetOrLoad(key, () =>
            {
                bool ok = PlayRecordAccess.TryReadRecords(
                    records => new RadicleContainerRecords(records, key.PlayerLevel, PlayerOwnership.AllowsHeld).Read(refKey, baseKey),
                    out ContainerSetup? setup,
                    ex => GD.PushWarning($"[PlayCell] prompt of container {refKey}: {ex.Message}"));
                return ok && setup is not null ? (true, !WorkshopScrapRules.HoldsItems(null, false, () => setup.Stacks)) : default;
            }, out var empty))
            return empty;
        return !WorkshopScrapRules.HoldsItems(null, false, () => null);
    }

    private void UpdateScrapperHighlight(Node3D node)
    {
        if (!GodotObject.IsInstanceValid(node))
        {
            ClearScrapperHighlight();
            return;
        }
        var target = ActivationTargets.From(node);
        var rank = ReadScrapperRank();
        var shouldHighlight = ShouldHighlightForScrapper(
            ItemPickup.ItemBaseTypes.Contains(target.BaseType),
            target.BaseKey,
            target.RefKey,
            target.Groups.Contains("containers"),
            rank,
            OpenCommonwealth.Services.Ui.PipBoy.ComponentSearchTags.ShouldHighlightForScrapper,
            refKey => ContainerItemIds(refKey, target.BaseKey));
        if (!shouldHighlight)
        {
            ClearScrapperHighlight();
            return;
        }
        if (ReferenceEquals(_highlightedNode, node)) return;
        ClearScrapperHighlight();
        var mat = _scrapperHighlightMaterial ??= new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(0.2f, 0.95f, 0.45f, 0.28f),
            RenderPriority = 8,
        };
        CollectHighlightMeshes(node, _highlightMeshes, mat);
        if (_highlightMeshes.Count > 0) _highlightedNode = node;
    }

    private void ClearScrapperHighlight()
    {
        if (_highlightMeshes.Count == 0 && _highlightedNode is null) return;
        var ours = _scrapperHighlightMaterial;
        for (int i = 0; i < _highlightMeshes.Count; i++)
        {
            var (mesh, original) = _highlightMeshes[i];
            if (GodotObject.IsInstanceValid(mesh) && (ours is null || ReferenceEquals(mesh.MaterialOverlay, ours)))
                mesh.MaterialOverlay = original;
        }
        _highlightMeshes.Clear();
        _highlightedNode = null;
    }

    private static void CollectHighlightMeshes(Node node, System.Collections.Generic.List<(MeshInstance3D Mesh, Material? Original)> target, Material mat)
    {
        if (node is MeshInstance3D mesh && mesh.IsInsideTree())
        {
            target.Add((mesh, mesh.MaterialOverlay));
            mesh.MaterialOverlay = mat;
        }
        foreach (var child in node.GetChildren())
            CollectHighlightMeshes(child, target, mat);
    }

    internal static bool ShouldHighlightForScrapper(
        bool isLooseItem,
        string baseKey,
        string refKey,
        bool isContainer,
        int scrapperRank,
        Func<string?, int, bool> itemCheck,
        Func<string, System.Collections.Generic.IEnumerable<string>> containerItemIds)
    {
        if (scrapperRank < OpenCommonwealth.Services.Ui.PipBoy.ComponentSearchTags.ScrapperHighlightMinRank)
            return false;
        if (isLooseItem && !string.IsNullOrWhiteSpace(baseKey) && itemCheck(baseKey, scrapperRank))
            return true;
        if (isContainer && !string.IsNullOrWhiteSpace(refKey))
        {
            foreach (var id in containerItemIds(refKey))
                if (itemCheck(id, scrapperRank)) return true;
        }
        return false;
    }

    private static int ReadScrapperRank() =>
        PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            if (reader.FindEditorId("Scrapper02", "PERK") is { } r2 && PlayerPerks.Current.RankOf(r2) > 0) return 2;
            var perkKey = reader.FindEditorId("Scrapper01", "PERK") ?? reader.FindEditorId("Scrapper", "PERK");
            return !string.IsNullOrWhiteSpace(perkKey) ? PlayerPerks.Current.RankOf(perkKey) : 0;
        }, out var rank) ? rank : 0;

    private static System.Collections.Generic.IEnumerable<string> ContainerItemIds(string refKey, string baseKey)
    {
        if (ContainerLedger.Current.Find(refKey) is { } held)
        {
            var ids = new System.Collections.Generic.List<string>(held.Entries.Count);
            foreach (var entry in held.Entries)
                if (entry.Count > 0) ids.Add(entry.Id);
            return ids;
        }
        if (string.IsNullOrWhiteSpace(baseKey)) return [];
        return PlayRecordAccess.TryReadRecords(
            records => new RadicleContainerRecords(records, PlayerLevelSource.Current, PlayerOwnership.AllowsHeld).Read(refKey, baseKey),
            out var setup) && setup is not null
            ? System.Linq.Enumerable.Select(System.Linq.Enumerable.Where(setup.Stacks, s => s.Count > 0), s => s.Id)
            : [];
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
