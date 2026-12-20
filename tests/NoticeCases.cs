using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UnityEngine {
    static class Time { public static float unscaledTime; }
    static class Debug { public static void Log(string m) {} public static void LogWarning(string m) {} }
}
namespace Steamworks {
    static class SteamUser {
        internal struct Id { public ulong m_SteamID; }
        internal static ulong Current;
        internal static bool Broken;
        internal static Id GetSteamID()=> Broken ? throw new Exception() : new Id{m_SteamID=Current};
    }
}
namespace WceHardBan {
    static class Entry { internal const string Version="1.0.1"; }
    static class Sw { internal static bool UpdateCheck; }
    static partial class UpdateCheck {
        internal enum Stage { Idle, Checking }
        internal static Stage State;
        internal static bool Visible, Online;
        internal static string PublishedVersion="";
        internal static int Checks;
        internal static void Nudge(string why) { Checks++; State=Stage.Checking; }
        internal static bool SteamOnline()=>Online;
    }
    static class Toasts {
        internal static string Last;
        internal static void Notice(string title,string body){ Last=title+" "+body; }
    }
    static class FakePool {
        internal static Queue<WaitCallback> Jobs=new();
        internal static bool Accept=true;
        internal static bool QueueUserWorkItem(WaitCallback job) {
            if(Accept)Jobs.Enqueue(job);
            return Accept;
        }
        internal static void Run() { Jobs.Dequeue()(null); }
    }
    class HttpResult { internal int Code; internal string Text; }
    static class Http {
        internal static readonly List<string> Posts=new();
        internal static int Code, Reads;
        internal static string Board;
        internal static HttpResult Send(string method,string address,string accept,string type,string body,int timeout) {
            if(method=="GET") { Reads++; return new HttpResult{Code=200,Text=Board}; }
            if(method!="POST" || timeout<=0 || type!="text/plain") throw new InvalidOperationException();
            Posts.Add(body);
            if(Code<0) throw new IOException();
            return new HttpResult{Code=Code};
        }
    }
    static class NoticeCases {
        static int n;
        static void Expect(bool value,string label){ if(!value)throw new Exception(label); n++; }
        static string Line(string v,long stamp) => new JObject {["message"]="WCETIP|v1|"+v+"|"+stamp+"|untrusted-user-text"}.ToString(Newtonsoft.Json.Formatting.None);
        static void Receive(string raw) {
            Http.Board=raw; Time.unscaledTime+=610;
            UpdateNotice.Tick(); FakePool.Run(); UpdateNotice.Tick();
        }
        static void Main() {
            UpdateNotice.Boot(Directory.GetCurrentDirectory());
            UpdateCheck.Online=true;
            Expect(!UpdateNotice.OwnerKnown,"未登录");
            Steamworks.SteamUser.Current=333;
            UpdateNotice.Confirm("1.0.1");
            Expect(!UpdateNotice.CanPublish&&FakePool.Jobs.Count==0,"普通账号没有入口");
            Steamworks.SteamUser.Current=43434343;
            Steamworks.SteamUser.Broken=true;
            Expect(!UpdateNotice.OwnerKnown,"Steam 初始化中");
            Steamworks.SteamUser.Broken=false;UpdateCheck.Online=false;
            Expect(UpdateNotice.OwnerKnown&&!UpdateNotice.CanPublish,"可识别离线作者，禁用发送");
            UpdateNotice.Confirm("1.0.1");
            Expect(FakePool.Jobs.Count==0,"离线确认无请求");
            UpdateCheck.Online=true;
            Expect(UpdateNotice.OwnerKnown&&UpdateNotice.CanPublish,"在线作者");
            Expect(UpdateNotice.TargetVersion=="1.0.1","本机候选");
            UpdateCheck.PublishedVersion="1.0.0";
            Expect(UpdateNotice.TargetVersion=="1.0.1","旧工坊版本不覆盖本机");
            UpdateCheck.PublishedVersion="1.0.2";
            Expect(UpdateNotice.TargetVersion=="1.0.2","更新的工坊版本");
            UpdateNotice.Confirm("1.0.1"); UpdateNotice.Confirm("01.0.2");
            Expect(FakePool.Jobs.Count==0,"版本变更要求重新确认");
            Steamworks.SteamUser.Current=333; UpdateNotice.Confirm("1.0.2");
            Expect(FakePool.Jobs.Count==0,"切账号后不能确认");
            Steamworks.SteamUser.Current=43434343;
            FakePool.Accept=false;UpdateNotice.Confirm("1.0.2");UpdateNotice.Tick();FakePool.Accept=true;
            Expect(!UpdateNotice.Publishing&&UpdateNotice.Sent==0,"排队失败释放锁");
            Http.Code=-1;UpdateNotice.Confirm("1.0.2");FakePool.Run();UpdateNotice.Tick();
            Expect(!UpdateNotice.Publishing&&UpdateNotice.Sent==0,"网络异常可重试");
            Http.Code=429;UpdateNotice.Confirm("1.0.2");UpdateNotice.Confirm("1.0.2");
            Expect(UpdateNotice.Publishing&&FakePool.Jobs.Count==1,"连续确认只发送一次");
            FakePool.Run();UpdateNotice.Tick();
            Expect(UpdateNotice.Sent==0&&!UpdateNotice.Publishing,"限流不记成功");
            Http.Code=202; UpdateNotice.Confirm("1.0.2");FakePool.Run();
            Expect(UpdateNotice.Publishing && UpdateNotice.Sent==0,"主线程确认前保持待定");
            UpdateNotice.Tick();
            Expect(!UpdateNotice.Publishing&&UpdateNotice.Sent==1,"通道接收");
            Expect(Http.Posts.Count==3&&Http.Posts.TrueForAll(m=>m.StartsWith("WCETIP|v1|1.0.2|")&&!m.Contains("43434343")&&m.Split('|').Length==5),"只发送提醒内容");
            Expect(File.ReadAllText("update-notice.txt").Trim()=="1.0.2","成功后持久化版本");
            Time.unscaledTime=100;UpdateNotice.Tick();
            Expect(FakePool.Jobs.Count==0,"关闭检查无轮询");
            Sw.UpdateCheck=true; UpdateCheck.Online=false;UpdateNotice.Tick();
            Expect(FakePool.Jobs.Count==0,"Steam 离线无轮询");
            UpdateCheck.Online=true; Steamworks.SteamUser.Current=333;
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Receive(string.Join("\n",new[]{"broken",Line("1.0.2",now),Line("1.0.1",now),Line("1.0.3",now-90001),Line("1.0.4",now+5200),Line("1.X.0",now)}));
            Expect(UpdateCheck.Checks==0&&UpdateNotice.Received==0,"已看、旧版本、过期、未来和损坏记录均忽略");
            Receive(Line("1.1.0",now)+"\n"+Line("500.1.2",now));
            Expect(UpdateCheck.Checks==1&&UpdateNotice.Received==0,"公共提醒只触发检查");
            UpdateCheck.State=UpdateCheck.Stage.Idle; UpdateCheck.PublishedVersion="1.0.9"; UpdateNotice.Tick();
            Expect(UpdateNotice.Received==0,"拒绝未核实版本");
            UpdateCheck.PublishedVersion="1.1.0";UpdateNotice.Tick();UpdateNotice.Tick();
            Expect(UpdateNotice.Received==1&&Toasts.Last.Contains("1.1.0")&&!Toasts.Last.Contains("untrusted"),"大版本不能遮挡已核实版本，不显示公共文字");
            Receive(Line("1.1.0",now));
            Expect(UpdateNotice.Received==1&&UpdateCheck.Checks==1,"重复轮询不再打扰");
            Expect(Http.Reads==3&&Http.Posts.Count==3,"查询不自动上报");
            Console.WriteLine("author and notices PASS "+n+" assertions");
        }
    }
}
