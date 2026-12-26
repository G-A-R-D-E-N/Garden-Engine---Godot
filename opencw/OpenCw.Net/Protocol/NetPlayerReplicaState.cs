using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Protocol;

[Flags]
public enum NetPlayerStateFlags : ushort
{
    None = 0,
    Grounded = 1 << 0,
    Crouching = 1 << 1,
    Sprinting = 1 << 2,
    Swimming = 1 << 3,
    Aiming = 1 << 4,
    IronSights = 1 << 5,
    WeaponDrawn = 1 << 6,
    Reloading = 1 << 7,
    PipBoyOpen = 1 << 8,
    PowerArmor = 1 << 9,
    Downed = 1 << 10,
    Jumped = 1 << 11,
    Attacked = 1 << 12,
}

public readonly record struct NetPlayerKinematicState(
    PlayerId PlayerId,
    EngineVector3 Position,
    EngineVector3 Velocity,
    double YawRad,
    double PitchRad,
    int MoveModeIndex,
    float MoveDirX,
    float MoveDirY,
    float CrouchBlend,
    NetPlayerStateFlags Flags);

public sealed record NetPlayerAppearanceState(
    PlayerId PlayerId,
    string BodySex,
    string AppearancePresetJson,
    string EquippedWeaponFormKey,
    IReadOnlyList<string> EquippedArmorFormKeys);

public static class NetPlayerReplicaCodec
{
    public const int MaxArmorSlots = 64;
    public const int MaxAppearanceJsonBytes = 32768;

    public static void WriteKinematic(PacketWriter writer, in NetPlayerKinematicState state)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteVarUInt32(state.PlayerId.Value);
        writer.WriteVector3(state.Position);
        writer.WriteSingle((float)state.Velocity.X);
        writer.WriteSingle((float)state.Velocity.Y);
        writer.WriteSingle((float)state.Velocity.Z);
        writer.WriteQuantizedYaw(state.YawRad);
        writer.WriteQuantizedPitch(state.PitchRad);
        writer.WriteVarInt32(state.MoveModeIndex);
        writer.WriteQuantizedUnitFloat(state.MoveDirX);
        writer.WriteQuantizedUnitFloat(state.MoveDirY);
        writer.WriteQuantizedUnitFloat(state.CrouchBlend);
        writer.WriteUInt16((ushort)state.Flags);
    }

    public static bool TryReadKinematic(ref PacketReader reader, out NetPlayerKinematicState state)
    {
        state = default;
        if (!reader.TryReadVarUInt32(out var playerIdValue))
        {
            return false;
        }

        if (!reader.TryReadVector3(out var position))
        {
            return false;
        }

        if (!reader.TryReadSingle(out var vx)
            || !reader.TryReadSingle(out var vy)
            || !reader.TryReadSingle(out var vz))
        {
            return false;
        }

        if (!reader.TryReadQuantizedYaw(out var yawRad)
            || !reader.TryReadQuantizedPitch(out var pitchRad))
        {
            return false;
        }

        if (!reader.TryReadVarInt32(out var moveModeIndex))
        {
            return false;
        }

        if (!reader.TryReadQuantizedUnitFloat(out var moveDirX)
            || !reader.TryReadQuantizedUnitFloat(out var moveDirY)
            || !reader.TryReadQuantizedUnitFloat(out var crouchBlend))
        {
            return false;
        }

        if (!reader.TryReadUInt16(out var rawFlags))
        {
            return false;
        }

        state = new NetPlayerKinematicState(
            new PlayerId(playerIdValue),
            position,
            new EngineVector3(vx, vy, vz),
            yawRad,
            pitchRad,
            moveModeIndex,
            moveDirX,
            moveDirY,
            crouchBlend,
            (NetPlayerStateFlags)rawFlags);
        return true;
    }

    public static void WriteAppearance(PacketWriter writer, NetPlayerAppearanceState state)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(state);
        writer.WriteVarUInt32(state.PlayerId.Value);
        writer.WriteOptionalString(state.BodySex);
        writer.WriteOptionalString(state.AppearancePresetJson);
        writer.WriteOptionalString(state.EquippedWeaponFormKey);

        var armorList = state.EquippedArmorFormKeys;
        var count = armorList is null ? 0 : Math.Min(armorList.Count, MaxArmorSlots);
        writer.WriteVarUInt32((uint)count);
        for (var i = 0; i < count; i++)
        {
            writer.WriteString(armorList![i] ?? string.Empty);
        }
    }

    public static bool TryReadAppearance(ref PacketReader reader, out NetPlayerAppearanceState state)
    {
        state = new NetPlayerAppearanceState(
            PlayerId.None,
            string.Empty,
            string.Empty,
            string.Empty,
            Array.Empty<string>());

        if (!reader.TryReadVarUInt32(out var playerIdValue))
        {
            return false;
        }

        if (!reader.TryReadOptionalString(out var bodySex))
        {
            return false;
        }

        if (!reader.TryReadOptionalString(out var appearanceJson, MaxAppearanceJsonBytes))
        {
            return false;
        }

        if (!reader.TryReadOptionalString(out var weaponKey))
        {
            return false;
        }

        if (!reader.TryReadVarUInt32(out var armorCount) || armorCount > MaxArmorSlots)
        {
            return false;
        }

        string[] armorKeys;
        if (armorCount == 0)
        {
            armorKeys = Array.Empty<string>();
        }
        else
        {
            armorKeys = new string[armorCount];
            for (var i = 0; i < armorCount; i++)
            {
                if (!reader.TryReadString(out var itemKey))
                {
                    return false;
                }

                armorKeys[i] = itemKey;
            }
        }

        state = new NetPlayerAppearanceState(
            new PlayerId(playerIdValue),
            bodySex ?? string.Empty,
            appearanceJson ?? string.Empty,
            weaponKey ?? string.Empty,
            armorKeys);
        return true;
    }
}
