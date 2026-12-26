using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using RadicleKey = Radicle.Interop.FormKey;
using RecordSource = OpenCommonwealth.Services.RecordSource;

namespace OpenCommonwealth;

internal static class WeaponHitEffectsHost
{
    private static readonly EffectApplier Applier = new();
    private static WeaponController? _weapons;
    private static (WeaponInfo? Weapon, string? Explosion) _impact;
    private static WeaponInfo? _perkWeapon;
    private static int _perkReset = -1;
    private static (string Shooter, string Weapon, IReadOnlyList<string> Mods)? _landing;
    private static double _slowTimeRemaining;
    private static double _slowTimeSavedScale = 1.0;
    private static double _chameleonRemaining;
    private static double _chameleonStrength;
    private static double _nightEyeRemaining;
    private static double _detectLifeRemaining;
    private static double _cloakRemaining;
    private static double _cloakTickAccum;
    private static double _cloakMagnitude;
    private static string? _cloakSource;
    private static double _lightRemaining;
    private static double _playerParalysisRemaining;
    private static OmniLight3D? _magicLight;
    private static readonly Dictionary<string, double> ParalyzedNpcRemaining = new(StringComparer.OrdinalIgnoreCase);
    private sealed class TempAvOverride
    {
        public required OpenCommonwealth.Core.IActorStateService Service { get; init; }
        public required double AppliedDelta { get; set; }
        public required double RemainingSeconds { get; set; }
    }
    private sealed class CommandedSummonEntry
    {
        public required PapyrusRuntime? Runtime { get; init; }
        public required bool WasTeammate { get; init; }
        public required double RemainingSeconds { get; set; }
    }
    private sealed class ActiveSummonEntry
    {
        public required Node3D Node { get; init; }
        public required string RefKey { get; init; }
        public required double RemainingSeconds { get; set; }
    }
    private sealed class DetectLifeHighlightEntry
    {
        public required MeshInstance3D[] Meshes { get; init; }
        public required Material?[] OriginalOverlays { get; init; }
    }
    private static readonly Dictionary<(string RefKey, string AvName), TempAvOverride> TempAvOverrides = new();
    private static readonly Dictionary<string, CommandedSummonEntry> CommandedSummons = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<ActiveSummonEntry> ActiveSummons = new();
    private static readonly Dictionary<ulong, DetectLifeHighlightEntry> DetectLifeHighlights = new();
    private static readonly Dictionary<(string Source, string Effect), MagicEffectKind> PlayerEffectKinds = new();
    private static readonly Dictionary<MagicEffectKind, (string Source, string Effect)> PlayerStateOwners = new();
    private static StandardMaterial3D? _detectLifeMaterial;
    private static OpenCommonwealth.Net.Session.ChemMultiplayerBuff? _activeMpChemBuff;
    private static double _mpChemBuffRemaining;
    private static readonly Dictionary<MagicEffectKind, Action<MagicEffectActionEvent, PlayerController>> PlayerSpecialHandlers = BuildPlayerSpecialHandlers();
    private static readonly Dictionary<MagicEffectKind, Action<MagicEffectActionEvent, ActorCombat>> NpcSpecialHandlers = BuildNpcSpecialHandlers();

    private const double DefaultEmotionDurationSeconds = 30.0;
    private const double DefaultParalysisDurationSeconds = 5.0;
    private const double DefaultSummonDurationSeconds = 60.0;
    private const float DetectLifeRangeMeters = 45.0f;

    internal static double ChameleonStrength => _chameleonRemaining > 0 ? _chameleonStrength : 0.0;
    internal static bool IsNightEyeActive => _nightEyeRemaining > 0;
    internal static bool IsDetectLifeActive => _detectLifeRemaining > 0;
    internal static bool IsSlowTimeActive => _slowTimeRemaining > 0 || _mpChemBuffRemaining > 0;
    public static OpenCommonwealth.Net.Session.ChemMultiplayerBuff? ActiveMultiplayerChemBuff => _mpChemBuffRemaining > 0 ? _activeMpChemBuff : null;
    internal static bool IsPlayerParalyzed => _playerParalysisRemaining > 0;
    internal static bool IsNpcParalyzed(string? refKey) => !string.IsNullOrWhiteSpace(refKey) && ParalyzedNpcRemaining.ContainsKey(refKey);

    internal static EffectApplier Effects => Applier;

    internal static PerkEntryPointEvaluator? Perks => _weapons?.Perks;

    internal static WeaponController? Weapons => _weapons;

    internal static WeaponConditionFacts? WeaponFactsFor(string? weaponKey)
    {
        if (string.IsNullOrEmpty(weaponKey)) return null;
        if (_weapons is { Weapon: { } held } && string.Equals(_weapons.WeaponKey, weaponKey, StringComparison.OrdinalIgnoreCase))
            return new WeaponConditionFacts(weaponKey, held.Links.Keywords);
        return PlayRecordAccess.TryReadRecords(
            records => new RadicleRecordReader(records).KeywordsOf(weaponKey),
            out var keywords,
            ex => GD.PushWarning($"WeaponHitEffectsHost.WeaponFactsFor record read failed: {ex.Message}"))
            ? new WeaponConditionFacts(weaponKey, keywords)
            : null;
    }

    public static void Bind(WeaponController weapons)
    {
        _weapons = weapons;
        if (weapons.Perks is { } perks) perks.OtherFacts = PlayerTargetPerks.Facts;
        PlayerHealth.IncomingRadiationPerk = rads => _weapons?.Perks?.ApplyOr(PerkEntryPointEvaluator.ModIncomingRadiation, PlayerIdentity.PlayerRefKey, rads) ?? rads;
        PlayerHealth.IncomingLimbDamagePerk = dmg => _weapons?.Perks?.IncomingLimbDamage(PlayerIdentity.PlayerRefKey, dmg) ?? dmg;
        ActorCombat.Hit -= OnHit;
        ActorCombat.Hit += OnHit;
    }

    public static void Tick(double seconds)
    {
        Applier.Tick(seconds);
        TickActiveSpecialStates(seconds);
        GrantWeaponPerks();
        if (Runtime() is { ActiveMagicEffects: { Count: > 0 } effects }) PapyrusActorServiceWiring.SettleSpellTime(effects);
    }

