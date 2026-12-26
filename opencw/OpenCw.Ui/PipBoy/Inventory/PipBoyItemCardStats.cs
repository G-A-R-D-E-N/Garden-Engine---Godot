namespace OpenCommonwealth.Services.Ui.PipBoy;

using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Combat;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Trade;
using OmodPropertyEntry = global::Radicle.Interop.OmodPropertyEntry;
using OmodValueType = global::Radicle.Interop.OmodValueType;

public readonly record struct ItemCardInput(
    string Id,
    ItemState? State = null,
    IObjectModRecords? Mods = null,
    Func<string, int>? StockCount = null);

public static class PipBoyItemCardStats
{
    public const string EnergyDamageStat = "Energy damage";
    public const string RadiationDamageStat = "Radiation damage";
    public const string PoisonDamageStat = "Poison damage";
    public const string FireRateStat = "Fire rate";
    public const string RangeStat = "Range";
    public const string AccuracyStat = "Accuracy";
    public const string SpeedStat = "Speed";
    public const string EnergyResistStat = "Energy resist";
    public const string RadiationResistStat = "Radiation resist";
    public const string PoisonResistStat = "Poison resist";
    public const string HealthStat = "Health";
    public const string ChargeStat = "Charge";
    public const string EnergyKind = "Energy";
    public const string RadiationKind = "Radiation";
    public const string PoisonKind = "Poison";

    public const string WeaponAmmoPath = "WEAP\\Ammo";
    public const string WeaponAnimationTypePath = "WEAP\\AnimationType";
    public const string WeaponMeleeSpeedPath = "WEAP\\MeleeSpeed";
    public const string WeaponSpeedPath = "WEAP\\Speed";
    public const string WeaponAttackDelayPath = "WEAP\\AttackDelay";
    public const string WeaponFireSecondsPath = "WEAP\\AnimationFireSeconds";
    public const string WeaponAttackSecondsPath = "WEAP\\AnimationAttackSeconds";
    public const string WeaponFullPowerSecondsPath = "WEAP\\FullPowerSeconds";
    public const string WeaponBoltSecondsPath = "WEAP\\BoltAnimationSeconds";
    public const string WeaponFlagsPath = "WEAP\\Flags";
    public const string WeaponMinRangePath = "WEAP\\MinRange";
    public const string WeaponMaxRangePath = "WEAP\\MaxRange";
    public const string WeaponAccuracyBonusPath = "WEAP\\AccuracyBonus";
    public const string WeaponAimModelPath = "WEAP\\AimModel";
    public const string WeaponZoomPath = "WEAP\\Zoom";
    public const string AmmoShortNamePath = "AMMO\\ShortName";
    public const string AmmoNamePath = "AMMO\\Name";
    public const string AmmoFlagsPath = "AMMO\\Flags";
    public const string AmmoDamagePath = "AMMO\\Damage";
    public const string AmmoHealthPath = "AMMO\\Health";
    public const string ArmorHealthPath = "ARMO\\Health";
    public const string AimMinConePath = "AMDL\\ConeOfFireMinAngle";
    public const string AimMaxConePath = "AMDL\\ConeOfFireMaxAngle";
    public const string AimIronSightsMultPath = "AMDL\\ConeOfFireIronSightsMult";
    public const string AimRecoilMinPath = "AMDL\\RecoilMinPerShot";
    public const string AimRecoilMaxPath = "AMDL\\RecoilMaxPerShot";
    public const string AimRunawayShotsPath = "AMDL\\RunawayRecoilShots";
    public const string ZoomFovMultPath = "ZOOM\\FOVMultiplier";

    public const string DispRoFMultSetting = "fDispRoFMult";
    public const string DispRangeMaxMultSetting = "fDispRangeMaxRangeMult";
    public const string DispRangeMinMultSetting = "fDispRangeMinRangeMult";
    public const string AccuracyConeMinSetting = "fWeaponAccuracyConeOfFireNormalizationMin";
    public const string AccuracyConeMaxSetting = "fWeaponAccuracyConeOfFireNormalizationMax";
    public const string AccuracyConeWeightSetting = "fWeaponAccuracyConeOfFireWeight";
    public const string AccuracyRecoilMinSetting = "fWeaponAccuracyRecoilNormalizationMin";
    public const string AccuracyRecoilMaxSetting = "fWeaponAccuracyRecoilNormalizationMax";
    public const string AccuracyRecoilWeightSetting = "fWeaponAccuracyRecoilWeight";
    public const string AccuracyFovMinSetting = "fWeaponAccuracyFOVNormalizationMin";
    public const string AccuracyFovMaxSetting = "fWeaponAccuracyFOVNormalizationMax";
    public const string AccuracyFovWeightSetting = "fWeaponAccuracyFOVWeight";
    public const string VatsMeleeChanceSetting = "fVATSMeleeChanceToHit";

