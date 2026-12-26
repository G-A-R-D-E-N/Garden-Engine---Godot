using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Session;

public enum ExplosiveKind : byte
{
    FragGrenade = 0,
    Molotov = 1,
    PlasmaGrenade = 2,
    Rocket = 3,
    MiniNuke = 4,
    FragMine = 5,
    CryoMine = 6,
    PulseMine = 7,
}

public readonly record struct TrackedExplosive(
    uint ExplosiveId,
    ExplosiveKind Kind,
    PlayerId Owner,
    string WorldspaceKey,
    string? InteriorCellKey,
    EngineVector3 Position,
    EngineVector3 Velocity,
    float SplashRadiusMeters,
    float BaseDamage,
    bool IsPlacedMine,
    double SpawnedAtSeconds);

/// <summary>
/// Server-authoritative tracker for thrown/launched explosives and placed mines.
/// Enforces per-player mine caps, same-cell scoping, linear splash falloff, and
/// friendly-fire protection when PVP is disabled.
/// </summary>
public sealed class ProjectileAndExplosiveAuthority
{
    public const int DefaultMaxPlacedMinesPerPlayer = 6;

    private readonly object _gate = new();
    private readonly Dictionary<uint, TrackedExplosive> _explosives = new();
    private readonly Dictionary<PlayerId, LinkedList<uint>> _minesByOwner = new();
    private uint _nextExplosiveId = 1u;

