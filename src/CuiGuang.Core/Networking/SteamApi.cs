using System.Globalization;
using System.Runtime.InteropServices;
using Steamworks;

namespace CuiGuang.Networking;

// Keep the SDK boundary small. Offline tests drive the same lobby and packet state machine.
internal interface ISteamApi : IDisposable
{
    ulong UserId { get; }
    void Initialize(SteamTransport transport, uint appId);
    ulong LaunchLobby();
    void CreateLobby(int capacity);
    void JoinLobby(ulong id);
    void Invite();
    void Poll();
    bool Send(ulong remote, byte[] packet, DeliveryMode mode);
    void Close(ulong remote);
}

internal sealed class SteamApi : ISteamApi
{
    const int Channel = 17;
    const string HostKey = "cuiguang.net.v1.host";
    static int inUse;
    static SteamApi? prepared;
    readonly List<IDisposable> registrations = [];
    readonly IntPtr[] incoming = new IntPtr[32];
    SteamTransport session = null!;
    CSteamID lobby;
    bool acquired, initialized;
    public ulong UserId { get; private set; }

    // In a standalone development build Steam must hook Direct3D device creation.
    // Only initialize the client here. No matchmaking or relay requests until the player selects Steam.
    internal static IDisposable Prepare(uint appId)
    {
        if (appId == 0) throw new ArgumentOutOfRangeException(nameof(appId));
        var api = new SteamApi();
        try
        {
            api.Open();
            api.CheckApp(appId);
            prepared = api;
            return api;
        }
        catch { api.Dispose(); throw; }
    }

    void Open()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("Steam 联机适用于 Windows x64。");
        string library = Path.Combine(AppContext.BaseDirectory, "steam_api64.dll");
        if (!File.Exists(library))
            throw new FileNotFoundException("缺少 Steamworks SDK 的 Windows x64 运行库，请放在 " + library, library);
        if (Interlocked.CompareExchange(ref inUse, 1, 0) != 0)
            throw new InvalidOperationException("同一进程只能开启一个 Steam 会话。");
        acquired = true;
        if (CallbackDispatcher.IsInitialized)
            throw new InvalidOperationException("当前进程的 Steamworks 已由其他模块初始化。");

