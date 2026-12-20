using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;

// 纯内存替身。只测计时、状态隔离、消息完整性和读取位置，不打开网络连接。
namespace UnityEngine {
    static class Time { public static float unscaledTime; }
    static class Debug {
        public static int Warnings;
        public static void LogWarning(string s){Warnings++;}
        public static void Log(string s){}
    }
}
namespace Mirror {
    class NetworkConnectionToClient { public int connectionId; }
    static class NetworkServer {
        public static Dictionary<int,NetworkConnectionToClient> connections=new();
        public static NetworkConnectionToClient localConnection=new();
    }
    static class Channels { public const int Reliable=0; }
    class NetworkReader {
        public ushort Id=1;
        public int Position=4,End=6;
        public int Remaining=>End-Position;
        public ushort ReadUShort(){Position+=2;return Id;}
        public ulong ElementMarker;
    }
    struct TeacherSlashEnd_C2S {public ulong[] eraserTargetUIDs;}
    class Writer: IDisposable {public int Position; public void Dispose(){}}
    static class NetworkWriterPool {public static Writer Get()=>new();}
    static class NetworkMessages {
        public static ushort GetId<T>()=>2;
        public static bool Known=true;
        public static bool TryResolveMessageType(ushort id,out Type t){t=typeof(object);return Known;}
        public static bool Calibrate=true;
        public static void Pack(TeacherSlashEnd_C2S m,Writer w){
            w.Position=Calibrate?9+(m.eraserTargetUIDs?.Length??0)*5:0;
        }
    }
    static class Compression {
        public static ulong DecompressVarUInt(NetworkReader r){
            if(r.Remaining<1)throw new InvalidOperationException();
            r.Position++;return r.ElementMarker;
        }
    }
}
namespace WceHardBan {
    static class AnchorGuard { public static int reset;public static void Forget(ulong uid)=>reset++; }
    static class Core {
        public static bool loading,banned;
        public static int checks;
        public static ulong UidOf(NetworkConnectionToClient c){checks++;return 1;}
        public static bool InTeleportGrace()=>loading;
        public static bool InRoundGrace()=>false;
        public static bool IsBannedUid(ulong uid)=>banned;
    }
    static class Sw {public static bool AggressiveAntiBomb=true;}
    static class MapRefresh {public static bool IsRefreshing=>false;}
    static class PacketGuard {
        static ushort _syncTransformId;
        static float _nextSyncRestore;
        static bool HasServerHandler(ushort id)=>true;
        static void TryRestoreSyncTransform(){}
        static bool TryFirstMessageId(ArraySegment<byte> x,out ushort id){id=0;return false;}
        /* SOURCE */
        static int checks;
        static void Check(bool ok,string test){if(!ok)throw new Exception(test);checks++;}
        static bool Native(NetworkConnectionToClient c,int channel=1,NetworkReader r=null){
            bool result=false;
            bool run=Prefix(c,r??new NetworkReader(),channel,ref result);
            if(!run&&!result)throw new Exception("跳过消息不能令游戏断开");
            return run;
        }
        static bool Allowed(NetworkConnectionToClient c)=>OnTransportDataPrefix(c.connectionId,default,1);
        static void Main(){
            ReceiveWindow w=default;
            bool exceeded=false;
            for(int i=0;i<170;i++)exceeded|=w.Observe(.06f,150,3);
            Check(!exceeded&&w.LastRate(.3f)==0,"不能用一帧估算整秒");
            Check(!w.Observe(1.1f,150,3)&&w.Consecutive==1,"一次集中补发");
            Check(!w.Observe(2.2f,150,3)&&w.Consecutive==0,"一次正常即重置");
            w=default;
            for(int sec=0;sec<3;sec++){
                for(int j=0;j<151;j++)exceeded|=w.Observe(sec,150,3);
            }
            Check(!exceeded&&w.Consecutive==2&&w.Observe(3,150,3),"三个完整窗口持续超限");
            Check(!w.Observe(5,150,3)&&w.LastRate(5)==0&&w.Consecutive==0,"长帧后重新采样");
            w.Observe(5.3f,150,3);w.Observe(5.2f,150,3);
            Check(w.Count==1,"时钟回退丢弃旧样本");
            Time.unscaledTime=10;
            MessageIntegrity.Boot();
            Check(MessageIntegrity.Ready,"正常写入器");
            var reader=new NetworkReader{Id=2,End=18,ElementMarker=2};
            Check(MessageIntegrity.ReadHeader(reader,out ushort id)&&id==2&&reader.Position==4,"完整消息不移动读取位置");
            reader.End--;
            Check(!MessageIntegrity.ReadHeader(reader,out _)&&reader.Position==4,"不完整消息保留游标");
            reader.End=13;reader.ElementMarker=1;
            Check(MessageIntegrity.ReadHeader(reader,out _)&&reader.Position==4,"空列表正常");
            reader.ElementMarker=0;
            Check(MessageIntegrity.ReadHeader(reader,out _)&&reader.Position==4,"空引用正常");
            reader.End=6;
            Check(!MessageIntegrity.ReadHeader(reader,out _)&&reader.Position==4,"缺少消息体");
            NetworkMessages.Calibrate=false;MessageIntegrity.Boot();
            Check(!MessageIntegrity.Ready&&MessageIntegrity.ReadHeader(reader,out _),"版本不匹配交回游戏");
            NetworkMessages.Calibrate=true;MessageIntegrity.Boot();
            var a=new NetworkConnectionToClient{connectionId=7};
            var b=new NetworkConnectionToClient{connectionId=8};
            NetworkServer.connections[7]=a;
            NetworkServer.connections[8]=b;
            int warnings=Debug.Warnings;
            bool quiet=true;
            for(int i=0;i<367;i++)quiet&=!Native(a,1,reader);
            Check(quiet&&Incomplete==367&&Debug.Warnings==warnings+1&&reader.Position==4,"多次不完整消息仅输出一次警告");
            Check(Native(a)&&Allowed(a)&&RateOf(a)==0,"正常消息紧接着通过");
            bool passed=true;
            for(int i=1;i<BurstLimit;i++)passed&=Native(a);
            Check(passed&&Core.checks<=2,"短时正常流量限制身份查询频率");
            Check(!Native(a)&&ShortBursts==1&&Allowed(a),"瞬时超量无法触发长时限制");
            Check(Native(a,Channels.Reliable),"优先保留关键状态消息");
            Check(Native(b)&&ShortBursts==1,"其他连接正常");
            Time.unscaledTime+=.11f;
            Check(Native(a)&&AnchorGuard.reset>0,"短窗后立即恢复并重建测速基准");
            DropAll(a);Check(!Allowed(a)&&Allowed(b),"持续限制仅命中对应连接");
            var c=new NetworkConnectionToClient{connectionId=7};
            NetworkServer.connections[7]=c;
            Check(Allowed(c)&&Native(c),"编号复用无继承");
            DropAll(a);
            Check(Allowed(c),"迟到回调无权影响新连接");
            DropAll(c);ForgetConnection(a);Check(!Allowed(c),"旧连接清理保留新状态");
            Time.unscaledTime+=DropHold+.01f;
            Check(Allowed(c)&&Native(c)&&RateOf(c)==0,"限制到时正常恢复");
            ResetSession();DropAll(c);
            Check(!Allowed(c),"未进入解包流程也可按当前连接处理");
            NetworkServer.connections[7]=a;
            Check(Allowed(a)&&Native(a),"只有传输数据时编号复用同样安全");
            NetworkServer.connections.Clear();PruneMap();PruneTransport(Time.unscaledTime);
            Check(Map.Count==0&&TransportStates.Count==0,"漏掉离开通知时也清理");
            Allowed(a);PruneTransport(Time.unscaledTime+5f);
            Check(Unknown.Count==0,"未映射连接的计数及时过期");
            ResetSession();NetworkServer.connections[8]=b;
            Core.loading=true;
            for(int i=0;i<300;i++)passed&=Native(b);
            Check(passed&&ShortBursts==0,"切场后补发");
            Core.loading=false;
            NetworkMessages.Known=false;for(int i=0;i<5;i++)Native(b);
            NetworkMessages.Known=true;Check(Native(b),"未知消息仅跳过当前消息");
            Core.banned=true;for(int i=0;i<45;i++)Native(b);
            Check(!Allowed(b),"未知消息日志限频不干扰独立名单状态检查");
            ResetSession();
            Check(Map.Count==0&&Unknown.Count==0&&TransportStates.Count==0&&Incomplete==0&&ShortBursts==0,"跨房清理");
            Console.WriteLine("traffic PASS "+checks+" assertions");
        }
    }
}
