using System;
using System.Collections.Generic;
using UnityEngine;
namespace Mirror { static class NetworkServer {public static bool active=true;} }
namespace UnityEngine {
    struct Vector3 {public float x,y,z; public Vector3(float x,float y,float z){this.x=x;this.y=y;this.z=z;} }
    static class Mathf {public static float Min(float a,float b)=>Math.Min(a,b);public static float Max(float a,float b)=>Math.Max(a,b);public static float Sqrt(float x)=>(float)Math.Sqrt(x);public static float Abs(float x)=>Math.Abs(x);}
    static class Time {public static float unscaledTime=10; public static double timeAsDouble=>unscaledTime;}
    static class Debug {public static void Log(string s){}public static void LogWarning(string s){} }
    enum KeyCode {Y}
    static class Input {public static bool down,up;public static bool GetKeyDown(KeyCode k)=>down;public static bool GetKeyUp(KeyCode k)=>up;}
}
namespace cfg {
    class Item {public float BuffDuration=12f;}
    static class Tables {public static Dictionary<int,Item> TbItem=new();}
}
namespace WceHardBan {
    class SpeedPotionState {public float SpeedIncrease; public double EndsAt;}
    class Data {public SpeedPotionState SpeedPotion=new();}
    class RoleData {public Data NetData=new();}
    class Unit {
        public ulong UID;public string pid;
        public int ID=1000;public bool isPlayer=true,isActived=true,IsTeacher,Sitting;
        public Vector3 Position;
        public RoleData role=new(); public T GetData<T>()where T:class=>role as T;
    }
    static class HostGate {public static bool IsHost=true;}
    static class NetRuntime {public static bool HasSession=true;public static double SessionTime=>Time.unscaledTime;}
    static class AiDecoy {public static bool IsDecoy(ulong uid)=>uid==88;}
    static class VictimGuard {public static bool IsProtected(ulong uid)=>false;}
    static class Whitelist {public static bool Is(Unit u)=>false;}
    static class Core {
        public static int bans;
        public static List<Unit> units=new(), roster=new();
        public static List<Unit> PlayerList()=>units;
        public static List<Unit> RoomPlayerList()=>roster;
        public static string PlayerIdOf(Unit u)=>u.pid;
        public static string NameOf(Unit u)=>"同名";
        public static ulong SelfUid()=>1;
        public static bool InRoundGrace()=>false;
        public static bool InGrace(ulong uid)=>false;
        public static bool IsLocked(ulong uid)=>false;
        public static bool CorridorReturnSpeedGrace(ulong uid)=>false;
        public static bool ServerTpRecent(ulong uid,float t)=>false;
        public static bool SelfTpRecent(ulong uid,float t)=>false;
        public static void BanUid(ulong uid,string why)=>bans++;
    }
    static partial class Sw {public static bool SpeedBan=true,Gray;public static float SpeedLimit=1.5f;}
    static class Ui {public static bool Typing,Modal;public static int toggles;public static bool enabled=true;public static void Toggle()=>toggles++;public static bool CanToggle()=>enabled;}
    class SingletonT<T> where T:new(){public static T Instance=new();}
    enum ERoomRuleId {TeacherSpeed,StudentSpeed}
    class RoomRuleDataManager {public static float speed=2f;public float GetCurrentFloatValue(ERoomRuleId id)=>speed;}
    class ConfigManager { public static ConfigManager MovementSetting=new(); public float runningFactor=1.5f,teacherRunwayFactor=1,studentRunwayFactor=1; }
    static partial class AnchorGuard {
        static int FloorOf(Unit u)=>1;
        static bool IsStunned(Unit u)=>false;
        static bool IsSitting(Unit u)=>u.Sitting;
        static bool IsHeld(Unit u)=>false;
        static bool RidingMoving(Unit u)=>false;
        static bool IsDead(Unit u)=>false;
        static bool IsOnBed(Unit u)=>false;
        static bool IsCrawling(Unit u)=>false;
        static bool HasGroundSupport(Unit u)=>u.Position.y==0;
        static bool StandingOn(Unit u,Vector3 cur)=>false;
        static bool OnBedSurface(Unit u,Vector3 cur)=>false;
        static bool TryWorldFloor(Vector3 p,out float y){y=0;return true;}
        static float TeacherSprint(Unit u,out bool ready){ready=true;return 1.2f;}
        static void FlushDiagnostics(float t){}
    }
    static partial class ItemScaleGuard {
        internal static void Test(Unit a,Unit b){
            var t=new Track();
            Check(!Repeated(t,a,2.8f)&&!Repeated(t,b,2.8f),"换手");
            Check(Repeated(t,b,2.8f),"同一人连续达到阈值");
            Check(!Repeated(t,b,2.2f)&&!Repeated(t,b,2.8f),"仅触发修正的尺寸不累计");
            Check(!Repeated(t,null,4)&&!Repeated(t,a,4),"无持有人");
            Sw.Gray=true;Check(!Repeated(t,a,3),"物品灰度");Sw.Gray=false;
            Check(Math.Abs(ScaleBack(.03f,3,1)-.01f)<.0001f,"手骨缩放");
        }
        static void Check(bool ok,string label)=>Cases.Check(ok,label);
    }
    static class Cases {
        static int n;
        static Unit a=new(){UID=2,pid="A"},b=new(){UID=3,pid="B"};
        public static void Check(bool ok,string label){if(!ok)throw new Exception(label);n++;}
        static void Step(float x,float y=0){Time.unscaledTime+=.5f;a.Position=new Vector3(x,y,0);AnchorGuard.Tick();}
        static void Main(){
            Core.units.Add(a);Core.roster.Add(a);
            ItemScaleGuard.Test(a,b);
            Check(AnchorGuard.NormalizeSpeedLimitInput(-1)==4.3f,"合法房规下限");
            Check(AnchorGuard.NormalizeSpeedLimitInput(7.26f)==7.3f,"小数位");
            Check(AnchorGuard.NormalizeSpeedLimitInput(float.NaN)==4.3f,"非数值");
            Step(0);Step(1);Step(2);Check(Core.bans==0,"正常走路");
            a.Sitting=true;Step(100);a.Sitting=false;Step(100);Step(100);
            Check(Core.bans==0,"坐下起身不带入前一位置");
            var st=a.role.NetData.SpeedPotion;
            st.SpeedIncrease=10;st.EndsAt=Time.unscaledTime+1.2;
            Step(106);Step(112);Step(113);Step(114);
            Check(Core.bans==0,"加速结束不扣罚");
            RoomRuleDataManager.speed=0;Step(130);RoomRuleDataManager.speed=2;Step(131);
            Check(Core.bans==0,"房规数据暂缺");
            Step(132);Step(150);Check(Core.bans==0,"单次跳变不作为完整证据");
            Step(150);Step(151);Check(Core.bans==0,"重新采样后恢复正常");
            AnchorGuard.ClearAll();
            Sw.SpeedLimit=5f;
            Step(0);Step(2.6f);Step(5.13f);Step(5.14f);Step(6);
            Check(Core.bans==0,"实测 5.13 对 5.0 单窗口不处罚");
            Step(9);Step(12);Step(15);Step(18);Check(Core.bans==1,"独立窗口持续超速仍判定");
            Core.bans=0;AnchorGuard.ClearAll();Step(0);Step(0);Step(0,5);Check(Core.bans==1,"独立飞行判定");
            Core.bans=0;st.EndsAt=Time.unscaledTime+30;SpeedBuffGuard.Tick();
            Check(Core.bans==0,"缺药水表不处罚");
            cfg.Tables.TbItem[6013]=new(){BuffDuration=35};Time.unscaledTime++;SpeedBuffGuard.Tick();
            Check(Core.bans==0,"自定义药水");
            cfg.Tables.TbItem[6013].BuffDuration=10;Time.unscaledTime++;SpeedBuffGuard.Tick();
            Check(Core.bans==1,"动态更新药水限制");
            JoinSpeedGuard.ResetSession();JoinSpeedGuard.Tick();
            float enter=Time.unscaledTime;
            Check(JoinSpeedGuard.TryForgive(a,enter+1,out int k)&&k==1,"首次入房豁免");
            Core.roster.Clear();JoinSpeedGuard.Prune();Core.roster.Add(a);JoinSpeedGuard.Track(a,enter+2);
            Check(JoinSpeedGuard.TryForgive(a,enter+2,out k)&&k==2,"名册暂空保留次数");
            Check(!JoinSpeedGuard.TryForgive(a,enter+3,out k),"第三次不豁免");
            a.pid="C";JoinSpeedGuard.Track(a,enter+4);
            Check(JoinSpeedGuard.TryForgive(a,enter+4,out k)&&k==1,"编号复用重新登记");
            Check(!JoinSpeedGuard.TryForgive(a,enter+24,out k),"20 秒边界");
            Input.down=true;Sw.TickHotkey();Input.down=false;Time.unscaledTime++;Sw.TickHotkey();
            Check(Ui.toggles==1,"按住 Y 不反复开关");
            Input.up=true;Sw.TickHotkey();Input.up=false;Ui.enabled=false;Input.down=true;Sw.TickHotkey();
            Input.down=false;Time.unscaledTime+=.25f;Sw.TickHotkey();Check(Ui.toggles==1,"其他界面短按无效");
            Time.unscaledTime+=.25f;Sw.TickHotkey();Check(Ui.toggles==2,"长按只触发一次");
        Ui.enabled=true;Ui.Typing=true;Input.down=true;Sw.TickHotkey();
        Input.down=false;Ui.Typing=false;Time.unscaledTime+=2;Sw.TickHotkey();Check(Ui.toggles==2,"搜索框 Y 不穿透");
        Ui.Modal=true;Input.down=true;Sw.TickHotkey();Input.down=false;Time.unscaledTime+=1;Sw.TickHotkey();
        Ui.Modal=false;Check(Ui.toggles==2,"确认窗口不接受长按 Y");
            Console.WriteLine("movement and controls PASS "+n+" assertions");
        }
    }
}
