using System;
using System.Reflection;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.1.0：房主强制结束本局。
    ///
    /// 原生 ClassEnd(bool) 只在 Classing 阶段生效，夹在开局准备阶段就点不动。
    /// 这里先走公开的 ClassEnd；准备阶段改用私有的 FinishClass(teacherWin, outcome, allowDuringPrepare: true)，
    /// 两边都走原生的结算链路（成就、礼物、遥测、广播一样不少）。
    /// </summary>
    internal static class ForceEnd
    {
        internal static int Count;

        internal static bool Run(bool teacherWin)
        {
            try
            {
                if (!NetworkServer.active || !HostGate.CanToggleMaster || IdentityRefresh.Busy || MapRefresh.IsRefreshing)
                {
                    Debug.LogWarning("[HardBan] 强制结束：需要房主验证通过并完成地图或身份刷新");
                    return false;
                }
                var cm = MonoSingletonT<ClassroomManager>.Instance;
                if (cm == null || (cm.curState != EClassroomState.Classing && cm.curState != EClassroomState.Prepare))
                    return false;

                if (cm.curState == EClassroomState.Classing)
                {
                    cm.ClassEnd(teacherWin);
                }
                else
                {
                    MethodInfo m = typeof(ClassroomManager).GetMethod("FinishClass",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                    if (m == null) { Debug.LogWarning("[HardBan] 强制结束：找不到 FinishClass"); return false; }
                    m.Invoke(cm, new object[] { teacherWin, null, true });
                }

                if (cm.curState != EClassroomState.ClassFinish) return false;
                Count++;
                // 结算会把全房传回大厅/结算台，这段位移全是原生行为
                Core.BeginRoundGrace(2f, "房主强制结束本局");
                Core.BeginIdentityGrace(1.5f);
                Debug.Log("[HardBan] 已强制结束本局（" + (teacherWin ? "判老师胜" : "判学生胜") + "）");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 强制结束失败：" + e.Message);
                return false;
            }
        }
    }
}