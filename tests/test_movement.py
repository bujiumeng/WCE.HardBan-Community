from harness import *
a=load("AnchorGuard")
i=load("ItemScaleGuard")
s=load('Sw')
code='''using System;
using System.Collections.Generic;
using UnityEngine;
using System.Globalization;
namespace WceHardBan {
static partial class AnchorGuard {
''' +portion(a,'internal static int SpeedHits;', 'static readonly MethodInfo SprintMi')+portion(a,'static readonly Dictionary<string, int> SkipStats', 'static MethodInfo FindSprintMethod')+block(a,'static void Skip(')+portion(a,'internal static float NormalizeSpeedLimitInput(', 'static float TeacherSprint(')+'''
}
static partial class ItemScaleGuard {
''' + portion(i,'const float RepairRatio', 'static readonly Dictionary<ulong, Track>')+block(i,'static bool Repeated(')+block(i,'static float ScaleBack(')+'''
}
static partial class Sw {
''' +portion(s,'const float ForceHold','internal static void Boot(')+block(s,'internal static void TickHotkey(')+'''
}}'''
run('movement',{'Anchor':code,'Tests':load('MovementCases',TEST),**{n:load(n) for n in ['JoinSpeedGuard','SpeedBuffGuard']}})