    private const ushort OmodMinRangeProperty = 2;
    private const ushort OmodAttackDelayProperty = 4;
    private const ushort OmodAimMinConeProperty = 33;
    private const ushort OmodAimMaxConeProperty = 34;
    private const ushort OmodAimRecoilMaxProperty = 41;
    private const ushort OmodAimRecoilMinProperty = 42;
    private const ushort OmodAimRunawayShotsProperty = 44;
    private const ushort OmodAimIronSightsProperty = 47;
    private const ushort OmodFireSecondsProperty = 50;
    private const ushort OmodAccuracyBonusProperty = 78;
    private const ushort OmodBoltActionProperty = 81;
    private const ushort OmodChargeAttackProperty = 93;
    private const ushort OmodArmorHealthProperty = 11;

    private const uint ChargingAttackFlag = 1u << 3;
    private const uint AutomaticFlag = 1u << 15;
    private const uint BoltActionFlag = 1u << 22;
    private const uint AmmoNonPlayableFlag = 1u << 1;

    private static readonly string[] MeleeSpeedLabels = ["Very Slow", "Slow", "Medium", "Fast", "Very Fast"];

    private readonly record struct NormBand(double Min, double Max, double Weight);

    private readonly record struct AccuracyGmsts(NormBand Cone, NormBand Recoil, NormBand Fov);

    public static IReadOnlyList<ItemStat>? Build(string? signature, IRecordReader? reader, ItemCardInput input)
    {
        if (reader is null || string.IsNullOrWhiteSpace(input.Id))
            return null;
        return signature switch
        {
            "WEAP" => WeaponStats(reader, input),
            "ARMO" => ArmorStats(reader, input),
            "AMMO" => AmmoStats(reader, input),
            "MISC" => MiscStats(reader, input.Id),
            _ => null,
        };
    }

    public static IReadOnlyList<DamageTotal>? WeaponDamageTotals(IRecordReader? reader, ItemCardInput input)
    {
        if (reader is null || string.IsNullOrWhiteSpace(input.Id))
            return null;
        var rows = WeaponModRows(input);
        var melee = IsMeleeWeapon(reader, input.Id);
        var channels = WeaponDamageByType(reader, input.Id, rows, melee);
        if (channels.Count == 0)
            return null;
        var totals = new List<DamageTotal>(channels.Count);
        foreach (var (type, amount) in channels)
            totals.Add(new DamageTotal(DamageKindOf(type), amount));
        return totals;
    }

    public static IReadOnlyList<DamageTotal>? ArmorResistTotals(PlayerEquipment? equipment, IRecordReader? reader)
    {
        if (equipment is null || reader is null)
            return null;
        double ballistic = 0;
        double energy = 0;
        double radiation = 0;
        double poison = 0;
        foreach (var worn in equipment.Armor)
        {
            var profile = ArmorProfile(reader, worn.Id, worn.State);
            ballistic += profile.Ballistic;
            energy += profile.Energy;
            radiation += profile.Radiation;
            poison += profile.Poison;
        }
        var totals = new List<DamageTotal>(4) { new(PlayerInventoryItems.PhysicalKind, ballistic) };
        if (energy > 0) totals.Add(new DamageTotal(EnergyKind, energy));
        if (radiation > 0) totals.Add(new DamageTotal(RadiationKind, radiation));
        if (poison > 0) totals.Add(new DamageTotal(PoisonKind, poison));
        return totals;
    }

    public static string MeleeSpeedLabel(int speedIndex) =>
        MeleeSpeedLabels[Math.Clamp(speedIndex, 0, MeleeSpeedLabels.Length - 1)];

