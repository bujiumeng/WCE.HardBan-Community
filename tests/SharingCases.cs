using System;
using System.IO;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
namespace UnityEngine {
    static class Time { public static float unscaledTime=5; }
    static class Mathf { public static int CeilToInt(float v)=>(int)Math.Ceiling(v); }
    static class Debug { public static void Log(string s){} public static void LogWarning(string s){} }
    static class Application {public static string persistentDataPath=>"data";}
    class WaitForSecondsRealtime {public float sec; public WaitForSecondsRealtime(float n){sec=n;}}
}
namespace Steamworks {
    class SteamUser {
        public static SteamUser profile=new();
        public ulong m_SteamID=76561198000000100;
        public static SteamUser GetSteamID()=>profile;
        public static bool on=true;
        public static bool BLoggedOn()=>on;
    }
}
namespace WceHardBan {
    class Unit {public string pid,sid,name; public ulong UID;}
    static class SteamId {public static string FromKick(string s)=>s?.Length==17?s:"";public static string Of(Unit u)=>u.sid;}
    static class AiDecoy {public static bool IsDecoy(ulong uid)=>false;}
    static class Core {
        public static List<string> pids=new();
        public static IEnumerable<string> LocalBanKeys(){
            if(pids.Count>0)foreach(var p in pids)yield return p;
            else{
                foreach(var p in IdBans)yield return p;
                foreach(var p in Names)yield return p;
            }
        }
        internal static string _file="data/ban.txt";
        internal static HashSet<string> IdBans=new(StringComparer.OrdinalIgnoreCase),Names=new(StringComparer.OrdinalIgnoreCase);
        internal static Dictionary<string,string> Notes=new(StringComparer.OrdinalIgnoreCase);
        internal static int Enforced;
        internal static void EnforceNow()=>Enforced++;
        internal static void Reload()=>Load();
        /* CORE */
        public static string PlayerIdOf(Unit u)=>u.pid;
        public static string NameOf(Unit u)=>u.name;
        public static string ReasonOf(ulong uid)=>"";
    }
    static class Toasts { public static void Notice(string a,string b){} }
    static class ProxyRoute {public const string Label="offline";public static bool Starting;}
    class HttpResult { public int Code; public string Error,Text;public HttpResult(int c,string t=""){Code=c;Text=t;} }
    class Driver {
        public static Driver Instance=new();
        public static bool operator !(Driver d)=>d==null;
        public static Action<object> paused;
        static void Run(IEnumerator e){
            try {
                while(e.MoveNext()){
                    if(e.Current is IEnumerator child)Run(child);
                    else paused?.Invoke(e.Current);
                }
            }finally{(e as IDisposable)?.Dispose();}
        }
        public void StartCoroutine(IEnumerator e)=>Run(e);
    }
    internal static partial class Shared {
        static int Gets,n;
        static Queue<HttpResult> Responses=new();
        static List<string> Posted=new();
        static void Reply(int code,string s="")=>Responses.Enqueue(new(code,s));
        static void Check(bool ok,string test){if(!ok)throw new Exception(test);n++;}
        static string Pid(int n)=>n.ToString("x32");
        static string Sid(int n)=>(76561198000000200L+n).ToString();
        static IEnumerable<string> Broken(){yield return "partial"; throw new IOException("模拟写入中断");}
        static void LocalTests(){
            string path="data/sample.txt";
            LocalFile.WriteAllLines(path,new[]{"初始"});
            try{LocalFile.WriteAllLines(path,Broken());}catch(IOException){}
            Check(File.ReadAllLines(path)[0]=="初始"&&Directory.GetFiles("data","*.tmp").Length==0,"落盘中断");
            LocalFile.WriteAllText(path,"完成");
            Check(File.ReadAllText(path)=="完成","成功替换");
            ViolationBook.Boot("data");
            var a=new Unit{pid=Pid(1),sid=Sid(1),name="同名"};
            var b=new Unit{pid=Pid(2),sid=Sid(2),name="同名"};
            ViolationBook.Record(a,a.pid,"",a.name,"移速");
            ViolationBook.Record(b,b.pid,b.sid,b.name,"炸房");
            ViolationBook.Record(a,a.pid,a.sid,a.name,"移速");
            Check(ViolationBook.ForUnit(a).Count==2&&ViolationBook.ForUnit(b).Count==1,"同名隔离");
            Check(ViolationBook.Compare(ViolationBook.ForUnit(b),ViolationBook.ForUnit(a))<0,"按严重度排序");
            a.sid=Sid(3);Check(ViolationBook.ForUnit(a).Count==0,"身份冲突不拼接");
            a.sid=Sid(1);ViolationBook.Flush();ViolationBook.Boot("data");
            Check(ViolationBook.ForUnit(a).Count==2,"退出前写回");
            Whitelist.Boot("data");Whitelist.Add(a);Whitelist.Boot("data");
            Check(Whitelist.Is(a)&&!Whitelist.Is(b),"稳定身份白名单");
            Whitelist.Remove(a);Whitelist.Boot("data");Check(!Whitelist.Is(a),"移出白名单");
        }
        static void Main(){
            Directory.CreateDirectory("data");LocalTests();Boot("data");
            string host=HostHash(OwnSteamId());
            Report(Pid(1),OwnSteamId(),"自我","x");
            Steamworks.SteamUser.on=false;Report(Pid(1),Sid(1),"甲","x");FlushPending();
            Check(Posted.Count==0&&PendingCount==0,"排除本机与离线");
            Steamworks.SteamUser.on=true;
            Report(Pid(1),Sid(1),"甲|乙\n丙","x");
            Report(Pid(2),Sid(1),"改名","y");
            Core.pids.AddRange(new[]{Pid(1),Pid(2),Pid(3)});
            Check(Posted.Count==0&&PendingCount==1&&PendingTotal==1,"手动上传+多编号去重");
            Check(_pending[0].Split('|').Length==7&&!_pending[0].Contains("\n"),"分隔符处理");
            Check(San(new string('|',100),24).Length<=24&&San("好😊",2)=="好","超长内容与代理项");
            var preview=Preview();string orig=_pending[0];
            Check(preview.Valid()&&preview.Labels.Count==1&&Posted.Count==0&&PendingCount==1&&_pending[0]==orig,"预览无写入");
            _pending[0]=orig+"新";FlushPending(preview);
            Check(!preview.Valid()&&Posted.Count==0,"同数量不同内容时取消上传");
            _pending[0]=orig;Steamworks.SteamUser.on=false;
            Check(!preview.Valid(),"预览后账号改变");
            Steamworks.SteamUser.on=true;
            Reply(200);FlushPending(preview);Check(Posted.Count==1&&PendingTotal==0&&PendingCount==0,"发送成功");
            Check(!Posted[0].Contains(Sid(1))&&!Posted[0].Contains(Pid(1)),"不上报原始身份");
            Check(Hit(Pid(1),Sid(1)),"本机确认");
            Report(Pid(1),Sid(1),"又改名","新原因");Check(PendingCount==0,"今日已发送");
            _map.Clear();_own.Clear();Boot("data");Check(Hit(Pid(1),Sid(1)),"离线启动恢复本机已发");
            Suppress(Pid(1),Sid(1),"甲");Check(!Hit(Pid(2),Sid(1))&&PendingTotal==0&&EffectiveCount==0,"撤回后不补传");
            Report(Pid(4),Sid(4),"四","x");Reply(429);
            Driver.paused=x=>{if(x is WaitForSecondsRealtime t&&t.sec==20)Suppress(Pid(4),Sid(4),"四");};
            FlushPending();Check(Posted.Count==2&&PendingCount==0&&!Flushing,"限流时撤回");
            Report(Pid(5),Sid(5),"五","x");Reply(200);
            Driver.paused=x=>Suppress(Pid(5),Sid(5),"五");
            FlushPending();Check(!_own.ContainsKey(SidKey(Sid(5)))&&Posted.Count==3,"传输中撤回不恢复");
            Report(Pid(6),Sid(6),"六","x");Reply(503);
            Driver.paused=x=>{if(x is WaitForSecondsRealtime)Steamworks.SteamUser.profile.m_SteamID++;};
            FlushPending();Check(Posted.Count==4&&PendingTotal==0&&HeldCount==1,"账号变更");
            Steamworks.SteamUser.profile.m_SteamID--;Driver.paused=null;
            Reply(500);FlushPending();Check(PendingCount==1&&LastReportFail==1,"失败保留");
            Reply(429);Reply(200);FlushPending();Check(PendingCount==0&&LastReportOk==1&&Posted.Count==7,"限流重试成功");
            _pending.Add("WCEHB|v1|"+Pid(7)+"|"+host+"|1|旧记录|x|legacy");
            _briefUntil=0;FlushPending();Check(HeldCount==1&&PendingTotal==0&&Posted.Count==7,"旧行缺少映射时仅暂存");
            Remember(Pid(7),Sid(7),"七");Reply(200);FlushPending();
            Check(Posted.Count==8&&Posted[7].StartsWith("WCEHB|v3|")&&!Posted[7].Contains(Pid(7)),"旧行带映射转为摘要");
            PullTests();
            ReviewTests();
            Console.WriteLine("sharing and storage PASS "+n+" assertions");
        }

