from harness import *
# 仅替换游戏入口注册方式。投影、出生、回退、连接和姿态均直接编译发布源码。
def hooks(s,a,b,init):
    s=s.replace(portion(s,a,b),init)
    return re.sub(r'^[ \t]*\[Harmony(?:Patch|Priority).*$', '', s,flags=re.M)
ai=hooks(load('AiDecoy'), 'internal static void Install()', 'static bool ClassOpen()', '''
internal static void Install(){
    _creating=typeof(StudentNPCManager).GetField("isCreating");
    _entries=typeof(StudentNPCManager).GetField("npcEntries");
    _lastJoin=typeof(Room).GetField("join");
    _installed=true;
}
''')
for s in ('static void Prefix(', 'static void Postfix(', 'static Exception Finalizer('):
    ai=ai.replace(s,'internal '+s)
capture=hooks(load('AiCaptureGuard'),'internal static void Install()', 'static bool BeforeCatch(','''
internal static void Install(){Ready = true;}
''').replace('static bool BeforeCatch(', 'internal static bool BeforeCatch(').replace('static void BeforePublish(', 'internal static void BeforePublish(')
net=hooks(load('NetCull'),'internal static void Install()', 'static bool BeforePlayerPose(','''
internal static void Install(){Ready = true;}
''').replace('static bool BeforeTransform(', 'internal static bool BeforeTransform(')
run('decoys',{'AiDecoy':ai,'AiCaptureGuard':capture,'NetCull':net,'ProjectionView':load('ProjectionView'),'Cases':load('DecoyCases',TEST)})
