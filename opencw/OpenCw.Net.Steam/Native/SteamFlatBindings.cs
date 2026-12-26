using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace OpenCommonwealth.Net.Steam;

internal sealed unsafe class SteamFlatBindings
{
    public const int IdentityTypeSteamId = 16;

    public nint LibraryHandle;

    public delegate* unmanaged[Cdecl]<byte*, int> InitFlat;
    public delegate* unmanaged[Cdecl]<byte> InitLegacy;
    public delegate* unmanaged[Cdecl]<void> Shutdown;
    public delegate* unmanaged[Cdecl]<void> RunCallbacks;
    public delegate* unmanaged[Cdecl]<void> ManualDispatchInit;
    public delegate* unmanaged[Cdecl]<int, void> ManualDispatchRunFrame;
    public delegate* unmanaged[Cdecl]<int, SteamCallbackMsgNative*, byte> ManualDispatchGetNextCallback;
    public delegate* unmanaged[Cdecl]<int, void> ManualDispatchFreeLastCallback;
    public delegate* unmanaged[Cdecl]<int> GetHSteamPipe;
    public delegate* unmanaged[Cdecl]<int> GameServerGetHSteamPipe;

    public delegate* unmanaged[Cdecl]<nint, ulong, byte*, byte> IsApiCallCompleted;
    public delegate* unmanaged[Cdecl]<nint, ulong, void*, int, int, byte*, byte> GetApiCallResult;
    public delegate* unmanaged[Cdecl]<nint, byte> IsOverlayEnabled;

    public delegate* unmanaged[Cdecl]<nint, ulong> GetSteamId;
    public delegate* unmanaged[Cdecl]<nint, byte*> GetPersonaName;
    public delegate* unmanaged[Cdecl]<nint, ulong, void> ActivateOverlayInvite;
    public delegate* unmanaged[Cdecl]<nint, byte*, byte*, byte> SetRichPresence;
    public delegate* unmanaged[Cdecl]<nint, void> ClearRichPresence;

    public delegate* unmanaged[Cdecl]<nint, int, int, nint, uint> CreateListenSocketP2P;
    public delegate* unmanaged[Cdecl]<nint, SteamNetworkingIpAddrNative*, int, nint, uint> CreateListenSocketIP;
    public delegate* unmanaged[Cdecl]<nint, SteamNetworkingIdentityNative*, int, int, nint, uint> ConnectP2P;
    public delegate* unmanaged[Cdecl]<nint, SteamNetworkingIpAddrNative*, int, nint, uint> ConnectByIPAddress;
    public delegate* unmanaged[Cdecl]<nint, uint, int> AcceptConnection;
    public delegate* unmanaged[Cdecl]<nint, uint, int, byte*, byte, byte> CloseConnection;
    public delegate* unmanaged[Cdecl]<nint, uint, byte> CloseListenSocket;
    public delegate* unmanaged[Cdecl]<nint, uint> CreatePollGroup;
    public delegate* unmanaged[Cdecl]<nint, uint, byte> DestroyPollGroup;
    public delegate* unmanaged[Cdecl]<nint, uint, uint, byte> SetConnectionPollGroup;
    public delegate* unmanaged[Cdecl]<nint, uint, void*, uint, int, long*, int> SendMessageToConnection;
    public delegate* unmanaged[Cdecl]<nint, uint, SteamNetworkingMessageNative**, int, int> ReceiveMessagesOnPollGroup;
    public delegate* unmanaged[Cdecl]<nint, uint, SteamNetConnectionRealTimeStatusNative*, int, nint, int> GetConnectionRealTimeStatus;

