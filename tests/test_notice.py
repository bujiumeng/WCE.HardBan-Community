from harness import *
notice=load('UpdateNotice')
# 仅替换后台队列的调度器。Http、Steam、Unity 和界面全部为离线测试替身。
assert notice.count("ThreadPool.QueueUserWorkItem(")==2
notice=notice.replace("ThreadPool.QueueUserWorkItem(","FakePool.QueueUserWorkItem(")
update=load('UpdateCheck')
extract='''using System;
namespace WceHardBan {
static class Shared {
    internal const string OwnerSteamId="43434343";
'''+block(load('Shared'),'internal static bool OwnerLoggedIn(')+'''
}
static partial class UpdateCheck {
'''+block(update,'internal static int Compare(')+block(update,'static int[] Split(')+'''
}
static class ReleaseFiles {
'''+block(load('ReleaseFiles'),'internal static bool VersionOk(')+'''
}
}
'''
run('notices',{'UpdateNotice':notice,'CommunityServices':load('CommunityServices'),'TestServices':load('TestServices',TEST),'Rules':extract,'NoticeCases':load('NoticeCases',TEST)},json_ref=True)

# A missing deployment must also block the manual author path, even with Steam online.
off=load('NoticeCases',TEST)
off=off.replace(block(off,'static void Main()'),'''static void Main() {
            Steamworks.SteamUser.Current=43434343;
            UpdateCheck.Online=true;
            Sw.UpdateCheck=true;
            UpdateNotice.Boot(Directory.GetCurrentDirectory());
            Expect(!UpdateNotice.CanPublish && !UpdateNotice.OwnerKnown,"author requires a configured channel");
            UpdateNotice.Confirm("1.0.1");
            Expect(!UpdateNotice.Publishing && FakePool.Jobs.Count==0,"no manual work");
            Time.unscaledTime=1800;
            UpdateNotice.Tick();
            Expect(FakePool.Jobs.Count==0 && UpdateCheck.Checks==0,"no polling");
            Expect(Http.Posts.Count==0 && Http.Reads==0,"no outgoing notices");
            Console.WriteLine("local notices PASS "+n+" assertions");
        }''')
run('localnotices',{'UpdateNotice':notice,'CommunityServices':load('CommunityServices'),'Rules':extract,'NoticeCases':off},json_ref=True)
