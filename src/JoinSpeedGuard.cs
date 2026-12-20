using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.4.51：真人入房后的移速同步容错。
    /// 每个 UID 首次出现可活动的真人单位时开启 20 秒窗口，总共只豁免前两次超速；
    /// 第三次不豁免，交回 AnchorGuard 的正常拉黑链。这里绝不处理飞行或其他违规。
    /// 场景/地图刷新不会重置次数；房间名册确认玩家离开后才删除，重新进房才获得新窗口。
    /// </summary>
    internal static class JoinSpeedGuard
    {
        internal const float WindowSeconds = 20f;
        internal const int MaxForgives = 2;

        sealed class Window
        {
            internal float Until;
            internal string Pid;
            internal float MissingAt = -1f;
            internal int Used;
        }

        static readonly Dictionary<ulong, Window> Map = new Dictionary<ulong, Window>();
        internal static int Forgiven;
        internal static int ExhaustedHits;
        static float _nextTick;
        static bool _wasServer;

        /// <summary>独立登记入房时间，不受 RoundGrace 和 SpeedBan 开关影响；每 0.25 秒最多查一次真人列表。</summary>
        internal static void Tick()
        {
            bool server = NetworkServer.active;
            if (!server)
            {
                if (Map.Count > 0) Map.Clear();
                _wasServer = false;
                return;
            }
            if (!_wasServer)
            {
                Map.Clear();
                _wasServer = true;
            }
            float now = Time.unscaledTime;
            if (now < _nextTick) return;
            _nextTick = now + 0.25f;
            if (!HostGate.IsHost) return;
            try
            {
                var players = Core.PlayerList();
                if (players != null)
                {
                    ulong self = Core.SelfUid();
                    foreach (var u in players)
                        if (u != null && u.UID != self) Track(u, now);
                }
                Prune();
            }
            catch (Exception e)
            {
                if (now >= _nextPruneWarning)
                {
                    _nextPruneWarning = now + 15f;
                    Debug.LogWarning("[HardBan] 入房移速窗口登记失败（保留原计数）：" + e.Message);
                }
            }
        }

        internal static void Track(Unit u, float now)
        {
            if (u == null || !u.isPlayer || !u.isActived || AiDecoy.IsDecoy(u.UID)) return;
            string pid = Core.PlayerIdOf(u);
            if (Map.TryGetValue(u.UID, out var existing))
            {
                if (string.IsNullOrEmpty(existing.Pid) || string.IsNullOrEmpty(pid)
                    || string.Equals(existing.Pid, pid, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrEmpty(existing.Pid)) existing.Pid = pid;
                    existing.MissingAt = -1f;
                    return;
                }
            }
            Map[u.UID] = new Window { Pid = pid, Until = now + WindowSeconds, Used = 0 };
            Debug.Log("[HardBan] 入房移速保护：" + Core.NameOf(u) + "（UID=" + u.UID
                + "）20 秒内前两次超速仅重新取样，第三次直接拉黑；飞行等规则不豁免");
        }

        /// <summary>只有真正进入处罚阶段且非灰度的纯/组合移速命中才调用。</summary>
        internal static bool TryForgive(Unit u, float now, out int used)
        {
            used = 0;
            if (u == null) return false;
            Window w;
            if (!Map.TryGetValue(u.UID, out w) || now >= w.Until) return false;
            if (w.Used >= MaxForgives)
            {
                ExhaustedHits++;
                Debug.LogWarning("[HardBan] 入房移速豁免已用完：" + Core.NameOf(u) + "（UID=" + u.UID
                    + "）20 秒内第 " + (w.Used + 1) + " 次超速，超过两次豁免，直接交给拉黑链");
                return false;
            }

            w.Used++;
            used = w.Used;
            Forgiven++;
            return true;
        }

        /// <summary>按房间名册而不是瞬时 playerList 清理，避免单位尚未加载时误删并重送窗口。</summary>
        internal static void Prune()
        {
            if (Map.Count == 0) return;
            try
            {
                var roster = Core.RoomPlayerList();
                if (roster == null) return;
                if (roster.Count == 0) return;
                var live = new HashSet<ulong>();
                foreach (var u in roster)
                    if (u != null && u.isPlayer && !AiDecoy.IsDecoy(u.UID)) live.Add(u.UID);
                List<ulong> dead = null;
                foreach (var uid in Map.Keys)
                {
                    var window = Map[uid];
                    if (live.Contains(uid)) { window.MissingAt = -1f; continue; }
                    if (window.MissingAt < 0f) window.MissingAt = Time.unscaledTime;
                    if (Time.unscaledTime - window.MissingAt < 2f) continue;
                    if (dead == null) dead = new List<ulong>();
                    dead.Add(uid);
                }
                if (dead != null) foreach (var uid in dead) Map.Remove(uid);
            }
            catch (Exception e)
            {
                // 清理失败只保留原窗口，不会重置已用次数；限频日志避免刷屏。
                if (Time.unscaledTime >= _nextPruneWarning)
                {
                    _nextPruneWarning = Time.unscaledTime + 15f;
                    Debug.LogWarning("[HardBan] 入房移速窗口清理失败（保留原计数）：" + e.Message);
                }
            }
        }

        static float _nextPruneWarning;

        /// <summary>只在房间实例改变或关闭时调用，SceneGuard/MapRefresh 不得调用。</summary>
        internal static void ResetSession()
        {
            _nextTick = 0f;
            Map.Clear();
        }
    }
}