    public delegate* unmanaged[Cdecl]<nint, int, int, ulong> CreateLobby;
    public delegate* unmanaged[Cdecl]<nint, ulong, ulong> JoinLobby;
    public delegate* unmanaged[Cdecl]<nint, ulong, void> LeaveLobby;
    public delegate* unmanaged[Cdecl]<nint, ulong, byte*, byte*, byte> SetLobbyData;
    public delegate* unmanaged[Cdecl]<nint, ulong, byte*, byte*> GetLobbyData;
    public delegate* unmanaged[Cdecl]<nint, ulong, int> GetLobbyDataCount;
    public delegate* unmanaged[Cdecl]<nint, ulong, int, byte*, int, byte*, int, byte> GetLobbyDataByIndex;
    public delegate* unmanaged[Cdecl]<nint, byte*, byte*, int, void> AddLobbyListStringFilter;
    public delegate* unmanaged[Cdecl]<nint, ulong> RequestLobbyList;
    public delegate* unmanaged[Cdecl]<nint, int, ulong> GetLobbyByIndex;
    public delegate* unmanaged[Cdecl]<nint, ulong, ulong> GetLobbyOwner;
    public delegate* unmanaged[Cdecl]<nint, ulong, int> GetNumLobbyMembers;

    public delegate* unmanaged[Cdecl]<nint, void*, int, uint*, SteamNetworkingIdentityNative*, uint> GetAuthSessionTicket;
    public delegate* unmanaged[Cdecl]<nint, uint, void> CancelAuthTicket;
    public delegate* unmanaged[Cdecl]<nint, void*, int, ulong, int> UserBeginAuthSession;
    public delegate* unmanaged[Cdecl]<nint, ulong, void> UserEndAuthSession;
    public delegate* unmanaged[Cdecl]<nint, void*, int, ulong, int> GameServerBeginAuthSession;
    public delegate* unmanaged[Cdecl]<nint, ulong, void> GameServerEndAuthSession;

    public delegate* unmanaged[Cdecl]<uint, ushort, ushort, int, byte*, byte*, byte*, int> GameServerInitV2;
    public delegate* unmanaged[Cdecl]<uint, ushort, ushort, int, byte*, byte*, byte> GameServerInitLegacy;
    public delegate* unmanaged[Cdecl]<void> GameServerShutdown;
    public delegate* unmanaged[Cdecl]<void> GameServerRunCallbacks;
    public delegate* unmanaged[Cdecl]<nint, void> GameServerLogOnAnonymous;
    public delegate* unmanaged[Cdecl]<nint, byte> GameServerLoggedOn;
    public delegate* unmanaged[Cdecl]<nint, byte, void> GameServerSetAdvertise;
    public delegate* unmanaged[Cdecl]<nint, byte*, void> GameServerSetServerName;
    public delegate* unmanaged[Cdecl]<nint, byte*, void> GameServerSetMapName;
    public delegate* unmanaged[Cdecl]<nint, byte*, void> GameServerSetGameTags;
    public delegate* unmanaged[Cdecl]<nint, int, void> GameServerSetMaxPlayerCount;
    public delegate* unmanaged[Cdecl]<nint, byte*, void> GameServerSetGameDescription;
    public delegate* unmanaged[Cdecl]<nint, byte*, byte*, void> GameServerSetKeyValue;
    public delegate* unmanaged[Cdecl]<nint, ulong> GameServerGetSteamId;

    public bool TryLoad(string? searchDirectory)
    {
        var libraryFileName = GetPlatformLibraryName();
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(searchDirectory))
        {
            candidates.Add(Path.Combine(searchDirectory, libraryFileName));
        }

        candidates.Add(Path.Combine(AppContext.BaseDirectory, libraryFileName));
        candidates.Add(libraryFileName);

        foreach (var candidate in candidates)
        {
            if (!NativeLibrary.TryLoad(candidate, out var handle))
            {
                continue;
            }

            LibraryHandle = handle;
            if (BindCoreExports())
            {
                return true;
            }

            NativeLibrary.Free(handle);
            LibraryHandle = 0;
        }