    public static void Clear()
    {
        Applier.Clear();
        ClearSpecialStates();
    }

    private static void TickActiveSpecialStates(double seconds)
    {
        if (seconds <= 0 || !double.IsFinite(seconds)) return;
        if (_slowTimeRemaining > 0)
        {
            _slowTimeRemaining -= seconds;
            if (_slowTimeRemaining <= 0)
            {
                _slowTimeRemaining = 0;
                Engine.TimeScale = _slowTimeSavedScale;
            }
        }
        if (_mpChemBuffRemaining > 0)
        {
            _mpChemBuffRemaining = Math.Max(0, _mpChemBuffRemaining - seconds);
            if (_mpChemBuffRemaining == 0) _activeMpChemBuff = null;
        }
        if (_chameleonRemaining > 0)
        {
            _chameleonRemaining = Math.Max(0, _chameleonRemaining - seconds);
            if (_chameleonRemaining == 0) _chameleonStrength = 0;
        }
        if (_nightEyeRemaining > 0) _nightEyeRemaining = Math.Max(0, _nightEyeRemaining - seconds);
        if (_detectLifeRemaining > 0) _detectLifeRemaining = Math.Max(0, _detectLifeRemaining - seconds);
        if (_playerParalysisRemaining > 0) _playerParalysisRemaining = Math.Max(0, _playerParalysisRemaining - seconds);
        SyncDetectLifeHighlights();
        TickParalysis(seconds);
        TickTempAvOverrides(seconds);
        TickCommandedSummons(seconds);
        TickActiveSummons(seconds);
        if (_lightRemaining > 0)
        {
            _lightRemaining -= seconds;
            if (_lightRemaining <= 0) RemoveMagicLight();
        }
        if (_cloakRemaining > 0)
        {
            _cloakRemaining -= seconds;
            _cloakTickAccum += seconds;
            if (_cloakTickAccum >= 1.0 && ActorRegistry.Player is { Node: { } pNode } player && GodotObject.IsInstanceValid(pNode))
            {
                _cloakTickAccum = 0;
                var dmg = (float)Math.Max(1.0, _cloakMagnitude);
                foreach (var npc in ActorRegistry.Npcs())
                {
                    if (!GodotObject.IsInstanceValid(npc.Node) || npc.Node.GlobalPosition.DistanceSquaredTo(pNode.GlobalPosition) > 16f) continue;
                    if (ActorCombat.Of(npc.Node) is { State.IsDead: false } combat)
                        combat.Damage(dmg, player, _cloakSource, new ActorDamageSpec());
                }
            }
            if (_cloakRemaining <= 0) { _cloakRemaining = 0; _cloakTickAccum = 0; _cloakMagnitude = 0; _cloakSource = null; }
        }
    }

    private static void ClearSpecialStates()
    {
        if (_slowTimeRemaining > 0)
        {
            _slowTimeRemaining = 0;
            Engine.TimeScale = _slowTimeSavedScale;
        }
        _chameleonRemaining = 0;
        _chameleonStrength = 0;
        _nightEyeRemaining = 0;
        _detectLifeRemaining = 0;
        _playerParalysisRemaining = 0;
        _cloakRemaining = 0;
        _cloakTickAccum = 0;
        _cloakMagnitude = 0;
        _cloakSource = null;
        PlayerEffectKinds.Clear();
        PlayerStateOwners.Clear();
        ClearDetectLifeHighlights();
        ClearParalysis();
        ClearTempAvOverrides();
        ClearCommandedSummons();
        ClearActiveSummons();
        RemoveMagicLight();
    }

    internal static void ClearSpecialStatesForSource(string source, string effectId)
    {
        var key = (source, effectId);
        if (!PlayerEffectKinds.Remove(key, out var kind)) return;
        if (PlayerStateOwners.TryGetValue(kind, out var owner) && owner == key)
        {
            PlayerStateOwners.Remove(kind);
            ClearPlayerStateKind(kind);
        }
    }

    private static void ClearPlayerStateKind(MagicEffectKind kind)
    {
        if (kind == MagicEffectKind.SlowTime && _slowTimeRemaining > 0)
        {
            _slowTimeRemaining = 0;
            Engine.TimeScale = _slowTimeSavedScale;
        }
        else if (kind == MagicEffectKind.Chameleon) { _chameleonRemaining = 0; _chameleonStrength = 0; }
        else if (kind == MagicEffectKind.NightEye) _nightEyeRemaining = 0;
        else if (kind == MagicEffectKind.DetectLife) { _detectLifeRemaining = 0; ClearDetectLifeHighlights(); }
        else if (kind == MagicEffectKind.Light) RemoveMagicLight();
        else if (kind == MagicEffectKind.Cloak) { _cloakRemaining = 0; _cloakTickAccum = 0; _cloakMagnitude = 0; _cloakSource = null; }
        else if (kind == MagicEffectKind.Paralysis) _playerParalysisRemaining = 0;
    }

    private static void TrackPlayerStateOwner(MagicEffectActionEvent ev)
    {
        var key = (ev.Source, ev.Effect);
        PlayerEffectKinds[key] = ev.Archetype;
        PlayerStateOwners[ev.Archetype] = key;
    }

    private static void TickParalysis(double seconds)
    {
        if (ParalyzedNpcRemaining.Count == 0) return;
        List<string>? expired = null;
        foreach (var (refKey, remaining) in ParalyzedNpcRemaining)
        {
            var next = remaining - seconds;
            if (next <= 0) (expired ??= []).Add(refKey);
            else ParalyzedNpcRemaining[refKey] = next;
        }
        if (expired is null) return;
        foreach (var refKey in expired)
        {
            ParalyzedNpcRemaining.Remove(refKey);
            if (ActorRegistry.Find(refKey)?.Node is { } node && GodotObject.IsInstanceValid(node) && ActorCombat.Of(node) is { } combat)
                combat.State.SetParalyzed(false);
        }
    }

    private static void ClearParalysis()
    {
        foreach (var refKey in ParalyzedNpcRemaining.Keys)
        {
            if (ActorRegistry.Find(refKey)?.Node is { } node && GodotObject.IsInstanceValid(node) && ActorCombat.Of(node) is { } combat)
                combat.State.SetParalyzed(false);
        }
        ParalyzedNpcRemaining.Clear();
    }

