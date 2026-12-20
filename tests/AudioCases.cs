using System;
using System.Collections.Generic;
using UnityEngine;
using static WceHardBan.AudioEvents;
using static WceHardBan.EPlaySoundType;

namespace UnityEngine {
    static class Time { public static float unscaledTime = 100; }
    static class Debug { public static void Log(string _){} public static void LogWarning(string _){} }
}

namespace WceHardBan {
enum EPlaySoundType { None, Position, UID, OneShoot, Stop, Global, RepeatPosition }
enum EUnitPartType { None, HandPosition, Mouth, PlayerAnim_Pen, StudentSnake }
enum HotPotOperation { Eat, Return }
enum StudentExamState { None, Viewing, Writing }
struct PlaySoundRequest { public AudioEvents AudioName; public ulong UserUID; public EPlaySoundType PlaySoundType; }
struct HotPotRequest_C2S { public ulong ItemUID,UserUID; public uint Version; public HotPotOperation Operation; }
class PhoneComponent {}
class BubbleGumComponent {}
class PenComponent {}
class FoodComponent {}
class DroneItemComponent {}
class PlungerComponent {}
class HotPotIngredientComponent { public Data State = new Data(); }
class PlayerDroneComponent { public Data State=new Data(); }
class StudentItemUseComponent { public Unit currentHoldUnit; }
class MouthItemUseComponent { public Unit currentMouthItem; }
class StudentExamComponent { public StudentExamState State; public object Paper; }
class RoleData { public Data NetData=new Data(); }
class ComputerStationComponent {
    public const int SnakeGameAppID=1, StudyAppID=2, TetrisGameAppID=3, BreakoutGameAppID=4, GoldMinerGameAppID=5;
    public Data data=new Data();
}
class Data {
    public Data MountingPointNet;
    public bool HaveValue,Cooked,Consumed;
    public ulong MountingUID,HolderUID,SeatedPlayerUID,airframeUID,token;
    public uint Version;
    public float RemainingDurability;
    public int ForegroundAppID;
    public EUnitPartType MountingPoint;
}
class TableConfig {
    public bool IsExamDesk;
    public Unit sheet;
    public Unit GetExamPaperUnit()=>sheet;
}
class ChairComponent {public Unit sitter; public TableConfig config;}
class ExamPaperComponent {public ulong PaperStudentUID;}
class Unit {
    public Unit currentSitUnit;
    public void Remove<T>()=>components.Remove(typeof(T));
    public ulong UID; public string Pid;
    public bool IsTeacher,IsStudent,IsSitting,isPlayer,IsDead,isActived=true,fail;
    Dictionary<Type,object> components=new Dictionary<Type,object>();
    public Unit(ulong uid,bool player=false) {
        UID=uid; isPlayer=IsStudent=player;
        Pid="test"+uid; Core.Map[uid]=this;
        Add<RoleData>().NetData.MountingPointNet=new Data();
    }
    public T Add<T>() where T:new() { var a=new T();components[typeof(T)]=a;return a; }
    public T GetComponent<T>() where T:class {
        if(fail)throw new Exception("loading");
        return components.TryGetValue(typeof(T),out var x)?x as T:null;
    }
    public T GetData<T>() where T:class => GetComponent<T>();
    public void SetHolder(ulong uid,EUnitPartType point=EUnitPartType.HandPosition){
        var m=GetData<RoleData>().NetData.MountingPointNet;
        m.HaveValue=uid!=0; m.MountingUID=uid;m.MountingPoint=point;
    }
}
class NetworkConnectionToClient { public int connectionId=1; public ulong Actor=11; }
class ClassroomComputerManager {public Dictionary<ulong,ComputerStationComponent> computers=new(); }
class UnitManager {
    public Dictionary<ulong,Unit> unitsDict => Core.Map;
    public List<Unit> mounted=new();
    internal IReadOnlyList<Unit> GetMountedUnits(ulong uid)=>mounted;
}
class MonoSingletonT<T> where T:new() { public static T Instance=new T(); }
static class Core {
    public static Dictionary<ulong,Unit> Map=new Dictionary<ulong,Unit>();
    public static ulong UidOf(NetworkConnectionToClient conn)=>conn.Actor;
    public static string NameOf(Unit unit)=>"test";
    public static string PlayerIdOf(Unit unit)=>unit?.Pid??"";
    public static Unit UnitOf(ulong uid)=>Map.TryGetValue(uid,out var result)?result:null;
    public static bool Grace,Locked;
    public static bool InIdentityGrace()=>Grace;
    public static bool IsLocked(ulong uid)=>Locked;
}
static class IdentityRefresh { public static bool Busy; }
static class SteamId { public static string Of(Unit u)=>""; }
static class Tune { public static int Limit(int n)=>n; }
static class Toasts { public static int Count; public static void Notice(string a,string b) {Count++;} }
static class AiDecoy { public static bool IsDecoy(ulong uid)=>uid==88; }
static class SoundMuteGuard { public static bool On; public static bool DropRequest()=>On; }
internal static partial class Detect {
    static int hits,checks;
    static bool personalMute;
    static bool Muted(ulong u)=>personalMute;
    static bool ServerOnly()=>true;
    static bool IsHostConn(NetworkConnectionToClient c)=>c.Actor==1;
    static bool Hit(NetworkConnectionToClient c,ulong uid,string why){hits++;return false;}
    static Unit me,phone,gum,meal,other;
    static StudentItemUseComponent hands;
    static MouthItemUseComponent mouth;
    static readonly NetworkConnectionToClient connection=new NetworkConnectionToClient();
    static void Reset() {
        MonoSingletonT<UnitManager>.Instance.mounted.Clear();
        Time.unscaledTime+=10f;Core.Map.Clear();MonoSingletonT<ClassroomComputerManager>.Instance.computers.Clear();
        connection.Actor=11; me=new Unit(11,true);other=new Unit(12,true);
        phone=new Unit(21);phone.Add<PhoneComponent>();gum=new Unit(22);gum.Add<BubbleGumComponent>();
        meal=new Unit(23);meal.Add<FoodComponent>();hands=me.Add<StudentItemUseComponent>();
        mouth=me.Add<MouthItemUseComponent>();
        Core.Locked=Core.Grace=personalMute=SoundMuteGuard.On=IdentityRefresh.Busy=false;
        Toasts.Count=hits=0;
#if LEGACY
        _sound.Clear();_soundEvidence.Clear();_soundName.Clear();
#else
        ResetSoundRound();
#endif
    }
    static void Assert(bool ok,string name){
        checks++;
        if(!ok)throw new Exception("FAIL "+name);
        Console.WriteLine("PASS "+name);
    }
    static bool Play(AudioEvents a,ulong id,EPlaySoundType k=OneShoot) =>
        BeforePlaySound(connection,new PlaySoundRequest{AudioName=a,UserUID=id,PlaySoundType=k});
    static bool Quiet() {
        SoundStatus(connection.Actor,out bool confirmed);
        return !confirmed && hits==0 && Toasts.Count==0;
    }
    static void Release(Unit item){
#if !LEGACY
        SoundPolicy.BeforeRelease(me.UID,item);
#endif
        hands.currentHoldUnit=null;mouth.currentMouthItem=null;item.isActived=false;Core.Map.Remove(item.UID);
    }
    const AudioEvents bell=sfx_PhoneBell_sfx,eat=sfx_StudentEat_sfx,pop=sfx_bubbleExplode_sfx;
    static void Main(){
        Reset(); hands.currentHoldUnit=phone;
        Assert(Play(bell,21)&&Quiet(),"正常手持手机");
        Reset(); hands.currentHoldUnit=phone;Release(phone);
        bool ringing=Play(bell,21);
#if LEGACY
        Assert(!ringing&&hits==1&&Toasts.Count==1,"旧版重现·手机回收后收到铃声，调用处罚入口");
        Reset();Assert(!Play(eat,11)&&hits==0&&Toasts.Count==1,"旧版重现·进食清手后弹异常但不处罚");
        Reset();phone.SetHolder(11);Assert(!Play(bell,21)&&hits==1,"旧版重现·仅挂点同步时误罚");
        Reset();Assert(!Play(sfx_WriteTest_sfx,11)&&hits==1,"旧版重现·收卷后收到书写音误罚");
#else
        Assert(ringing&&Quiet(),"手机最后耐久先回收仍播收尾");
        Assert(!Play(bell,21)&&Quiet(),"收尾只消费一次");
        Reset();phone.SetHolder(11);Assert(Play(bell,21)&&Quiet(),"手上字段为空，服务端手部挂点有效");
        Reset();Assert(!Play(bell,21)&&Quiet(),"无持有证据不播且不记异常");
        Reset();hands.currentHoldUnit=phone;phone.SetHolder(12);
        Assert(!Play(bell,21)&&Quiet(),"手持字段旧，挂点已换人");
        Reset();hands.currentHoldUnit=phone;Release(phone);Time.unscaledTime+=1.51f;
        Assert(!Play(bell,21)&&Quiet(),"逾期收尾不播放");
        Reset();hands.currentHoldUnit=phone;Release(phone);Time.unscaledTime+=1.5f;
        Assert(Play(bell,21)&&Quiet(),"1.5秒边界内有效");
        Reset();hands.currentHoldUnit=phone;Release(phone);connection.Actor=12;
        Assert(!Play(bell,21)&&Quiet(),"收尾不跨玩家");
        connection.Actor=11;Assert(!Play(bell,22)&&Play(bell,21)&&Quiet(),"其他道具不消耗手机凭据");
        Reset();hands.currentHoldUnit=phone;Release(phone);me.Pid="changed";
        Assert(!Play(bell,21)&&Quiet(),"角色编号复用不沿用原身份");
        Reset();hands.currentHoldUnit=phone;Release(phone);me=new Unit(11,true);
        Assert(!Play(bell,21)&&Quiet(),"单位重建不串用凭据");
        Reset();hands.currentHoldUnit=phone;Release(phone);ResetSoundRound();
        Assert(!Play(bell,21)&&Quiet(),"换局清凭据");
        Reset();hands.currentHoldUnit=phone;Release(phone);SoundPolicy.Forget(11);
        Assert(!Play(bell,21)&&Quiet(),"解除时清凭据");
        Reset();hands.currentHoldUnit=phone;SoundPolicy.BeforeRelease(11,phone);phone.SetHolder(12);
        Assert(!Play(bell,21)&&Quiet(),"换手后凭据不压过新持有人");
        Reset();hands.currentHoldUnit=phone;Assert(!Play(bell,21,Global)&&hits==0&&Toasts.Count==1,"非法播放类型仍然拦截");
        var mounted=MonoSingletonT<UnitManager>.Instance.mounted;
        Reset();me.Remove<StudentItemUseComponent>();meal.SetHolder(11);mounted.Add(meal);
        Assert(Play(eat,11)&&Quiet(),"远端没有本机组件，手部挂点确认零食");
        Release(meal);Assert(Play(eat,11)&&Quiet(),"远端零食清手后接受一次");
        Assert(!Play(eat,11)&&Quiet(),"远端零食清手后拒绝重复");
        Reset();me.Remove<StudentItemUseComponent>();mounted.Add(meal);meal.SetHolder(12);
        Assert(!Play(eat,11)&&Quiet(),"挂载索引存在旧信息，其他玩家的食物不采信");
        meal.SetHolder(11,EUnitPartType.Mouth);
        Assert(!Play(eat,11)&&Quiet(),"食物挂点错误");
        meal.SetHolder(11);mounted.Add(phone);phone.SetHolder(11);
        Assert(!Play(eat,11)&&Quiet(),"两件道具同时占用手部，暂时静默");
        mounted.Remove(phone);Core.Map.Remove(meal.UID);new Unit(meal.UID);
        Assert(!Play(eat,11)&&Quiet(),"已换实例的旧道具不采信");
        Reset();me.Remove<StudentItemUseComponent>();var tool=new Unit(32);tool.Add<PlungerComponent>();
        tool.SetHolder(11,EUnitPartType.StudentSnake);mounted.Add(tool);
        Assert(Play(sfx_toiletUnClogging_sfx,11,Position)&&Quiet(),"远端搋子专用挂点");
        Reset();me.Remove<StudentItemUseComponent>();var remotePen=new Unit(40);remotePen.Add<PenComponent>();
        remotePen.SetHolder(11,EUnitPartType.PlayerAnim_Pen);mounted.Add(remotePen);
        Assert(!Play(sfx_WriteTest_sfx,11)&&Quiet(),"未就座仅持笔不转发书写声");
        me.IsSitting=true;me.currentSitUnit=new Unit(41);var chair=me.currentSitUnit.Add<ChairComponent>();
        chair.sitter=me;chair.config=new TableConfig{IsExamDesk=true,sheet=new Unit(42)};
        var paper=chair.config.sheet.Add<ExamPaperComponent>();paper.PaperStudentUID=11;
        Assert(Play(sfx_WriteTest_sfx,11)&&Quiet(),"远端考桌、试卷与笔三者一致");
        paper.PaperStudentUID=12;
        Assert(!Play(sfx_WriteTest_sfx,11)&&Quiet(),"试卷已易主，不转发书写声");
        paper.PaperStudentUID=11;chair.sitter=other;
        Assert(!Play(sfx_WriteTest_sfx,11)&&Quiet(),"远端座位已经换人");
        Reset();hands.currentHoldUnit=meal;Assert(Play(eat,11)&&Quiet(),"正常零食最后一口");
        Reset();hands.currentHoldUnit=meal;meal.SetHolder(12);
        Assert(!Play(eat,11)&&Quiet(),"旧手持字段与食物实际挂点冲突时不判责");
        Reset();hands.currentHoldUnit=meal;Release(meal);Assert(Play(eat,11)&&Quiet(),"刚清手的零食");
        Reset();Assert(!Play(eat,11)&&Quiet(),"无道具进食尾音不报异常");
        Reset();var hot=new Unit(30);var st=hot.Add<HotPotIngredientComponent>().State;
        st.Cooked=true;st.Version=5;st.RemainingDurability=1;st.HolderUID=11;
        var req=new HotPotRequest_C2S{ItemUID=30,UserUID=11,Version=5,Operation=HotPotOperation.Eat};
        BeforeHotPot(connection,req);Core.Map.Remove(30);
        Assert(Play(eat,11)&&!Play(eat,11)&&Quiet(),"火锅最后一口先清手，只播一次");
        Core.Map[30]=hot;st.Version=6;BeforeHotPot(connection,req);
        Assert(!Play(eat,11)&&Quiet(),"火锅状态版本不匹配不建立收尾");
        st.Version=5;st.HolderUID=12;BeforeHotPot(connection,req);
        Assert(!Play(eat,11)&&Quiet(),"他人火锅不建立收尾");
        st.HolderUID=11;st.RemainingDurability=2;BeforeHotPot(connection,req);
        Assert(!Play(eat,11)&&Quiet(),"非最后一口不建立收尾");
        Reset();Assert(!Play(eat,12)&&hits==1,"明确冒用在线玩家归属仍走处罚");
        Reset();Core.Grace=true;Assert(!Play(eat,12)&&Quiet(),"换角色时旧归属不处罚");
        Reset();mouth.currentMouthItem=gum;Assert(Play(pop,22)&&Quiet(),"口中泡泡糖");
        Release(gum);Assert(Play(pop,22)&&Quiet(),"泡泡糖回收后到音");
        Reset();Assert(!Play(pop,22)&&Quiet(),"口中状态未同步只拦声音");
        Reset();var pen=new Unit(33);pen.Add<PenComponent>();hands.currentHoldUnit=pen;
        var exam=me.Add<StudentExamComponent>();exam.Paper=new object();exam.State=StudentExamState.Viewing;
        Assert(Play(sfx_WriteTest_sfx,11)&&Quiet(),"答题UI仍在查看阶段");
        exam.State=StudentExamState.Writing;Assert(Play(sfx_WriteTest_sfx,11)&&Quiet(),"书写中");
        exam.Paper=null;Assert(!Play(sfx_WriteTest_sfx,11)&&Quiet(),"收卷后不处罚");
        hands.currentHoldUnit=null;exam.State=StudentExamState.None;Assert(!Play(sfx_WriteTest_sfx,11)&&Quiet(),"笔和试卷都已清空");
        Reset();var plunger=new Unit(24);plunger.Add<PlungerComponent>();hands.currentHoldUnit=plunger;
        Assert(Play(sfx_toiletUnClogging_sfx,11,Position)&&Quiet(),"疏通音开始");
        hands.currentHoldUnit=null;Assert(Play(sfx_toiletUnClogging_sfx,11,Stop)&&Quiet(),"清手后可停止本人疏通音");
        Assert(!Play(sfx_toiletUnClogging_sfx,11,Position)&&Quiet(),"迟到的疏通音只拦截");
        Reset();var screen=new Unit(31);var pc=screen.Add<ComputerStationComponent>();me.IsSitting=true;
        MonoSingletonT<ClassroomComputerManager>.Instance.computers[31]=pc;
        pc.data.SeatedPlayerUID=11;pc.data.ForegroundAppID=3;
        Assert(Play(sfx_GameAddScore_sfx,11)&&Play(sfx_GamOver_sfx,31)&&Quiet(),"电脑小游戏两种合法归属");
        pc.data.SeatedPlayerUID=12;Assert(!Play(sfx_GameAddScore_sfx,11)&&Quiet(),"电脑已换座位");
        pc.data.SeatedPlayerUID=11;pc.data.ForegroundAppID=2;
        Assert(!Play(sfx_GameAddScore_sfx,31)&&Quiet(),"电脑学习页面");
        pc.data.ForegroundAppID=3;
        Assert(!Play(sfx_GameAddScore_sfx,32)&&Quiet(),"其他电脑归属");
        me.IsSitting=false;Assert(!Play(sfx_GameAddItem_sfx,11)&&Quiet(),"离开座位后的电脑音");
        Reset();me.IsTeacher=true;me.IsStudent=false;
        Assert(Play(sfx_ChalkThrow_sfx,11)&&Play(sfx_EraserHit_sfx,11)&&Quiet(),"教师正常挥动和命中");
        me.IsStudent=true;me.IsTeacher=false;Core.Grace=true;
        Assert(!Play(sfx_EraserHitWall_sfx,11)&&!Play(sfx_DoubaoSwordSwing_sfx,11)&&Quiet(),"教师变学生后残留音效");
        Reset();Assert(Play(sfx_keyUnlockDoor_sfx,11,RepeatPosition)&&Play(sfx_keyUnlockDoor_sfx,11,Stop)&&Quiet(),"门锁循环和停止");
        var drone=me.Add<PlayerDroneComponent>();drone.State.token=3;drone.State.airframeUID=42;
        Assert(Play(sfx_keyUnlockDoor_sfx,42,RepeatPosition)&&Play(sfx_keyUnlockDoor_sfx,42,Stop)&&Quiet(),"无人机开门和停止");
        Reset();Assert(!Play(sfx_lightSwitch_sfx,23)&&hits==1,"已确认仅由服务端发出的声音继续拦截");
        Reset();Assert(!Play(sfx_DroneFlyLoop_sfx,24)&&hits==1,"无人机长音规则保留");
        Reset();hands.currentHoldUnit=phone;SoundMuteGuard.On=true;
        Assert(!Play(bell,21)&&Quiet()&&_soundEvidence.Count==0,"全房静音优先");
        Reset();hands.currentHoldUnit=phone;personalMute=true;Assert(!Play(bell,21)&&Quiet(),"个人静音不记违规");
        for (int i=0; i<25; i++) Play(bell,21);
        personalMute=false;
        Assert(Quiet()&&Play(bell,21),"个人静音期间不叠正常音效频率，取消立即可听");
        Reset();hands.currentHoldUnit=phone;Core.Locked=true;Assert(!Play(bell,21)&&Quiet(),"关押中不转发");
        Reset();hands.currentHoldUnit=phone;me.fail=true;Assert(!Play(bell,21)&&Quiet(),"组件读取异常不处罚");
        Reset();Core.Map.Remove(me.UID);Assert(!Play(eat,11)&&Quiet(),"单位尚未就绪");
        Reset();Assert(!Play(LocalOnly,11)&&hits==0&&Toasts.Count==1,"未识别音效不直接封禁");
        Time.unscaledTime+=1;Play(LocalOnly,11);Assert(SoundStatus(11,out var b).Contains("2 次")&&b,"违规行刷新不受普通溯源节流影响");
        ResetSoundRound();Assert(SoundStatus(11,out b)==""&&!b,"下一局不显示旧违规");
        Reset();hands.currentHoldUnit=phone;
        int played=0;for(int i=0;i<10;i++)if(Play(bell,21))played++;
        Assert(played==5&&hits==0,"仍保留频率限制");
        Reset();for(int i=0;i<10000;i++){Play(bell,21);Play(eat,11);Time.unscaledTime+=0.03f;}
        Assert(Quiet()&&_soundEvidence.Count==1,"每种一万次状态不明确，零处罚零违规弹窗");
#endif
        Console.WriteLine($"audio ok: {checks}");
    }
}
}