        return false;
    }

    public void Free()
    {
        if (LibraryHandle != 0)
        {
            NativeLibrary.Free(LibraryHandle);
            LibraryHandle = 0;
        }
    }

    public nint InvokeAccessor(params string[] exportNames)
    {
        foreach (var name in exportNames)
        {
            var fn = (delegate* unmanaged[Cdecl]<nint>)TryGetExport(name);
            if (fn != null)
            {
                var ptr = fn();
                if (ptr != 0)
                {
                    return ptr;
                }
            }
        }

        return 0;
    }

    public static void InvokeUtf8Setter(nint instance, delegate* unmanaged[Cdecl]<nint, byte*, void> fn, string value)
    {
        var ptr = Marshal.StringToCoTaskMemUTF8(value ?? string.Empty);
        try
        {
            fn(instance, (byte*)ptr);
        }
        finally
        {
            Marshal.FreeCoTaskMem(ptr);
        }
    }

    public static SteamNetworkingIdentityNative BuildSteamIdIdentity(SteamId64 steamId)
    {
        SteamNetworkingIdentityNative identity = default;
        identity.Type = IdentityTypeSteamId;
        identity.Size = sizeof(ulong);
        identity.SteamId64 = steamId.Value;
        return identity;
    }

    public static SteamId64 ExtractSteamId(SteamNetworkingIdentityNative identity)
    {
        return identity.Type == IdentityTypeSteamId ? new SteamId64(identity.SteamId64) : SteamId64.Invalid;
    }

    public static SteamNetworkingIpAddrNative BuildIpAddr(string ipText, ushort port)
    {
        SteamNetworkingIpAddrNative native = default;
        if (!IPAddress.TryParse(string.IsNullOrWhiteSpace(ipText) ? "0.0.0.0" : ipText, out var parsed))
        {
            parsed = IPAddress.Any;
        }

        var v6 = parsed.AddressFamily == AddressFamily.InterNetwork ? parsed.MapToIPv6() : parsed;
        Span<byte> addrBytes = stackalloc byte[16];
        v6.TryWriteBytes(addrBytes, out _);
        for (var i = 0; i < 16; i++)
        {
            native.Ipv6[i] = addrBytes[i];
        }

        native.Port = port;
        return native;
    }

    public static uint ParseIpv4HostOrder(string ipText)
    {
        if (!IPAddress.TryParse(string.IsNullOrWhiteSpace(ipText) ? "0.0.0.0" : ipText, out var parsed) ||
            parsed.AddressFamily != AddressFamily.InterNetwork)
        {
            return 0u;
        }

        Span<byte> bytes = stackalloc byte[4];
        parsed.TryWriteBytes(bytes, out _);
        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }

    public static SteamConnectionState MapNativeConnectionState(int state)
    {
        return state switch
        {
            1 => SteamConnectionState.Connecting,
            2 => SteamConnectionState.FindingRoute,
            3 => SteamConnectionState.Connected,
            4 => SteamConnectionState.ClosedByPeer,
            5 => SteamConnectionState.ProblemDetectedLocally,
            _ => SteamConnectionState.None,
        };
    }

    private static string GetPlatformLibraryName()
    {
        if (OperatingSystem.IsWindows())
        {
            return "steam_api64.dll";
        }

        if (OperatingSystem.IsMacOS())
        {
            return "libsteam_api.dylib";
        }

        return "libsteam_api.so";
    }

    private bool BindCoreExports()
    {
        InitFlat = (delegate* unmanaged[Cdecl]<byte*, int>)TryGetExport("SteamAPI_InitFlat");
        InitLegacy = (delegate* unmanaged[Cdecl]<byte>)TryGetExport("SteamAPI_Init");
        Shutdown = (delegate* unmanaged[Cdecl]<void>)TryGetExport("SteamAPI_Shutdown");
        RunCallbacks = (delegate* unmanaged[Cdecl]<void>)TryGetExport("SteamAPI_RunCallbacks");
        ManualDispatchInit = (delegate* unmanaged[Cdecl]<void>)TryGetExport("SteamAPI_ManualDispatch_Init");
        ManualDispatchRunFrame = (delegate* unmanaged[Cdecl]<int, void>)TryGetExport("SteamAPI_ManualDispatch_RunFrame");
        ManualDispatchGetNextCallback = (delegate* unmanaged[Cdecl]<int, SteamCallbackMsgNative*, byte>)TryGetExport("SteamAPI_ManualDispatch_GetNextCallback");
        ManualDispatchFreeLastCallback = (delegate* unmanaged[Cdecl]<int, void>)TryGetExport("SteamAPI_ManualDispatch_FreeLastCallback");
        GetHSteamPipe = (delegate* unmanaged[Cdecl]<int>)TryGetExport("SteamAPI_GetHSteamPipe");
        GameServerGetHSteamPipe = (delegate* unmanaged[Cdecl]<int>)TryGetExport("SteamGameServer_GetHSteamPipe");

        IsApiCallCompleted = (delegate* unmanaged[Cdecl]<nint, ulong, byte*, byte>)TryGetExport("SteamAPI_ISteamUtils_IsAPICallCompleted");
        GetApiCallResult = (delegate* unmanaged[Cdecl]<nint, ulong, void*, int, int, byte*, byte>)TryGetExport("SteamAPI_ISteamUtils_GetAPICallResult");
        IsOverlayEnabled = (delegate* unmanaged[Cdecl]<nint, byte>)TryGetExport("SteamAPI_ISteamUtils_IsOverlayEnabled");

        GetSteamId = (delegate* unmanaged[Cdecl]<nint, ulong>)TryGetExport("SteamAPI_ISteamUser_GetSteamID");
        GetPersonaName = (delegate* unmanaged[Cdecl]<nint, byte*>)TryGetExport("SteamAPI_ISteamFriends_GetPersonaName");
        ActivateOverlayInvite = (delegate* unmanaged[Cdecl]<nint, ulong, void>)TryGetExport("SteamAPI_ISteamFriends_ActivateGameOverlayInviteDialog");
        SetRichPresence = (delegate* unmanaged[Cdecl]<nint, byte*, byte*, byte>)TryGetExport("SteamAPI_ISteamFriends_SetRichPresence");
        ClearRichPresence = (delegate* unmanaged[Cdecl]<nint, void>)TryGetExport("SteamAPI_ISteamFriends_ClearRichPresence");

        CreateListenSocketP2P = (delegate* unmanaged[Cdecl]<nint, int, int, nint, uint>)TryGetExport("SteamAPI_ISteamNetworkingSockets_CreateListenSocketP2P");
        CreateListenSocketIP = (delegate* unmanaged[Cdecl]<nint, SteamNetworkingIpAddrNative*, int, nint, uint>)TryGetExport("SteamAPI_ISteamNetworkingSockets_CreateListenSocketIP");
        ConnectP2P = (delegate* unmanaged[Cdecl]<nint, SteamNetworkingIdentityNative*, int, int, nint, uint>)TryGetExport("SteamAPI_ISteamNetworkingSockets_ConnectP2P");
        ConnectByIPAddress = (delegate* unmanaged[Cdecl]<nint, SteamNetworkingIpAddrNative*, int, nint, uint>)TryGetExport("SteamAPI_ISteamNetworkingSockets_ConnectByIPAddress");
        AcceptConnection = (delegate* unmanaged[Cdecl]<nint, uint, int>)TryGetExport("SteamAPI_ISteamNetworkingSockets_AcceptConnection");
        CloseConnection = (delegate* unmanaged[Cdecl]<nint, uint, int, byte*, byte, byte>)TryGetExport("SteamAPI_ISteamNetworkingSockets_CloseConnection");
        CloseListenSocket = (delegate* unmanaged[Cdecl]<nint, uint, byte>)TryGetExport("SteamAPI_ISteamNetworkingSockets_CloseListenSocket");
        CreatePollGroup = (delegate* unmanaged[Cdecl]<nint, uint>)TryGetExport("SteamAPI_ISteamNetworkingSockets_CreatePollGroup");
        DestroyPollGroup = (delegate* unmanaged[Cdecl]<nint, uint, byte>)TryGetExport("SteamAPI_ISteamNetworkingSockets_DestroyPollGroup");
        SetConnectionPollGroup = (delegate* unmanaged[Cdecl]<nint, uint, uint, byte>)TryGetExport("SteamAPI_ISteamNetworkingSockets_SetConnectionPollGroup");
        SendMessageToConnection = (delegate* unmanaged[Cdecl]<nint, uint, void*, uint, int, long*, int>)TryGetExport("SteamAPI_ISteamNetworkingSockets_SendMessageToConnection");
        ReceiveMessagesOnPollGroup = (delegate* unmanaged[Cdecl]<nint, uint, SteamNetworkingMessageNative**, int, int>)TryGetExport("SteamAPI_ISteamNetworkingSockets_ReceiveMessagesOnPollGroup");
        GetConnectionRealTimeStatus = (delegate* unmanaged[Cdecl]<nint, uint, SteamNetConnectionRealTimeStatusNative*, int, nint, int>)TryGetExport("SteamAPI_ISteamNetworkingSockets_GetConnectionRealTimeStatus");

        CreateLobby = (delegate* unmanaged[Cdecl]<nint, int, int, ulong>)TryGetExport("SteamAPI_ISteamMatchmaking_CreateLobby");
        JoinLobby = (delegate* unmanaged[Cdecl]<nint, ulong, ulong>)TryGetExport("SteamAPI_ISteamMatchmaking_JoinLobby");
        LeaveLobby = (delegate* unmanaged[Cdecl]<nint, ulong, void>)TryGetExport("SteamAPI_ISteamMatchmaking_LeaveLobby");
        SetLobbyData = (delegate* unmanaged[Cdecl]<nint, ulong, byte*, byte*, byte>)TryGetExport("SteamAPI_ISteamMatchmaking_SetLobbyData");
        GetLobbyData = (delegate* unmanaged[Cdecl]<nint, ulong, byte*, byte*>)TryGetExport("SteamAPI_ISteamMatchmaking_GetLobbyData");
        GetLobbyDataCount = (delegate* unmanaged[Cdecl]<nint, ulong, int>)TryGetExport("SteamAPI_ISteamMatchmaking_GetLobbyDataCount");
        GetLobbyDataByIndex = (delegate* unmanaged[Cdecl]<nint, ulong, int, byte*, int, byte*, int, byte>)TryGetExport("SteamAPI_ISteamMatchmaking_GetLobbyDataByIndex");
        AddLobbyListStringFilter = (delegate* unmanaged[Cdecl]<nint, byte*, byte*, int, void>)TryGetExport("SteamAPI_ISteamMatchmaking_AddRequestLobbyListStringFilter");
        RequestLobbyList = (delegate* unmanaged[Cdecl]<nint, ulong>)TryGetExport("SteamAPI_ISteamMatchmaking_RequestLobbyList");
        GetLobbyByIndex = (delegate* unmanaged[Cdecl]<nint, int, ulong>)TryGetExport("SteamAPI_ISteamMatchmaking_GetLobbyByIndex");
        GetLobbyOwner = (delegate* unmanaged[Cdecl]<nint, ulong, ulong>)TryGetExport("SteamAPI_ISteamMatchmaking_GetLobbyOwner");
        GetNumLobbyMembers = (delegate* unmanaged[Cdecl]<nint, ulong, int>)TryGetExport("SteamAPI_ISteamMatchmaking_GetNumLobbyMembers");

        GetAuthSessionTicket = (delegate* unmanaged[Cdecl]<nint, void*, int, uint*, SteamNetworkingIdentityNative*, uint>)TryGetExport("SteamAPI_ISteamUser_GetAuthSessionTicket");
        CancelAuthTicket = (delegate* unmanaged[Cdecl]<nint, uint, void>)TryGetExport("SteamAPI_ISteamUser_CancelAuthTicket");
        UserBeginAuthSession = (delegate* unmanaged[Cdecl]<nint, void*, int, ulong, int>)TryGetExport("SteamAPI_ISteamUser_BeginAuthSession");
        UserEndAuthSession = (delegate* unmanaged[Cdecl]<nint, ulong, void>)TryGetExport("SteamAPI_ISteamUser_EndAuthSession");
        GameServerBeginAuthSession = (delegate* unmanaged[Cdecl]<nint, void*, int, ulong, int>)TryGetExport("SteamAPI_ISteamGameServer_BeginAuthSession");
        GameServerEndAuthSession = (delegate* unmanaged[Cdecl]<nint, ulong, void>)TryGetExport("SteamAPI_ISteamGameServer_EndAuthSession");

        GameServerInitV2 = (delegate* unmanaged[Cdecl]<uint, ushort, ushort, int, byte*, byte*, byte*, int>)TryGetExport("SteamInternal_GameServer_Init_V2");
        GameServerInitLegacy = (delegate* unmanaged[Cdecl]<uint, ushort, ushort, int, byte*, byte*, byte>)TryGetExport("SteamInternal_GameServer_Init");
        GameServerShutdown = (delegate* unmanaged[Cdecl]<void>)TryGetExport("SteamGameServer_Shutdown");
        GameServerRunCallbacks = (delegate* unmanaged[Cdecl]<void>)TryGetExport("SteamGameServer_RunCallbacks");
        GameServerLogOnAnonymous = (delegate* unmanaged[Cdecl]<nint, void>)TryGetExport("SteamAPI_ISteamGameServer_LogOnAnonymous");
        GameServerLoggedOn = (delegate* unmanaged[Cdecl]<nint, byte>)TryGetExport("SteamAPI_ISteamGameServer_BLoggedOn");
        GameServerSetAdvertise = (delegate* unmanaged[Cdecl]<nint, byte, void>)TryGetExport("SteamAPI_ISteamGameServer_SetAdvertiseServerActive");
        GameServerSetServerName = (delegate* unmanaged[Cdecl]<nint, byte*, void>)TryGetExport("SteamAPI_ISteamGameServer_SetServerName");
        GameServerSetMapName = (delegate* unmanaged[Cdecl]<nint, byte*, void>)TryGetExport("SteamAPI_ISteamGameServer_SetMapName");
        GameServerSetGameTags = (delegate* unmanaged[Cdecl]<nint, byte*, void>)TryGetExport("SteamAPI_ISteamGameServer_SetGameTags");
        GameServerSetMaxPlayerCount = (delegate* unmanaged[Cdecl]<nint, int, void>)TryGetExport("SteamAPI_ISteamGameServer_SetMaxPlayerCount");
        GameServerSetGameDescription = (delegate* unmanaged[Cdecl]<nint, byte*, void>)TryGetExport("SteamAPI_ISteamGameServer_SetGameDescription");
        GameServerSetKeyValue = (delegate* unmanaged[Cdecl]<nint, byte*, byte*, void>)TryGetExport("SteamAPI_ISteamGameServer_SetKeyValue");
        GameServerGetSteamId = (delegate* unmanaged[Cdecl]<nint, ulong>)TryGetExport("SteamAPI_ISteamGameServer_GetSteamID");

        return InitFlat != null || InitLegacy != null || GameServerInitV2 != null || GameServerInitLegacy != null;
    }

    private nint TryGetExport(string exportName)
    {
        if (LibraryHandle == 0)
        {
            return 0;
        }

        return NativeLibrary.TryGetExport(LibraryHandle, exportName, out var address) ? address : 0;
    }
}
