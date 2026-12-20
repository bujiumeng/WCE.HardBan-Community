using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
namespace WceHardBan {
static partial class TestRelease {
    static int n;
    static readonly string root=Environment.GetEnvironmentVariable("HB_ROOT");
    const string dll="WCE.HardBan.dll",json="mod.json";
    static string manifest=File.ReadAllText(Path.Combine(root,json));
    static string version=(string)JObject.Parse(manifest)["version"];
    static void Check(bool ok,string label){ if(!ok)throw new Exception(label); n++; }
    static void Fixture(string dir,string ver="1.4.51",bool complete=true){
        Directory.CreateDirectory(dir);
        var doc=JObject.Parse(manifest);
        doc["version"]=ver;
        File.WriteAllText(Path.Combine(dir,json),doc.ToString());
        if(complete)File.WriteAllText(Path.Combine(dir,dll),"original");
    }
    static bool Install(params string[] targets) {
        try{ReleaseFiles.Install("cache",version,targets);return true;}
        catch(IOException){return false;}
    }
    static void Main(){
        Fixture("cache",version);
        Check(ReleaseFiles.Ready("cache")==null,"截断缓存");
        File.Copy(Path.Combine(root,"build",dll),Path.Combine("cache",dll),true);
        Check(ReleaseFiles.Ready("cache")==version,"本次编译产物");
        Fixture("a");Fixture("b","1.4.51",false);
        var old=File.ReadAllBytes("a/mod.json");
        Check(!Install("a","b"),"第二个目录缺少文件");
        Check(File.ReadAllText("a/"+dll)=="original"&&old.SequenceEqual(File.ReadAllBytes("a/mod.json")),"已写入目录全部回滚");
        Check(Directory.GetDirectories("a").Length==0&&Directory.GetDirectories("b").Length==0,"无暂存残留");
        Fixture("b","2.0.0");
        Check(!Install("b")&&File.ReadAllText("b/"+dll)=="original","避免降级");
        Fixture("b");
        File.WriteAllText("cache/mod.json",manifest.Replace(version,"1.4.99"));
        Check(!Install("a")&&ReleaseFiles.Ready("cache")==null,"清单和程序集不符");
        File.WriteAllText("cache/mod.json",manifest.Replace("wce.hardban","wce.unknown"));
        Check(!Install("a"),"非本模组");
        File.WriteAllText("cache/mod.json",manifest);
        using(var locked=new FileStream("b/mod.json",FileMode.Open,FileAccess.Read,FileShare.None)){
            Check(!Install("a","b")&&File.ReadAllText("a/"+dll)=="original","目标被锁定");
        }
        Check(Install("a","b","a")&&ReleaseFiles.Ready("a")==version&&ReleaseFiles.Ready("b")==version,"同时升级多处");
        Check(Install("a","b"),"重复操作");
        Check(Install("cache"),"同路径不复写");
        foreach(string v in new[]{"v1.2.3","1.2","0.3.4.5","1.3.4-beta","80000.2.1","-1.2.3","1.2.3\n"})Check(!ReleaseFiles.VersionOk(v),"拒绝错误的版本号");
        string api="{\"response\":{\"publishedfiledetails\":[{\"result\":1,\"consumer_app_id\":5175310,\"creator\":\"test-author\",\"banned\":0,\"publishedfileid\":\"1234567\",\"description\":\"\\u7248\\u672c：1.4.52\\n说明\"}]}}";
        Check(ParseVersion(ParseDescription(api))=="1.4.52","正确解析转义文本");
        Check(ParseDescription(api.Replace("1234567","0000"))==null,"对象不符");
        Check(ParseDescription(api.Replace("test-author","unknown"))==null,"作者不符");
        Check(ParseDescription(api.Replace("5175310","456"))==null,"游戏不符");
        Check(ParseDescription(api.Replace("banned\":0","banned\":1"))==null,"工坊条目不可用");
        Check(IsSevere("【强制更新 v1.4.52】","1.4.52")&&!IsSevere("【强制更新 v1.4.51】","1.4.52"),"仅标记目标版本");
        Check(Compare("1.4.99","1.4.101")<0,"数值版本排序");
        Console.WriteLine("release PASS "+n+" assertions");
    }
}
}
