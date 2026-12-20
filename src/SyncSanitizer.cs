using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 只修复已脱离的残余椅子挂点。入座、离座与解救是不同事件。
    /// 姿态同步停止不能证明有人被抓，不据此构造或广播松绑消息。
    /// </summary>
    internal static class SyncSanitizer
    {
        static float _next;
        static readonly Dictionary<ulong, float> Since = new Dictionary<ulong, float>();
        internal static int Cleared { get; private set; }

        internal static void ResetSession() { Since.Clear(); _next = 0f; Cleared = 0; }
        internal static void Forget(ulong uid) { Since.Remove(uid); }

        internal static void Tick()
        {
            if (!NetworkServer.active || !Sw.Master || !HostGate.IsHost || Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.25f;
            var players = Core.RoomPlayerList();
            if (players == null) return;
            foreach (var u in players)
            {
                if (u == null || !u.isPlayer) continue;
                try
                {
                    if (!TryClear(u)) Since.Remove(u.UID);
                }
                catch { Since.Remove(u.UID); }
            }
        }

        static bool TryClear(Unit u)
        {
            if (u.isLocal || !u.isActived || u.IsDead || u.IsSitting || u.IsOnBed || Core.IsLocked(u.UID)
                || u.GetComponent<BeCatchedComponent>()?.catcher != null) return false;
            int state = u.CurState();
            if (state != 0 && state != 1) return false;
            var role = u.GetData<RoleData>();
            if (role == null) return false;
            var net = role.NetData;
            var mount = net.MountingPointNet;
            if (!mount.HaveValue || mount.MountingUID == 0) return false;
            var seat = Core.UnitOf(mount.MountingUID);
            var chair = seat?.GetComponent<ChairComponent>();
            if (chair == null || ReferenceEquals(chair.sitter, u)) return false;
            float now = Time.unscaledTime;
            if (!Since.TryGetValue(u.UID, out float start))
            {
                Since[u.UID] = now;
                return true;
            }
            if (now - start < .75f) return true;
            net.MountingPointNet = new MountingPointDataNet { HaveValue = true, isSync = true, resetLocalScale = true };
            role.NetData = net;
            if (u.transform != null && seat.transform != null && u.transform.IsChildOf(seat.transform))
                u.transform.SetParent(null, true);
            u.GetComponent<SyncTransformComponet>()?.SetStopSyncState(false, false);
            AnchorGuard.Forget(u.UID);
            Cleared++;
            return false;
        }
    }
}
