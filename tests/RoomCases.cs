using System;
using System.IO;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
namespace UnityEngine {
    static class Time {public static float unscaledTime=10;}
    static class Application {public static string persistentDataPath=>"sandbox";}
    static class Debug {public static void Log(string s){}public static void LogWarning(string s){} }
    static class Resources { public static object[] FindObjectsOfTypeAll(Type t)=>Array.Empty<object>(); }
    struct Vector3 {
        public float x,y,z;
        public static Vector3 up=>default;public static Vector3 down=>default;
        public static Vector3 operator +(Vector3 v,Vector3 w)=>v;
        public static Vector3 operator *(Vector3 v,float f)=>v;
    }
    class Transform {public Vector3 position,eulerAngles;}
    enum QueryTriggerInteraction { Ignore }
    class RaycastHit {}
    static class Physics { public static bool Raycast(Vector3 a,Vector3 b,out RaycastHit hit,float d,int mask,QueryTriggerInteraction q){hit=null;return true;} }
}
namespace WceHardBan {
    static class Sw {public static bool RoomNameRainbow,ClassBellHostOnly=true;public static string PresetDefaultKey="";public static int saves;public static void Save()=>saves++;}
    static class MonoSingletonT<T> where T:new() {public static T Instance=new();}
    static class SingletonT<T> where T:new() {public static T Instance=new();}
    static class IdentityRefresh {public static bool Busy;}
    static class HostGate {public static bool CanToggleMaster=true;}
    enum ERoomRuleCategory{Props}
    enum ERoomRuleId{Speed}
    class RoomRuleValue {public ERoomRuleCategory Category; public ERoomRuleId RuleId; public int ItemID; public string Value;}
    class RoomRulePanel{}
    class RoomRuleDataManager {
        public int applied;
        public string SelectedLocalPresetId {get; set;}
        public bool TryRestoreDefaultRules(out int x){x=0;applied++;return true;}
        public bool TrySaveDraftValues(out int x){x=0;applied++;return true;}
        public void InitData(object o){}
        internal bool TryLoadPresetDraft(IReadOnlyList<RoomRuleValue> list)=>list[0].Value=="1.5";
    }
    static class ConfigManager { public static object RoomRuleConfig; }
    enum EClassroomState {BeforeClass,Classing}
    class ClassroomManager {public EClassroomState curState;}
    class NetManager { public bool host=true;public bool IsHost()=>host; }
    class Room {
        public int RoomID=42;
        public Dictionary<ulong,Unit> players=new();
        public Dictionary<ulong,Unit> GetPlayers()=>players;
    }
    class RoomManager {
        public bool CreatePlayersComplete=true,ClassBellHostOnly;
        public Room CurrentRoom=new();
        public int sends;
        public object connection=new();
        public object GetConnectByPlayerUID(ulong uid)=>connection;
        public RoomManager GetRoomMessageHandler()=>this;
        public void OnEnterLevelSceneResponse(EnterLevelSceneResponse resp){}
        public void BroadcastToAllExceptHost(EnterLevelSceneResponse resp){sends++;}
        public bool TrySetClassBellHostOnly(bool x){ClassBellHostOnly=x;return true;}
    }
    struct EnterLevelSceneResponse {public int SceneID;public List<LevelPlayerInitData> PlayerInitData;}
    struct LevelPlayerInitData { public ulong UID; public Vector3 Position,Rotation; }
    class SceneManager {public Scene CurrentScene=new(); public bool IsChangingScene;}
    enum ESceneKind { Login,Room }
    class Scene { public SceneData SceneData=new(); public ESceneKind SceneKind=ESceneKind.Room; }
    class SceneData { public int ID=3;public string Name="Test"; }
    class Unit {
        public ulong UID=2; public bool IsTeacher,isPlayer=true,isActived=true;
        public string pid="A";public Transform transform=new();
    }
    static class AiDecoy {public static bool IsDecoy(ulong uid)=>false;}
    static class AnchorGuard {public static void ClearAll(){}}
    static class Core {
        public static int moved;public static bool grace;
        public static string PlayerIdOf(Unit u)=>u.pid;
        public static int FloorOf(Unit u)=>2;
        public static int RoomFloor()=>2;
        public static void BeginTeleportGrace(float f){}
        public static void BeginRoundGrace(float f,string s){}
        public static void ResetPoseBaselines(){grace=false;}
        public static bool TeacherSpawnOf(int floor,out Vector3 p,out float yaw){p=default;yaw=0;return false;}
        public static void PushTeleport(Unit u,Vector3 pos,float yaw,int floor){u.transform.position=pos;moved++;}
        public static void NoteServerTeleport(ulong uid){}
        public static void BeginGrace(ulong uid,float f)=>grace=true;
    }
    static class Cases {
        static int n;
        static void Check(bool ok,string test){if(!ok)throw new Exception(test);n++;}
        static void Main(){
            Directory.CreateDirectory("sandbox");
            string name=new string('房',47);
            Check(RoomNameFeature.Clamp(name+"😊")==name,"不切断表情");
            Check(RoomNameFeature.Clamp(name+"e\u0301")==name,"不切断组合字符");
            Check(RoomNameFeature.Clamp(" 你\n好\t🌻 ")=="你好 🌻","空白");
            Check(RoomNameFeature.Clamp("A\uD800")=="A","不完整代理对");
            Sw.RoomNameRainbow=true;
            foreach(var s in new[]{"早上好","abc😊",new string('学',48),new string('A',48),"<b>房间</b>"}){
                string wire=RoomNameFeature.BuildPublishedName(s);
                Check(Encoding.UTF8.GetByteCount(wire)<=400&&RoomNameText.Strip(wire)==RoomNameText.Strip(s),"彩色名长度和内容");
            }
            Sw.RoomNameRainbow=false;Check(RoomNameFeature.BuildPublishedName("<b>房名</b>")=="房名","纯文本");
            var rm=MonoSingletonT<RoomManager>.Instance;
            var sm=MonoSingletonT<SceneManager>.Instance;
            var nm=MonoSingletonT<NetManager>.Instance;
            var cm=MonoSingletonT<ClassroomManager>.Instance;
            var rule=SingletonT<RoomRuleDataManager>.Instance;
            File.WriteAllText(RoomPresets.FilePath,"{\"Presets\":[{\"Id\":\"p1\",\"Name\":\"房规\",\"Values\":[{\"Value\":\"1.5\"}]}]}");
            RoomPresets.Boot();Check(RoomPresets.Items.Count==1,"加载房规");
            File.WriteAllText(RoomPresets.FilePath,"{");RoomPresets.Reload();
            Check(RoomPresets.Items.Count==1&&RoomPresets.Status.Contains("失败"),"中断写入保留原预设");
            HostGate.CanToggleMaster=false;
            Check(!RoomPresets.Apply(0,out _)&&rule.applied==0,"非房主不可应用");
            HostGate.CanToggleMaster=true;cm.curState=EClassroomState.Classing;
            Check(!RoomPresets.Apply(0,out _)&&rule.applied==0&&Sw.saves==1,"上课期间不应用也不反复写盘");
            cm.curState=EClassroomState.BeforeClass;
            Check(RoomPresets.Apply(0,out _)&&rule.applied==1&&rule.SelectedLocalPresetId=="p1","准备阶段");
            Check(RoomPresets.ApplyDefault(out _)&&rule.applied==2&&Sw.PresetDefaultKey=="default","系统默认");
            ClassBellPermission.Tick();Check(rm.ClassBellHostOnly,"套用铃声权限");rm.ClassBellHostOnly=false;ClassBellPermission.Tick();
            Check(!Sw.ClassBellHostOnly,"记住房主手动变更");
            var u=new Unit();u.transform.position.x=10;
            rm.CurrentRoom.players.Add(2,u);
            nm.host=false;Check(!MapRefresh.Run(out _)&&rm.sends==0,"非房主禁刷新");nm.host=true;
            Check(MapRefresh.Run(out _)&&!MapRefresh.Run(out _),"开始刷新且禁止连续执行");
            u.transform.position.x=0;Time.unscaledTime+=1;MapRefresh.Tick();
            Check(Core.moved==1&&Core.grace&&u.transform.position.x==10,"恢复位置并保留保护时间");
            Time.unscaledTime+=13;MapRefresh.Run(out _);rm.CurrentRoom=new Room();rm.CurrentRoom.players[2]=u;
            Time.unscaledTime++;MapRefresh.Tick();Check(Core.moved==1&&!MapRefresh.IsRefreshing,"同号新房间");
            Time.unscaledTime+=13;MapRefresh.Run(out _);sm.CurrentScene.SceneData.ID++;Time.unscaledTime++;MapRefresh.Tick();
            Check(rm.sends==3&&Core.moved==1&&!MapRefresh.IsRefreshing,"切图停止恢复");
            Time.unscaledTime+=13;MapRefresh.Run(out _);sm.IsChangingScene=true;Time.unscaledTime+=21;MapRefresh.Tick();
            Check(!MapRefresh.IsRefreshing&&Core.moved==1,"超时清理");sm.IsChangingScene=false;
            u.pid="";MapRefresh.Run(out _);rm.connection=new();Time.unscaledTime++;MapRefresh.Tick();
            Check(!MapRefresh.IsRefreshing&&Core.moved==1,"临时编号已换人");
            Console.WriteLine("room PASS "+n+" assertions");
        }
    }
}
