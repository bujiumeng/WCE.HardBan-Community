using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 未装模组的观察者离座时会重新等待位置起点。同一序列的起点如果先于离座事件送达，
    /// 后续普通位置都会被忽略。只暂存已经通过游戏校验的坐姿关键帧的身份与序号。
    /// 坐姿由椅子立即定位，房主本机始终实时处理移动。观察者在离座广播之后收到游戏原生补帧。
    /// </summary>
    internal static class SeatRelay
    {
        // 常规入座：短时间内等候同批状态消息。收到下一次定位，或已离开座位点时，
        // 多给弱网一些时间。离座后下一帧立刻补发，无需等待上限。
        const float MaxDelay = .55f;
        const float LeavingDelay = 3f;
        const float SeatTolerance = .15f;
        struct Pending
        {
            internal Room Room;
            internal Unit Actor;
            internal NetworkConnectionToClient Sender;
            internal SyncTransformComponet Sync;
            internal uint Epoch;
            internal float At;
            internal bool Leaving;
            internal Unit Chair;
        }

        static readonly Dictionary<ulong, Pending> Waiting = new Dictionary<ulong, Pending>();
        static readonly HashSet<ulong> Anchored = new HashSet<ulong>();
        static readonly List<ulong> Done = new List<ulong>();
        static readonly List<ulong> Ready = new List<ulong>();
        internal static int Reordered { get; private set; }
        internal static int Count => Waiting.Count;

        internal static bool SendNow(Room room, SyncTransform_S2C pose, NetworkConnectionToClient sender, int channel)
        {
            if (!pose.IsCritical || channel != Channels.Reliable || sender == null || room == null ||
                pose.PoseEpoch == 0 || !NetworkServer.active || sender == NetworkServer.localConnection) return true;
            try
            {
                ulong id = pose.UnitUID;
                // 新起点替代旧起点，不保留跨传送、跨角色的数据。
                bool superseded = Waiting.Remove(id);
                if (!Sw.Master || !SyncObserverGuard.SeatHookReady || AiDecoy.IsDecoy(id)) return true;
                Unit u = Core.UnitOf(id);
                if (u == null || u.isLocal || !u.isPlayer || !u.IsStudent || !u.isActived || u.IsDead ||
                    !u.IsSitting || u.CurState() != 100 || Core.IsLocked(id) || (uint)u.ID != pose.UnitID ||
                    !ReferenceEquals(room.GetConnectByPlayerUID(id),sender) || Core.UidOf(sender) != id) return true;
                var sync = u.GetComponent<SyncTransformComponet>();
                if (!SyncRecovery.HasBody(sync, u, pose.PoseEpoch, pose.Sequence)) return true;
                var seat = u.currentSitUnit;
                var point = seat?.GetComponent<ChairComponent>()?.sitPosTrans;
                bool leaving = superseded || Anchored.Contains(id) ||
                    (point != null && Vector3.Distance(point.position, pose.Position) > SeatTolerance);
                Waiting[id] = new Pending { Room=room, Actor=u, Sender=sender, Sync=sync, Chair=seat,
                    Epoch=pose.PoseEpoch, At=Time.unscaledTime, Leaving=leaving };
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[HardBan] 座位观察同步沿用原生广播 " + ex.GetType().Name);
                return true;
            }
        }

        // 中途加入的玩家也走原生补帧。若先收到同一序列的起点，离座后会拒收后续位移。
        // 只合并这一个暂存中的序列，其他单位、房间和新传送均立即沿用原版逻辑。
        internal static bool AllowCatchup(SyncTransformComponet __instance)
        {
            if (Waiting.Count == 0 || __instance == null || !NetworkServer.active || !Sw.Master) return true;
            try
            {
                Unit u = __instance.owner;
                if (u == null || !Waiting.TryGetValue(u.UID, out var p) || !ReferenceEquals(p.Actor,u)
                    || !ReferenceEquals(p.Sync,__instance)
                    || !ReferenceEquals(MonoSingletonT<RoomManager>.Instance?.CurrentRoom,p.Room)
                    || !ReferenceEquals(p.Room.GetConnectByPlayerUID(u.UID),p.Sender)) return true;
                return !SyncRecovery.HasBody(__instance,u,p.Epoch,null);
            }
            catch { return true; }
        }

        internal static void Tick()
        {
            if (Waiting.Count == 0) return;
            if (!NetworkServer.active) { ResetSession(); return; }
            float now = Time.unscaledTime;
            Done.Clear();
            Ready.Clear();
            foreach (var pair in Waiting)
            {
                ulong id = pair.Key;
                Pending pending = pair.Value;
                try
                {
                    Unit u = pending.Actor;
                    bool live = u != null && u.isPlayer && !u.isLocal && u.IsStudent && u.isActived &&
                        !u.IsDead && u.UID == id && ReferenceEquals(Core.UnitOf(id),u) && !Core.IsLocked(id) &&
                        ReferenceEquals(u.GetComponent<SyncTransformComponet>(),pending.Sync) &&
                        ReferenceEquals(MonoSingletonT<RoomManager>.Instance?.CurrentRoom,pending.Room) &&
                        ReferenceEquals(pending.Room.GetConnectByPlayerUID(id),pending.Sender);
                    if (live)
                    {
                        int state = u.CurState();
                        bool seated = state == 100 && u.IsSitting;
                        bool sameSeat = !seated || ReferenceEquals(u.currentSitUnit,pending.Chair);
                        float delay = pending.Leaving ? LeavingDelay : MaxDelay;
                        if (sameSeat && seated && Sw.Master && now >= pending.At && now - pending.At < delay)
                            continue;
                        // 同一帧内可能已经接上互动或趴下。抓捕、受罚、床位与新传送不重播旧位置。
                        if (sameSeat && (seated || state == 0 || state == 1 || state == 101 || state == 104)
                            && !u.IsOnBed && SyncRecovery.HasBody(pending.Sync, u, pending.Epoch, null))
                        {
                            Ready.Add(id);
                            continue;
                        }
                    }
                }
                catch (Exception ex) { Debug.LogWarning("[HardBan] 座位同步已取消 " + ex.GetType().Name); }
                Done.Add(id);
            }
            // 先从等待表中取出再调原生补帧，既不拦截自己的重播，也避免回调修改枚举器。
            foreach (ulong id in Ready)
            {
                if (!Waiting.TryGetValue(id, out var pending)) continue;
                Waiting.Remove(id);
                try
                {
                    bool seated = pending.Actor.IsSitting;
                    if (seated) Anchored.Add(id);
                    int sent = SyncRecovery.ReplayToObservers(pending.Actor, pending.Sync);
                    if (!seated && sent > 0) Reordered++;
                }
                catch (Exception ex) { Debug.LogWarning("[HardBan] 座位补帧已取消 " + ex.GetType().Name); }
            }
            foreach (ulong id in Done) Waiting.Remove(id);
            Done.Clear();
            Ready.Clear();
        }

        internal static void SeatTransition(ulong uid) { Anchored.Remove(uid); }
        internal static void Forget(ulong uid) { Waiting.Remove(uid); Anchored.Remove(uid); }
        internal static void ResetSession()
        {
            Waiting.Clear(); Anchored.Clear(); Done.Clear(); Ready.Clear(); Reordered=0;
        }
    }
}
