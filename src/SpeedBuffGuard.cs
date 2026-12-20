using System.Collections.Generic;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 加速药水（可乐，TbItem 6013）状态处理（1.0.15）：
    /// ① 身上有加速状态时，AnchorGuard 直接豁免移速判定——玩家喝了可乐合法变快，不该被拉黑；
    /// ② 状态剩余时长超过「道具规则时长 + 3 秒」即判「无限/超长加速」：正常再喝一瓶只会把
    ///    EndsAt 刷成 now + 规则时长，不可能超出这个上限，只有改包或改状态才会超。
    /// 加成取 RoleData.NetData.SpeedPotion（服务端权威，与 GetCurrentMoveSpeed 里 ActiveBonus 同源）。
    /// </summary>
    internal static class SpeedBuffGuard
    {
        const int PotionId = 6013;      // SpeedPotionComponent.ItemID
        const float Slack = 3f;         // 放宽 3 秒（广播延迟 + 时钟差）

        internal static int OverHits;

        static float _next;
        static readonly Dictionary<ulong, float> Warned = new Dictionary<ulong, float>();

        /// <summary>当前加速加成（米/秒）；无状态或已过期返回 0。</summary>
        internal static float Bonus(Unit u)
        {
            double remain;
            return State(u, out remain);
        }

        internal static float State(Unit u, out double remain)
        {
            remain = 0.0;
            if (u == null || !u.isPlayer) return 0f;
            try
            {
                var rd = u.GetData<RoleData>();
                if (rd == null) return 0f;
                SpeedPotionState st = rd.NetData.SpeedPotion;
                if (float.IsNaN(st.SpeedIncrease) || float.IsInfinity(st.SpeedIncrease)
                    || double.IsNaN(st.EndsAt) || double.IsInfinity(st.EndsAt) || st.SpeedIncrease <= 0.01f) return 0f;
                remain = st.EndsAt - (NetRuntime.HasSession ? NetRuntime.SessionTime : Time.timeAsDouble);
                return remain > 0.0 ? st.SpeedIncrease : 0f;
            }
            catch { return 0f; }
        }

        /// <summary>合法上限 = 道具 BuffDuration + 3 秒。</summary>
        internal static float Limit()
        {
            try
            {
                var it = cfg.Tables.TbItem[PotionId];
                if (it != null && it.BuffDuration > 0.5f && !float.IsInfinity(it.BuffDuration))
                    return it.BuffDuration + Slack;
            }
            catch { }
            return 0f; // 缺配置时不使用猜测时长定责
        }

        internal static void Tick()
        {
            float now = Time.unscaledTime;
            if (now < _next) return;
            _next = now + 1f;
            if (Core.InRoundGrace()) return;

            var pl = Core.PlayerList();
            if (pl == null) return;
            float limit = Limit();
            if (limit <= 0f) return;
            ulong self = Core.SelfUid();

            foreach (var u in pl)
            {
                if (u == null || !u.isPlayer || !u.isActived) continue;
                ulong uid = u.UID;
                if (uid == 0 || uid == self) continue;
                if (Core.IsLocked(uid) || Core.InGrace(uid) || Whitelist.Is(u)) continue;

                double remain;
                float bonus = State(u, out remain);
                if (bonus <= 0.1f) continue;
                if (remain <= limit) continue;

                float last;
                if (Warned.TryGetValue(uid, out last) && now - last < 30f) continue;
                if (Warned.Count > 64) Warned.Clear();
                Warned[uid] = now;

                OverHits++;
                Core.BanUid(uid, "无限加速状态：剩余 " + remain.ToString("F1") + " 秒（上限 "
                    + limit.ToString("F1") + " 秒，加成 " + bonus.ToString("F1") + "）");
            }
        }

        internal static void Forget(ulong uid)
        {
            if (uid != 0) Warned.Remove(uid);
        }

        internal static void ResetSession()
        {
            Warned.Clear();
            _next = 0f;
        }
    }
}
