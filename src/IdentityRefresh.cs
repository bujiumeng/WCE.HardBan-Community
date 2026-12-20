using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 一键解控（1.1.38 重写）。
    ///
    /// 原生没有「清状态」接口，只能借 RoomMessageHandler.ChangePlayerIdentifyOnServer
    /// 重建单位来顺带刷掉眩晕 / 定身 / 被抓 / 挂载。1.1.16 的写法是「全房统一变学生，
    /// 2 秒后把老师换回来」，中途没有校验，换面失败也不会重试，实测就是点了没反应、
    /// 身份根本没动。
    ///
    /// 1.1.38 按用户口径重写，三阶段都有回读校验：
    ///   1) 翻面：老师→学生、学生→老师，各调一次原生接口重建单位；
    ///   2) 1 秒后换回：每个人回到自己原本的身份，已经是原身份的直接跳过；
    ///   3) 观察 5 秒：每 0.5 秒回读一次身份，谁没回到原样就再强制改一次，
    ///      5 秒结束时写一条最终核对日志（还剩几个人没归位）。
    /// 全程 Busy + TeacherGuard.Suspend，并开全量豁免，避免互换期间被反作弊误判。
    /// </summary>
    internal static class IdentityRefresh
    {
        internal static bool Busy;
        internal static int Done;

        const float FlipDelay = 1f;     // 翻面后等多久换回（用户口径：差不多一秒）
        const float WatchSpan = 5f;     // 换回后持续观察多久
        const float WatchStep = 0.5f;   // 观察期回读间隔

        sealed class Item
        {
            internal string Pid;        // PlayerID 跨重建不变，用来找回新单位
            internal string Name;
            internal bool WasTeacher;   // 原本身份
            internal Unit Actor;
            internal ulong Uid;
        }

        static readonly List<Item> _items = new List<Item>();
        static int _stage;               // 0 空闲 / 1 等换回 / 2 观察 / 3 收尾
        static float _at;
        static float _watchEnd;
        static float _startedAt;
        static int _fixes;
        static NetworkConnectionToClient _hostConnection;

        internal static void Start()
        {
            if (_stage != 0) return;
            try
            {
                if (!NetworkServer.active || !HostGate.CanToggleMaster || MapRefresh.IsRefreshing)
                {
                    Debug.LogWarning("[HardBan] 解控：只有房主端能执行");
                    return;
                }

                var pl = Core.PlayerList();
                if (pl == null || pl.Count == 0)
                {
                    Debug.LogWarning("[HardBan] 解控：拿不到玩家列表（不在房间里？）");
                    return;
                }
                // 1.1.39：必须先拍快照。ChangePlayerIdentifyOnServer 会新建单位并改写
                // UnitManager.playerList，直接 foreach 这张活表会抛
                // 「Collection was modified; enumeration operation may not execute」，
                // 整个 Start() 被 catch 掉、Reset() 清空，表现就是点了完全没反应。
                var snap = new List<Unit>(pl);

                _items.Clear();
                _fixes = 0;
                _hostConnection = NetworkServer.localConnection;
                Busy = true;
                _startedAt = Time.unscaledTime;
                TeacherGuard.Suspend = true;
                Core.BeginRoundGrace(FlipDelay + 1.5f, "一键解控：翻面");
                Core.BeginIdentityGrace(FlipDelay + WatchSpan + 1f);

                int ok = 0, fail = 0;
                foreach (var u in snap)
                {
                    if (u == null || !u.isPlayer || !u.isActived) continue;
                    try { if (u.IsDead) continue; } catch { }
                    if (Core.IsLocked(u.UID) || (Core.IsBanned(u) && !Whitelist.Is(u))) continue;   // 拉黑者不动

                    string pid = Core.PlayerIdOf(u);
                    bool wasTeacher;
                    try { wasTeacher = u.IsTeacher; } catch { continue; }

                    var it = new Item
                    {
                        Actor = u,
                        Pid = pid,
                        Name = Core.NameOf(u),
                        WasTeacher = wasTeacher,
                        Uid = u.UID
                    };
                    _items.Add(it);
                    if (Flip(it)) ok++; else fail++;
                }

                _stage = 1;
                _at = Time.unscaledTime + FlipDelay;
                Debug.Log("[HardBan] 解控：阶段一完成，翻面 " + ok + " 人（失败 " + fail + " 人），"
                    + FlipDelay.ToString("F1") + " 秒后换回原身份");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 解控启动失败：" + e.Message);
                Reset();
            }
        }

        /// <summary>把一个人翻到相反身份（老师↔学生），靠重建单位刷新状态。</summary>
        static bool Flip(Item it)
        {
            var u = Find(it);
            if (u == null)
            {
                Debug.LogWarning("[HardBan] 解控：翻面失败，找不到 " + it.Name + " 的单位");
                return false;
            }
            bool from = Role(u);
            var nu = Change(u, !from);
            if (nu == null)
            {
                Debug.LogWarning("[HardBan] 解控：翻面失败 " + it.Name + "（" + (from ? "老师→学生" : "学生→老师") + "）");
                return false;
            }
            // 1.1.39：回读确认真的换过去了。原生在「已经是该身份」时会把原单位原样返回，
            // 不重建就刷不掉状态，这里必须当成失败处理。
            if (Role(nu) == from)
            {
                Debug.LogWarning("[HardBan] 解控：翻面无变化 " + it.Name + "（原生返回原单位，身份未动）");
                return false;
            }
            it.Uid = nu.UID;
            it.Actor = nu;
            Core.BeginGrace(nu.UID, FlipDelay + 1f);
            return true;
        }

        internal static void Tick()
        {
            if (_stage == 0) return;
            if (!NetworkServer.active || !ReferenceEquals(_hostConnection, NetworkServer.localConnection))
            {
                Reset();
                return;
            }
            float now = Time.unscaledTime;

            // 1.1.83：任何阶段异常或外部等待卡住，都不能让 Busy 永久为 true；
            // 超时后强制复位，界面从“刷新中…”恢复，可再次点击。
            if (_startedAt > 0f && now - _startedAt > FlipDelay + WatchSpan + 3f)
            {
                Debug.LogWarning("[HardBan] 解控：等待超时，自动复位（阶段 " + _stage + "）");
                Reset();
                return;
            }

            if (now < _at) return;

            if (_stage == 1) { RestoreAll(now); return; }
            if (_stage == 2) { WatchAll(now); }
        }

        /// <summary>阶段二：换回原本身份（已经是原身份的直接跳过，不再多重建一次）。</summary>
        static void RestoreAll(float now)
        {
            int ok = 0, lost = 0;
            foreach (var it in _items)
            {
                var u = Find(it);
                if (u == null) { lost++; continue; }
                if (Role(u) == it.WasTeacher) { ok++; continue; }   // 已经是原身份

                var nu = Change(u, it.WasTeacher);
                if (nu == null)
                {
                    lost++;
                    Debug.LogWarning("[HardBan] 解控：换回失败 " + it.Name
                        + "（目标 " + (it.WasTeacher ? "老师" : "学生") + "）");
                    continue;
                }
                it.Uid = nu.UID;
                it.Actor = nu;
                Core.BeginGrace(nu.UID, 1f);
                ok++;
            }

            _stage = 2;
            _watchEnd = now + WatchSpan;
            _at = now + WatchStep;
            Debug.Log("[HardBan] 解控：阶段二完成，换回 " + ok + " 人（未找回 " + lost + " 人），开始 "
                + WatchSpan.ToString("F0") + " 秒身份核对");
        }

        /// <summary>阶段三：持续 5 秒回读，身份不对就再强制改一次。</summary>
        static void WatchAll(float now)
        {
            int bad = 0, fixedNow = 0;
            foreach (var it in _items)
            {
                var u = Find(it);
                if (u == null) continue;
                if (Role(u) == it.WasTeacher) continue;
                bad++;
                var nu = Change(u, it.WasTeacher);
                if (nu != null)
                {
                    it.Uid = nu.UID;
                    it.Actor = nu;
                    Core.BeginGrace(nu.UID, 1f);
                    fixedNow++;
                    _fixes++;
                }
            }
            if (fixedNow > 0)
                Debug.Log("[HardBan] 解控：观察期纠正 " + fixedNow + " 人身份（累计 " + _fixes + " 次）");

            if (now >= _watchEnd)
            {
                int still = 0;
                foreach (var it in _items)
                {
                    var u = Find(it);
                    if (u == null) continue;
                    if (Role(u) != it.WasTeacher) still++;
                }
                Debug.Log("[HardBan] 解控完成：核对 " + _items.Count + " 人，纠正 " + _fixes
                    + " 次，最终未归位 " + still + " 人");
                Done++;
                Reset();
                return;
            }
            _at = now + WatchStep;
        }

        static Unit Find(Item it)
        {
            var u = it.Uid != 0 ? Core.UnitOf(it.Uid) : null;
            // 重建时旧 UID 可能已分给另一名玩家。原身份不匹配时只按 PlayerID 查找。
            if (u != null && u.isPlayer && u.isActived
                && !Core.IsLocked(u.UID) && (string.IsNullOrEmpty(it.Pid)
                    ? ReferenceEquals(u, it.Actor)
                    : string.Equals(Core.PlayerIdOf(u), it.Pid, StringComparison.OrdinalIgnoreCase))) return u;
            if (string.IsNullOrEmpty(it.Pid)) return null;

            var pl = Core.PlayerList();
            if (pl == null) return null;
            List<Unit> snap;
            try { snap = new List<Unit>(pl); } catch { return null; }   // 1.1.39：活表快照，避免切换期间被改写
            foreach (var p in snap)
            {
                if (p == null || !p.isPlayer || !p.isActived || Core.IsLocked(p.UID)) continue;
                if (string.Equals(Core.PlayerIdOf(p), it.Pid, StringComparison.OrdinalIgnoreCase)) return p;
            }
            return null;
        }

        static bool Role(Unit u)
        {
            try { return u.IsTeacher; } catch { return false; }
        }

        static Unit Change(Unit u, bool teacher)
        {
            try
            {
                var rm = MonoSingletonT<RoomManager>.Instance;
                var handler = rm != null ? rm.GetRoomMessageHandler() : null;
                if (handler == null) return null;
                return handler.ChangePlayerIdentifyOnServer(u, teacher, default(Vector3), 1001, false);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 解控：切换身份异常：" + e.Message);
                return null;
            }
        }

        internal static void Reset()
        {
            _items.Clear();
            _hostConnection = null;
            _stage = 0;
            Busy = false;
            TeacherGuard.Suspend = false;
            _at = 0f;
            _watchEnd = 0f;
            _startedAt = 0f;
        }
    }
}
