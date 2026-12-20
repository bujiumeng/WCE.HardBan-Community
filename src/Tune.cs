using System;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 按房主在「房间规则」里设的数值自动放宽判定。
    /// 规则读的是 RoomRuleDataManager 里当前生效值与默认值的比值，房主改一次，这边最多 5 秒内跟上。
    /// 读不到规则时按 1.4 倍宽容兜底，并把来源写进状态行，避免悄悄按默认值判人。
    /// </summary>
    internal static class Tune
    {
        /// <summary>事件类频率阈值的放大系数。</summary>
        internal static float ActionScale = 1.4f;

        /// <summary>移动相关阈值（位置跳变）的放大系数。</summary>
        internal static float MoveBoost = 1.4f;

        internal static string Source = "未读取";

        static float _next;

        internal static void Tick()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 5f;
            Recalc();
        }

        internal static void Recalc()
        {
            _next = Time.unscaledTime + 5f;
            if (!Sw.RuleAdapt)
            {
                ActionScale = 1f;
                MoveBoost = 1f;
                Source = "自适应已关闭（按原阈值）";
                return;
            }

            try
            {
                var m = SingletonT<RoomRuleDataManager>.Instance;
                if (m == null)
                {
                    ActionScale = 1.4f;
                    MoveBoost = 1.4f;
                    Source = "规则管理器未就绪，按 1.4 倍宽容";
                    return;
                }

                float student = Ratio(m, ERoomRuleId.StudentSpeed);
                float teacher = Ratio(m, ERoomRuleId.TeacherSpeed);
                float eat = Ratio(m, ERoomRuleId.StudentCSWSD);      // 进食耗时倍率：越小越快
                float sprint = Ratio(m, ERoomRuleId.TeacherSprintSpeedMultiplier);
                float crawl = Ratio(m, ERoomRuleId.StudentPFSD);

                float eatSpeed = eat > 0.01f ? 1f / eat : 1f;
                float a = Mathf.Max(1f, Mathf.Max(student, Mathf.Max(teacher, Mathf.Max(eatSpeed, sprint))));
                float b = Mathf.Max(1f, Mathf.Max(student, Mathf.Max(teacher, Mathf.Max(sprint, crawl))));

                ActionScale = Mathf.Clamp(a, 1f, 4f);
                MoveBoost = Mathf.Clamp(b, 1f, 4f);
                Source = "学生速度 x" + student.ToString("F2")
                    + " · 教师速度 x" + teacher.ToString("F2")
                    + " · 进食 x" + eatSpeed.ToString("F2")
                    + " · 奔跑 x" + sprint.ToString("F2");
            }
            catch (Exception e)
            {
                ActionScale = 1.4f;
                MoveBoost = 1.4f;
                Source = "读规则失败，按 1.4 倍宽容：" + e.Message;
            }
        }

        static float Ratio(RoomRuleDataManager m, ERoomRuleId id)
        {
            RoomRuleData d;
            if (!m.TryGetRuleData(id, out d) || d == null) return 1f;
            float cur = m.GetCurrentFloatValue(id);
            float def = d.DefaultValue;
            if (float.IsNaN(def) || float.IsNaN(cur) || float.IsInfinity(def) || float.IsInfinity(cur)
                || def <= 0.0001f || cur <= 0.0001f) return 1f;
            return cur / def;
        }

        /// <summary>频率阈值：先按规则放大，再给 2 次固定余量吸收网络抖动。</summary>
        internal static int Limit(int baseLimit)
        {
            return Mathf.CeilToInt(baseLimit * ActionScale) + 2;
        }

        /// <summary>位置跳变阈值：一次轮询（0.5 秒）内允许的位移。</summary>
        internal static float JumpThreshold
        {
            get { return 8f * Mathf.Clamp(MoveBoost, 1f, 4f); }
        }
    }
}