    public ProjectileAndExplosiveAuthority(int maxPlacedMinesPerPlayer = DefaultMaxPlacedMinesPerPlayer)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxPlacedMinesPerPlayer, 0);
        MaxPlacedMinesPerPlayer = maxPlacedMinesPerPlayer;
    }

    public int MaxPlacedMinesPerPlayer { get; }

    public int ActiveCount
    {
        get
        {
            lock (_gate)
            {
                return _explosives.Count;
            }
        }
    }

    public TrackedExplosive SpawnProjectile(
        ExplosiveKind kind,
        PlayerId owner,
        string worldspaceKey,
        string? interiorCellKey,
        EngineVector3 position,
        EngineVector3 velocity,
        float splashRadiusMeters,
        float baseDamage,
        double spawnedAtSeconds)
    {
        return AddExplosive(
            kind,
            owner,
            worldspaceKey,
            interiorCellKey,
            position,
            velocity,
            splashRadiusMeters,
            baseDamage,
            isPlacedMine: false,
            spawnedAtSeconds);
    }

    public TrackedExplosive PlaceMine(
        ExplosiveKind kind,
        PlayerId owner,
        string worldspaceKey,
        string? interiorCellKey,
        EngineVector3 position,
        float splashRadiusMeters,
        float baseDamage,
        double spawnedAtSeconds)
    {
        return AddExplosive(
            kind,
            owner,
            worldspaceKey,
            interiorCellKey,
            position,
            EngineVector3.Zero,
            splashRadiusMeters,
            baseDamage,
            isPlacedMine: true,
            spawnedAtSeconds);
    }

    public static bool CanSplashDamageTarget(
        PlayerId attacker,
        PlayerId target,
        PvpMode pvpMode,
        bool allowSelfDamage = true)
    {
        if (attacker == target)
        {
            return allowSelfDamage;
        }

        return pvpMode != PvpMode.Off;
    }

    public IReadOnlyList<(PlayerId Target, float Damage)> EvaluateDetonation(
        uint explosiveId,
        EngineVector3 detonationPos,
        IReadOnlyList<(PlayerId Player, string WorldspaceKey, string? InteriorCellKey, EngineVector3 Position)> candidates,
        PvpMode pvpMode,
        bool allowSelfDamage = true)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        TrackedExplosive explosive;
        lock (_gate)
        {
            if (!_explosives.TryGetValue(explosiveId, out explosive))
            {
                return Array.Empty<(PlayerId Target, float Damage)>();
            }
        }

        if (explosive.SplashRadiusMeters <= 0f || explosive.BaseDamage <= 0f || candidates.Count == 0)
        {
            return Array.Empty<(PlayerId Target, float Damage)>();
        }

        var hits = new List<(PlayerId Target, float Damage)>();
        var radius = (double)explosive.SplashRadiusMeters;

        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (!candidate.Player.IsValid || string.IsNullOrWhiteSpace(candidate.WorldspaceKey))
            {
                continue;
            }

            if (!SameCell(
                    explosive.WorldspaceKey,
                    explosive.InteriorCellKey,
                    candidate.WorldspaceKey.Trim(),
                    NormalizeInteriorCell(candidate.InteriorCellKey)))
            {
                continue;
            }

            if (!CanSplashDamageTarget(explosive.Owner, candidate.Player, pvpMode, allowSelfDamage))
            {
                continue;
            }

            var distance = detonationPos.DistanceTo(candidate.Position);
            if (distance >= radius)
            {
                continue;
            }

            var falloff = distance <= 0.0 ? 1.0 : 1.0 - (distance / radius);
            var damage = (float)(explosive.BaseDamage * falloff);
            if (damage > 0f)
            {
                hits.Add((candidate.Player, damage));
            }
        }

        return hits.Count == 0 ? Array.Empty<(PlayerId Target, float Damage)>() : hits;
    }

    public bool TryGetExplosive(uint explosiveId, out TrackedExplosive explosive)
    {
        lock (_gate)
        {
            return _explosives.TryGetValue(explosiveId, out explosive);
        }
    }

    public bool RemoveExplosive(uint explosiveId)
    {
        lock (_gate)
        {
            if (!_explosives.Remove(explosiveId, out var removed))
            {
                return false;
            }

            if (removed.IsPlacedMine && _minesByOwner.TryGetValue(removed.Owner, out var mineList))
            {
                mineList.Remove(explosiveId);
                if (mineList.Count == 0)
                {
                    _minesByOwner.Remove(removed.Owner);
                }
            }

            return true;
        }
    }

    public int RemovePlayerMines(PlayerId owner)
    {
        lock (_gate)
        {
            if (!_minesByOwner.Remove(owner, out var mineList) || mineList.Count == 0)
            {
                return 0;
            }

            var count = 0;
            foreach (var mineId in mineList)
            {
                if (_explosives.Remove(mineId))
                {
                    count++;
                }
            }

            return count;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _explosives.Clear();
            _minesByOwner.Clear();
        }
    }

    private TrackedExplosive AddExplosive(
        ExplosiveKind kind,
        PlayerId owner,
        string worldspaceKey,
        string? interiorCellKey,
        EngineVector3 position,
        EngineVector3 velocity,
        float splashRadiusMeters,
        float baseDamage,
        bool isPlacedMine,
        double spawnedAtSeconds)
    {
        if (string.IsNullOrWhiteSpace(worldspaceKey))
        {
            throw new ArgumentException("Worldspace key must be non-empty.", nameof(worldspaceKey));
        }

        if (float.IsNaN(splashRadiusMeters) || float.IsInfinity(splashRadiusMeters) || splashRadiusMeters < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(splashRadiusMeters), "Splash radius must be finite and non-negative.");
        }

        if (float.IsNaN(baseDamage) || float.IsInfinity(baseDamage) || baseDamage < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(baseDamage), "Base damage must be finite and non-negative.");
        }

        var normalizedWorldspace = worldspaceKey.Trim();
        var normalizedInterior = NormalizeInteriorCell(interiorCellKey);

        lock (_gate)
        {
            if (isPlacedMine)
            {
                if (!_minesByOwner.TryGetValue(owner, out var mineList))
                {
                    mineList = new LinkedList<uint>();
                    _minesByOwner[owner] = mineList;
                }

                while (mineList.Count >= MaxPlacedMinesPerPlayer && mineList.First is { } oldestNode)
                {
                    var oldestId = oldestNode.Value;
                    mineList.RemoveFirst();
                    _explosives.Remove(oldestId);
                }
            }

            var id = _nextExplosiveId++;
            if (_nextExplosiveId == 0u)
            {
                _nextExplosiveId = 1u;
            }

            var explosive = new TrackedExplosive(
                id,
                kind,
                owner,
                normalizedWorldspace,
                normalizedInterior,
                position,
                velocity,
                splashRadiusMeters,
                baseDamage,
                isPlacedMine,
                spawnedAtSeconds);

            _explosives[id] = explosive;
            if (isPlacedMine)
            {
                _minesByOwner[owner].AddLast(id);
            }

            return explosive;
        }
    }

    private static string? NormalizeInteriorCell(string? interiorCellKey) =>
        string.IsNullOrWhiteSpace(interiorCellKey) ? null : interiorCellKey.Trim();

    private static bool SameCell(
        string worldspaceA,
        string? interiorA,
        string worldspaceB,
        string? interiorB) =>
        string.Equals(worldspaceA, worldspaceB, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(interiorA, interiorB, StringComparison.OrdinalIgnoreCase);
}
