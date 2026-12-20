using System.Collections.Generic;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    // 姿态序列归角色的实际控制端所有。房主不能替远端玩家创建更新的序列。
    internal static class SyncAnchorRepair
    {
        static readonly Dictionary<ulong, float> _lastAt = new Dictionary<ulong, float>();
        internal static void ResetSession() { _lastAt.Clear(); }

        internal static void SendFor(Unit u, string why, bool force = false)
        {
            if (!Sw.Master || !HostGate.IsHost || !NetworkServer.active || !NetRuntime.IsConnected) return;
            if (u == null || !u.isLocal || !u.isPlayer || !u.isActived || u.IsDead || u.IsSitting
                || u.IsOnBed || u.UID != Core.SelfUid() || Core.IsLocked(u.UID)) return;
            float now = Time.unscaledTime;
            if (!force && _lastAt.TryGetValue(u.UID, out float last) && now - last < .5f) return;
            _lastAt[u.UID] = now;
            u.GetComponent<SyncTransformComponet>()?.ForceSendTransformSync();
        }
    }
}
