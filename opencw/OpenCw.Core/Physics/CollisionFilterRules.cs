using System;

namespace OpenCommonwealth.Services.Physics;

public static class CollisionFilterFlags
{
    public const uint NoCollision = 1u << 14;
    public const uint LinkedLayer = 30;
    public const int LayerCount = 64;
    public const int BipedPartCount = 32;
}

public readonly record struct CollisionFilterTag(
    uint Layer,
    byte BipedPart = 0,
    bool NoCollideCc = false,
    ushort SystemGroup = 0,
    uint Flags = 0,
    byte Quality = 0,
    uint ResolvedMaterialCrc = 0)
{
    public bool HasNoCollisionFlag => (Flags & CollisionFilterFlags.NoCollision) != 0;
}

public enum CollisionDecision
{
    Allow = 0,
    AllowLinkedLayer = 1,
    DenyNoCollisionFlag = 2,
    DenyCharacterController = 3,
    DenyLayerOutOfRange = 4,
    DenySameGroupAdjacentPart = 5,
    DenyLayerMatrix = 6,
    DenyBipedPartMatrix = 7,
}

public sealed class CollisionLayerMatrix
{
    private readonly ulong[] _rows = new ulong[CollisionFilterFlags.LayerCount];

    public void SetPair(int layerA, int layerB, bool collides)
    {
        if ((uint)layerA >= CollisionFilterFlags.LayerCount)
            throw new ArgumentOutOfRangeException(nameof(layerA), layerA, "Collision layer must be in [0, 63].");
        if ((uint)layerB >= CollisionFilterFlags.LayerCount)
            throw new ArgumentOutOfRangeException(nameof(layerB), layerB, "Collision layer must be in [0, 63].");

        ulong bitB = 1UL << layerB;
        ulong bitA = 1UL << layerA;
        if (collides)
        {
            _rows[layerA] |= bitB;
            _rows[layerB] |= bitA;
        }
        else
        {
            _rows[layerA] &= ~bitB;
            _rows[layerB] &= ~bitA;
        }
    }

    public bool Collides(uint layerA, uint layerB)
    {
        if (layerA >= CollisionFilterFlags.LayerCount || layerB >= CollisionFilterFlags.LayerCount)
            return false;
        return (_rows[layerA] & (1UL << (int)layerB)) != 0;
    }

    public static CollisionLayerMatrix CreateEmpty() => new();

    public static CollisionLayerMatrix CreateAllowAll()
    {
        var matrix = new CollisionLayerMatrix();
        Array.Fill(matrix._rows, ulong.MaxValue);
        return matrix;
    }

    public static CollisionLayerMatrix FromCollidesWith(
        int layerCount,
        Func<uint, System.Collections.Generic.IReadOnlyCollection<uint>>? collidesWith)
    {
        var matrix = new CollisionLayerMatrix();
        if (collidesWith is null || layerCount <= 0)
            return matrix;

        int limit = Math.Min(layerCount, CollisionFilterFlags.LayerCount);
        for (uint layerA = 0; layerA < (uint)limit; layerA++)
        {
            var targets = collidesWith(layerA);
            if (targets is null)
                continue;
            foreach (uint layerB in targets)
            {
                if (layerB < CollisionFilterFlags.LayerCount)
                    matrix.SetPair((int)layerA, (int)layerB, true);
            }
        }
        return matrix;
    }
}

public sealed class BipedPartMatrix
{
    private readonly uint[] _rows = new uint[CollisionFilterFlags.BipedPartCount];

    public void SetPair(int partA, int partB, bool collides)
    {
        if ((uint)partA >= CollisionFilterFlags.BipedPartCount)
            throw new ArgumentOutOfRangeException(nameof(partA), partA, "Biped part index must be in [0, 31].");
        if ((uint)partB >= CollisionFilterFlags.BipedPartCount)
            throw new ArgumentOutOfRangeException(nameof(partB), partB, "Biped part index must be in [0, 31].");

        uint bitB = 1u << partB;
        uint bitA = 1u << partA;
        if (collides)
        {
            _rows[partA] |= bitB;
            _rows[partB] |= bitA;
        }
        else
        {
            _rows[partA] &= ~bitB;
            _rows[partB] &= ~bitA;
        }
    }

