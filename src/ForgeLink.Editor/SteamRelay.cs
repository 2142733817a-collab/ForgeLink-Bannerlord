using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Steamworks;
using ForgeLink.Protocol;

namespace ForgeLink.Editor
{
    // Steam Networking Sockets carries a reliable, encrypted stream in 16 KiB chunks.
    // Steam API calls happen only on the editor thread; TCP I/O is done by worker threads.
    internal static class SteamRelay
    {
        private const int VirtualPort = 27183;
        private const int MaxChunk = 16384;
        private const int MaxQueuedChunks = 512; // At most 8 MiB plus one pending chunk.
        private static Callback<SteamNetConnectionStatusChangedCallback_t> callback;
        private static HSteamListenSocket listen = HSteamListenSocket.Invalid;
        private static HSteamNetConnection guestConnection = HSteamNetConnection.Invalid;
        private static readonly Dictionary<uint, Peer> peers = new Dictionary<uint, Peer>();
        private static readonly ConcurrentQueue<Action> onMain = new ConcurrentQueue<Action>();
        private static TcpListener guestListener;
        private static int hostPort;
        private static bool host;
        private static int generation;
        private static DateTime startedUtc;
        private static bool guestConnected;
        private static ulong guestHostId;
        public static bool Active => callback != null;
        // Includes handshakes and map downloads, not only ready room members.
        // Called on the editor thread after Tick has drained departed peers.
        internal static bool HasHostPeers => Active && host && peers.Count != 0;
        public static string LastDisconnect { get; private set; }
        internal static SteamRoomCode GuestRoom { get; private set; }
        internal static string NetworkStatus { get; private set; }
        private static DateTime nextNetworkSample;
        internal static ulong GuestHostId => Active && !host ? guestHostId : 0;

        // The editor calls this on its Steam thread before starting the
        // background socket worker; Steam API access stays on the editor thread.
        public static string LocalPersonaName()
        {
            try { return PlayerNames.Clean(SteamFriends.GetPersonaName()); }
            catch (Exception) { return PlayerNames.Fallback; }
        }

