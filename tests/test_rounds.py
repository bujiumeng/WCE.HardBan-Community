from harness import *
d=load('Detect')
flow=load('FlowGuard')
st=load('SpawnGuard')
def methods(t,names):
    return '\n'.join(block(t,'static '+name+'(') for name in names)
dmethods=methods(d,['bool BeforeStun','bool BeforeBanana','bool Rate','void RemoveSenderKeys'])
fmethods=methods(flow,['bool Excluded','bool AllNeutralized','bool Punished','void AfterTargetScore','void AfterAllPunished','int SafeState','bool SafeAct'])
spawn=st[st.index('static readonly Dictionary<ulong, float> Forged'):]
code='''using System;
using System.Collections.Generic;
using UnityEngine;
using Mirror;
namespace WceHardBan {
static partial class Rules {
'''+dmethods+'\n'+block(d,'sealed class Win ')+fmethods+block(load('ClassEndGuard'),'static void AfterFinish(')+'''
}
static class SpawnGuard {
'''+spawn
run('rounds',{'Cases':load('RoundCases',TEST),'Extract':code,'TeleportHold':load('TeleportHold'),'ForceEnd':load('ForceEnd')})
