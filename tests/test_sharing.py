from harness import *
s=load('Shared').replace('internal static class Shared','internal static partial class Shared')
# 测试不引用网络库，替代实际请求边界并保留协程的挂起点。
s=s.replace(block(s,'static IEnumerator Call('),'''static IEnumerator Call(string method, string url, string accept, string body, int timeout, Action<HttpResult> done)
{
    if(method=="POST") Posted.Add(body);
    else Gets++;
    yield return null;
    done(Responses.Dequeue());
}''')
assert 'Http.Send(' not in s
c=load('Core')
logic=portion(c,'static void Load()', 'internal static string PlayerIdOf(')+portion(c,'internal static bool UnderReview(', 'internal static bool IsBannedUid(')
cases=load('SharingCases',TEST).replace('/* CORE */',logic)
run('sharing',{'Shared':s,'CommunityServices':load('CommunityServices'),'TestServices':load('TestServices',TEST),'Simulation':cases,**{n:load(n) for n in ['LocalFile','ViolationBook','Whitelist']}})
