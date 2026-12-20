using System;
using System.Collections.Generic;
using System.Reflection;
using Mirror;
using UnityEngine;
namespace UnityEngine {
    class Time { public static float unscaledTime=10; }
    static class Mathf {
        public static int Max(int a,int b)=>Math.Max(a,b);
        public static float Max(float a,float b)=>Math.Max(a,b);
        public static float Abs(float v)=>Math.Abs(v);
    }
    struct Vector3 { public float x; public static float Distance(Vector3 a,Vector3 b)=>Math.Abs(a.x-b.x); }
    static class Debug { public static void Log(string text){} public static void LogWarning(string text){if(!text.Contains("需要房主验证"))throw new Exception(text);} }
}
namespace Mirror {
    static class NetworkServer { public static bool active=true; }
    class NetworkConnectionToClient {}
}
namespace WceHardBan {
class MonoSingletonT<T> where T:new() {public static T Instance=new();}
class UnitManager {public List<Unit> playerList=new();public Unit GetUnitByUID(ulong uid)=>Core.UnitOf(uid);}
enum EClassroomState {BeforeClass, Prepare, Classing, ClassFinish}
class ClassroomManager {
    public EClassroomState curState;
    public Dictionary<ulong,float> playerScoreList=new();
    public float GetStudentTargetScore(int n)=>n*10;
    public bool accepted=true;
    public void ClassEnd(bool win){ if (accepted) curState=EClassroomState.ClassFinish; }
    void FinishClass(bool win,object o,bool allow){ if (allow) ClassEnd(win); }
}
class FoodComponent{}
class ThrowablePeelFoodComponent:FoodComponent{}
class BananaComponent:ThrowablePeelFoodComponent{}
class BeCatchedComponent{public Unit catcher;public ulong CapturingTeacherUID;}
class PunishPillarComponent{public Unit bindStudent;}
struct MountingPointDataNet {public bool HaveValue;public ulong MountingUID;}
class RoleData {public RoleData NetData=>this;public MountingPointDataNet MountingPointNet;}
struct ClassFinishPlayerScore {public ulong uid;public bool isTeacher;public float score;}
struct ClassEndMessageResponse_S2C {public ClassFinishPlayerScore[] playerScores;public float studentScore,studentTargetScore;public int teacherScore,studentCount;}
class Unit {
    public ulong UID;
    public bool isPlayer=true,isActived=true,IsStudent=true,banned,locked,white,ai;
    public Vector3 Position;
    public Dictionary<Type,object> components=new();
    public T GetComponent<T>() where T:class=>components.GetValueOrDefault(typeof(T)) as T;
    public T GetData<T>() where T:class=>GetComponent<T>();
    public int CurState()=>0;
    public Unit(ulong id){UID=id;Core.units[id]=this;components[typeof(RoleData)]=new RoleData();}
}
static class HostGate {public static bool CanToggleMaster=true;}
static class Sw { public static bool Master=true, StunBan; }
static class AiDecoy {public static bool IsDecoy(ulong id)=>Core.UnitOf(id)?.ai==true;}
static class Whitelist {public static bool Is(Unit u)=>u.white;}
static class Core {
    public static Dictionary<ulong,Unit> units=new();
    public static ulong UidOf(NetworkConnectionToClient c)=>1;
    public static Unit UnitOf(ulong id)=>units.GetValueOrDefault(id);
    public static bool IsLocked(ulong id)=>UnitOf(id)?.locked==true;
    public static bool IsBanned(Unit u)=>u.banned;
    public static bool grace;
    public static string NameOf(Unit u)=>u.UID.ToString();
    public static bool InIdentityGrace()=>grace;
    public static bool InRoundGrace()=>grace;
    public static void BeginRoundGrace(float v,string r){}
    public static void BeginTeleportGrace(float v){}
    public static void BeginIdentityGrace(float v){}
    public static int pushed;
    public static void PushTeleport(Unit u,Vector3 v,float a,int f){if(!TeleportHold.Suppress)throw new Exception("recursive");pushed++;}
}
static class Armor {public static Type PeelType=typeof(ThrowablePeelFoodComponent);public static bool On,Auto;public static void Set(bool v,bool silent){On=v;}}
static class Announce {public static void Delay(float d,Func<string> text){}}
static class VictimGuard {public static void Mark(ulong uid){}}
static class Tune {public static int Limit(int v)=>v;}
static class IdentityRefresh {public static bool Busy;}
static class MapRefresh {public static bool IsRefreshing;}
struct BananaPeel_C2S {public ulong userUID,itemUID;}
struct StudentGetStunRequest_C2S {public bool isStun;public ulong unitUID;public int stunType;}
static partial class Rules {
    static int checks,hits,CutTotal;
    static float _lastArmorTip,_lastTarget;
    static MethodInfo _targetScore=typeof(ClassroomManager).GetMethod("GetStudentTargetScore");
    static int StunPerSec=3,BananaPerSec=5;
    static Dictionary<ulong,Win> _banana=new(),_stun=new();
    static void Why(string t){}
    static bool ServerOnly()=>NetworkServer.active;
    static bool IsHostConn(NetworkConnectionToClient c)=>c==null;
    static bool HitHard(NetworkConnectionToClient c,ulong uid,string r){hits++;return false;}
    static bool Soft(NetworkConnectionToClient c,ulong uid,string r)=>HitHard(c,uid,r);
    static bool Hit(NetworkConnectionToClient c,ulong uid,string r)=>HitHard(c,uid,r);
    static void Check(bool ok,string text){ if(!ok)throw new Exception(text); checks++; }
    static void Main(){
        var c=new NetworkConnectionToClient();
        var student=new Unit(1);
        var other=new Unit(2);
        var fruit=new Unit(3){isPlayer=false};
        var peel=new BananaPeel_C2S{userUID=1,itemUID=3};
        Check(!BeforeBanana(c,peel)&&hits==0,"香蕉单位未就绪");
        fruit.components[typeof(FoodComponent)]=new FoodComponent();
        Check(!BeforeBanana(c,peel)&&hits==0,"普通食物不能当果皮");
        fruit.components[typeof(FoodComponent)]=new ThrowablePeelFoodComponent();
        Check(BeforeBanana(c,peel),"1.3.0 通用果皮");
        fruit.components[typeof(FoodComponent)]=new BananaComponent();
        Check(BeforeBanana(c,peel)&&hits==0,"香蕉正常使用");
        fruit.isActived=false;Check(!BeforeBanana(c,peel)&&hits==0,"香蕉已失活");
        Core.units.Remove(3);Check(!BeforeBanana(c,peel)&&hits==0,"清理后的香蕉");
        peel.userUID=2;Core.grace=true;Check(!BeforeBanana(c,peel)&&hits==0,"切换身份");
        Core.grace=false;Check(!BeforeBanana(c,peel)&&hits==1,"冒用其他真人");
        var stun=new StudentGetStunRequest_C2S{unitUID=1,isStun=true};
        Check(BeforeStun(c,stun),"自身眩晕");
        stun.unitUID=2;
        Check(!BeforeStun(c,stun)&&hits==1,"默认阻止跨目标");
        Sw.StunBan=true;other.ai=true;
        Check(!BeforeStun(c,stun)&&hits==1,"投影不处罚");
        other.ai=false;Check(!BeforeStun(c,stun)&&hits==2,"开关打开后仅一次");
        stun.unitUID=1;stun.isStun=false;Check(!BeforeStun(c,stun)&&hits==3,"本人违规解除");
        Dictionary<string,Win> counters=new(){{"1:x",new()},{"11:x",new()},{"1:3:y",new()}};
        RemoveSenderKeys(counters,"1:");Check(counters.Count==1&&counters.ContainsKey("11:x"),"清理不能串号");
        Check(!SpawnGuard.NoteSmokeForged(1)&&!SpawnGuard.NoteSmokeForged(1),"首次开窗");
        Time.unscaledTime=31f;Check(SpawnGuard.NoteSmokeForged(1),"从第一次开始计时");
        SpawnGuard.Forget(1);Check(!SpawnGuard.NoteSmokeForged(1),"限频清除");
        SpawnGuard.MarkForged(4);Check(SpawnGuard.IsForged(4),"场景内记账");
        SpawnGuard.ResetScene();Check(!SpawnGuard.IsForged(4),"同名场景重载");
        SpawnGuard.MarkForged(5);Time.unscaledTime+=301;Check(!SpawnGuard.IsForged(5),"过期");
        SpawnGuard.NoteFlashForged(1);SpawnGuard.NoteFlashForged(1);SpawnGuard.ResetSession();
        Check(!SpawnGuard.NoteFlashForged(1),"跨房不累计");
        var pos=new Vector3{x=12};
        TeleportHold.Arm(1,pos,0,1);Check(TeleportHold.Held(1),"传送锁位");
        Time.unscaledTime+=0.3f;TeleportHold.Tick();Check(Core.pushed==1&&!TeleportHold.Suppress,"窗口内补位");
        student=new Unit(1);Check(!TeleportHold.Held(1),"编号复用");
        TeleportHold.Arm(1,pos,0,1);Time.unscaledTime+=4f;TeleportHold.Tick();
        Check(Core.pushed==1&&!TeleportHold.Held(1),"长时间暂停不追回");
        TeleportHold.Arm(1,pos,0,1);student=new Unit(1);Time.unscaledTime+=0.4f;TeleportHold.Tick();
        Check(Core.pushed==1&&!TeleportHold.Held(1),"补位前核验对象");
        var list=MonoSingletonT<UnitManager>.Instance.playerList;
        var cm=MonoSingletonT<ClassroomManager>.Instance;cm.curState=EClassroomState.Classing;
        var ai=new Unit(88){ai=true};list.Add(ai);
        Check(!AllNeutralized(),"假玩家不能单独触发结束");
        list.Add(other);other.locked=true;Check(AllNeutralized(),"仅剩受管控学生");
        other.white=true;Check(!AllNeutralized(),"白名单优先");
        other.white=false;list.Add(student);student.isActived=false;
        Check(!AllNeutralized(),"加载中不会提前判胜");
        other.locked=false;float target=0;AfterTargetScore(cm,ref target);
        Check(target==20,"计入加载中的合法学生");
        other.locked=true;AfterTargetScore(cm,ref target);Check(target==10,"剔除锁定和假玩家");
        student.isActived=true;
        var teacher=new Unit(7){IsStudent=false};var pillar=new Unit(9){isPlayer=false,IsStudent=false};
        student.components[typeof(BeCatchedComponent)]=new BeCatchedComponent{catcher=pillar,CapturingTeacherUID=teacher.UID};
        student.GetData<RoleData>().MountingPointNet=new MountingPointDataNet{HaveValue=true,MountingUID=9};
        Check(AllNeutralized(),"挂桩学生");
        bool done=false;MapRefresh.IsRefreshing=true;AfterAllPunished(cm,ref done);Check(!done,"刷新地图时不重算");
        MapRefresh.IsRefreshing=false;
        var res=new ClassEndMessageResponse_S2C{studentScore=8,studentCount=3,
            playerScores=new ClassFinishPlayerScore[]{new(){uid=2,score=5},new(){uid=7,isTeacher=true,score=0},new(){uid=1,score=3}}};
        Sw.Master=false;AfterFinish(cm,ref res);Check(res.studentScore==8&&CutTotal==0,"关闭时保留原生结果");
        Sw.Master=true;AfterFinish(cm,ref res);
        Check(res.studentScore==3&&res.studentCount==1&&res.studentTargetScore==10&&res.teacherScore==1,"剔除锁定与投影");
        Check(res.playerScores[0].uid==7&&res.playerScores[0].score==1&&res.playerScores[1].uid==1,"抓捕记给原老师且重新排序");
        HostGate.CanToggleMaster=false;Check(!ForceEnd.Run(false)&&ForceEnd.Count==0,"无房主授权");
        HostGate.CanToggleMaster=true;cm.curState=EClassroomState.BeforeClass;Check(!ForceEnd.Run(false),"未开局");
        cm.curState=EClassroomState.Prepare;Check(ForceEnd.Run(true)&&ForceEnd.Count==1,"准备阶段");
        Check(!ForceEnd.Run(true)&&ForceEnd.Count==1,"不重复结算");
        cm.curState=EClassroomState.Classing;cm.accepted=false;Check(!ForceEnd.Run(false)&&ForceEnd.Count==1,"原生拒绝不误计成功");
        cm.accepted=true;Check(ForceEnd.Run(false)&&ForceEnd.Count==2,"正常上课结算");
        Console.WriteLine("rounds PASS "+checks+" assertions");
    }
}
}
