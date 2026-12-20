using System;
using System.Collections.Generic;
using System.Reflection;
using Mirror;
using UnityEngine;
namespace UnityEngine {
    static class Time {internal static float unscaledTime=1;}
    static class Debug {internal static void Log(string s){} internal static void LogWarning(string s){throw new Exception(s);}}
    struct Vector3 {
        public float x,y,z;
        public Vector3(float a,float b=0,float c=0){x=a;y=b;z=c;}
        public static float Distance(Vector3 a,Vector3 b)=>(float)Math.Sqrt(Math.Pow(a.x-b.x,2)+Math.Pow(a.y-b.y,2)+Math.Pow(a.z-b.z,2));
    }
    static class Mathf {public static float Min(float a,float b)=>Math.Min(a,b);}
    class Transform {public Vector3 position;public Transform parent; public bool IsChildOf(Transform t)=>t==parent;public void SetParent(Transform t,bool keep){parent=t;}}
}
namespace Mirror {
    class NetworkConnectionToClient {public ulong uid;}
    static class Channels {public const int Reliable=0;}
    static class NetworkServer {public static bool active=true;public static NetworkConnectionToClient localConnection=new();}
}
namespace WceHardBan {
    class StudentReleaseMessageRequest_C2S {public ulong studentUID,teacherUID,pillarUID,pliersUID;}
    static class HostGate {public static bool IsHost=true;}
    static class Sw {public static bool Master=true, RemoteReleaseCheck=true,ReleaseCheck=true;}
    static class Whitelist {public static bool Is(Unit u)=>false;}
    static class Detect {public static int hits; public static bool Hit(NetworkConnectionToClient c,ulong uid,string reason){hits++;return false;}}
    struct MountingPointDataNet {public ulong MountingUID; public bool HaveValue,isSync,resetLocalScale;}
    struct Net {public MountingPointDataNet MountingPointNet;}
    class RoleData {public Net NetData;}
    class PunishPillarComponent {public Unit bindStudent;}
    class BeCatchedComponent {public Unit catcher;}
    class ChairComponent {public Unit sitter;public Transform sitPosTrans=new();}
    class UnitStateStudentSit {public Unit owner;}
    class SyncTransformComponet {
        public Unit owner;public int snapshots,resumes;
        public void SetStopSyncState(bool a,bool b){if(!a&&!b)resumes++;}
        public void ApplySnapshotImmediately(Vector3 p,Vector3 r){owner.Position=p;snapshots++;}
    }
    class Unit {
        public int ID=2001;public bool IsStudent=>!IsTeacher;
        public ulong UID; public bool isPlayer=true,isActived=true,IsDead,IsTeacher,IsSitting,IsOnBed,isLocal;
        public Vector3 Position;
        public Unit currentSitUnit;
        public Transform transform=new();
        public int state;
        public int CurState()=>state;
        public Dictionary<Type,object> components=new();
        public T GetComponent<T>() where T:class=>components.GetValueOrDefault(typeof(T)) as T;
        public T GetData<T>() where T:class=>GetComponent<T>();
        public T Put<T>(T value){components[typeof(T)]=value;return value;}
    }
    static class Core {
        public static Dictionary<ulong,Unit> all=new();
        public static List<Unit> players=new();
        public static HashSet<ulong> locked=new();
        public static List<Unit> RoomPlayerList()=>players;
        public static ulong UidOf(NetworkConnectionToClient c)=>c.uid;
        public static bool IsLocked(ulong uid)=>locked.Contains(uid);
        public static bool IsBanned(Unit u)=>false;
        public static Unit UnitOf(ulong u)=>all.GetValueOrDefault(u);
        public static string NameOf(Unit u)=>"示例";
        public static Unit Add(ulong id,bool player=true)=>all[id]=new(){UID=id,isPlayer=player};
    }
    struct SyncTransform_S2C {public Vector3 Position;public uint UnitID,PoseEpoch,Sequence;public ulong UnitUID;public bool IsCritical;}
    class Room {
        public NetworkConnectionToClient conn;
        public NetworkConnectionToClient GetConnectByPlayerUID(ulong id)=>conn?.uid==id?conn:null;
    }
    class RoomManager {public Room CurrentRoom=new();}
    class MonoSingletonT<T> where T:new() {public static T Instance=new();}
    static class SyncObserverGuard {public static bool SeatHookReady=true;}
    static class AiDecoy {public static bool IsDecoy(ulong id)=>false;}
    static class SyncRecovery {
        internal static int sent;
        internal static uint epoch=20;
        public static bool HasBody(SyncTransformComponet s,Unit a,uint e,uint? n)=>s?.owner==a&&epoch==e&&(!n.HasValue||n==1);
        public static int ReplayToObservers(Unit a,SyncTransformComponet s){sent++;return 1;}
        public static Vector3? recent;
        public static bool TryGetRecentPosition(Unit u,out Vector3 p){p=recent??default;return recent.HasValue;}
    }
    static class AnchorGuard {public static int reset; public static void Forget(ulong uid){reset++;}}
    static class Observer {
        /* REAL SEAT */
        public static bool Seat(Unit u,Unit other=null){
            _applySnapshot=typeof(SyncTransformComponet).GetMethod("ApplySnapshotImmediately");
            BeforeSeat(new UnitStateStudentSit{owner=u},out Unit old);
            try{return Prefix((other??u).GetComponent<SyncTransformComponet>(),new Vector3(1),default);}
            finally{AfterSeat(old);}
        }
        public static bool Ordinary(Unit u)=>Prefix(u.GetComponent<SyncTransformComponet>(),new Vector3(2),default);
    }
    static class FlowGuard {
        static float _lastTarget,_rescueLogAt;
        /* REAL FLOW */
        static int checks;
        static void Check(bool ok,string test){if(!ok)throw new Exception(test);checks++;}
        static void Main(){
            var a=Core.Add(1);
            var b=Core.Add(2);
            var pole=Core.Add(3,false);
            var chair=Core.Add(4,false);
            var bind=pole.Put(new PunishPillarComponent{bindStudent=b});
            var c=chair.Put(new ChairComponent{sitter=a});
            var role=a.Put(new RoleData());
            var sync=a.Put(new SyncTransformComponet{owner=a});
            var other=b.Put(new SyncTransformComponet{owner=b});
            Core.players.Add(a);
            var conn=new NetworkConnectionToClient{uid=1};
            var msg=new StudentReleaseMessageRequest_C2S{pillarUID=3,studentUID=2};
            Check(!Observer.Seat(a)&&sync.snapshots==1&&AnchorGuard.reset==1,"远端玩家坐下保留位置序列");
            Check(Observer.Ordinary(a)&&Observer.Seat(a,b),"离座钩子仅作用于对应角色");
            a.isLocal=true;Check(Observer.Seat(a),"不改本机原生行为");a.isLocal=false;
            Core.locked.Add(1);Check(Observer.Seat(a),"关押中不接管");Core.locked.Clear();
            Sw.Master=false;Check(Observer.Seat(a),"停用时保留游戏逻辑");Sw.Master=true;
            a.IsSitting=true;a.state=100;
            a.transform.parent=chair.transform;
            role.NetData.MountingPointNet=new(){HaveValue=true,MountingUID=4};
            void Scan(float s){Time.unscaledTime=s;SyncSanitizer.Tick();}
            Scan(2);Scan(4);
            Check(sync.resumes==0&&role.NetData.MountingPointNet.MountingUID==4,"坐姿不是抓捕释放");
            a.IsSitting=false;a.state=1;
            Scan(5);Scan(6);
            Check(sync.resumes==0,"椅子仍登记坐者时不抢先清理");
            c.sitter=null;Scan(7);Scan(7.5f);
            Check(sync.resumes==0,"暂时未同步仍等待");
            a.state=103;Scan(8);
            a.state=1;Scan(8.5f);
            Check(sync.resumes==0,"受罚中断后重新计时");
            Scan(9.3f);Scan(10);
            Check(sync.resumes==1&&a.transform.parent==null&&role.NetData.MountingPointNet.MountingUID==0,"持续残余椅子挂载只清一次");
            role.NetData.MountingPointNet=new(){HaveValue=true,MountingUID=3};
            Scan(11);Scan(13);
            Check(sync.resumes==1,"不清理木桩或其他合法挂载");
            Check(!Observer.Seat(a)&&Observer.SeatTransitions==2,"进入与退出均应用位置快照");
            a.Position=new Vector3(2.5f);
            Check(BeforeRelease(conn,msg),"近距离边界可救");
            a.Position=new Vector3(7);
            for(int i=0;i<20;i++)Check(!BeforeRelease(conn,msg),"位置未确认暂缓交互");
            Check(RemoteReleases==20&&Detect.hits==0,"同目标多次重试不处罚");
            SyncRecovery.recent=new Vector3(1);
            Check(BeforeRelease(conn,msg)&&Detect.hits==0,"动画落后使用最新确认位置");
            a.Position=new Vector3(1);SyncRecovery.recent=new Vector3(8);
            Check(!BeforeRelease(conn,msg),"新位置优先于旧显示位置");
            SyncRecovery.recent=null;
            a.Position=new Vector3(0,4);
            Check(!BeforeRelease(conn,msg)&&Detect.hits==0,"不同楼层只拦请求");
            a.Position=new Vector3(1);bind.bindStudent=null;
            Check(!BeforeRelease(conn,msg)&&Detect.hits==0,"绑定信息不完整不处罚");
            bind.bindStudent=b;Check(BeforeRelease(conn,msg),"同步恢复后立即可重试");
            Core.locked.Add(2);
            Check(!BeforeRelease(conn,msg),"普通救援不解除处罚");
            msg.pliersUID=5;Check(!BeforeRelease(conn,msg),"工具不解除处罚");
            a.IsTeacher=true;Check(!BeforeRelease(conn,msg),"老师不解除处罚");
            Core.locked.Clear();
            a.Position=new Vector3(8);msg.pliersUID=0;
            Check(BeforeRelease(conn,msg),"老师原生处理");
            a.IsTeacher=false;msg.pliersUID=5;Check(BeforeRelease(conn,msg),"工具交原生校验");
            msg.pliersUID=0;msg.studentUID=1;
            Check(BeforeRelease(conn,msg)&&Detect.hits==0,"木桩上可自己挣脱");
            var room=MonoSingletonT<RoomManager>.Instance.CurrentRoom;
            room.conn=conn;
            var pose=new SyncTransform_S2C{UnitUID=1,UnitID=2001,PoseEpoch=20,Sequence=1,IsCritical=true};
            bool Immediate()=>SeatRelay.SendNow(room,pose,conn,Channels.Reliable);
            Check(Immediate(),"普通走动不等待");
            a.IsSitting=true;a.state=100;
            Check(!Immediate()&&SeatRelay.Count==1,"只挂起座位上的真实已接受起点");
            Time.unscaledTime+=.18f;SeatRelay.Tick();
            Check(SyncRecovery.sent==0,"等候离座广播");
            a.IsSitting=false;a.state=0;SeatRelay.Tick();SeatRelay.Tick();
            Check(SeatRelay.Reordered==1&&SyncRecovery.sent==1&&SeatRelay.Count==0,"离座后只重播一次");
            a.IsSitting=true;a.state=100;
            Check(!Immediate(),"重复入座");
            Time.unscaledTime+=.6f;SeatRelay.Tick();
            Check(SyncRecovery.sent==2&&SeatRelay.Count==0,"保持坐姿也按时补帧");
            Check(!Immediate(),"新起点");
            a.IsSitting=false;a.state=102;SeatRelay.Tick();
            Check(SyncRecovery.sent==2&&SeatRelay.Count==0,"抓捕优先，旧坐姿不补");
            a.IsSitting=true;a.state=100;Immediate();SyncRecovery.epoch++;
            Time.unscaledTime+=.7f;SeatRelay.Tick();
            Check(SyncRecovery.sent==2&&Immediate(),"被传送覆盖的起点作废");
            SyncRecovery.epoch=20;Immediate();room.conn=new(){uid=1};
            Time.unscaledTime+=.7f;SeatRelay.Tick();
            Check(SyncRecovery.sent==2&&SeatRelay.Count==0&&Immediate(),"重连不补旧帧");
            room.conn=conn;Immediate();SeatRelay.Forget(1);
            Check(SeatRelay.Count==0,"断开清空");
            Immediate();SeatRelay.ResetSession();
            Check(SeatRelay.Count==0&&SeatRelay.Reordered==0,"新房不继承之前的位置");
            a.currentSitUnit=chair; a.IsSitting=true;a.state=100;
            pose.Position=new Vector3(.58f);
            Check(!Immediate()&&!SeatRelay.AllowCatchup(sync)&&SeatRelay.AllowCatchup(other),
                "进房同步不能让正在离座的关键帧提前到达，正常玩家不受影响");
            Time.unscaledTime+=1.05f;SeatRelay.Tick();
            Check(SeatRelay.Count==1&&SyncRecovery.sent==2,"离座位置比消息早一秒");
            a.IsSitting=false;a.state=104;SeatRelay.SeatTransition(1);SeatRelay.Tick();
            Check(SeatRelay.Count==0&&SyncRecovery.sent==3&&SeatRelay.AllowCatchup(sync),"离座立刻趴下给观察端补帧");
            a.IsSitting=true;a.state=100;pose.Position=default;
            Immediate();Time.unscaledTime+=.6f;SeatRelay.Tick();
            Check(SyncRecovery.sent==4&&SeatRelay.Count==0,"正常入座短时补帧");
            Immediate();Time.unscaledTime+=1.4f;SeatRelay.Tick();
            Check(SeatRelay.Count==1,"第二次起点即使仍在原坐标也等待");
            a.IsSitting=false;a.state=101;SeatRelay.SeatTransition(1);SeatRelay.Tick();
            Check(SyncRecovery.sent==5,"离座立刻互动不会吞起点");
            a.IsSitting=true;a.state=100;pose.Position=new Vector3(.4f);
            Immediate();Time.unscaledTime+=3.1f;SeatRelay.Tick();
            Check(SeatRelay.Count==0&&SyncRecovery.sent==6,"离座保护有最长等待时限");
            Immediate();a.currentSitUnit=Core.Add(61,false);SeatRelay.Tick();
            Check(SeatRelay.Count==0&&SyncRecovery.sent==6,"换椅不补旧位置");
            SeatRelay.ResetSession();
            ResetSession();
            Check(RemoteReleases==0&&BlockedReleases==0,"换房计数归零");
            Console.WriteLine("seat and rescue PASS "+checks+" assertions");
        }
    }
}