        public static SteamRoomCode NewCode()
        {
            EnsureSteam();
            var id = (ulong)SteamUser.GetSteamID();
            if (id == 0) throw new InvalidOperationException("无法获取 Steam 身份，请从 Steam 启动游戏和编辑器。");
            return SteamRoomCode.Create(id);
        }
        private static void EnsureSteam()
        {
            try
            {
                if (!SteamAPI.IsSteamRunning() || !SteamUser.BLoggedOn())
                    throw new InvalidOperationException("请先登录 Steam，再通过 Steam 启动 Modding Kit。");
            }
            catch (InvalidOperationException) { throw; }
            catch (Exception ex) { throw new InvalidOperationException("当前编辑器无法访问 Steam 联网接口：" + ex.Message); }
        }
        private static void Initialize(bool isHost)
        {
            if (Active) throw new InvalidOperationException("请先断开当前房间");
            EnsureSteam();
            host = isHost; guestConnected = false; guestHostId = 0; startedUtc = DateTime.UtcNow; LastDisconnect = null;
            generation++;
            callback = Callback<SteamNetConnectionStatusChangedCallback_t>.Create(OnStatus);
            SteamNetworkingUtils.InitRelayNetworkAccess();
        }
        public static void StartHost(int localPort)
        {
            Initialize(true);
            hostPort = localPort;
            try
            {
                listen = SteamNetworkingSockets.CreateListenSocketP2P(VirtualPort, 0, new SteamNetworkingConfigValue_t[0]);
                if (listen == HSteamListenSocket.Invalid) throw new InvalidOperationException("Steam 房间监听失败。");
            }
            catch { Stop(); throw; }
        }
        public static int StartGuest(SteamRoomCode code)
        {
            Initialize(false);
            try
            {
                guestHostId = code.HostId;
                GuestRoom = code;
                var identity = new SteamNetworkingIdentity();
                identity.SetSteamID64(code.HostId);
                guestConnection = SteamNetworkingSockets.ConnectP2P(ref identity, VirtualPort, 0, new SteamNetworkingConfigValue_t[0]);
                if (guestConnection == HSteamNetConnection.Invalid) throw new InvalidOperationException("无法连接房主的 Steam 房间。");
                var peer = new Peer(guestConnection);
                peers.Add(guestConnection.m_HSteamNetConnection, peer);
                guestListener = new TcpListener(IPAddress.Loopback, 0);
                guestListener.Start();
                int localPort = ((IPEndPoint)guestListener.LocalEndpoint).Port;
                var listener = guestListener;
                int currentGeneration = generation;
                Task.Run(() =>
                {
                    try
                    {
                        var socket = listener.AcceptTcpClient();
                        if (currentGeneration != Volatile.Read(ref generation)) { socket.Close(); return; }
                        onMain.Enqueue(() =>
                        {
                            if (currentGeneration != generation || !peers.ContainsKey(peer.Id)) { socket.Close(); return; }
                            peer.Attach(socket);
                        });
                        if (currentGeneration != Volatile.Read(ref generation)) socket.Close();
                    }
                    catch (SocketException) { }
                    catch (ObjectDisposedException) { }
                });
                return localPort;
            }
            catch { Stop(); throw; }
        }
        private static void OnStatus(SteamNetConnectionStatusChangedCallback_t change)
        {
            var handle = change.m_hConn;
            uint id = handle.m_HSteamNetConnection;
            var state = change.m_info.m_eState;
            if (host && change.m_info.m_hListenSocket == listen && state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting)
            {
                if (peers.Count >= 5)
                { Log.FileOnly("Steam relay: incoming connection rejected; room full"); SteamNetworkingSockets.CloseConnection(handle, 0, "room full", false); return; }
                var accepted = SteamNetworkingSockets.AcceptConnection(handle);
                if (accepted != EResult.k_EResultOK)
                { Log.FileOnly("Steam relay: accepting incoming connection failed: " + accepted); SteamNetworkingSockets.CloseConnection(handle, 0, "accept failed", false); return; }
                Log.FileOnly("Steam relay: incoming connection accepted");
                peers[id] = new Peer(handle);
                return;
            }
            if (!peers.TryGetValue(id, out var peer)) return; // Do not affect the game's own Steam connections.
            if (state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected)
            {
                peer.Connected = true;
                Log.FileOnly("Steam relay: peer connected (" + (host ? "host" : "guest") + ")");
                if (host)
                {
                    try { var tcp = new TcpClient(); tcp.Connect(IPAddress.Loopback, hostPort); peer.Attach(tcp); }
                    catch (Exception ex) { peer.Failure = "房主本地房间服务连接失败：" + ex.GetType().Name; peer.Dead = true; }
                }
                else guestConnected = true;
            }
            else if (state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer ||
                     state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally)
            {
                int reason = change.m_info.m_eEndReason;
                // A normal app close (including a host closing the room) or
                // an authentication failure must not start a reconnect loop.
                if (!host && (reason < 3000 || reason == 3005 || reason == 4002 || reason == 4003))
                    GuestRoom = null;
                peer.Failure = "Steam 连接断开：代码 " + reason +
                    (state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer ? "（对方关闭）" : "（本地异常）") + "。";
                Log.FileOnly("Steam relay: connection ended; state=" + state + "; reason=" + change.m_info.m_eEndReason + "; connected=" + peer.Connected);
                peer.RemoteEnded = true;
                peer.CloseStarted = DateTime.UtcNow;
                if (!peer.Connected) peer.Dead = true;
            }
        }
        public static void Tick()
        {
            if (!Active) return;
            SteamAPI.RunCallbacks();
            while (onMain.TryDequeue(out var action)) action();
            if (DateTime.UtcNow >= nextNetworkSample) SampleNetwork();
            if (!host && !guestConnected && (DateTime.UtcNow - startedUtc).TotalSeconds > 40)
            {
                LastDisconnect = "Steam 连接超时，请检查房间码和 Steam 网络。";
                Log.FileOnly("Steam relay: guest connection timed out before connecting");
                if (Session.IsActive) Session.TransportLost(LastDisconnect); else Stop();
                return;
            }
            foreach (var peer in new List<Peer>(peers.Values))
            {
                if (!peer.Connected && (DateTime.UtcNow - peer.CreatedUtc).TotalSeconds > 40) peer.Dead = true;
                if (peer.Dead)
                {
                    Close(peer);
                    if (!host)
                    {
                        LastDisconnect = peer.Failure ?? "Steam 连接已断开。";
                        if (Session.IsActive) Session.TransportLost(LastDisconnect); else Stop();
                        return;
                    }
                    continue;
                }
                if (!peer.Connected || !peer.Attached) continue;
                if (peer.RemoteEnded)
                {
                    int count = Receive(peer, true);
                    if (peer.Dead || (count < 32 && Volatile.Read(ref peer.PendingTcpWrites) == 0) || (DateTime.UtcNow - peer.CloseStarted).TotalSeconds > 3)
                    {
                        if (!host) LastDisconnect = peer.Failure;
                        Close(peer);
                        // Closing the local TCP bridge lets RoomConnection consume any
                        // final rejection before it reports the disconnect.
                    }
                    continue;
                }
                if (peer.ReadEnded)
                {
                    Send(peer);
                    if (peer.Dead || (peer.PendingSteam == null && peer.ToSteam.Count == 0))
                    {
                        Close(peer, !peer.Dead);
                        if (!host) { Session.TransportLost("本地房间连接已关闭。"); return; }
                    }
                    continue;
                }
                Receive(peer, false);
                if (!peer.Dead) Send(peer);
            }
        }
        private static void SampleNetwork()
        {
            nextNetworkSample = DateTime.UtcNow.AddSeconds(1);
            int worstPing = -1, count = 0;
            bool interrupted = false, connecting = false;
            foreach (var peer in peers.Values)
            {
                if (peer.Dead || peer.RemoteEnded) { interrupted = true; continue; }
                if (!peer.Connected) { connecting = true; continue; }
                try
                {
                    var status = new SteamNetConnectionRealTimeStatus_t { reserved = new uint[16] };
                    var lane = new SteamNetConnectionRealTimeLaneStatus_t { reserved = new uint[10] };
                    if (SteamNetworkingSockets.GetConnectionRealTimeStatus(peer.Handle, ref status, 0, ref lane) != EResult.k_EResultOK ||
                        status.m_nPing < 0) continue;
                    worstPing = Math.Max(worstPing, status.m_nPing);
                    count++;
                }
                catch (Exception) { /* Optional diagnostics must not disconnect the session. */ }
            }
            NetworkStatus = interrupted ? "Steam 连接中断" :
                count > 0 ? (count > 1 ? "Steam 最高延迟 " : "Steam 延迟 ") + worstPing + " ms" +
                    (worstPing >= 250 ? "（延迟较高）" : "") :
                connecting ? "Steam 正在连接……" : peers.Count > 0 ? "Steam 已连接，等待延迟数据" : "";
        }
        private static int Receive(Peer peer, bool connectionEnded)
        {
            // Do not remove Steam messages until the TCP writer has room for
            // them. Otherwise a slow disk/downloader could overflow ToTcp.
            int available = Math.Min(32, peer.ToTcp.BoundedCapacity - peer.ToTcp.Count);
            if (available <= 0) return 32;
            var messages = new IntPtr[32];
            int count = SteamNetworkingSockets.ReceiveMessagesOnConnection(peer.Handle, messages, available);
            if (count < 0) { if (!connectionEnded) { peer.Failure = "Steam 接收消息失败。"; peer.Dead = true; } return 0; }
            for (int i = 0; i < count; i++)
            {
                try
                {
                    var message = SteamNetworkingMessage_t.FromIntPtr(messages[i]);
                    if (message.m_cbSize < 1 || message.m_cbSize > MaxChunk) { peer.Dead = true; continue; }
                    var bytes = new byte[message.m_cbSize];
                    Marshal.Copy(message.m_pData, bytes, 0, bytes.Length);
                    Interlocked.Increment(ref peer.PendingTcpWrites);
                    if (!peer.ToTcp.TryAdd(bytes)) { Interlocked.Decrement(ref peer.PendingTcpWrites); peer.Failure = "房间接收队列已满。"; peer.Dead = true; }
                }
                catch { peer.Dead = true; }
                finally { SteamNetworkingMessage_t.Release(messages[i]); }
            }
            // A full reduced batch does not prove that Steam's queue is empty.
            return count == available && available < 32 ? 32 : count;
        }
        private static void Send(Peer peer)
        {
            for (int i = 0; i < 64; i++)
            {
                if (peer.PendingSteam == null && !peer.ToSteam.TryTake(out peer.PendingSteam)) break;
                var bytes = peer.PendingSteam;
                var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                try
                {
                    long messageNumber;
                    var result = SteamNetworkingSockets.SendMessageToConnection(peer.Handle, pin.AddrOfPinnedObject(), (uint)bytes.Length, 9, out messageNumber);
                    if (result == EResult.k_EResultLimitExceeded) break;
                    if (result != EResult.k_EResultOK) { peer.Failure = "Steam 发送消息失败：" + result; peer.Dead = true; break; }
                    peer.PendingSteam = null;
                }
                finally { pin.Free(); }
            }
        }
        private static void Close(Peer peer, bool linger = false)
        {
            peers.Remove(peer.Id);
            peer.Dispose();
            SteamNetworkingSockets.CloseConnection(peer.Handle, 0, "", linger);
        }
        public static void Stop()
        {
            generation++;
            try { guestListener?.Stop(); } catch { }
            guestListener = null;
            foreach (var peer in new List<Peer>(peers.Values)) { try { Close(peer); } catch { peer.Dispose(); } }
            peers.Clear();
            if (listen != HSteamListenSocket.Invalid) { try { SteamNetworkingSockets.CloseListenSocket(listen); } catch { } }
            listen = HSteamListenSocket.Invalid; guestConnection = HSteamNetConnection.Invalid;
            callback?.Dispose(); callback = null; guestConnected = false; guestHostId = 0;
            GuestRoom = null; NetworkStatus = null; nextNetworkSample = default;
            while (onMain.TryDequeue(out var action)) { try { action(); } catch { } }
        }
        private sealed class Peer : IDisposable
        {
            public readonly HSteamNetConnection Handle;
            public readonly DateTime CreatedUtc = DateTime.UtcNow;
            public uint Id => Handle.m_HSteamNetConnection;
            public volatile bool Connected, Attached, Dead, ReadEnded, RemoteEnded;
            public volatile string Failure;
            public DateTime CloseStarted;
            public int PendingTcpWrites;
            public readonly BlockingCollection<byte[]> ToSteam = new BlockingCollection<byte[]>(MaxQueuedChunks);
            public byte[] PendingSteam; // Accessed only by the editor thread.
            public readonly BlockingCollection<byte[]> ToTcp = new BlockingCollection<byte[]>(256);
            private readonly CancellationTokenSource stop = new CancellationTokenSource();
            private TcpClient socket;
            public Peer(HSteamNetConnection handle) { Handle = handle; }
            public void Attach(TcpClient client)
            {
                if (Dead || Attached) { client.Close(); return; }
                socket = client; socket.NoDelay = true; Attached = true;
                Task.Run(ReadLoop); Task.Run(WriteLoop);
            }
            private void ReadLoop()
            {
                try
                {
                    var stream = socket.GetStream(); var buffer = new byte[MaxChunk];
                    while (!Dead)
                    {
                        int count = stream.Read(buffer, 0, buffer.Length);
                        if (count == 0) { ReadEnded = true; break; }
                        var bytes = new byte[count]; Buffer.BlockCopy(buffer, 0, bytes, 0, count);
                        // When Steam is slower than the local room, block this
                        // worker instead of dropping the room connection. TCP
                        // naturally slows the sender while memory stays bounded.
                        ToSteam.Add(bytes, stop.Token);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { if (!Dead) { Failure = "本地房间读取失败：" + ex.GetType().Name; Dead = true; } }
            }
            private void WriteLoop()
            {
                try { foreach (var bytes in ToTcp.GetConsumingEnumerable()) { try { socket.GetStream().Write(bytes, 0, bytes.Length); } finally { Interlocked.Decrement(ref PendingTcpWrites); } } }
                catch { Dead = true; }
            }
            public void Dispose()
            {
                Dead = true;
                try { stop.Cancel(); } catch { }
                try { ToTcp.CompleteAdding(); } catch { }
                try { socket?.Close(); } catch { }
            }
        }
#if STEAM_PROBE
        // Only compiled into the isolated local test executable, never the shipped mod.
        internal static void AttachProbePair(HSteamNetConnection first, TcpClient firstTcp, HSteamNetConnection second, TcpClient secondTcp)
        {
            Initialize(false); guestConnected = true;
            var a = new Peer(first) { Connected = true }; var b = new Peer(second) { Connected = true };
            peers.Add(a.Id, a); peers.Add(b.Id, b);
            a.Attach(firstTcp); b.Attach(secondTcp);
        }
#endif
    }
}