    public static double? ComputeAccuracyScore(IRecordReader reader, string weaponId, IReadOnlyList<OmodPropertyEntry> rows, double attacksPerSecond)
    {
        var aimId = EffectiveFormLink(Link(reader, weaponId, WeaponAimModelPath), rows, WeaponProperty.AimModel);
        if (aimId is null)
            return IsMeleeWeapon(reader, weaponId) ? GmstFloat(reader, VatsMeleeChanceSetting) : null;
        if (ReadAccuracyGmsts(reader) is not { } gmst)
            return null;
        var minCone = FoldProperty(Number(reader, aimId, AimMinConePath) ?? 0, rows, OmodAimMinConeProperty, WeaponProperty.AimModelMinConeDegrees);
        var maxCone = FoldProperty(Number(reader, aimId, AimMaxConePath) ?? 0, rows, OmodAimMaxConeProperty, WeaponProperty.AimModelMaxConeDegrees);
        var ironSights = FoldProperty(Number(reader, aimId, AimIronSightsMultPath) ?? 1, rows, OmodAimIronSightsProperty, WeaponProperty.AimModelConeIronSightsMult);
        var coneScore = 1.0 - Normalize((minCone + maxCone) * ironSights, gmst.Cone.Min, gmst.Cone.Max);
        var minRecoil = FoldProperty(Number(reader, aimId, AimRecoilMinPath) ?? 0, rows, OmodAimRecoilMinProperty);
        var maxRecoil = FoldProperty(Number(reader, aimId, AimRecoilMaxPath) ?? 0, rows, OmodAimRecoilMaxProperty);
        var runaway = FoldProperty(Number(reader, aimId, AimRunawayShotsPath) ?? 0, rows, OmodAimRunawayShotsProperty);
        var recoil = (maxRecoil + minRecoil) * attacksPerSecond / (runaway > 0 ? runaway : 1.0);
        var recoilScore = 1.0 - Normalize(recoil, gmst.Recoil.Min, gmst.Recoil.Max);
        var zoomId = EffectiveFormLink(Link(reader, weaponId, WeaponZoomPath), rows, WeaponProperty.ZoomData);
        var zoomFov = zoomId is not null && Number(reader, zoomId, ZoomFovMultPath) is { } fov ? fov : 1.0;
        var fovMult = FoldProperty(zoomFov, rows, WeaponProperty.FovMult);
        var fovScore = Normalize(fovMult, gmst.Fov.Min, gmst.Fov.Max);
        var bonus = FoldProperty(Number(reader, weaponId, WeaponAccuracyBonusPath) ?? 0, rows, OmodAccuracyBonusProperty);
        return gmst.Cone.Weight * coneScore + gmst.Recoil.Weight * recoilScore + gmst.Fov.Weight * fovScore + bonus * 0.01;
    }

    private static IReadOnlyList<ItemStat>? WeaponStats(IRecordReader reader, ItemCardInput input)
    {
        var rows = WeaponModRows(input);
        var melee = IsMeleeWeapon(reader, input.Id);
        var stats = new List<ItemStat>(8);
        foreach (var (type, amount) in WeaponDamageByType(reader, input.Id, rows, melee))
            stats.Add(new ItemStat(DamageStatOf(type), amount));
        if (AmmoStat(reader, input, rows) is { } ammoStat)
            stats.Add(ammoStat);
        if (melee)
        {
            var speedIndex = MeleeSpeedIndex(reader, input.Id);
            stats.Add(new ItemStat(SpeedStat, speedIndex, true, MeleeSpeedLabel(speedIndex)));
        }
        else
        {
            AddRangedStats(reader, input.Id, rows, stats);
        }
        return stats.Count > 0 ? stats : null;
    }

    private static void AddRangedStats(IRecordReader reader, string weaponId, IReadOnlyList<OmodPropertyEntry> rows, List<ItemStat> stats)
    {
        var aps = AttacksPerSecond(reader, weaponId, rows);
        if (aps > 0 && GmstFloat(reader, DispRoFMultSetting) is { } rofMult)
            stats.Add(new ItemStat(FireRateStat, aps * rofMult));
        if (DisplayRange(reader, weaponId, rows) is { } range)
            stats.Add(new ItemStat(RangeStat, range));
        if (ComputeAccuracyScore(reader, weaponId, rows, aps) is { } score)
            stats.Add(new ItemStat(AccuracyStat, score * 100.0));
    }

