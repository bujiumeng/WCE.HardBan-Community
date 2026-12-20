using System;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.0.19：把「这一局规则下的合法速度基准」打进日志，方便核对阈值。
    ///
    /// 日志只报告房规与配置基准，不再输出已经废弃的“基础 ×1.5”阈值。
    /// 当前判罚阈值由 AnchorGuard 计算：固定米/秒与每名玩家的合法候选速度取较大者；
    /// 普通/角色奔跑、教师冲刺、跑道三个候选取最大值并加 1 米/秒，不在日志里伪造另一套公式。
    /// </summary>
    internal static class SpeedReport
    {
        static bool _done;
        static float _next;

        internal static void Tick()
        {
            try
            {
                if (!NetworkServer.active) return;
                var cm = MonoSingletonT<ClassroomManager>.Instance;
                if (cm == null || cm.curState != EClassroomState.Classing) { _done = false; return; }
                float now = Time.unscaledTime;
                if (_next > now) return;
                _next = now + 5f;
                if (_done) return;

                float student = Rule(ERoomRuleId.StudentSpeed);
                float teacher = Rule(ERoomRuleId.TeacherSpeed);
                float crawl = Rule(ERoomRuleId.StudentPFSD);
                float run = 1f, sRunway = 1f, tRunway = 1f;
                try
                {
                    run = ConfigManager.MovementSetting.runningFactor;
                    sRunway = ConfigManager.MovementSetting.studentRunwayFactor;
                    tRunway = ConfigManager.MovementSetting.teacherRunwayFactor;
                }
                catch { }

                if (student <= 0.01f && teacher <= 0.01f) return;   // 规则还没就绪，下个 5 秒再试
                _done = true;

                Debug.Log("[HardBan] 速度基准：学生 " + F(student) + " 米/秒 · 教师 " + F(teacher)
                    + " · 匍匐 x" + F(crawl) + " · 奔跑 x" + F(run)
                    + " · 跑道 学生x" + F(sRunway) + " 教师x" + F(tRunway));
                Debug.Log("[HardBan] 当前固定移速=" + F(Sw.SpeedLimit)
                    + " 米/秒；实际阈值=max（固定值，各玩家最大合法候选速度+1米/秒）。"
                    + "候选参考：学生普通/角色奔跑 " + F(student * Mathf.Max(1f, run))
                    + "，学生跑道候选 " + F(student * Mathf.Max(1f, run) * Mathf.Max(1f, sRunway))
                    + "；教师普通/角色奔跑 " + F(teacher * Mathf.Max(1f, run))
                    + "，教师跑道候选 " + F(teacher * Mathf.Max(1f, run) * Mathf.Max(1f, tRunway))
                    + "；教师个人冲刺另由原生 LevelBalanceConfig / TbLevelBalance 读取。");
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 速度基准输出异常：" + e.Message); }
        }

        static float Rule(ERoomRuleId id)
        {
            try
            {
                var m = SingletonT<RoomRuleDataManager>.Instance;
                if (m != null) return m.GetCurrentFloatValue(id);
            }
            catch { }
            return 0f;
        }

        static string F(float v) { return v.ToString("F2"); }
    }
}

