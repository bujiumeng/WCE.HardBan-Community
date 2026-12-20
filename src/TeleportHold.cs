using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 传送锁位：房主端 PushTeleport 之后，目标单位自己的客户端会在随后一帧把
    /// 旧坐标 / 旧姿势再发上来（SyncTransform、SyncPlayerPose、SyncHeadTransform），
    /// 服务端照单全收就等于把传送撤消了，所以真人老师怎么都送不进点。
    ///
    /// 处理：传送后 1 秒窗口内丢弃该单位的这三类同步包，并在窗口内按 0.25 秒循环
    /// 补发权威位置；NPC 没有客户端、不会发同步包，压位一次即生效。
    /// </summary>
    internal static class TeleportHold
    {
        internal static int Holds;
        internal static int Dropped;
        internal static int Repushed;

        const float Window = 1f;
        const float RepushGap = 0.25f;
        const float Tolerance = 0.6f;

        sealed class Hold
        {
            internal Unit Actor;
            internal float Until;
            internal Vector3 Pos;
            internal float Yaw;
            internal int Floor;
            internal float NextPush;
        }

        static readonly Dictionary<ulong, Hold> Map = new Dictionary<ulong, Hold>();

        /// <summary>补位重发自己发起的传送不再续期，否则窗口永远关不掉。</summary>
        internal static bool Suppress;

        internal static void Arm(ulong uid, Vector3 pos, float yaw, int floor)
        {
            if (uid == 0) return;
            Unit actor = Core.UnitOf(uid);
            if (actor == null || !actor.isPlayer) { Map.Remove(uid); return; }
            Hold h;
            if (!Map.TryGetValue(uid, out h)) { h = new Hold(); Map[uid] = h; }
            h.Actor = actor;
            h.Pos = pos;
            h.Yaw = yaw;
            h.Floor = floor > 0 ? floor : 1;
            h.Until = Time.unscaledTime + Window;
            h.NextPush = Time.unscaledTime + RepushGap;
            Holds++;
        }

        /// <summary>该单位的同步包是否落在锁位窗口内（是则丢弃）。</summary>
        internal static bool Held(ulong uid)
        {
            if (uid == 0) return false;
            Hold h;
            if (!Map.TryGetValue(uid, out h)) return false;
            if (Time.unscaledTime > h.Until || h.Actor == null || !ReferenceEquals(h.Actor, Core.UnitOf(uid))) { Map.Remove(uid); return false; }
            Dropped++;
            return true;
        }

        internal static void Tick()
        {
            if (!NetworkServer.active || Map.Count == 0) return;
            float now = Time.unscaledTime;
            List<ulong> done = null;

            foreach (var kv in Map)
            {
                var h = kv.Value;
                if (now <= h.Until)
                {
                    if (now < h.NextPush) continue;
                    h.NextPush = now + RepushGap;
                    Unit u = Core.UnitOf(kv.Key);
                    if (u == null || !ReferenceEquals(u, h.Actor)) { if (done == null) done = new List<ulong>(); done.Add(kv.Key); continue; }
                    if (Vector3.Distance(u.Position, h.Pos) <= Tolerance) continue;

                    // 循环补位：窗口内偏了就再压一次，不让客户端把位置带回去
                    Repush(u, h);
                    Repushed++;
                    continue;
                }

                // 窗口结束：最后确认一次，然后释放
                Unit last2 = Core.UnitOf(kv.Key);
                if (now <= h.Until + RepushGap && last2 != null && ReferenceEquals(last2, h.Actor)
                    && Vector3.Distance(last2.Position, h.Pos) > Tolerance)
                {
                    Repush(last2, h);
                    Repushed++;
                }
                if (done == null) done = new List<ulong>();
                done.Add(kv.Key);
            }

            if (done != null) foreach (var id in done) Map.Remove(id);
        }

        /// <summary>锁位期间的权威重发：自己发起，不触发续期。</summary>
        static void Repush(Unit u, Hold h)
        {
            bool old = Suppress;
            Suppress = true;
            try { Core.PushTeleport(u, h.Pos, h.Yaw, h.Floor); }
            finally { Suppress = old; }
        }

        internal static void Clear() { Map.Clear(); }

        /// <summary>1.0.11：解除拉黑时撤掉这个人的锁位窗口，别让他刚被放出来就继续被压位/丢包。</summary>
        internal static void ClearFor(ulong uid)
        {
            if (uid != 0) Map.Remove(uid);
        }
    }
}