    private static ItemStat? AmmoStat(IRecordReader reader, ItemCardInput input, IReadOnlyList<OmodPropertyEntry> rows)
    {
        var ammoId = EffectiveFormLink(Link(reader, input.Id, WeaponAmmoPath), rows, WeaponProperty.Ammo);
        if (ammoId is null)
            return null;
        if (UInt(reader, ammoId, AmmoFlagsPath) is { } flags && (flags & AmmoNonPlayableFlag) != 0)
            return null;
        var label = NonEmpty(reader.Text(ammoId, AmmoShortNamePath))
            ?? NonEmpty(reader.Scalar(ammoId, AmmoShortNamePath))
            ?? NonEmpty(reader.Name(ammoId))
            ?? NonEmpty(reader.Text(ammoId, AmmoNamePath));
        if (label is null)
            return null;
        var count = input.StockCount?.Invoke(ammoId) ?? 0;
        return new ItemStat(label, count) { Text = count.ToString(CultureInfo.InvariantCulture) };
    }

    private static List<(DamageType Type, double Amount)> WeaponDamageByType(
        IRecordReader reader,
        string weaponId,
        IReadOnlyList<OmodPropertyEntry> rows,
        bool melee)
    {
        var baseDamage = Number(reader, weaponId, PlayerInventoryItems.WeaponDamagePath);
        double ballistic = baseDamage is { } raw ? ObjectModMath.Fold(raw, rows, WeaponProperty.AttackDamage) : 0;
        if (!melee && baseDamage is not null)
        {
            var ammoId = EffectiveFormLink(Link(reader, weaponId, WeaponAmmoPath), rows, WeaponProperty.Ammo);
            if (ammoId is not null && Number(reader, ammoId, AmmoDamagePath) is { } ammoDamage && ammoDamage > 0)
                ballistic += ammoDamage;
        }
        var typed = FoldTypedWeaponDamage(WeaponDamageChannels.Read(reader, weaponId), rows);
        var typeMap = typed.Count > 0 ? WeaponDamageChannels.Types(reader) : null;
        var byType = new Dictionary<DamageType, double>();
        if (baseDamage is not null)
            byType[DamageType.Ballistic] = ballistic;
        foreach (var entry in typed)
        {
            var kind = ResolveDamageType(reader, entry.TypeKey, typeMap);
            byType[kind] = byType.GetValueOrDefault(kind) + entry.Amount;
        }
        return OrderedDamageChannels(byType, baseDamage is not null);
    }

    private static List<(DamageType Type, double Amount)> OrderedDamageChannels(Dictionary<DamageType, double> byType, bool includeZeroBallistic)
    {
        var result = new List<(DamageType, double)>(4);
        if (byType.TryGetValue(DamageType.Ballistic, out var ballistic) && (ballistic > 0 || includeZeroBallistic))
            result.Add((DamageType.Ballistic, ballistic));
        if (byType.TryGetValue(DamageType.Energy, out var energy) && energy > 0)
            result.Add((DamageType.Energy, energy));
        if (byType.TryGetValue(DamageType.Radiation, out var radiation) && radiation > 0)
            result.Add((DamageType.Radiation, radiation));
        if (byType.TryGetValue(DamageType.Poison, out var poison) && poison > 0)
            result.Add((DamageType.Poison, poison));
        return result;
    }

    private static IReadOnlyList<WeaponTypedDamage> FoldTypedWeaponDamage(
        IReadOnlyList<WeaponTypedDamage> baseTyped,
        IReadOnlyList<OmodPropertyEntry> rows)
    {
        if (rows.Count == 0)
            return baseTyped;
        Dictionary<string, double>? baseTotals = null;
        Dictionary<string, double>? totals = null;
        foreach (var row in rows)
        {
            if (row.Property != WeaponDamageChannels.DamageTypeValuesProperty || row.Value1Form is not { } form)
                continue;
            if (totals is null)
            {
                baseTotals = baseTyped.GroupBy(entry => entry.TypeKey, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.Sum(entry => entry.Amount), StringComparer.OrdinalIgnoreCase);
                totals = new Dictionary<string, double>(baseTotals, StringComparer.OrdinalIgnoreCase);
            }
            var key = RecordKey.Format(form);
            var current = totals.GetValueOrDefault(key);
            var baseAmount = baseTotals!.GetValueOrDefault(key);
            totals[key] = ObjectModMath.ApplyNumeric(current, baseAmount, row);
        }
        return totals is null
            ? baseTyped
            : totals.Where(pair => pair.Value > 0).Select(pair => new WeaponTypedDamage(pair.Key, pair.Value)).ToList();
    }

