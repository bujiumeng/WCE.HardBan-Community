using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
namespace UnityEngine{
class Application{public static Action quitting; public static string dataPath=>Path.GetFullPath("game/Data");}
class Time{public static float unscaledTime=10;}
class Mathf{public static float Max(float a,float b)=>Math.Max(a,b);}
class Debug{public static void Log(string t){} public static void LogWarning(string t){}}
enum KeyCode{Y}
class Input{public static bool GetKeyDown(KeyCode k)=>false;public static bool GetKeyUp(KeyCode k)=>false;}
}
namespace WceHardBan {
class MonoSingletonT<T> where T:new(){public static T Instance=new();}
class RoomManager{
    public List<string> Messages=new();
    public void BroadcastToAllExceptHost(ElevatorTip_S2C t)=>Messages.Add(t.text);
}
class ElevatorTip_S2C{public string text;}
class GameNotifyManager{ public void ShowCommonNotify(string msg,object k,float t){} }
static class Core{public static int count; public static void Kill(object c,ulong n,string text)=>count++;}
static class HostGate{public static bool IsHost=true;public static bool Locked=>!IsHost;public static bool CanToggleMaster=>IsHost;}
static class AnchorGuard{public static void ResetSpeedHistories(){}}
static class WallCross{public static void Reset(){}}
static class Ui{public static bool Typing,Modal;public static void Toggle(){} public static bool CanToggle()=>true;}
static class Shared{public static bool ReadOn=true;}
static class Tune{public static void Recalc(){}}
static class Test{
    static int n;
    static void Check(bool ok,string msg){if(!ok)throw new Exception(msg);n++;}
    static void Main(){
        var dir=Path.GetFullPath("Mods/Config/wce.hardban");Directory.CreateDirectory(dir);
        var cfg=Path.GetFullPath("Mods/load-order.json");
        var a=new JObject{{"id","alpha"},{"enabled",false},{"name","[ { \\\""}};
        var b=new JObject{{"id","top"},{"enabled",true},{"priority",100},{"note","other mods"}};
        var c=new JObject{{"id","beta"},{"enabled",true},{"extra",new JObject{{"enabled",false}}}};
        var self=new JObject{{"id","wce.hardban"},{"enabled",true}};
        void WriteMods(params JObject[] mods){
            File.WriteAllText(cfg,new JObject{{"version",1},{"mods",new JArray(mods)}}.ToString());
            Time.unscaledTime+=65;
        }
        JArray ReadMods()=>(JArray)JObject.Parse(File.ReadAllText(cfg))["mods"];
        WriteMods(a,b,c,self);var old=File.ReadAllText(cfg);LoadOrderGuard.Boot(dir);
        Check(JToken.DeepEquals(ReadMods(),new JArray(a,b,self,c)),"优先条目和其他模组相对顺序");
        Check(File.ReadAllText(cfg+".bak-loadorder")==old,"首次修改备份");
        WriteMods(a,c,self);LoadOrderGuard.Tick();Check(JToken.DeepEquals(ReadMods(),new JArray(self,a,c)),"普通置顶");
        WriteMods(self,a,c,self);old=File.ReadAllText(cfg);LoadOrderGuard.Tick();Check(File.ReadAllText(cfg)==old,"来源冲突");
        self["enabled"]=false;WriteMods(a,c,self);old=File.ReadAllText(cfg);LoadOrderGuard.Tick();Check(File.ReadAllText(cfg)==old,"禁用");
        old="{\"mods\":[{\"enabled\":true},null, {\"id\":\"wce.hardban\",\"enabled\":true}]}";
        File.WriteAllText(cfg,old);Time.unscaledTime+=65;LoadOrderGuard.Tick();Check(File.ReadAllText(cfg)==old,"非对象条目");
        File.WriteAllText(cfg,"{");LoadOrderGuard.Boot(dir);Check(File.ReadAllText(cfg)=="{","损坏配置保持原状");
        Sw.Boot(dir);Sw.Set("shareread",false,true);Shared.ReadOn=true;Sw.Boot(dir);Check(!Shared.ReadOn,"记住自动下载");
        HostGate.IsHost=false;bool oldValue=Sw.AggressiveAntiBomb;
        Sw.Flip("aggressive");Check(Sw.AggressiveAntiBomb==oldValue,"非房主禁用测试开关");
        Announce.Tip("x");var messages=MonoSingletonT<RoomManager>.Instance.Messages;
        Check(messages.Count==0,"非房主不能发送");
        HostGate.IsHost=true;Announce.Rename("alpha","beta","1234567890",false);
        Check(messages.Count==1&&messages[0].Contains("7890")&&!messages[0].Contains("1234567890"),"改名公告仅尾号");
        Announce.Ban("abc","test");Announce.Ban("abc","test");
        Time.unscaledTime+=3;Announce.Tick();Time.unscaledTime+=3;Announce.Tick();
        Check(messages.Count==2,"排队去重");
        Announce.Delay(1,()=>"old");Announce.ResetSession();Time.unscaledTime+=3;Announce.Tick();Check(messages.Count==2,"换房清公告");
        var api=HardBanApi.Instance;api.Register("   ",()=>new());Check(api.Categories().Length==0,"拒绝空类别");
        api.Register("bad",()=>throw new Exception());
        api.Register("test",()=>{api.Unregister("test");return new HardBanHit{Hit=true,PlayerUid=2};});
        api.Pump();api.Pump();Check(Core.count==1&&api.Categories().Length==1,"检测器移除、异常隔离");
        api.Register("bad",()=>new(){Hit=true,PlayerUid=3});Sw.Gray=true;api.Pump();api.Report(1,"test");Check(Core.count==1,"灰度");
        Sw.Gray=false;HostGate.IsHost=false;api.Pump();api.Report(1,"test");Check(Core.count==1,"非房主");
        HostGate.IsHost=true;api.Pump();Check(Core.count==2,"回调缓存刷新");
        VictimGuard.Mark(1);Check(VictimGuard.IsProtected(1),"受害保护");
        Time.unscaledTime+=5;Check(!VictimGuard.IsProtected(1)&&VictimGuard.Sweep()==0,"受害保护到期");
        VictimGuard.Mark(1);VictimGuard.Forget(1);Check(!VictimGuard.IsProtected(1),"离房释放受害保护");
        Console.WriteLine("settings PASS "+n+" assertions");
    }
}
}
