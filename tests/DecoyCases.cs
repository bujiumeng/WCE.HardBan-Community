using System;
using System.Collections.Generic;
using System.Linq;
using Mirror;
using UnityEngine;
namespace HarmonyLib { public class Harmony {} }
namespace UnityEngine
{
    public static class Debug { public static void Log(string s){} public static void LogWarning(string s){} }
    public static class Time { public static float unscaledTime; }
    public static class Mathf { public static float Min(float a,float b)=>Math.Min(a,b); }
    public struct Vector3
    {
        public float x,y,z;
        public static Vector3 zero=>default;
        public float sqrMagnitude => x*x+y*y+z*z;
        public static Vector3 operator -(Vector3 a,Vector3 b)=>new Vector3{x=a.x-b.x,y=a.y-b.y,z=a.z-b.z};
    }
    public static class Quaternion
    {
        public static Vector3 Euler(Vector3 a)=>a;
        public static float Angle(Vector3 a,Vector3 b)=>Math.Abs(a.y-b.y);
    }
}
namespace Mirror
{
    public static class Channels { public const int Reliable=0,Unreliable=1; }
    public static class NetworkServer { public static bool active=true; public static NetworkConnectionToClient localConnection=new(); }
    public static class NetworkTime { public static double localTime => Time.unscaledTime; }
    public class NetworkConnectionToClient
    {
        public bool isReady=true;
        public Type FailOnce;
        public List<object> Sent = new();
        public List<int> Output = new();
        public int N<T>()=>Sent.OfType<T>().Count();
        public T Last<T>()=>Sent.OfType<T>().Last();
        public void Send<T>(T data,int channel=0)
        {
            if (FailOnce==typeof(T)){FailOnce=null; throw new InvalidOperationException("transient");}
            Sent.Add(data);Output.Add(channel);
        }
        public void Clear(){Sent.Clear();Output.Clear();}
    }
}
namespace WceHardBan
{
    static class NetRuntime { public static int GetServerTick()=>(int)(Time.unscaledTime*50); }
    static class Sw { public static bool AiDecoy=true,MasterWanted=true;public static bool Master=>MasterWanted&&HostGate.IsHost; }
    static class HostGate { public static bool IsHost=true; }
    static class Core { public static Dictionary<ulong,Unit> Map=new(); public static Unit UnitOf(ulong uid)=>Map.GetValueOrDefault(uid); }
    class MonoSingletonT<T> where T:new()
    {
        public static T Instance=new();public static bool IsSingletonActive()=>Instance!=null;
    }
    public struct UnitDataNet
    {
        public ulong UID,SteamID;public int ID,BodyMeshIndex,UnitCurState;
        public string Name; public bool FromPool,IsInteraction; public Vector3 Position,BornPosition,Rotation;
    }
    public class RoleData {public UnitDataNet NetData;}
    public class Unit
    {
        public bool isActived=true,IsDead,isPlayer,IsTeacher,ignoreJoinRoomInit,backNextFrame;
        public ulong UID;public int ID;public Vector3 Position,Rotation;
        public RoleData Role=new();public T GetData<T>() where T:class => Role as T;
        public int CurState()=>5;public string GetPlayerUnitName()=>"张梓涵";
    }
    static class UnitUID
    {
        public static bool TryNextJoinId(ref uint last,out uint id)
        {
            if(last==uint.MaxValue){id=0;return false;}
            id=++last;return true;
        }
        public static ulong Compose(uint join,uint sequence)=>((ulong)join<<32)|sequence;
    }
    class Room
    {
        public int RoomID=10001;
        public int MaxPlayers=8,PlayerLimit=5;
        public uint join=20;public bool noSeat;
        public Dictionary<int,uint> joins=new();
        public Dictionary<ulong,Unit> people=new();
        public Dictionary<ulong,NetworkConnectionToClient> links=new();
        public int Reads;
        public bool TryAllocatePlayerUID(int seat,out ulong id)
        {
            id=0;if(noSeat || seat<0 || seat>=MaxPlayers) return false;
            joins[seat]=++join;id=((ulong)join<<32)|1;return true;
        }
        public uint GetJoinIdBySeatIndex(int i)=>joins.GetValueOrDefault(i);
        public NetworkConnectionToClient GetConnectByPlayerUID(ulong id)=>links.GetValueOrDefault(id);
        public Dictionary<ulong,Unit> GetPlayers(){++Reads;return people;}
    }
    class RoomManager
    {
        public Room CurrentRoom;
        public List<StudentNpcBorn_S2C> Fallback=new();
        public void BroadcastToAllExceptHost(StudentNpcBorn_S2C m){Fallback.Add(m);}
    }
    class UnitManager
    {
        public static uint UNIT_UID_INSTANCE_AUTOSYNC=1;
        public UnitDataNet CreateUnitNetData(int id,Vector3 pos,Vector3 rot,object o,ulong uid,bool sync,bool pool)
            => new(){ID=id,Position=pos,BornPosition=pos,Rotation=rot,UID=uid};
    }
    class StudentNPCManager {public List<int> npcEntries=new(); public bool isCreating;}
    class StudentNPCSpawner {}
    class SyncTransformComponet { public Unit owner; }
    class StudentNPCComponent { public Unit owner; }
    class ChairComponent {}
    enum EClassroomState { Prepare,Classing,ClassFinish }
    class ClassroomManager
    {
        public EClassroomState curState;public int currentFloor=3;
        public List<ulong> catchedPlayerList=new();
        public void CheckIfAllStudengPunished(){}
    }
    struct StudentNpcBorn_S2C { public ulong UnitUID;public int BodyMeshIndex;public Vector3 Position,Rotation; }
    struct UnitBornMessageResponse_S2C { public ulong unitUID; }
    struct UnitStateMessageResponse_S2C { public ulong UnitUID; }
    struct LeaveRoom_S2C {public ulong UID;public bool IsHost;}
    struct UnitDestroyMessageResponse_S2C {public ulong unitUID;}
    struct SetNameResponse_S2C {public ulong UID;public string Name;}
    struct OtherPlayerComing_S2C {public RoomPlayerInfo RoomPlayerInfo;}
    struct RoomPlayerInfo
    {
        public UnitDataNet NetData;public int SeatIndex,currentFloor; public uint JoinId,AutoSyncUIDOffset;public string dissonanceUUID;
    }
    struct SyncPlayerPose_S2C {public SyncTransform_S2C Pose;}
    struct SyncHeadTransform_S2C {public ulong UnitUID;}
    struct SyncTransform_S2C
    {
        public ulong UnitUID;public uint UnitID,Sequence,PoseEpoch;public int ServerTick;public double ServerTime;
        public Vector3 Position,Rotation,RigidVelocity; public bool IsCritical;
    }