    private static DamageType ResolveDamageType(IRecordReader reader, string typeKey, IReadOnlyDictionary<string, DamageType>? map)
    {
        if (map is not null && map.TryGetValue(typeKey, out var mapped))
            return mapped;
        var label = reader.EditorId(typeKey) ?? typeKey;
        if (label.Contains("energy", StringComparison.OrdinalIgnoreCase)) return DamageType.Energy;
        if (label.Contains("rad", StringComparison.OrdinalIgnoreCase)) return DamageType.Radiation;
        if (label.Contains("poison", StringComparison.OrdinalIgnoreCase)) return DamageType.Poison;
        return DamageType.Ballistic;
    }

    private static double AttacksPerSecond(IRecordReader reader, string weaponId, IReadOnlyList<OmodPropertyEntry> rows)
    {
        var rawSpeed = Number(reader, weaponId, WeaponSpeedPath) ?? 0;
        var speed = FoldProperty(rawSpeed > 0 ? rawSpeed : 1.0, rows, WeaponProperty.Speed);
        if (speed <= 0)
            speed = 1.0;
        var flags = UInt(reader, weaponId, WeaponFlagsPath) ?? 0u;
        var boltAction = FoldBool((flags & BoltActionFlag) != 0, rows, OmodBoltActionProperty);
        var charging = FoldBool((flags & ChargingAttackFlag) != 0, rows, OmodChargeAttackProperty);
        var automatic = FoldBool((flags & AutomaticFlag) != 0, rows, WeaponProperty.IsAutomatic);
        var attackDelay = FoldProperty(Number(reader, weaponId, WeaponAttackDelayPath) ?? 0, rows, OmodAttackDelayProperty);
        var fireSeconds = FoldProperty(Number(reader, weaponId, WeaponFireSecondsPath) ?? 0, rows, OmodFireSecondsProperty);
        var fullPower = Number(reader, weaponId, WeaponFullPowerSecondsPath) ?? 0;
        var boltSeconds = Number(reader, weaponId, WeaponBoltSecondsPath) ?? 0;
        var attackSeconds = Number(reader, weaponId, WeaponAttackSecondsPath) ?? 0;
        double period;
        if (boltAction && boltSeconds > 0)
            period = fireSeconds / speed + boltSeconds;
        else if (charging && fullPower > 0)
            period = fullPower / speed;
        else if (automatic && attackDelay <= 0 && fireSeconds > 0)
            period = fireSeconds / speed;
        else if (attackDelay > 0)
            period = attackDelay / speed;
        else if (fireSeconds > 0)
            period = fireSeconds / speed;
        else
            period = attackSeconds > 0 ? attackSeconds / speed : 0;
        return period > 0 ? 1.0 / period : 0;
    }

    private static double? DisplayRange(IRecordReader reader, string weaponId, IReadOnlyList<OmodPropertyEntry> rows)
    {
        var minRaw = Number(reader, weaponId, WeaponMinRangePath);
        var maxRaw = Number(reader, weaponId, WeaponMaxRangePath);
        if (minRaw is null && maxRaw is null)
            return null;
        if (GmstFloat(reader, DispRangeMaxMultSetting) is not { } maxMult
            || GmstFloat(reader, DispRangeMinMultSetting) is not { } minMult)
            return null;
        var minRange = FoldProperty(minRaw ?? 0, rows, OmodMinRangeProperty);
        var maxRange = FoldProperty(maxRaw ?? 0, rows, WeaponProperty.MaxRange);
        return maxMult * maxRange + minMult * minRange;
    }

