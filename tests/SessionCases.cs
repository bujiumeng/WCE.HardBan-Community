using System;
using System.Collections.Generic;
using UnityEngine;
using Mirror;
namespace UnityEngine {
    static class Time { public static float unscaledTime; }
    static class Debug { public static void Log(string s){} public static void LogWarning(string s){} }
}
namespace Mirror {
    class NetworkConnectionToClient {
        public int connectionId;
        public ulong uid;
        public string name, kick;
        public NetworkConnectionToClient(int id,ulong player,string pid="x",string key=""){connectionId=id;uid=player;name=pid;kick=key;}
    }
    static class NetworkServer {
        public static bool active=true;
        public static NetworkConnectionToClient localConnection=new(0,1,"host");
        public static Dictionary<int,NetworkConnectionToClient> connections=new();
    }
}
namespace WceHardBan {
    class NetManager {
        public string UOSRoomCode="test";
        public bool host=true;
        public bool IsHost()=>host;
        public bool IsClientOnly()=>!host;
    }
    static class NetRuntime { public static bool IsServer=true,IsConnected=true; }
    static class HostIntegrity { public static bool Compromised;public static string Reason="test"; }
    class RoleData { public string PlayerID; }
    class Unit {
        public ulong UID;
        public bool isPlayer=true,isActived=true;
        public RoleData data=new();
        public T GetData<T>() where T:class => data as T;
        public Unit(ulong id,string pid){UID=id;data.PlayerID=pid;}
    }
    class Room {
        public Dictionary<ulong,Unit> mPlayers=new();
        public Dictionary<ulong,NetworkConnectionToClient> mPlayerConnections=new();
        public Dictionary<NetworkConnectionToClient,ulong> mPlayerUIDByConnection=new();
        public Dictionary<ulong,int> mPlayerSeats=new();
        public Dictionary<int,int> mSeatJoinIds=new();
        public List<NetworkConnectionToClient> mCacheConnecntion=new();
    }
    class RoomManager {
        public Room CurrentRoom=new();
        public HashSet<ulong> audio=new(),ready=new();
        public HashSet<string> kicked=new();
        public RoomManager GetLoginMessageHandler()=>this;
        public string GetKickIdentity(NetworkConnectionToClient c)=>c.kick;
        public string GetPlayerID(NetworkConnectionToClient c)=>c.name;
        public bool IsPlayerKicked(string key)=>kicked.Contains(key);
        public void KickRoomPlayer(ulong uid)=>kicked.Add(CurrentRoom.mPlayerConnections[uid].kick);
        public bool CanMuteRoomPlayer(ulong uid)=>ready.Contains(uid);
        public bool IsPlayerVoiceMuted(ulong uid)=>audio.Contains(uid);
        public void TogglePlayerVoiceMute(ulong uid){if(ready.Contains(uid)&&!audio.Remove(uid))audio.Add(uid);}
    }
    static class MonoSingletonT<T> where T:new() {public static T Instance=new();public static bool IsSingletonActive()=>true;}
    static class Shared {public static void ClearSessionKeys(){} }
    static class Sw { public static bool AntiBomb=true, Master=true,Gray; }
    static class Whitelist {public static bool safe; public static bool Is(Unit u)=>safe;}
    static class AiDecoy {public static bool IsDecoy(ulong uid)=>false;}
    static class JoinBlock {public static int adds;public static void Remember(string pid,string k)=>adds++;}
    static class Toasts {public static void Notice(string a,string b){}}
    static class RoomDiagnostics {
        public static void KickRequested(NetworkConnectionToClient c){}
    }
    static class PacketGuard {
        public static int Storms,drops,rate;
        public const float DropHold=8;
        public static int RateOf(NetworkConnectionToClient c)=>rate;
        public static bool press;
        public static bool Sustained(NetworkConnectionToClient c)=>press;
        public static NetworkConnectionToClient TopSender(out int x){x=0;return null;}
        public static void DropAll(NetworkConnectionToClient c)=>drops++;
        public static void ForgetConnection(NetworkConnectionToClient c){}
    }
    static partial class Core {
        static int hits,n;
        static RoomManager rm=MonoSingletonT<RoomManager>.Instance;
        static Room room=rm.CurrentRoom;
        public static ulong UidOf(NetworkConnectionToClient c)=>c.uid;
        public static Unit UnitOf(ulong uid)=>room.mPlayers.GetValueOrDefault(uid);
        public static string NameOf(Unit u)=>"同名";
        public static ulong SelfUid()=>1;
        public static IEnumerable<Unit> PlayerList()=>room.mPlayers.Values;
        static void Kill(NetworkConnectionToClient c,ulong uid,string why,bool hard,string nm)=>hits++;
        static void Check(bool ok,string label){if(!ok)throw new Exception(label); n++;}
        static void Main(){
            var nm=MonoSingletonT<NetManager>.Instance;
            var a=new NetworkConnectionToClient(2,2,"A","steam:76561198000000123");
            var b=new NetworkConnectionToClient(2,3,"B","steam:76561198000000456");
            var w=new NetworkConnectionToClient(4,4);
            var players=room.mPlayers;
            players[1]=new(1,"host");players[2]=new(2,"A");players[3]=new(3,"B");
            var conns=NetworkServer.connections;conns[2]=a;
            Time.unscaledTime=10;
            HostGate.Tick();HostGate.Tick();Check(!HostGate.CanToggleMaster&&HostGate.Checks==1,"重复检查不得解锁");
            Time.unscaledTime+=.25f;HostGate.Tick();Check(!HostGate.CanToggleMaster,"验证第二次");
            Time.unscaledTime+=.25f;HostGate.Tick();Check(HostGate.CanToggleMaster,"验证三次");
            nm.UOSRoomCode="B";HostGate.Tick();Check(!HostGate.CanToggleMaster,"换房复核");
            nm.host=false;Time.unscaledTime+=1;HostGate.Tick();Check(!HostGate.CanToggleMaster,"客户端锁");
            nm.host=true;for(int i=0;i<3;i++){Time.unscaledTime++;HostGate.Tick();}
            Check(HostGate.CanToggleMaster,"再次开房");
            SteamId.Tick();Check(SteamId.Of("a",0).EndsWith("123"),"绑定");
            Check(SteamId.Of("B",2)=="","身份优先");
            Check(SteamId.FromKick("steam:00000000000000000")=="","无效身份");
            RecordPreJoin(a,"a");Check(!ApplyPreJoin(b)&&hits==0,"编号复用");
            conns[2]=b;PumpPreJoin();Check(PendingBans.Count==0&&hits==0,"旧连接失效");
            RecordPreJoin(b,"b");ForgetConnection(a);Check(SteamId.Of("A",2)=="","断开时清绑定");
            Check(ApplyPreJoin(b)&&!ApplyPreJoin(b)&&hits==1,"新连接保留，单次落实");
            RecordPreJoin(b,"b");Time.unscaledTime+=121;Check(!ApplyPreJoin(b),"记录过期");
            RecordPreJoin(b,"b");Sw.Gray=true;Check(!ApplyPreJoin(b)&&hits==1,"灰度");
            Sw.Gray=false;RecordPreJoin(b,"b");Whitelist.safe=true;Check(!ApplyPreJoin(b)&&hits==1,"白名单");
            Whitelist.safe=false;RecordPreJoin(NetworkServer.localConnection,"h");Check(PendingBans.Count==0,"房主排除");
            room.mPlayerConnections[2]=a;room.mPlayerConnections[3]=b;rm.kicked.Add(a.kick);
            KickTracked(rm,2,"A",a);Check(JoinBlock.adds==0,"保留房主原生踢出");
            KickTracked(rm,3,"B",b);Check(JoinBlock.adds==1,"跟踪本模组创建的踢出");
            room.mPlayerConnections[9]=w;players[9]=null;room.mPlayerUIDByConnection[w]=9;
            room.mPlayerSeats[9]=18;room.mSeatJoinIds[18]=1;
            room.mCacheConnecntion.Add(w);room.mCacheConnecntion.Add(b);
            JoinGuard.Clean();Check(!players.ContainsKey(9)&&!room.mPlayerSeats.ContainsKey(9)&&!room.mSeatJoinIds.ContainsKey(18),"失效席位");
            Check(!room.mPlayerUIDByConnection.ContainsKey(w)&&room.mCacheConnecntion.Count==1&&room.mCacheConnecntion[0]==b,"保留待加入连接");
            players[10]=null;room.mPlayerConnections[10]=b;room.mPlayerUIDByConnection[b]=3;
            JoinGuard.Clean();Check(room.mPlayerUIDByConnection[b]==3&&room.mCacheConnecntion.Count==1,"新旧映射重合");
            Detect.MuteManual(1);Detect.MuteManual(99);Check(Detect.MutedCount()==0,"跳过自己与失效目标");
            Detect.MuteManual(2);Check(Detect.Muted(2)&&!Detect.Muted(3)&&!rm.audio.Contains(2),"同名与未注册语音");
            rm.ready.Add(2);Detect.TickVoice();Check(rm.audio.Contains(2),"注册后补静音");
            Time.unscaledTime+=600;Detect.TickVoice();Check(Detect.MutedCount()==0&&!rm.audio.Contains(2),"语音和音效到期");
            rm.audio.Add(2);Detect.MuteManual(2);Detect.Unmute(2);Check(rm.audio.Contains(2)&&!Detect.Muted(2),"保留原生静音");
            rm.audio.Clear();players[2].data.PlayerID="";Detect.MuteManual(2);
            players[2].data.PlayerID="A";Check(Detect.Muted(2),"身份就绪");
            players[2]=new(2,"D");Check(!Detect.Muted(2),"临时编号复用");
            players[4]=new(4,"A");Check(Detect.Muted(4),"改名重连");Detect.Unmute(4);
            players[5]=new(5,"");Detect.MuteManual(5);players[5]=new(5,"E");
            Check(!Detect.Muted(5)&&Detect.MutedCount()==0,"未完成认证前换人");
            for(int i=0;i<20;i++)Check(AntiBomb.NoteBorn(b,3),"未超过窗口");
            Check(!AntiBomb.NoteBorn(b,3)&&PacketGuard.drops==1,"超限短时抑制");
            Time.unscaledTime+=8;Check(AntiBomb.NoteBorn(b,3),"冷却正常结束");
            Sw.Gray=true;for(int i=0;i<35;i++)AntiBomb.NoteBorn(b,3);
            Check(PacketGuard.drops==1,"只记录不静默");
            Sw.Gray=false;AntiBomb.Reset();PacketGuard.rate=105;AntiBomb.Tick();Check(PacketGuard.drops==1,"单秒峰值");
            Time.unscaledTime+=1;AntiBomb.Tick();Check(PacketGuard.drops==1,"稳定普通负载不拦截");
            PacketGuard.press=true;PacketGuard.rate=200;
            Time.unscaledTime+=1;AntiBomb.Tick();Check(PacketGuard.drops==2,"完整窗口持续超限");
            NetworkServer.active=false;Check(!HostGate.CanToggleMaster,"服务端离线");
            Console.WriteLine("session PASS "+n+" assertions");
        }
    }
}
