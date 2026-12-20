from harness import *
d=load('Detect')
c=load('Core')
body='''using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;
namespace WceHardBan {
static partial class Core {
'''+'\n'.join([portion(c,'sealed class PendingBan','/// <summary>1.0.25'),
  portion(c,'internal static void RecordPreJoin','/// <summary>检测命中'),
  block(c,'static void KickTracked('),block(c,'internal static string PlayerIdOf(')])+'''
}
static class Detect {
static bool ServerOnly() => NetworkServer.active;
static Dictionary<int,int> _soundUnknown = new();
static Dictionary<ulong,int> _destroyWin = new();
'''+block(d,'static ulong DestroyKey(')+block(d,'internal static void ForgetConnection(')+portion(d,'static readonly Dictionary<ulong, float> _muteSaid','static readonly Dictionary<string, Win> _soundName')+re.search(r'const float MuteSec = .*?;',d).group()+portion(d,'static string MuteName','static void BeforeHotPot')+'''
}}'''
run('session',{'Extract':body,'Simulation':load('SessionCases',TEST),**{n:load(n) for n in ['AntiBomb','SteamId','JoinGuard','HostGate']}})