        try
        {
            var result = SteamAPI.InitEx(out string detail);
            if (result != ESteamAPIInitResult.k_ESteamAPIInitResult_OK)
                throw new InvalidOperationException($"无法初始化 Steam，请确认 Steam 已登录并检查游戏 App ID。{result} · {detail}");
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new InvalidOperationException("无法加载 steam_api64.dll，请检查 Windows x64 运行库和 Steamworks SDK 版本。", error);
        }
        initialized = true;
    }

    void CheckApp(uint appId)
    {
        uint actual = SteamUtils.GetAppID().m_AppId;
        if (actual != appId)
            throw new InvalidOperationException($"Steam App ID 不符，游戏要求 {appId}，实际为 {actual}。");
    }

    public void Initialize(SteamTransport transport, uint appId)
    {
        session = transport;
        if (Interlocked.Exchange(ref prepared, null) is { } startup)
        {
            // Transfer ownership to the first transport. Only its Dispose will shut down Steam.
            startup.acquired = false;
            acquired = initialized = true;
        }
        else Open();
        CheckApp(appId);
        if (!SteamUser.BLoggedOn()) throw new InvalidOperationException("Steam 未在线登录。");
        UserId = SteamUser.GetSteamID().m_SteamID;
        SteamNetworkingUtils.InitRelayNetworkAccess();
        registrations.Add(Callback<GameLobbyJoinRequested_t>.Create(m => session.Invited(m.m_steamIDLobby.m_SteamID)));
        registrations.Add(Callback<NewUrlLaunchParameters_t>.Create(_ =>
        {
            if (session.IsServer || session.LobbyId != 0) return;
            try { session.Invited(LaunchLobby()); }
            catch (ArgumentException error) { session.Fail(error.Message); }
        }));
        registrations.Add(Callback<LobbyChatUpdate_t>.Create(m => Refresh(m.m_ulSteamIDLobby)));
        registrations.Add(Callback<LobbyDataUpdate_t>.Create(m => Refresh(m.m_ulSteamIDLobby)));
        registrations.Add(Callback<LobbyKicked_t>.Create(m =>
        {
            if (m.m_ulSteamIDLobby == lobby.m_SteamID) session.Fail("已被移出 Steam 房间。");
        }));
        registrations.Add(Callback<SteamNetworkingMessagesSessionRequest_t>.Create(m =>
        {
            ulong remote = m.m_identityRemote.GetSteamID64();
            if (session.Accepts(remote)) SteamNetworkingMessages.AcceptSessionWithUser(ref m.m_identityRemote);
        }));
        registrations.Add(Callback<SteamNetworkingMessagesSessionFailed_t>.Create(m =>
            session.Drop(m.m_info.m_identityRemote.GetSteamID64(), $"Steam 连接失败 · {m.m_info.m_eEndReason}")));
        registrations.Add(Callback<SteamServersDisconnected_t>.Create(m => session.Fail($"Steam 已离线 · {m.m_eResult}")));
        registrations.Add(Callback<SteamShutdown_t>.Create(_ => session.Fail("Steam 正在退出。")));
    }

    public ulong LaunchLobby()
    {
        // Steamworks' "Use launch command line" can keep the invitation out of the OS command line.
        if (SteamApps.GetLaunchCommandLine(out string args, 4096) <= 0) return 0;
        return SteamTransport.ParseLaunchLobby(args.Split([' ', '\t', '"'], StringSplitOptions.RemoveEmptyEntries));
    }

    public void CreateLobby(int capacity)
    {
        var created = CallResult<LobbyCreated_t>.Create((m, failed) =>
        {
            if (failed || m.m_eResult != EResult.k_EResultOK)
            {
                session.Fail($"创建 Steam 房间失败 · {m.m_eResult}");
                return;
            }
            lobby = new(m.m_ulSteamIDLobby);
            if (!SteamMatchmaking.SetLobbyData(lobby, HostKey, UserId.ToString(CultureInfo.InvariantCulture)))
                session.Fail("无法发布 Steam 房间信息。");
            else Refresh(m.m_ulSteamIDLobby);
        });
        registrations.Add(created);
        var call = SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, capacity);
        if (call == SteamAPICall_t.Invalid) session.Fail("Steam 拒绝创建房间。");
        else created.Set(call);
    }

    public void JoinLobby(ulong id)
    {
        var joined = CallResult<LobbyEnter_t>.Create((m, failed) =>
        {
            var result = (EChatRoomEnterResponse)m.m_EChatRoomEnterResponse;
            if (failed || result != EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
            {
                session.Fail($"加入 Steam 房间失败 · {result}");
                return;
            }
            lobby = new(m.m_ulSteamIDLobby);
            Refresh(m.m_ulSteamIDLobby);
        });
        registrations.Add(joined);
        var call = SteamMatchmaking.JoinLobby(new CSteamID(id));
        if (call == SteamAPICall_t.Invalid) session.Fail("Steam 拒绝加入房间。");
        else joined.Set(call);
    }

    void Refresh(ulong id)
    {
        if (id == 0 || id != lobby.m_SteamID) return;
        ulong host = SteamMatchmaking.GetLobbyOwner(lobby).m_SteamID;
        if (!session.IsServer)
        {
            string original = SteamMatchmaking.GetLobbyData(lobby, HostKey);
            // Lobby data can arrive just after LobbyEnter_t. Poll enforces a deadline.
            if (string.IsNullOrEmpty(original) && session.LobbyId == 0) return;
            if (original != host.ToString(CultureInfo.InvariantCulture))
            {
                session.Fail("Steam 房主已更换或房间版本不匹配。");
                return;
            }
        }
        int count = SteamMatchmaking.GetNumLobbyMembers(lobby);
        if (count is < 1 or > NetworkLimits.MaxPlayers)
        {
            session.Fail("Steam 房间成员数量无效。");
            return;
        }
        var members = new HashSet<ulong>();
        for (int i = 0; i < count; ++i)
            members.Add(SteamMatchmaking.GetLobbyMemberByIndex(lobby, i).m_SteamID);
        session.LobbyChanged(id, host, members);
        // The first session request can arrive before Steam has reported the new lobby member.
        // AcceptSessionWithUser never initiates a connection if no request is pending.
        if (session.IsServer)
            foreach (ulong member in members)
            {
                if (!session.Accepts(member)) continue;
                SteamNetworkingIdentity peer = default;
                peer.SetSteamID64(member);
                SteamNetworkingMessages.AcceptSessionWithUser(ref peer);
            }
    }

    public void Invite()
    {
        if (!SteamUtils.IsOverlayEnabled()) throw new InvalidOperationException("Steam 游戏内界面未就绪，请检查 Steam 设置。");
        SteamFriends.ActivateGameOverlayInviteDialog(lobby);
    }

    public unsafe void Poll()
    {
        SteamAPI.RunCallbacks();
        // Limit work per frame. Steam owns every returned message until Release, even on invalid input.
        for (int batch = 0; batch < 4; batch++)
        {
            int count = SteamNetworkingMessages.ReceiveMessagesOnChannel(Channel, incoming, incoming.Length);
            if (count < 0) { session.Fail("接收 Steam 消息失败。"); return; }
            try
            {
                for (int i = 0; i < count; ++i)
                {
                    var message = SteamNetworkingMessage_t.FromIntPtr(incoming[i]);
                    ulong remote = message.m_identityPeer.GetSteamID64();
                    if (!session.Accepts(remote)) continue;
                    if (message.m_pData == IntPtr.Zero || message.m_cbSize is < 1 or > SteamTransport.MaxMessage)
                        session.Drop(remote, "收到无效的 Steam 消息。");
                    else session.Received(remote, new ReadOnlySpan<byte>((void*)message.m_pData, message.m_cbSize));
                }
            }
            finally
            {
                for (int i = 0; i < count; ++i) SteamNetworkingMessage_t.Release(incoming[i]);
            }
            if (count < incoming.Length) break;
        }
    }

    public unsafe bool Send(ulong remote, byte[] packet, DeliveryMode mode)
    {
        SteamNetworkingIdentity peer = default;
        peer.SetSteamID64(remote);
        fixed (byte* data = packet)
            return SteamNetworkingMessages.SendMessageToUser(ref peer, (IntPtr)data, (uint)packet.Length,
                mode == DeliveryMode.Unreliable ? Constants.k_nSteamNetworkingSend_UnreliableNoNagle
                    : Constants.k_nSteamNetworkingSend_ReliableNoNagle, Channel) == EResult.k_EResultOK;
    }

    public void Close(ulong remote)
    {
        SteamNetworkingIdentity peer = default;
        peer.SetSteamID64(remote);
        SteamNetworkingMessages.CloseSessionWithUser(ref peer);
    }

    public void Dispose()
    {
        if (!acquired) return;
        Interlocked.CompareExchange(ref prepared, null, this);
        acquired = false;
        try
        {
            foreach (var item in registrations) item.Dispose();
            if (lobby.m_SteamID != 0) SteamMatchmaking.LeaveLobby(lobby);
        }
        finally
        {
            try { if (initialized) SteamAPI.Shutdown(); }
            finally { Interlocked.Exchange(ref inUse, 0); }
        }
    }
}
