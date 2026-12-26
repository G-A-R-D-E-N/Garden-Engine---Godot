using System.Runtime.InteropServices;

namespace OpenCommonwealth.Net.Steam;

[StructLayout(LayoutKind.Explicit, Size = 136)]
internal struct SteamNetworkingIdentityNative
{
    [FieldOffset(0)]
    public int Type;

    [FieldOffset(4)]
    public int Size;

    [FieldOffset(8)]
    public ulong SteamId64;
}

[StructLayout(LayoutKind.Explicit, Size = 18)]
internal unsafe struct SteamNetworkingIpAddrNative
{
    [FieldOffset(0)]
    public fixed byte Ipv6[16];

    [FieldOffset(16)]
    public ushort Port;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SteamNetworkingMessageNative
{
    public void* Data;
    public int DataSize;
    public uint Connection;
    public SteamNetworkingIdentityNative IdentityPeer;
    public long ConnectionUserData;
    public long ReceiveTimeUsec;
    public long MessageNumber;
    public nint FreeDataFn;
    public delegate* unmanaged[Cdecl]<SteamNetworkingMessageNative*, void> ReleaseFn;
    public int Channel;
    public int Flags;
    public long UserData;
    public ushort LaneIndex;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SteamNetConnectionRealTimeStatusNative
{
    public int State;
    public int Ping;
    public float ConnectionQualityLocal;
    public float ConnectionQualityRemote;
    public float OutPacketsPerSec;
    public float OutBytesPerSec;
    public float InPacketsPerSec;
    public float InBytesPerSec;
    public int SendRateBytesPerSecond;
    public int PendingUnreliable;
    public int PendingReliable;
    public int SentUnackedReliable;
    public long QueueTimeUsec;
    public fixed uint Reserved[16];
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SteamCallbackMsgNative
{
    public int SteamUserHandle;
    public int CallbackId;
    public byte* ParamPtr;
    public int ParamSize;
}

[StructLayout(LayoutKind.Explicit, Size = 696)]
internal unsafe struct SteamNetConnectionInfoNative
{
    [FieldOffset(0)]
    public SteamNetworkingIdentityNative IdentityRemote;

    [FieldOffset(136)]
    public long UserData;

    [FieldOffset(144)]
    public uint ListenSocket;

    [FieldOffset(148)]
    public SteamNetworkingIpAddrNative AddrRemote;

    [FieldOffset(172)]
    public uint PopIdRemote;

    [FieldOffset(176)]
    public uint PopIdRelay;

    [FieldOffset(180)]
    public int State;

    [FieldOffset(184)]
    public int EndReason;

    [FieldOffset(188)]
    public fixed byte EndDebug[128];
}

[StructLayout(LayoutKind.Explicit, Size = 712)]
internal struct SteamNetConnectionStatusChangedWinNative
{
    [FieldOffset(0)]
    public uint Connection;

    [FieldOffset(8)]
    public SteamNetConnectionInfoNative Info;

    [FieldOffset(704)]
    public int OldState;
}

[StructLayout(LayoutKind.Explicit, Size = 704)]
internal struct SteamNetConnectionStatusChangedPosixNative
{
    [FieldOffset(0)]
    public uint Connection;

    [FieldOffset(4)]
    public SteamNetConnectionInfoNative Info;

    [FieldOffset(700)]
    public int OldState;
}

[StructLayout(LayoutKind.Explicit, Size = 16)]
internal struct SteamLobbyCreatedWinNative
{
    [FieldOffset(0)]
    public int Result;

    [FieldOffset(8)]
    public ulong SteamIdLobby;
}

[StructLayout(LayoutKind.Explicit, Size = 12)]
internal struct SteamLobbyCreatedPosixNative
{
    [FieldOffset(0)]
    public int Result;

    [FieldOffset(4)]
    public ulong SteamIdLobby;
}

[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct SteamLobbyEnterWinNative
{
    [FieldOffset(0)]
    public ulong SteamIdLobby;

    [FieldOffset(8)]
    public uint ChatPermissions;

    [FieldOffset(12)]
    public byte Locked;

    [FieldOffset(16)]
    public uint ChatRoomEnterResponse;
}

[StructLayout(LayoutKind.Explicit, Size = 20)]
internal struct SteamLobbyEnterPosixNative
{
    [FieldOffset(0)]
    public ulong SteamIdLobby;

    [FieldOffset(8)]
    public uint ChatPermissions;

    [FieldOffset(12)]
    public byte Locked;

    [FieldOffset(16)]
    public uint ChatRoomEnterResponse;
}

[StructLayout(LayoutKind.Explicit, Size = 4)]
internal struct SteamLobbyMatchListNative
{
    [FieldOffset(0)]
    public uint LobbiesMatching;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct SteamGameLobbyJoinRequestedNative
{
    public ulong SteamIdLobby;
    public ulong SteamIdFriend;
}

[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct SteamValidateAuthTicketResponseWinNative
{
    [FieldOffset(0)]
    public ulong SteamId;

    [FieldOffset(8)]
    public int AuthSessionResponse;

    [FieldOffset(16)]
    public ulong OwnerSteamId;
}

[StructLayout(LayoutKind.Explicit, Size = 20)]
internal struct SteamValidateAuthTicketResponsePosixNative
{
    [FieldOffset(0)]
    public ulong SteamId;

    [FieldOffset(8)]
    public int AuthSessionResponse;

    [FieldOffset(12)]
    public ulong OwnerSteamId;
}

internal static unsafe class SteamFlatCallbackDecoder
{
    public static bool TryDecodeValidateAuthTicketResponse(
        byte* paramPtr,
        int paramSize,
        out SteamAuthTicketValidationEvent ev)
    {
        ev = default;
        if (paramPtr == null)
        {
            return false;
        }

        ulong steamId;
        int responseRaw;
        ulong ownerSteamId;
        if (OperatingSystem.IsWindows())
        {
            if (paramSize < sizeof(SteamValidateAuthTicketResponseWinNative))
            {
                return false;
            }
            var win = *(SteamValidateAuthTicketResponseWinNative*)paramPtr;
            steamId = win.SteamId;
            responseRaw = win.AuthSessionResponse;
            ownerSteamId = win.OwnerSteamId;
        }
        else
        {
            if (paramSize < sizeof(SteamValidateAuthTicketResponsePosixNative))
            {
                return false;
            }
            var posix = *(SteamValidateAuthTicketResponsePosixNative*)paramPtr;
            steamId = posix.SteamId;
            responseRaw = posix.AuthSessionResponse;
            ownerSteamId = posix.OwnerSteamId;
        }

        if (steamId == 0UL)
        {
            return false;
        }

        ev = new SteamAuthTicketValidationEvent(
            new SteamId64(steamId),
            (SteamAuthSessionResponse)responseRaw,
            new SteamId64(ownerSteamId));
        return true;
    }
}