        static void ReviewTests(){
            string pid=Pid(31),sid=Sid(31),hash=HashSid(sid),host=HostHash(OwnSteamId());
            string old="远程松绑：远距离/非老师替别人松绑（目标 4）";
            string phone="伪造手机音效：当前未使用对应手机道具（音效 已知收尾音）";
            string food="进食结束音缺少手持状态（兼容原生先消耗后播放）";
            int posts=Posted.Count;
            Core.pids.Clear();
            File.WriteAllLines(Core._file,new[]{pid+"\t"+old,Pid(32)+"\t"+phone,"旧名\t"+food,Pid(33)+"\t手动拉黑"});
            Core.Reload();
            Check(Core.ReviewCount()==3,"仅复核已知旧判词");
            Check(!Core.IsBannedJoin(pid,sid)&&!Core.IsBanned(new Unit{pid=pid,sid=sid,name="甲"}),"进入和在房两处暂停旧处罚");
            Check(Core.IsBannedJoin(Pid(33),Sid(33))&&!Core.IsBannedJoin(Pid(32),Sid(32)),"独立拉黑不受影响");
            Remember(pid,sid,"甲");
            _pending.Clear();
            foreach(string msg in new[]{old,phone,food}){
                Report(pid,sid,"甲",msg);
                Check(_pending.Count==0,"新上报入口排除存疑判词");
            }
            string line=LineFor(hash,host,"甲",old);
            _pending.Add(line);_briefUntil=0;
            Check(PendingTotal==0&&HeldCount==1&&Preview().Labels.Count==0,"队列与本地补录同时隔离");
            FlushPending();
            Check(Posted.Count==posts&&PendingCount==1,"手动上传也不发送");
            foreach(string h in new[]{"aaaaaaaa","bbbbbbbb","cccccccc"})
                Apply(_map,LineFor(hash,h,"甲",old));
            Check(!Hit(pid,sid),"旧误报不通过共享板生效");
            string localKey=SidKey(sid);
            _own[localKey]=new OwnRec{ Name="甲",Reason=old,Last=DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
            ReapplyOwn(_map);
            Check(!Hit(pid,sid)&&_own.ContainsKey(localKey),"旧自报保留原始记录，重载时不恢复处罚");
            var fresh=new Dictionary<string,Ent>();
            foreach(string h in new[]{"aaaaaaaa","bbbbbbbb","cccccccc"})
                Apply(fresh,LineFor(hash,h,"甲","独立有效记录"));
            ReapplyOwn(fresh);
            Check(fresh.TryGetValue(localKey,out var valid)&&!valid.Self&&Effective(valid)&&valid.Reason=="独立有效记录",
                "待复核的历史自报不覆盖三名房主独立确认的记录");
            _own.Remove(localKey);
            Check(!Core.ResolveReview(pid,"已变化",false)&&Core.UnderReview(pid),"详情过期不能撤销");
            string independent=LineFor(hash,host,"甲","另一条独立违规");
            _pending.Add(independent);
            Check(Core.ResolveReview(pid,old,false),"撤销误判");
            Check(_pending.Count==1&&_pending[0]==independent&&!Ignored(pid,sid),"仅移除该身份存疑报告");
            Core.Reload();
            Check(!Core.IdBans.Contains(pid)&&Core.IdBans.Contains(Pid(33)),"撤销后持久化");
            Check(Core.ResolveReview(Pid(32),phone,true)&&Core.Enforced==1,"复核保留");
            Core.Reload();
            Check(Core.IsBannedJoin(Pid(32),Sid(32))&&NeedsReview(Core.NoteOf(Pid(32))),"仅本机执行，旧理由不上传");
            Core._file="";
            Check(!Core.ResolveReview("旧名",food,false)&&Core.UnderReview("旧名"),"保存失败还原内存");
        }

        static void PullTests(){
            string key=SidKey(Sid(10));
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string Row(string host,long at,string why)=>"WCEHB|v3|"+key.Substring(2)+"|"+host+"|"+at+"|甲|"+why;
            var a=Row("aaaaaaaa",now,"新");
            var b=Row("bbbbbbbb",now-1,"前");
            var c=Row("cccccccc",now-2,"旧");
            foreach(var s in new[]{a,b,b,Row("dddddddd",now-4*86400,"过期"),"WCEHB|v3|xx"})Apply(_map,s);
            Check(!Hit("",Sid(10))&&ReasonOf("",Sid(10))=="","确认不足或过期");
            Apply(_map,c);
            Check(Hit("",Sid(10))&&ReasonOf("",Sid(10))=="新","不同确认来源和最新原因");
            _map[key].Hosts["aaaaaaaa"]=now-4*86400;
            Check(!Hit("",Sid(10)),"离线时过期");
            ReadOn=false;Tick();Check(Gets==0,"自动下载关闭");
            Reply(200,a);Reply(200,b);Reply(200,c);
            ForcePull();Tick();Check(Gets==3&&Hit("",Sid(10))&&BoardCount==1,"手动下载独立");
            ForcePull();Tick();Check(Gets==3,"手动冷却");
            Time.unscaledTime+=61;Reply(200,a);Reply(500);Reply(200,c);
            ForcePull();Tick();Check(Gets==6&&Hit("",Sid(10)),"部分下载失败保留当天缓存");
            Time.unscaledTime+=61;Reply(200,a);
            Driver.paused=x=>Clear();
            ForcePull();Tick();Check(Gets==7&&!Hit("",Sid(10))&&!_busy,"下载期间清除");
            Driver.paused=null;ReadOn=true;Tick();Check(Gets==7,"清除后暂停自动下载");
            ForcePull();Reply(404);Reply(404);Reply(404);Tick();Check(Gets==10&&BoardCount==0&&Hit(Pid(6),Sid(6)),"空板仍保留本机");
            Time.unscaledTime+=61;
            ProxyRoute.Starting=true;ForcePull();Tick();
            Check(Gets==10 && NeedsRoute,"线路初始化期间暂缓下载");
            ProxyRoute.Starting=false;Reply(0);Reply(200,a);Reply(200,b);Reply(200,c);Tick();
            Check(Gets==14 && Hit("",Sid(10)),"连接超时仅重试一次");
            Time.unscaledTime+=61;Reply(503);Reply(429);Reply(500);ForcePull();Tick();
            Check(Gets==17 && Hit("",Sid(10)) && _ghAt<0,"全失败保留旧数据和五分钟重试");
            Time.unscaledTime+=301;Reply(404);Reply(404);Reply(404);Tick();
            Check(Gets==20 && BoardCount==0,"未被早前的完整同步延迟");
            Check(Status.Contains("近三天未找到日文件") && _ghAt<0,"区分空文件与文件缺失");
            var t=new DateTimeOffset(2026,12,20,15,59,59,TimeSpan.Zero);
            Check(BoardDate(t).Day==20&&BoardDate(t.AddSeconds(1)).Day==21,"跨时区日期切换");
            Time.unscaledTime+=301; Reply(200);Reply(200);Reply(200);Tick();
            Check(Gets==23 && _ghAt>=0 && !Status.Contains("未找到"),"正常空文件");
            Check(Responses.Count==0,"所有模拟响应已消费");
        }
    }
}