    private static IReadOnlyList<ItemStat>? ArmorStats(IRecordReader reader, ItemCardInput input)
    {
        var profile = ArmorProfile(reader, input.Id, input.State);
        var hasRating = Number(reader, input.Id, PlayerInventoryItems.ArmorRatingPath) is not null;
        var stats = new List<ItemStat>(5);
        if (profile.Ballistic > 0 || hasRating)
            stats.Add(new ItemStat(PlayerInventoryItems.ResistStat, profile.Ballistic));
        if (profile.Energy > 0)
            stats.Add(new ItemStat(EnergyResistStat, profile.Energy));
        if (profile.Radiation > 0)
            stats.Add(new ItemStat(RadiationResistStat, profile.Radiation));
        if (profile.Poison > 0)
            stats.Add(new ItemStat(PoisonResistStat, profile.Poison));
        if (ArmorHealthStat(reader, input) is { } health)
            stats.Add(health);
        return stats.Count > 0 ? stats : null;
    }

    private static DamageResistanceProfile ArmorProfile(IRecordReader reader, string armorId, ItemState? state)
    {
        var profile = DamageResistanceRecords.OfArmor(reader, armorId, state?.Mods);
        if (profile.Ballistic == 0 && Number(reader, armorId, PlayerInventoryItems.ArmorRatingPath) is { } rating && rating > 0)
            profile = new DamageResistanceProfile(rating, profile.Energy, profile.Radiation, profile.Poison);
        return profile;
    }

    private static ItemStat? ArmorHealthStat(IRecordReader reader, ItemCardInput input)
    {
        if (Number(reader, input.Id, ArmorHealthPath) is not { } baseHealth || baseHealth <= 0)
            return null;
        var rows = ArmorModRows(reader, input);
        var maxHealth = FoldProperty(baseHealth, rows, OmodArmorHealthProperty);
        if (maxHealth <= 0)
            return null;
        var condition = Math.Clamp(input.State?.Condition ?? ItemState.FullCondition, 0.0, 1.0);
        var maxInt = (int)Math.Round(maxHealth, MidpointRounding.AwayFromZero);
        var currentInt = (int)Math.Round(maxHealth * condition, MidpointRounding.AwayFromZero);
        var display = string.Create(CultureInfo.InvariantCulture, $"{currentInt}/{maxInt}");
        return new ItemStat(HealthStat, currentInt, true, display);
    }

    private static IReadOnlyList<ItemStat>? AmmoStats(IRecordReader reader, ItemCardInput input)
    {
        var hasCharge = (Number(reader, input.Id, AmmoHealthPath) is { } health && health > 0)
            || HasFusionCoreKeyword(reader, input.Id);
        if (!hasCharge)
            return null;
        var condition = Math.Clamp(input.State?.Condition ?? ItemState.FullCondition, 0.0, 1.0);
        var current = (int)Math.Round(condition * 100.0, MidpointRounding.AwayFromZero);
        var display = string.Create(CultureInfo.InvariantCulture, $"{current}/100");
        return [new ItemStat(ChargeStat, current, true, display)];
    }

    private static IReadOnlyList<ItemStat>? MiscStats(IRecordReader reader, string itemId) =>
        InventoryCategories.Components(reader, itemId) is { Count: > 0 } parts ? parts : null;

