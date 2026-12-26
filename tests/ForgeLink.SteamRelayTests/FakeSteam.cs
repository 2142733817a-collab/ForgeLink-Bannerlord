using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Steamworks
{
    public struct CSteamID { public ulong Value; public static explicit operator ulong(CSteamID id)=>id.Value; }
    public static class SteamUser { public static bool BLoggedOn()=>true; public static CSteamID GetSteamID()=>new() {Value=76561198000000001}; }
    public static class SteamFriends { public static string GetPersonaName()=>"测试玩家"; }
    public static class SteamAPI { public static bool IsSteamRunning()=>true; public static void RunCallbacks()=>FakeSteam.Dispatch(); }
    public static class SteamNetworkingUtils { public static void InitRelayNetworkAccess() { } }
    public enum EResult { k_EResultOK, k_EResultLimitExceeded, k_EResultFail }
    public enum ESteamNetworkingConnectionState { k_ESteamNetworkingConnectionState_Connecting, k_ESteamNetworkingConnectionState_Connected, k_ESteamNetworkingConnectionState_ClosedByPeer, k_ESteamNetworkingConnectionState_ProblemDetectedLocally }
    public struct SteamNetworkingIdentity { public ulong Id; public uint[] m_reserved; public void SetSteamID64(ulong id)=>Id=id; }
    public struct SteamNetworkingConfigValue_t { }
    public struct SteamNetConnectionRealTimeStatus_t { public uint[] reserved; public int m_nPing; }
    public struct SteamNetConnectionRealTimeLaneStatus_t { public uint[] reserved; }
    public struct HSteamListenSocket
    {
        public uint Value; public static HSteamListenSocket Invalid=>new();
        public static bool operator ==(HSteamListenSocket a,HSteamListenSocket b)=>a.Value==b.Value;
        public static bool operator !=(HSteamListenSocket a,HSteamListenSocket b)=>!(a==b);
        public override bool Equals(object x)=>x is HSteamListenSocket o && o==this; public override int GetHashCode()=>Value.GetHashCode();
    }
    public struct HSteamNetConnection
    {
        public uint m_HSteamNetConnection; public static HSteamNetConnection Invalid=>new();
        public static bool operator ==(HSteamNetConnection a,HSteamNetConnection b)=>a.m_HSteamNetConnection==b.m_HSteamNetConnection;
        public static bool operator !=(HSteamNetConnection a,HSteamNetConnection b)=>!(a==b);
        public override bool Equals(object x)=>x is HSteamNetConnection o && o==this; public override int GetHashCode()=>m_HSteamNetConnection.GetHashCode();
    }
    public struct SteamNetConnectionInfo_t { public HSteamListenSocket m_hListenSocket; public ESteamNetworkingConnectionState m_eState; public int m_eEndReason; }
    public struct SteamNetConnectionStatusChangedCallback_t { public HSteamNetConnection m_hConn; public SteamNetConnectionInfo_t m_info; }
    public sealed class Callback<T> : IDisposable
    {
        public static Callback<T> Create(Action<T> action) { FakeSteam.Callback=(Action<SteamNetConnectionStatusChangedCallback_t>)(object)action; return new(); }
        public void Dispose() { FakeSteam.Callback=null; }
    }
    public struct SteamNetworkingMessage_t
    {
        public IntPtr m_pData; public int m_cbSize;
        public static SteamNetworkingMessage_t FromIntPtr(IntPtr p)=>FakeSteam.Messages[p];
        public static void Release(IntPtr p) { var m=FakeSteam.Messages[p]; FakeSteam.Messages.Remove(p); Marshal.FreeHGlobal(m.m_pData); Marshal.FreeHGlobal(p); }
    }
    public static class FakeSteam
    {
        public static Action<SteamNetConnectionStatusChangedCallback_t> Callback;
        public static readonly ConcurrentQueue<SteamNetConnectionStatusChangedCallback_t> Events=new();
        public static readonly ConcurrentQueue<byte[]> Incoming=new(), Outgoing=new();
        public static readonly ConcurrentQueue<bool> CloseLingers=new();
        public static bool RoutePair;
        public static bool SendLimited;
        public static readonly ConcurrentDictionary<uint,ConcurrentQueue<byte[]>> RoutedIncoming=new();
        public static readonly Dictionary<IntPtr,SteamNetworkingMessage_t> Messages=new();
        public static void Dispatch() { while(Events.TryDequeue(out var e)) Callback?.Invoke(e); }
        public static void Signal(uint connection,uint listener,ESteamNetworkingConnectionState state,int reason=0)=>Events.Enqueue(new() {m_hConn=new(){m_HSteamNetConnection=connection},m_info=new(){m_hListenSocket=new(){Value=listener},m_eState=state,m_eEndReason=reason}});
    }
    public static class SteamNetworkingSockets
    {
        public static EResult GetConnectionRealTimeStatus(HSteamNetConnection handle, ref SteamNetConnectionRealTimeStatus_t status,
            int count, ref SteamNetConnectionRealTimeLaneStatus_t lanes)
        { status.m_nPing = 86; return EResult.k_EResultOK; }
        public static HSteamListenSocket CreateListenSocketP2P(int port,int n,SteamNetworkingConfigValue_t[] options)=>new(){Value=77};
        public static HSteamNetConnection ConnectP2P(ref SteamNetworkingIdentity id,int port,int n,SteamNetworkingConfigValue_t[] options)=>new(){m_HSteamNetConnection=88};
        public static EResult AcceptConnection(HSteamNetConnection h)=>EResult.k_EResultOK;
        public static bool CloseConnection(HSteamNetConnection h,int reason,string msg,bool linger) { FakeSteam.CloseLingers.Enqueue(linger); return true; }
        public static bool CloseListenSocket(HSteamListenSocket h)=>true;
        public static EResult SendMessageToConnection(HSteamNetConnection h,IntPtr ptr,uint length,int flags,out long num)
        { num=1; if (FakeSteam.SendLimited) return EResult.k_EResultLimitExceeded; var data=new byte[length]; Marshal.Copy(ptr,data,0,(int)length); if (FakeSteam.RoutePair) FakeSteam.RoutedIncoming.GetOrAdd(h.m_HSteamNetConnection == 88 ? 99U : 88U,_=>new()).Enqueue(data); else FakeSteam.Outgoing.Enqueue(data); return EResult.k_EResultOK; }
        public static int ReceiveMessagesOnConnection(HSteamNetConnection h,IntPtr[] ptrs,int max)
        {
            int count=0;
            var queue = FakeSteam.RoutePair ? FakeSteam.RoutedIncoming.GetOrAdd(h.m_HSteamNetConnection,_=>new()) : FakeSteam.Incoming;
            while(count<max && queue.TryDequeue(out var bytes))
            {
                var data=Marshal.AllocHGlobal(bytes.Length); Marshal.Copy(bytes,0,data,bytes.Length);
                var p=Marshal.AllocHGlobal(1); FakeSteam.Messages.Add(p,new(){m_pData=data,m_cbSize=bytes.Length}); ptrs[count++]=p;
            }
            return count;
        }
    }
}
namespace ForgeLink.Editor { internal static class Session { public static string Stopped; public static bool IsActive => false; public static void TransportLost(string text)=>Stopped=text; } internal static class Log { public static void FileOnly(string text) { } } }