    private static void ApplyTempActorValue(string refKey, string avName, double targetValue, double durationSeconds)
    {
        var actorState = Runtime()?.Session?.Services?.ActorState;
        if (actorState is null || string.IsNullOrWhiteSpace(refKey)) return;
        var duration = durationSeconds > 0 ? durationSeconds : DefaultEmotionDurationSeconds;
        var key = (refKey.ToUpperInvariant(), avName.ToUpperInvariant());
        var current = actorState.TryGetActorValue(refKey, avName, out var entry) ? entry.CurrentValue : targetValue;
        if (TempAvOverrides.TryGetValue(key, out var existing))
        {
            actorState.ModifyActorValue(refKey, avName, OpenCommonwealth.Core.ActorValueModifierKind.Temporary, -existing.AppliedDelta);
            current = actorState.TryGetActorValue(refKey, avName, out var restored) ? restored.CurrentValue : current;
        }
        var delta = targetValue - current;
        actorState.ModifyActorValue(refKey, avName, OpenCommonwealth.Core.ActorValueModifierKind.Temporary, delta);
        TempAvOverrides[key] = new TempAvOverride { Service = actorState, AppliedDelta = delta, RemainingSeconds = duration };
    }

    private static void TickTempAvOverrides(double seconds)
    {
        if (TempAvOverrides.Count == 0) return;
        List<(string RefKey, string AvName)>? expired = null;
        foreach (var (key, entry) in TempAvOverrides)
        {
            entry.RemainingSeconds -= seconds;
            if (entry.RemainingSeconds <= 0) (expired ??= []).Add(key);
        }
        if (expired is null) return;
        foreach (var key in expired)
        {
            if (TempAvOverrides.Remove(key, out var entry))
                entry.Service.ModifyActorValue(key.RefKey, key.AvName, OpenCommonwealth.Core.ActorValueModifierKind.Temporary, -entry.AppliedDelta);
        }
    }

    private static void ClearTempAvOverrides()
    {
        foreach (var (key, entry) in TempAvOverrides)
            entry.Service.ModifyActorValue(key.RefKey, key.AvName, OpenCommonwealth.Core.ActorValueModifierKind.Temporary, -entry.AppliedDelta);
        TempAvOverrides.Clear();
    }

    private static void TickCommandedSummons(double seconds)
    {
        if (CommandedSummons.Count == 0) return;
        List<string>? expired = null;
        foreach (var (refKey, entry) in CommandedSummons)
        {
            entry.RemainingSeconds -= seconds;
            if (entry.RemainingSeconds <= 0) (expired ??= []).Add(refKey);
        }
        if (expired is null) return;
        foreach (var refKey in expired)
        {
            if (CommandedSummons.Remove(refKey, out var entry) && entry.Runtime is { } rt && GodotObject.IsInstanceValid(rt))
                rt.Teammates.Set(refKey, entry.WasTeammate);
        }
    }

    private static void ClearCommandedSummons()
    {
        foreach (var (refKey, entry) in CommandedSummons)
        {
            if (entry.Runtime is { } rt && GodotObject.IsInstanceValid(rt))
                rt.Teammates.Set(refKey, entry.WasTeammate);
        }
        CommandedSummons.Clear();
    }

    private static string? SummonActorNear(string actorKey, Node3D anchor, double durationSeconds)
    {
        if (string.IsNullOrWhiteSpace(actorKey) || !GodotObject.IsInstanceValid(anchor) || anchor.GetParent() is not { } parent)
            return null;
        var sig = RadicleFormLookup.Resolve(actorKey)?.Signature;
        string? npcKey = null;
        if (string.Equals(sig, "LVLN", StringComparison.OrdinalIgnoreCase))
            npcKey = NpcLeveledResolver.ChoiceOf(SpawnIdentity.LeveledType, actorKey, SpawnService.NextToken(), NpcPuppetSpawner.SpawnLevel)?.NpcKey;
        else if (string.Equals(sig, "NPC_", StringComparison.OrdinalIgnoreCase))
            npcKey = actorKey;
        if (string.IsNullOrWhiteSpace(npcKey)) return null;
        var forward = -anchor.GlobalTransform.Basis.Z.Normalized();
        var spawnOrigin = anchor.GlobalPosition + forward * 2.0f;
        var at = new Transform3D(anchor.GlobalTransform.Basis, spawnOrigin);
        var actor = SpawnService.Place(npcKey, at, parent);
        if (actor is null || !GodotObject.IsInstanceValid(actor)) return null;
        var token = actor.GetMeta(NpcPuppetSpawner.RefKeyMeta, "").AsString();
        if (string.IsNullOrWhiteSpace(token))
        {
            SpawnService.RemoveActor(actor);
            return null;
        }
        if (Runtime() is { } rt && GodotObject.IsInstanceValid(rt))
            rt.Teammates.Set(token, true);
        var duration = durationSeconds > 0 ? durationSeconds : DefaultSummonDurationSeconds;
        ActiveSummons.Add(new ActiveSummonEntry { Node = actor, RefKey = token, RemainingSeconds = duration });
        return token;
    }

    private static void TickActiveSummons(double seconds)
    {
        for (int i = ActiveSummons.Count - 1; i >= 0; i--)
        {
            var entry = ActiveSummons[i];
            entry.RemainingSeconds -= seconds;
            if (entry.RemainingSeconds > 0 && GodotObject.IsInstanceValid(entry.Node)) continue;
            if (Runtime() is { } rt && GodotObject.IsInstanceValid(rt))
                rt.Teammates.Set(entry.RefKey, false);
            if (GodotObject.IsInstanceValid(entry.Node))
                SpawnService.RemoveActor(entry.Node);
            ActiveSummons.RemoveAt(i);
        }
    }

    private static void ClearActiveSummons()
    {
        foreach (var entry in ActiveSummons)
        {
            if (Runtime() is { } rt && GodotObject.IsInstanceValid(rt))
                rt.Teammates.Set(entry.RefKey, false);
            if (GodotObject.IsInstanceValid(entry.Node))
                SpawnService.RemoveActor(entry.Node);
        }
        ActiveSummons.Clear();
    }