    internal static partial class AiDecoy
    {
        static int tests;
        static void Check(bool b,string name)
        {
            if(!b)throw new Exception("FAIL "+name);
            tests++;
        }
        static RoomManager RM=>MonoSingletonT<RoomManager>.Instance;
        static ClassroomManager CM=>MonoSingletonT<ClassroomManager>.Instance;
        static Room Start(bool enable=true,int limit=5)
        {
            ResetSession();
            Sw.AiDecoy=enable;Sw.MasterWanted=true;HostGate.IsHost=true;
            Core.Map.Clear();RM.Fallback.Clear();CM.curState=EClassroomState.Prepare;
            var r=RM.CurrentRoom=new Room{PlayerLimit=limit};
            ViewerAt(r,1,NetworkServer.localConnection);
            var manager=new StudentNPCManager();
            CreateNpcsPatch.Prefix(manager,new[]{new StudentNPCSpawner()});
            manager.isCreating=true;SpawnCountPatch.Postfix(100);
            return r;
        }
        static Unit ViewerAt(Room r,ulong id,NetworkConnectionToClient c,bool teacher=false)
        {
            r.links[id]=c;
            return Core.Map[id]=r.people[id]=new Unit{UID=id,ID=teacher?1001:2001,IsTeacher=teacher,isPlayer=true};
        }
        static int generated;
        static Unit Spawn(bool noRole=false,bool fail=false)
        {
            var pos=new Vector3{x=++generated};
            SpawnNpcPatch.Prefix(pos,out var p);
            ulong id=0;
            UnitDataPatch.Prefix(2002,pos,ref id,false,true);
            if(id==0)id=(ulong)(90000+generated);
            var result=new Unit{UID=id,ID=2002,Position=pos};
            if(noRole)result.Role=null;
            else result.Role.NetData=new UnitDataNet{UID=id,ID=2002,BodyMeshIndex=3};
            var msg=new StudentNpcBorn_S2C{UnitUID=id,Position=pos,BodyMeshIndex=3};
            if(BeforeNpcBorn(msg))RM.BroadcastToAllExceptHost(msg);
            if(!fail) Core.Map[id]=result;
            SpawnNpcPatch.Postfix(fail?null:result,p);
            SpawnNpcPatch.Finalizer(null,p);
            return result;
        }
        static void Step(float sec=0.55f){Time.unscaledTime+=sec;Tick();}
        public static void Main()
        {
            Install();AiCaptureGuard.Install();NetCull.Install();
            var r=Start(false);
            var npc=Spawn();
            Check(r.MaxPlayers==8&&Count==0&&RM.Fallback.Count==1,"disabled keeps vanilla");
            Check(BeforeNpcBorn(new(){UnitUID=95})&&BeforeUnitBorn(new(){unitUID=91}),"unrelated messages");
            r=Start();
            Check(r.MaxPlayers==8&&r.PlayerLimit==5&&TargetCount==64,"original player cap");
            r.join=uint.MaxValue;
            npc=Spawn();
            Check(!IsDecoy(npc.UID)&&RM.Fallback.Count==1&&!npc.ignoreJoinRoomInit,"no seat");
            r.join=20;
            var miss=Spawn(noRole:true);
            Check(!IsDecoy(miss.UID)&&RM.Fallback.Count==2&&RM.Fallback.Last().UnitUID==miss.UID,"restore once on missing role");
            var failed=Spawn(fail:true);
            Check(Count==0&&RM.Fallback.Count==2&&_pending==null,"null host actor");
            SpawnNpcPatch.Prefix(default,out var attempt);
            ulong fixedId=833;UnitDataPatch.Prefix(2002,default,ref fixedId,false,true);
            ulong other=0;UnitDataPatch.Prefix(2001,default,ref other,false,true);
            UnitDataPatch.Prefix(2002,new(){x=8},ref other,false,true);
            UnitDataPatch.Prefix(2002,default,ref other,true,true);
            Check(fixedId==833&&other==0,"only matching creation");
            SpawnNpcPatch.Prefix(default,out var nested);
            UnitDataPatch.Prefix(2002,default,ref other,false,true);
            SpawnNpcPatch.Postfix(null,nested);
            Check(other==0&&ReferenceEquals(_pending,attempt),"nested scope");
            ulong first=0;UnitDataPatch.Prefix(2002,default,ref first,false,true);
            UnitDataPatch.Prefix(2002,default,ref other,false,true);
            Check(first!=0&&other==0,"one assignment");
            var error=new Exception();
            Check(SpawnNpcPatch.Finalizer(error,attempt)==error&&_pending==null,"finalizer");
            var c=new NetworkConnectionToClient();
            var player=ViewerAt(r,2,c,true);
            var student=new NetworkConnectionToClient();ViewerAt(r,3,student);
            var a=Spawn();
            Check(!a.isPlayer&&a.ID==2002&&a.ignoreJoinRoomInit&&IsDecoy(a.UID),"native behavior");
            Check(Count==1&&r.people.Count==3&&RealCount==3,"no roster mutation");
            Check(NetworkServer.localConnection.Sent.Count==0,"no host duplication");
            Check(c.Sent.Count==3&&c.Sent[0] is OtherPlayerComing_S2C&&c.Sent[2] is SyncTransform_S2C,"ordered initial sync");
            var info=c.Last<OtherPlayerComing_S2C>().RoomPlayerInfo;
            Check(info.NetData.UID==a.UID&&info.NetData.ID==2001&&info.NetData.BodyMeshIndex==3&&info.NetData.SteamID==0,"student model without account");
            Check(!string.IsNullOrEmpty(info.NetData.Name)&&info.NetData.Name!="张梓涵"&&student.Last<SetNameResponse_S2C>().Name=="","nonidentifying names");
            Check(c.Last<SyncTransform_S2C>().UnitID==2001&&c.Last<SyncTransform_S2C>().IsCritical,"matching anchor");
            Check(!BeforeNpcBorn(new(){UnitUID=a.UID})&&BeforeNpcBorn(new(){UnitUID=28}),"filter only tracked");
            Check(NetCull.BeforeTransform(new(){UnitUID=2})&&!NetCull.BeforeTransform(new(){UnitUID=a.UID}),"no real player cull");
            Check(!AiCaptureGuard.BeforeCatch(CM,a)&&AiCaptureGuard.BeforeCatch(CM,player),"capture exclusion");
            CM.catchedPlayerList.AddRange(new[]{a.UID,2UL,a.UID});
            AiCaptureGuard.BeforePublish(CM);
            Check(CM.catchedPlayerList.SequenceEqual(new[]{2UL}),"cleanup capture progress");
            Check(ShareState(new(){UnitUID=2},null,0)&&!ShareState(new(){UnitUID=a.UID},null,0)&&c.N<UnitStateMessageResponse_S2C>()==1,"relay action only for registered NPC");
            c.Clear();Step();
            Check(c.Sent.Count==0,"no idle burst");
            a.Position=new(){x=800};Step(.12f);
            Check(c.Last<SyncTransform_S2C>().Position.x==800&&c.Output.Last()==1,"movement");
            Step(.12f);Check(c.Output.Last()==0&&c.Last<SyncTransform_S2C>().IsCritical,"stop settled");
            Step(6f);Check(c.N<SyncTransform_S2C>()==3,"periodic anchor");
            c.Clear();player.IsTeacher=false;NoteRoleChanged();Step(.12f);
            Check(c.N<OtherPlayerComing_S2C>()==0&&c.N<SetNameResponse_S2C>()==1&&c.Last<SetNameResponse_S2C>().Name=="","role only");
            c.Clear();c.isReady=false;Step();
            Check(c.Sent.Count==0,"pending viewer");
            c.isReady=true;Step();
            Check(c.N<OtherPlayerComing_S2C>()==0&&c.N<SyncTransform_S2C>()==1,"resume without birth");
            var late=new NetworkConnectionToClient();ViewerAt(r,4,late);
            Step();
            Check(late.Last<OtherPlayerComing_S2C>().RoomPlayerInfo.NetData.Position.x==800,"current position for late viewer");
            late.FailOnce=typeof(OtherPlayerComing_S2C);late.Clear();
            var b=Spawn();
            SendDirectPose(b,true,null);
            Check(late.Sent.Count==0,"no pose before birth");
            var d=Spawn();
            Check(late.N<OtherPlayerComing_S2C>()==2&&late.N<SyncTransform_S2C>()==2,"retry missing and subsequent");
            late.FailOnce=typeof(SetNameResponse_S2C);late.Clear();Spawn();Step();
            Check(late.N<OtherPlayerComing_S2C>()==1&&late.N<SetNameResponse_S2C>()==1,"resume failed name only");
            late.FailOnce=typeof(SyncTransform_S2C);late.Clear();Spawn();Step();
            Check(late.N<OtherPlayerComing_S2C>()==1&&late.N<SyncTransform_S2C>()>=1,"resume pose only");
            late.Clear();ForgetConnection(late);var next=new NetworkConnectionToClient();ViewerAt(r,4,next);Step();
            Check(late.Sent.Count==0&&next.N<OtherPlayerComing_S2C>()==Count,"new connection same slot");
            next.Clear();
            var replacement=Core.Map[b.UID]=new Unit{UID=b.UID,isPlayer=true};
            Step();
            Check(!IsDecoy(b.UID)&&next.N<LeaveRoom_S2C>()==0,"never retire replacement");
            d.backNextFrame=true;Step();
            Check(!IsDecoy(d.UID)&&next.N<LeaveRoom_S2C>()==1,"retire recycled NPC");
            Sw.AiDecoy=false;Step();int keep=Count;
            var normal=Spawn();
            Check(Count==keep&&a.isActived&&!normal.ignoreJoinRoomInit&&RM.Fallback.Last().UnitUID==normal.UID,"turn off during round");
            var after=new NetworkConnectionToClient();ViewerAt(r,5,after);Step();
            Check(after.N<StudentNpcBorn_S2C>()==keep&&after.N<OtherPlayerComing_S2C>()==0&&after.Last<SyncTransform_S2C>().UnitID==2002,"new viewers after disable");
            CM.curState=EClassroomState.ClassFinish;Step();
            Check(Count==0&&!a.ignoreJoinRoomInit&&ViewerCount==0&&after.N<UnitDestroyMessageResponse_S2C>()==keep,"end session");
            r=Start();
            for(int i=0;i<64;i++) Spawn();
            Check(Count==64&&Units.Values.Select(z=>z.Seat).Distinct().Count()==64&&Reserved.Min()>=8,"64 distinct seats");
            Check(Units.Values.Select(z=>z.Join).Distinct().Count()==64&&Units.Values.All(z=>z.Join==(z.Id>>32)),"join identifiers");
            Check(Units.Values.Select(z=>z.Data.Name).Distinct().Count()==64,"64 unique names");
            Check(r.MaxPlayers==8&&r.PlayerLimit==5&&r.joins.Count==0,"no real seat reservation");
            Check(r.TryAllocatePlayerUID(1,out var joined)&&!IsDecoy(joined)&&r.joins.Count==1,"native next join remains valid");
            normal=Spawn();
            Check(Count==64&&RM.Fallback.Count==1&&RM.Fallback[0].UnitUID==normal.UID,"overflow normal NPC");
            var links=Enumerable.Range(0,7).Select(i=>new NetworkConnectionToClient()).ToArray();
            for(int i=0;i<links.Length;i++)ViewerAt(r,(ulong)i+2,links[i]);
            Step();
            Check(links.All(x=>x.N<OtherPlayerComing_S2C>()==8),"bounded late join");
            for(int i=0;i<8;i++)Step(.18f);
            Check(links.All(x=>x.N<OtherPlayerComing_S2C>()==64),"64 by 7 completion");
            Step();r.Reads=0;
            foreach(var x in links)x.Clear();
            foreach(var x in Units.Values)x.Unit.Position=new(){x=700};
            Step(.12f);
            Check(links.All(x=>x.N<SyncTransform_S2C>()==64)&&r.Reads<=links.Length,"one roster pass for motion");
            RM.CurrentRoom=new();
            Step();
            Check(Count==0&&ViewerCount==0&&links.All(x=>x.N<LeaveRoom_S2C>()==0),"room switch isolation");
            Console.WriteLine($"decoys PASS {tests}");
        }
    }
}
