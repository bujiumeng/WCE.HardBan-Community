"""Exercise unconfigured services and a fake deployment without making network calls."""
from harness import *

source = load('CommunityServices')
test = load('CommunityCases', TEST)
run('defaults', {'CommunityServices':source,'Cases':test})
run('configured', {'CommunityServices':source,'TestServices':load('TestServices',TEST),
                   'Cases':'#define CONFIGURED\n'+test})
# Simulate a broken local configuration. The notification channel alone must not enable updates.
bad = load('TestServices',TEST).replace('https://board.', 'http://board.').replace('1234567UL','0UL')
bad = bad.replace('https://report.example.invalid/submit', 'https://report.example.invalid/submit?login=1')
run('incomplete', {'CommunityServices':source,'TestServices':bad,'Cases':'#define INCOMPLETE\n'+test})

# Use the real queue and switches, blocking the transport at its boundary.
shared=load('Shared').replace('internal static class Shared','internal static partial class Shared')
shared=shared.replace(block(shared,'static IEnumerator Call('),'''static IEnumerator Call(string method, string url, string accept, string body, int timeout, Action<HttpResult> done)
{
    throw new InvalidOperationException("network attempted in a local build");
}''')
assert 'Http.Send(' not in shared
core=load('Core')
logic=portion(core,'static void Load()', 'internal static string PlayerIdOf(')+portion(core,'internal static bool UnderReview(', 'internal static bool IsBannedUid(')
cases=load('SharingCases',TEST).replace('/* CORE */',logic)
cases=cases.replace(block(cases,'static void Main()'),'''static void Main(){
    Directory.CreateDirectory("data");
    File.WriteAllText("data/share-queue.txt","unmodified");
    Boot("data");
    ReadOn=true; // Simulate a previous version's saved preference.
    Check(!ReadOn && !ReportOn && !NeedsRoute,"saved switches cannot enable unavailable services");
    ForcePull(); Tick();
    Check(!Pulling && !NeedsRoute,"no manual download");
    Report(Pid(1),Sid(1),"mock","test");
    Check(PendingCount==0 && PendingTotal==0,"no pending reports");
    var p=Preview();
    Check(p.Labels.Count==0 && !p.Valid(),"no upload preview");
    FlushPending(); FlushPending(p);
    Check(!Flushing && !NeedsRoute && Posted.Count==0 && Gets==0,"no requests");
    Check(File.ReadAllText("data/share-queue.txt")=="unmodified","existing queue preserved");
    Check(!OwnerLoggedIn(),"controller unavailable");
    Console.WriteLine("local sharing PASS "+n+" assertions");
}''')
run('localsharing',{'Shared':shared,'CommunityServices':source,'Simulation':cases,
                    **{n:load(n) for n in ['LocalFile','ViolationBook','Whitelist']}})