    private static StandardMaterial3D DetectLifeMaterial() =>
        _detectLifeMaterial ??= new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            NoDepthTest = true,
            AlbedoColor = new Color(0.95f, 0.35f, 0.95f, 0.32f),
            RenderPriority = 10,
        };

    private static void SyncDetectLifeHighlights()
    {
        if (!IsDetectLifeActive)
        {
            if (DetectLifeHighlights.Count > 0) ClearDetectLifeHighlights();
            return;
        }
        var playerNode = ActorRegistry.Player?.Node;
        if (playerNode is null || !GodotObject.IsInstanceValid(playerNode)) return;
        var mat = DetectLifeMaterial();
        var rangeSq = DetectLifeRangeMeters * DetectLifeRangeMeters;
        var seen = new HashSet<ulong>();
        foreach (var npc in ActorRegistry.Npcs())
        {
            var node = npc.Node;
            if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree() || ActorDetection.IsDead(npc)) continue;
            if (node.GlobalPosition.DistanceSquaredTo(playerNode.GlobalPosition) > rangeSq) continue;
            var id = node.GetInstanceId();
            seen.Add(id);
            if (DetectLifeHighlights.ContainsKey(id)) continue;
            var meshes = CollectMeshes(node);
            if (meshes.Count == 0) continue;
            var originals = new Material?[meshes.Count];
            for (int i = 0; i < meshes.Count; i++)
            {
                originals[i] = meshes[i].MaterialOverlay;
                meshes[i].MaterialOverlay = mat;
            }
            DetectLifeHighlights[id] = new DetectLifeHighlightEntry { Meshes = meshes.ToArray(), OriginalOverlays = originals };
        }
        List<ulong>? stale = null;
        foreach (var id in DetectLifeHighlights.Keys)
            if (!seen.Contains(id)) (stale ??= []).Add(id);
        if (stale is null) return;
        foreach (var id in stale)
        {
            RestoreDetectLifeEntry(DetectLifeHighlights[id], mat);
            DetectLifeHighlights.Remove(id);
        }
    }

    private static void ClearDetectLifeHighlights()
    {
        if (DetectLifeHighlights.Count == 0) return;
        var mat = _detectLifeMaterial;
        foreach (var entry in DetectLifeHighlights.Values)
            RestoreDetectLifeEntry(entry, mat);
        DetectLifeHighlights.Clear();
    }

    private static void RestoreDetectLifeEntry(DetectLifeHighlightEntry entry, Material? ours)
    {
        for (int i = 0; i < entry.Meshes.Length; i++)
        {
            var mesh = entry.Meshes[i];
            if (GodotObject.IsInstanceValid(mesh) && (ours is null || ReferenceEquals(mesh.MaterialOverlay, ours)))
                mesh.MaterialOverlay = entry.OriginalOverlays[i];
        }
    }

    private static List<MeshInstance3D> CollectMeshes(Node root)
    {
        var list = new List<MeshInstance3D>();
        CollectMeshesInto(root, list);
        return list;
    }

    private static void CollectMeshesInto(Node node, List<MeshInstance3D> list)
    {
        if (node is MeshInstance3D mesh && mesh.IsInsideTree()) list.Add(mesh);
        foreach (var child in node.GetChildren()) CollectMeshesInto(child, list);
    }

    private static void RemoveMagicLight()
    {
        _lightRemaining = 0;
        if (_magicLight is { } light && GodotObject.IsInstanceValid(light) && !light.IsQueuedForDeletion())
            light.QueueFree();
        _magicLight = null;
    }

    private static void GrantWeaponPerks()
    {
        var weapon = _weapons?.Weapon;
        var reset = PlayerPerks.Current.ResetCount;
        if (ReferenceEquals(weapon, _perkWeapon) && reset == _perkReset) return;
        IReadOnlyList<string>? perks = [];
        var unread = weapon is { Links.Enchantments.Count: > 0 }
            && (!PlayRecordAccess.HasRecords || !Read("weapon perks", records =>
            {
                var reader = Reader(records, "weapon perks");
                var read = WeaponHitEffects.Perks(reader, weapon.Links.Enchantments);
                perks = reader.FailureCount == 0 ? read : null;
            }));
        if (unread || perks is null)
        {
            PlayerPerks.Current.Grant(PlayerPerks.WeaponGrant, []);
            _perkWeapon = null;
            return;
        }
        PlayerPerks.Current.Grant(PlayerPerks.WeaponGrant, perks);
        _perkWeapon = weapon;
        _perkReset = reset;
    }

    public static double AgainstPlayer(double amount, string? attacker, string? weapon)
    {
        var player = PlayerIdentity.PlayerRefKey;
        if (amount > 0 && attacker is not null && !string.Equals(attacker, player, StringComparison.OrdinalIgnoreCase) && _weapons?.Perks is { } perks)
        {
            var ricochetChance = perks.RicochetChance(player, 0.0, attacker);
            if (double.IsFinite(ricochetChance) && ricochetChance > 0.0 && Random.Shared.NextDouble() < ricochetChance * 0.01)
            {
                var reflected = perks.RicochetDamage(player, amount, attacker);
                if (reflected > 0 && ActorRegistry.Find(attacker)?.Node is { } attackerNode && ActorCombat.Of(attackerNode) is { State.IsDead: false } attackerCombat)
                    attackerCombat.Damage((float)reflected, ActorRegistry.Player, weapon, new ActorDamageSpec());
                return 0.0;
            }
        }
        return Perked(amount, player, attacker, weapon, records => new PlayerLiveConditionFacts(Reader(records, "damage perks")) { Weapons = _weapons });
    }

    public static double AgainstNpc(double amount, ActorCombat victim, ActorIdentity? source, string? weapon) =>
        Perked(amount, victim.Identity.RefKey, source?.RefKey, weapon, _ => WeaponHitEffects.Facts(SubjectOf(victim.Identity.RefKey)));

    private static double Perked(double amount, string victim, string? attacker, string? weapon, Func<RecordSource, IConditionFacts> owner)
    {
        if (!double.IsFinite(amount) || amount <= 0) return amount;
        var active = Runtime()?.ActiveMagicEffects.Capture()
            .Where(entry => string.Equals(entry.Target, victim, StringComparison.OrdinalIgnoreCase))
            .Select(entry => entry.Effect).ToArray() ?? [];
        // Constraint: the player's own weapon perks are already in the attack before it lands.
        var npcWeapon = attacker is null || attacker == PlayerIdentity.PlayerRefKey ? null : weapon;
        var held = victim == PlayerIdentity.PlayerRefKey ? PlayerPerks.Current.Granted.ToArray() : [];
        if (active.Length == 0 && held.Length == 0 && npcWeapon is null) return amount;
        var result = amount;
        Read("damage perks", records =>
        {
            var reader = Reader(records, "damage perks");
            var scaled = amount;
            if (npcWeapon is not null && Services.WeaponRecords.Of(npcWeapon) is { } info)
                scaled *= WeaponHitEffects.DamageMultiplier(reader, ObjectModMath.Apply(info, HitModsOf(attacker!, npcWeapon), PlayerWeaponRecords.ModRecords()), SubjectOf(attacker!), SubjectOf(victim));
            var perks = ActiveSpellEffects.GrantedPerks(reader, active).Union(held, StringComparer.OrdinalIgnoreCase).ToArray();
            Func<string, double?>? ownerValue = victim == PlayerIdentity.PlayerRefKey ? PlayerWeaponRecords.PlayerStatValue : null;
            if (perks.Length > 0) scaled = WeaponHitEffects.IncomingDamage(reader, perks, scaled, owner(records), SubjectOf(attacker), ownerValue);
            if (double.IsFinite(scaled) && scaled >= 0) result = scaled;
        });
        return result;
    }

    private static HitSubject SubjectOf(string? refKey)
    {
        var node = refKey is null ? null : ActorRegistry.Find(refKey)?.Node;
        var state = node is null ? null : ActorCombat.Of(node)?.State;
        double? health = refKey == PlayerIdentity.PlayerRefKey
            ? PlayerHealth.Current is { MaxHealth: > 0 } vitals ? vitals.Health / vitals.MaxHealth : null
            : state is { Health: { } current, MaxHealth: > 0 and { } max } ? current / max : null;
        return new HitSubject(health, () => node is null ? null : FurnitureClipSource.ActorKeywords(node));
    }

    public static WeaponAttack Scaled(WeaponAttack attack, ActorCombat target) => attack.Multiplied(DamageMultiplier(target));

    public static WeaponAttack Scaled(WeaponAttack attack, ActorCombat target, WeaponInfo? weapon, string? weaponKey) =>
        attack.Multiplied(DamageMultiplier(target, weapon, weaponKey));

    public static double DamageMultiplier(ActorCombat target) => DamageMultiplier(target, _weapons?.Weapon, _weapons?.WeaponKey);

    public static double DamageMultiplier(ActorCombat target, WeaponInfo? weapon, string? weaponKey)
    {
        var puppet = target.GetParent() as Node3D;
        return DamageMultiplier(new HitSubject(
            target.State.Health is { } health && target.State.MaxHealth is { } max && max > 0 ? health / max : null,
            () => puppet is null ? null : FurnitureClipSource.ActorKeywords(puppet)), weapon, weaponKey);
    }

    public static double ListedDamageMultiplier() => DamageMultiplier(new HitSubject(null, () => null), _weapons?.Weapon, _weapons?.WeaponKey);

    private static double DamageMultiplier(HitSubject victim, WeaponInfo? held, string? weaponKey)
    {
        if (held is not { Links.Enchantments.Count: > 0 } weapon) return 1;
        var wielder = new HitSubject(PlayerHealth.Current is { MaxHealth: > 0 } vitals ? vitals.Health / vitals.MaxHealth : null, () => null);
        var multiplier = 1.0;
        Read("damage perks", records => multiplier = WeaponHitEffects.DamageMultiplier(Reader(records, "damage perks"), weapon, wielder, victim, weaponKey));
        return double.IsFinite(multiplier) && multiplier >= 0 ? multiplier : 1;
    }

    public static string? Explode(Vector3 at)
    {
        if (_weapons?.Weapon is not { } weapon || ImpactExplosionOf(weapon) is not { } explosion) return null;
        return DetonateExplosion(explosion, _weapons.WeaponKey, at);
    }

    internal static string? ImpactExplosionKey(WeaponInfo? weapon) =>
        weapon is null ? null : ImpactExplosionOf(weapon);

    internal static string? DetonateExplosion(string explosion, string? weaponKey, Vector3 at)
    {
        if (PlayerCombatActions.Projectiles is not { } host || ActorRegistry.Player is not { } player) return null;
        host.Explode(explosion, player.RefKey, at, weaponKey);
        return explosion;
    }

    private static string? ImpactExplosionOf(WeaponInfo weapon)
    {
        if (ReferenceEquals(weapon, _impact.Weapon)) return _impact.Explosion;
        string? explosion = null;
        var failures = 0L;
        var read = Read("impact explosion", records =>
        {
            var reader = new RadicleRecordReader(records) { OnFailure = ex => WarnUnread("impact explosion", ex) };
            explosion = WeaponHitEffects.ImpactExplosion(reader, weapon);
            failures = reader.FailureCount;
        });
        if (read && failures == 0) _impact = (weapon, explosion);
        return explosion;
    }

    public static void PlayerStruck(string attacker, string weapon)
    {
        if (PlayerHealth.Target is not { } target) return;
        var player = PlayerIdentity.PlayerRefKey;
        var node = ActorRegistry.Player?.Node;
        Deliver(attacker, weapon, () => new HitEffect(target, attacker, Subject(player) with
        {
            HealthFraction = who => who == player && PlayerHealth.Current is { MaxHealth: > 0 } vitals ? vitals.Health / vitals.MaxHealth : null,
            HasKeyword = (who, keyword) => who == player && node is not null && FurnitureClipSource.ActorKeywords(node) is { } keywords ? keywords.Contains(keyword) : null,
        })
        {
            DamageActorValue = DamageActorValue,
            RestoreActorValue = RestoreActorValue,
            OnSpecialEffect = ev => ApplyPlayerSpecialEffect(ev, node as PlayerController),
            Presentation = MagicEffectPresentationHost.Current,
        });
        SurvivalDiseaseHost.TryContractFromHit(attacker, Random.Shared.NextDouble());
    }

    public static void ApplySpell(string attacker, string spellKey, ActorCombat combat, bool allowDeadTarget = false)
    {
        if (string.IsNullOrWhiteSpace(spellKey) || !GodotObject.IsInstanceValid(combat)) return;
        var source = ActorRegistry.Find(attacker) ?? ActorRegistry.Player;
        if (source is null) return;
        Read("critical effect", records =>
        {
            var reader = Reader(records, "critical effect");
            if (Runtime() is { } runtime) PapyrusActorServiceWiring.SettleSpellTime(runtime.ActiveMagicEffects);
            HitEffects.Apply(Applier, reader, spellKey, RadicleEffectConditions.Read(records, spellKey), Against(combat, source), allowDeadTarget);
        });
    }

    private static void OnHit(ActorCombat combat, ActorIdentity? source, string? weapon, ActorBodyPart? part, float? mitigated, bool alreadyMultiplied)
    {
        if (source is null || weapon is null) return;
        var attacker = source.RefKey;
        Deliver(attacker, weapon, () => Against(combat, source));
    }

    private static HitEffect Against(ActorCombat combat, ActorIdentity source)
    {
        var attacker = source.RefKey;
        var byPlayer = source.Kind == ActorKind.Player;
        var victim = combat.Identity.RefKey;
        var puppet = combat.GetParent() as Node3D;
        var target = new ActorStateTarget(combat.State, amount => combat.State.Damage(amount, attacker, null, byPlayer), () => GodotObject.IsInstanceValid(combat));
        var profile = ActorResistance.ProfileFor(combat.State, combat.Identity.NpcKey, ActorCombat.ResistanceReader ?? (_ => null));
        var subject = Subject(victim) with
        {
            HealthFraction = who => who == victim && combat.State.Health is { } health && combat.State.MaxHealth is { } max && max > 0 ? health / max : null,
            HasKeyword = (who, keyword) => who == victim && puppet is not null && FurnitureClipSource.ActorKeywords(puppet) is { } keywords ? keywords.Contains(keyword) : null,
        };
        return new HitEffect(target, attacker, subject)
        {
            Mitigate = (type, amount) => DamageResistanceCurve.Mitigate(amount, type, profile, ActorResistance.MitigationSettings),
            DamageActorValue = DamageActorValue,
            RestoreActorValue = RestoreActorValue,
            OnSpecialEffect = ev => ApplyNpcSpecialEffect(ev, combat),
            Presentation = MagicEffectPresentationHost.Current,
        };
    }

    private static void Deliver(string attacker, string weapon, Func<HitEffect> against)
    {
        var byPlayer = attacker == PlayerIdentity.PlayerRefKey;
        if (byPlayer && (weapon != _weapons?.WeaponKey || _weapons.Weapon is not { Links.Enchantments.Count: > 0 })) return;
        Read("on-hit effect", records =>
        {
            var reader = Reader(records, "on-hit effect");
            var enchantments = byPlayer ? _weapons!.Weapon!.Links.Enchantments : NpcEnchantments(reader, attacker, weapon);
            if (enchantments.Count == 0) return;
            if (Runtime() is { } runtime) PapyrusActorServiceWiring.SettleSpellTime(runtime.ActiveMagicEffects);
            var hit = against();
            foreach (var enchantment in enchantments)
                HitEffects.Apply(Applier, reader, enchantment, RadicleEffectConditions.Read(records, enchantment), hit);
        });
    }

    internal static IReadOnlyList<string>? ModsAtLaunch(string? shooter, string? weapon) =>
        shooter is null || weapon is null || shooter == PlayerIdentity.PlayerRefKey ? null : ModsOf(shooter, weapon);

    internal static bool LandAsLaunched(string? shooter, string? weapon, IReadOnlyList<string>? mods, Func<bool> land)
    {
        var previous = _landing;
        _landing = shooter is null || weapon is null || mods is null ? null : (shooter, weapon, mods);
        try { return land(); }
        finally { _landing = previous; }
    }

    private static IReadOnlyList<string> HitModsOf(string attacker, string weapon) =>
        _landing is { } shot && string.Equals(shot.Shooter, attacker, StringComparison.OrdinalIgnoreCase) && string.Equals(shot.Weapon, weapon, StringComparison.OrdinalIgnoreCase)
            ? shot.Mods
            : ModsOf(attacker, weapon);

    internal static IReadOnlyList<string> ModsOf(string attacker, string weapon)
    {
        var state = ContainerLedger.Current.Find(attacker)?.Entries.FirstOrDefault(entry => string.Equals(entry.Id, weapon, StringComparison.OrdinalIgnoreCase))?.State
            ?? ContainerLedger.Current.DefaultState?.Invoke(weapon);
        var scripted = Runtime()?.Session?.ObjectMods?.ModsOf(attacker, weapon) ?? [];
        return (state?.Mods ?? []).Union(scripted, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static IReadOnlyList<string> NpcEnchantments(RadicleRecordReader reader, string attacker, string weapon)
    {
        var mods = HitModsOf(attacker, weapon);
        return Services.WeaponRecords.Of(weapon) is { } info
            ? ObjectModMath.Apply(info, mods, PlayerWeaponRecords.ModRecords()).Links.Enchantments
            : EnchantmentsOf(reader, mods);
    }

    private static IReadOnlyList<string> EnchantmentsOf(RadicleRecordReader reader, IReadOnlyList<string> mods)
    {
        var enchantments = new List<string>();
        foreach (var row in mods.SelectMany(mod => reader.OmodProperties(mod) ?? []))
        {
            if (row.Property != WeaponProperty.Enchantments || row.FunctionType is not (0 or 2) || row.Form is not RadicleKey form) continue;
            if (row.FunctionType == 0) enchantments.Clear();
            enchantments.Add(form.ToString());
        }
        return enchantments.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static PapyrusRuntime? Runtime() =>
        OpenCommonwealth.Lighting.EnvironmentController.Active is { } environment ? PapyrusRuntime.Find(environment) : null;

    private static ConditionSubject Subject(string victim)
    {
        var runtime = Runtime();
        return PapyrusActorServiceWiring.Subject(victim, runtime?.ActiveMagicEffects, runtime?.Session?.Services?.ActorState);
    }

    private static void DamageActorValue(string actor, string value, double amount) =>
        Runtime()?.Session?.Services?.ActorState.DamageActorValue(actor, value, amount);

    private static void RestoreActorValue(string actor, string value, double amount) =>
        Runtime()?.Session?.Services?.ActorState.RestoreActorValue(actor, value, amount);

    internal static void ApplyPlayerSpecialEffect(MagicEffectActionEvent ev, PlayerController? player)
    {
        if (player is null || !GodotObject.IsInstanceValid(player)) return;
        if (PlayerSpecialHandlers.TryGetValue(ev.Archetype, out var handler))
            handler(ev, player);
    }

    internal static void ApplyNpcSpecialEffect(MagicEffectActionEvent ev, ActorCombat combat)
    {
        if (!GodotObject.IsInstanceValid(combat)) return;
        if (ev.Archetype == MagicEffectKind.Reanimate)
        {
            if (NpcSpecialHandlers.TryGetValue(ev.Archetype, out var reanimate)) reanimate(ev, combat);
            return;
        }
        if (combat.State.IsDead) return;
        if (NpcSpecialHandlers.TryGetValue(ev.Archetype, out var handler))
            handler(ev, combat);
    }

    private static Dictionary<MagicEffectKind, Action<MagicEffectActionEvent, PlayerController>> BuildPlayerSpecialHandlers() => new()
    {
        [MagicEffectKind.Stagger] = static (ev, player) =>
        {
            var magnitude = ev.Magnitude > 0 ? Math.Max(1, (int)Math.Round(ev.Magnitude)) : 2;
            player.ApplyExplosionKnockdown(magnitude, ActorCombatPuppet.Knockback());
        },
        [MagicEffectKind.Paralysis] = static (ev, player) =>
        {
            var duration = ev.DurationSeconds > 0 ? ev.DurationSeconds : DefaultParalysisDurationSeconds;
            _playerParalysisRemaining = Math.Max(_playerParalysisRemaining, duration);
            TrackPlayerStateOwner(ev);
            var magnitude = ev.Magnitude > 0 ? Math.Max(1, (int)Math.Round(ev.Magnitude)) : 2;
            player.ApplyExplosionKnockdown(magnitude, ActorCombatPuppet.Knockback());
        },
        [MagicEffectKind.SpawnHazard] = static (ev, player) =>
        {
            if (ev.AssociatedItemKey is { Length: > 0 } hazardKey)
                Runtime()?.Hazards.PlaceAtPosition(PlayerIdentity.PlayerRefKey, null, hazardKey, player.GlobalPosition, ev.Source);
        },
        [MagicEffectKind.SummonCreature] = static (ev, player) =>
        {
            if (ev.AssociatedItemKey is { Length: > 0 } actorKey)
                SummonActorNear(actorKey, player, ev.DurationSeconds);
        },
        [MagicEffectKind.SlowTime] = static (ev, _) =>
        {
            var duration = ev.DurationSeconds > 0 ? ev.DurationSeconds : 10.0;
            if (NetSessionController.Active is { IsNetworked: true })
            {
                // In multiplayer, replace global Engine.TimeScale slow-down (Jet, Psychojet, Nerd Rage)
                // with real-time combat buffs so one player never slows down the rest of the party.
                var buff = OpenCommonwealth.Net.Session.MultiplayerChemBuffCalculator.ConvertSlowMoChemForMultiplayer(
                    ev.Source ?? "Jet", duration, isMultiplayer: true);
                if (buff is not null)
                {
                    _activeMpChemBuff = buff;
                    _mpChemBuffRemaining = Math.Max(_mpChemBuffRemaining, buff.DurationSeconds);
                }
                TrackPlayerStateOwner(ev);
                return;
            }
            if (_slowTimeRemaining <= 0) _slowTimeSavedScale = Engine.TimeScale > 0 ? Engine.TimeScale : 1.0;
            var factor = ev.Magnitude > 0 && ev.Magnitude < 1.0 ? ev.Magnitude : 0.35;
            Engine.TimeScale = Math.Clamp(factor, 0.1, 1.0);
            _slowTimeRemaining = Math.Max(_slowTimeRemaining, duration);
            TrackPlayerStateOwner(ev);
        },
        [MagicEffectKind.Chameleon] = static (ev, _) =>
        {
            _chameleonStrength = Math.Clamp(ev.Magnitude > 0 ? ev.Magnitude : 50.0, 0.0, 100.0);
            _chameleonRemaining = Math.Max(_chameleonRemaining, ev.DurationSeconds > 0 ? ev.DurationSeconds : 30.0);
            TrackPlayerStateOwner(ev);
        },
        [MagicEffectKind.NightEye] = static (ev, _) =>
        {
            _nightEyeRemaining = Math.Max(_nightEyeRemaining, ev.DurationSeconds > 0 ? ev.DurationSeconds : 30.0);
            TrackPlayerStateOwner(ev);
        },
        [MagicEffectKind.DetectLife] = static (ev, _) =>
        {
            _detectLifeRemaining = Math.Max(_detectLifeRemaining, ev.DurationSeconds > 0 ? ev.DurationSeconds : 30.0);
            TrackPlayerStateOwner(ev);
            SyncDetectLifeHighlights();
        },
        [MagicEffectKind.Light] = static (ev, player) =>
        {
            RemoveMagicLight();
            var range = ev.Magnitude > 0 ? Math.Clamp((float)ev.Magnitude, 3f, 25f) : 10f;
            _magicLight = new OmniLight3D { Name = "MagicLight", LightColor = new Color(0.9f, 0.95f, 1f), OmniRange = range, LightEnergy = 1.6f, Position = Vector3.Up * 1.6f };
            player.AddChild(_magicLight);
            _lightRemaining = ev.DurationSeconds > 0 ? ev.DurationSeconds : 60.0;
            TrackPlayerStateOwner(ev);
        },
        [MagicEffectKind.Cloak] = static (ev, _) =>
        {
            _cloakSource = ev.Source;
            _cloakMagnitude = ev.Magnitude > 0 ? ev.Magnitude : 5.0;
            _cloakRemaining = Math.Max(_cloakRemaining, ev.DurationSeconds > 0 ? ev.DurationSeconds : 30.0);
            TrackPlayerStateOwner(ev);
        },
        [MagicEffectKind.Dispel] = static (_, _) =>
        {
            Runtime()?.ActiveMagicEffects.DispelAll(PlayerIdentity.PlayerRefKey, _ => true);
            ClearSpecialStates();
            if (PlayerHealth.Current is { } vitals)
            {
                var active = vitals.Buffs
                    .Where(b => !string.IsNullOrWhiteSpace(b.Source) && b.Source.StartsWith(PlayerVitalsEffectsBridge.ActiveSourcePrefix, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(b.Effect))
                    .Select(b => (Source: b.Source!, Effect: b.Effect!))
                    .ToArray();
                foreach (var (source, effect) in active)
                    vitals.DispelFrom(source, effect);
            }
        },
        [MagicEffectKind.Absorb] = static (ev, _) =>
        {
            var amount = ev.Magnitude > 0 ? ev.Magnitude : 0;
            if (amount <= 0) return;
            PlayerHealth.Current?.AddHealth(-amount);
        },
    };

    private static Dictionary<MagicEffectKind, Action<MagicEffectActionEvent, ActorCombat>> BuildNpcSpecialHandlers() => new()
    {
        [MagicEffectKind.Stagger] = static (ev, combat) =>
        {
            var magnitude = ev.Magnitude > 0 ? Math.Max(1, (int)Math.Round(ev.Magnitude)) : 2;
            combat.State.UseKnockbackSettings(ActorCombatPuppet.Knockback());
            combat.State.ApplyMagnitude(magnitude);
        },
        [MagicEffectKind.Paralysis] = static (ev, combat) =>
        {
            var duration = ev.DurationSeconds > 0 ? ev.DurationSeconds : DefaultParalysisDurationSeconds;
            combat.State.SetParalyzed(true);
            ParalyzedNpcRemaining[combat.Identity.RefKey] = ParalyzedNpcRemaining.TryGetValue(combat.Identity.RefKey, out var existing)
                ? Math.Max(existing, duration)
                : duration;
            var magnitude = ev.Magnitude > 0 ? Math.Max(1, (int)Math.Round(ev.Magnitude)) : 2;
            combat.State.UseKnockbackSettings(ActorCombatPuppet.Knockback());
            combat.State.ApplyMagnitude(magnitude);
        },
        [MagicEffectKind.SpawnHazard] = static (ev, combat) =>
        {
            if (ev.AssociatedItemKey is { Length: > 0 } hazardKey && combat.GetParent() is Node3D node && GodotObject.IsInstanceValid(node))
                Runtime()?.Hazards.PlaceAtPosition(combat.Identity.RefKey, null, hazardKey, node.GlobalPosition, ev.Source);
        },
        [MagicEffectKind.Absorb] = static (ev, combat) =>
        {
            var amount = ev.Magnitude > 0 ? ev.Magnitude : 0;
            if (amount <= 0) return;
            combat.State.Damage((float)amount, PlayerIdentity.PlayerRefKey, null, fromPlayer: true);
            PlayerHealth.Current?.AddHealth(amount);
        },
        [MagicEffectKind.Dispel] = static (_, combat) =>
            Runtime()?.ActiveMagicEffects.DispelAll(combat.Identity.RefKey, _ => true),
        [MagicEffectKind.Frenzy] = static (ev, combat) =>
        {
            ApplyTempActorValue(combat.Identity.RefKey, "Aggression", 3.0, ev.DurationSeconds);
            var target = ActorRegistry.Npcs().FirstOrDefault(a => !string.Equals(a.RefKey, combat.Identity.RefKey, StringComparison.OrdinalIgnoreCase) && GodotObject.IsInstanceValid(a.Node))?.RefKey
                ?? PlayerIdentity.PlayerRefKey;
            PapyrusCombatHost.CreateControl().StartCombat(combat.Identity.RefKey, target);
        },
        [MagicEffectKind.Calm] = static (ev, combat) =>
        {
            ApplyTempActorValue(combat.Identity.RefKey, "Aggression", 0.0, ev.DurationSeconds);
            PapyrusCombatHost.CreateControl().StopCombat(combat.Identity.RefKey);
        },
        [MagicEffectKind.Demoralize] = static (ev, combat) =>
        {
            ApplyTempActorValue(combat.Identity.RefKey, "Confidence", 0.0, ev.DurationSeconds);
            combat.State.ApplyMagnitude(2);
        },
        [MagicEffectKind.Rally] = static (ev, combat) =>
        {
            ApplyTempActorValue(combat.Identity.RefKey, "Confidence", 4.0, ev.DurationSeconds);
            if (ev.Magnitude > 0) combat.State.Heal((float)ev.Magnitude);
        },
        [MagicEffectKind.Reanimate] = static (_, combat) =>
        {
            if (!combat.State.IsDead) return;
            combat.State.RestoreAlive();
            if (combat.State.MaxHealth is { } max && max > 0) combat.State.Heal(max * 0.5f);
            PapyrusCombatHost.CreateControl().Resurrect(combat.Identity.RefKey);
        },
        [MagicEffectKind.CommandSummoned] = static (ev, combat) =>
        {
            var refKey = combat.Identity.RefKey;
            var rt = Runtime();
            var duration = ev.DurationSeconds > 0 ? ev.DurationSeconds : DefaultEmotionDurationSeconds;
            if (!CommandedSummons.ContainsKey(refKey))
            {
                var wasTeammate = rt?.Teammates.IsTeammate(refKey) == true;
                CommandedSummons[refKey] = new CommandedSummonEntry { Runtime = rt, WasTeammate = wasTeammate, RemainingSeconds = duration };
            }
            else
            {
                CommandedSummons[refKey].RemainingSeconds = Math.Max(CommandedSummons[refKey].RemainingSeconds, duration);
            }
            rt?.Teammates.Set(refKey, true);
            PapyrusCombatHost.CreateControl().StopCombat(refKey);
        },
        [MagicEffectKind.SummonCreature] = static (ev, combat) =>
        {
            if (ev.AssociatedItemKey is { Length: > 0 } actorKey && combat.GetParent() is Node3D node && GodotObject.IsInstanceValid(node))
                SummonActorNear(actorKey, node, ev.DurationSeconds);
        },
    };

    private static RadicleRecordReader Reader(RecordSource records, string what) =>
        new(records) { OnFailure = ex => GD.PushWarning($"[Legendary] {what} read failed: {ex.Message}") };

    private static bool Read(string what, Action<RecordSource> read) =>
        PlayRecordAccess.TryReadRecords(read, ex => WarnUnread(what, ex));

    private static void WarnUnread(string what, Exception ex) =>
        GD.PushWarning($"[Legendary] {what} unread: {ex.Message}");
}