    private static bool HasFusionCoreKeyword(IRecordReader reader, string ammoId)
    {
        foreach (var keyword in reader.KeywordsOf(ammoId))
        {
            var editorId = reader.EditorId(keyword) ?? keyword;
            if (editorId.Contains("FusionCore", StringComparison.OrdinalIgnoreCase)
                || editorId.Contains("PowerArmorBattery", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsMeleeWeapon(IRecordReader reader, string weaponId)
    {
        if (Int(reader, weaponId, WeaponAnimationTypePath) is { } animType)
            return animType is >= -1 and <= 6;
        return Int(reader, weaponId, WeaponMeleeSpeedPath) is not null;
    }

    private static int MeleeSpeedIndex(IRecordReader reader, string weaponId) =>
        Math.Clamp(Int(reader, weaponId, WeaponMeleeSpeedPath) ?? 2, 0, MeleeSpeedLabels.Length - 1);

    private static AccuracyGmsts? ReadAccuracyGmsts(IRecordReader reader)
    {
        if (ReadBand(reader, AccuracyConeMinSetting, AccuracyConeMaxSetting, AccuracyConeWeightSetting) is not { } cone
            || ReadBand(reader, AccuracyRecoilMinSetting, AccuracyRecoilMaxSetting, AccuracyRecoilWeightSetting) is not { } recoil
            || ReadBand(reader, AccuracyFovMinSetting, AccuracyFovMaxSetting, AccuracyFovWeightSetting) is not { } fov)
            return null;
        return new AccuracyGmsts(cone, recoil, fov);
    }

    private static NormBand? ReadBand(IRecordReader reader, string minId, string maxId, string weightId) =>
        GmstFloat(reader, minId) is { } min && GmstFloat(reader, maxId) is { } max && GmstFloat(reader, weightId) is { } weight
            ? new NormBand(min, max, weight)
            : null;

    private static IReadOnlyList<OmodPropertyEntry> WeaponModRows(ItemCardInput input) =>
        input.State is { Mods.Count: > 0 } && input.Mods is not null
            ? ObjectModMath.RowsOf(input.State.Mods, input.Mods).ToArray()
            : [];

    private static IReadOnlyList<OmodPropertyEntry> ArmorModRows(IRecordReader reader, ItemCardInput input)
    {
        if (input.State is not { Mods.Count: > 0 })
            return [];
        var ordered = ObjectModMath.SortByPriority(input.State.Mods, mod =>
            input.Mods?.Mod(mod)?.Priority ?? DamageResistanceRecords.ReadOmodPriority(reader, mod));
        var rows = new List<OmodPropertyEntry>();
        foreach (var mod in ordered)
        {
            var entries = input.Mods?.Properties(mod) ?? reader.OmodProperties(mod);
            if (entries is { Count: > 0 })
                rows.AddRange(entries);
        }
        return rows;
    }

    private static double FoldProperty(double baseValue, IReadOnlyList<OmodPropertyEntry> rows, ushort property, ushort alternate = ushort.MaxValue)
    {
        var current = baseValue;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Property != property && row.Property != alternate)
                continue;
            current = ObjectModMath.ApplyNumeric(current, baseValue, row);
        }
        return current;
    }

    private static bool FoldBool(bool current, IReadOnlyList<OmodPropertyEntry> rows, ushort property)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Property != property || row.Kind != OmodValueType.Bool)
                continue;
            var on = row.BoolValue == true;
            current = row.FunctionType switch { 0 => on, 1 => current && on, 2 => current || on, _ => current };
        }
        return current;
    }

    private static string? EffectiveFormLink(string? baseLink, IReadOnlyList<OmodPropertyEntry> rows, ushort property)
    {
        var current = baseLink;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Property == property && row.FunctionType == 0 && row.Form is { } form)
                current = RecordKey.Format(form);
        }
        return current;
    }

    private static double? OmodNumeric(OmodPropertyEntry row) => row.Kind switch
    {
        OmodValueType.Int or OmodValueType.FormInt when row.IntValue is { } iv => iv,
        OmodValueType.Float or OmodValueType.FormFloat when row.FloatValue is { } fv && float.IsFinite(fv) => fv,
        _ => null,
    };

    private static double ApplyOmodMath(double current, double baseValue, OmodPropertyEntry row) =>
        ObjectModMath.ApplyNumeric(current, baseValue, row);

    private static double Normalize(double value, double min, double max) =>
        max > min ? Math.Clamp((value - min) / (max - min), 0.0, 1.0) : 0.0;

    private static double? GmstFloat(IRecordReader reader, string editorId) =>
        reader.FindEditorId(editorId, GmstSettings.Signature) is { } id ? Number(reader, id, GmstSettings.FloatPath) : null;

    private static double? Number(IRecordReader reader, string id, string path) =>
        double.TryParse(reader.Scalar(id, path), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value
            : null;

    private static int? Int(IRecordReader reader, string id, string path) =>
        int.TryParse(reader.Scalar(id, path), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    private static uint? UInt(IRecordReader reader, string id, string path) =>
        uint.TryParse(reader.Scalar(id, path), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    private static string? Link(IRecordReader reader, string id, string path) =>
        RecordRows.Link(reader, id, path);

    private static string? NonEmpty(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string DamageStatOf(DamageType type) => type switch
    {
        DamageType.Energy => EnergyDamageStat,
        DamageType.Radiation => RadiationDamageStat,
        DamageType.Poison => PoisonDamageStat,
        _ => PlayerInventoryItems.DamageStat,
    };

    private static string DamageKindOf(DamageType type) => type switch
    {
        DamageType.Energy => EnergyKind,
        DamageType.Radiation => RadiationKind,
        DamageType.Poison => PoisonKind,
        _ => PlayerInventoryItems.PhysicalKind,
    };
}
