using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Physics;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Gameplay;

internal sealed class RadiclePhysicsTables
{
    public static readonly RadiclePhysicsTables Empty = new(
        layerMatrix: null,
        layerFlags: null,
        materialBuoyancy: null,
        materialFlags: null);

    private static readonly object Sync = new();
    private static int _cachedSessionId = int.MinValue;
    private static RadiclePhysicsTables _cached = Empty;

    private readonly IReadOnlyDictionary<uint, CollisionLayerFlags>? _layerFlags;
    private readonly IReadOnlyDictionary<uint, float>? _materialBuoyancy;
    private readonly IReadOnlyDictionary<uint, uint>? _materialFlags;

    public CollisionLayerMatrix? LayerMatrix { get; }

    public bool IsLoaded => LayerMatrix is not null;

    internal RadiclePhysicsTables(
        CollisionLayerMatrix? layerMatrix,
        IReadOnlyDictionary<uint, CollisionLayerFlags>? layerFlags,
        IReadOnlyDictionary<uint, float>? materialBuoyancy,
        IReadOnlyDictionary<uint, uint>? materialFlags)
    {
        LayerMatrix = layerMatrix;
        _layerFlags = layerFlags;
        _materialBuoyancy = materialBuoyancy;
        _materialFlags = materialFlags;
    }

    public static RadiclePhysicsTables Current
    {
        get
        {
            if (!GameLoader.HasLoadOrder) return Empty;
            int sessionId = GameLoader.SessionId;
            var env = GameLoader.Environment;
            if (env is null) return Empty;
            lock (Sync)
            {
                if (_cachedSessionId == sessionId)
                    return _cached;

                var loaded = TryLoadFromEnvironment(env);
                _cached = loaded;
                _cachedSessionId = sessionId;
                return loaded;
            }
        }
    }

    public CollisionLayerFlags? GetLayerFlags(uint layer) =>
        _layerFlags is not null && _layerFlags.TryGetValue(layer, out var flags) ? flags : null;

    public uint? GetMaterialFlags(uint materialCrc) =>
        materialCrc != 0 && _materialFlags is not null && _materialFlags.TryGetValue(materialCrc, out var flags)
            ? flags
            : null;

    public float ResolveMaterialBuoyancy(uint materialCrc, float fallback = 0f) =>
        ClutterBuoyancyRules.ResolveMaterialBuoyancy(
            materialCrc,
            crc => _materialBuoyancy is not null && _materialBuoyancy.TryGetValue(crc, out var b) ? b : null,
            fallback);

    private static RadiclePhysicsTables TryLoadFromEnvironment(RadicleEnvironment env)
    {
        try
        {
            using var names = PlainCollisionNames.Build(env);
            var layerMatrix = RadicleCollision.LoadLayerMatrix(names);

            int layerCount = names.LayerCount;
            var layerFlags = layerCount > 0 ? new Dictionary<uint, CollisionLayerFlags>(layerCount) : null;
            if (layerFlags is not null)
            {
                for (uint layer = 0; layer < (uint)layerCount; layer++)
                {
                    if (RadicleCollision.LoadLayerFlags(names, layer) is { } flags)
                        layerFlags[layer] = flags;
                }
            }

            int materialCount = names.MaterialCount;
            var materialBuoyancy = materialCount > 0 ? new Dictionary<uint, float>(materialCount) : null;
            var materialFlags = materialCount > 0 ? new Dictionary<uint, uint>(materialCount) : null;
            if (materialCount > 0)
            {
                for (int i = 0; i < materialCount; i++)
                {
                    if (names.MaterialAt(i) is not { } entry) continue;
                    if (materialBuoyancy is not null && names.MaterialBuoyancy(entry.Id) is { } buoyancy && float.IsFinite(buoyancy))
                        materialBuoyancy[entry.Id] = buoyancy;
                    if (materialFlags is not null && RadicleCollision.LoadMaterialFlags(names, entry.Id) is { } flags)
                        materialFlags[entry.Id] = flags;
                }
            }

            return new RadiclePhysicsTables(layerMatrix, layerFlags, materialBuoyancy, materialFlags);
        }
        catch (Exception e) when (e is RadicleException or RadicleAbiMismatchException or DllNotFoundException or BadImageFormatException or InvalidOperationException)
        {
            GardenLog.Error($"Physics collision tables unavailable, falling back to defaults: {e.Message}");
            return Empty;
        }
    }
}