    public bool Collides(byte partA, byte partB)
    {
        if (partA >= CollisionFilterFlags.BipedPartCount || partB >= CollisionFilterFlags.BipedPartCount)
            return false;
        return (_rows[partA] & (1u << partB)) != 0;
    }

    public static BipedPartMatrix CreateEmpty() => new();

    public static BipedPartMatrix CreateAllowAll()
    {
        var matrix = new BipedPartMatrix();
        Array.Fill(matrix._rows, uint.MaxValue);
        return matrix;
    }
}

public static class CollisionFilterRules
{
    public const uint ClutterLayer = 4;
    public const uint BipedLayer = 8;
    public const uint DebrisSmallLayer = 19;
    public const uint DebrisLargeLayer = 20;
    public const uint ClutterLargeLayer = 29;
    public const uint DeadBipLayer = 32;
    public const uint CritterLayer = 50;
    public const uint ClutterNoCutLayer = 55;

    public static bool IsAllowed(this CollisionDecision decision) =>
        decision is CollisionDecision.Allow or CollisionDecision.AllowLinkedLayer;

    public static bool IsClutterLayer(uint layer) =>
        layer is ClutterLayer or ClutterLargeLayer or ClutterNoCutLayer;

    public static bool IsBipedLayer(uint layer) =>
        layer is BipedLayer or DeadBipLayer or CritterLayer;

    public static bool IsDebrisLayer(uint layer) =>
        layer is DebrisSmallLayer or DebrisLargeLayer;

    public static bool IsAdjacentBipedPart(byte partA, byte partB)
    {
        if (partA == 0 && partB == 0) return false;
        int diff = partA - partB;
        return diff is >= -1 and <= 1;
    }

    public static bool ShouldCollideWithCharacterController(in CollisionFilterTag tag) =>
        !tag.HasNoCollisionFlag && !tag.NoCollideCc;

    public static CollisionDecision Evaluate(
        in CollisionFilterTag a,
        in CollisionFilterTag b,
        CollisionLayerMatrix? layerMatrix = null,
        BipedPartMatrix? partMatrix = null,
        bool isCharacterControllerPair = false,
        uint noCollisionFlagMask = CollisionFilterFlags.NoCollision)
    {
        if ((a.Flags & noCollisionFlagMask) != 0 || (b.Flags & noCollisionFlagMask) != 0)
            return CollisionDecision.DenyNoCollisionFlag;

        if (isCharacterControllerPair && (a.NoCollideCc || b.NoCollideCc))
            return CollisionDecision.DenyCharacterController;

        if (a.Layer >= CollisionFilterFlags.LayerCount || b.Layer >= CollisionFilterFlags.LayerCount)
            return CollisionDecision.DenyLayerOutOfRange;

        bool sameGroup = a.SystemGroup != 0 && a.SystemGroup == b.SystemGroup;

        if (sameGroup && (a.Layer == CollisionFilterFlags.LinkedLayer || b.Layer == CollisionFilterFlags.LinkedLayer))
            return CollisionDecision.AllowLinkedLayer;

        if (sameGroup && IsAdjacentBipedPart(a.BipedPart, b.BipedPart))
            return CollisionDecision.DenySameGroupAdjacentPart;

        if (layerMatrix != null && !layerMatrix.Collides(a.Layer, b.Layer))
            return CollisionDecision.DenyLayerMatrix;

        if (partMatrix != null
            && IsBipedLayer(a.Layer)
            && IsBipedLayer(b.Layer)
            && !partMatrix.Collides(a.BipedPart, b.BipedPart))
        {
            return CollisionDecision.DenyBipedPartMatrix;
        }

        return CollisionDecision.Allow;
    }

    public static bool ShouldCollide(
        in CollisionFilterTag a,
        in CollisionFilterTag b,
        CollisionLayerMatrix? layerMatrix = null,
        BipedPartMatrix? partMatrix = null,
        bool isCharacterControllerPair = false,
        uint noCollisionFlagMask = CollisionFilterFlags.NoCollision) =>
        Evaluate(in a, in b, layerMatrix, partMatrix, isCharacterControllerPair, noCollisionFlagMask).IsAllowed();
}
