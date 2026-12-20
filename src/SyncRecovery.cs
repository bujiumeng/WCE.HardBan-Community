using System;
using System.Collections.Generic;
using System.Reflection;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.4.47：网络波动后的短时姿态恢复。
    ///
    /// 原生释放/下椅子会让姿态流等待 anchor。可靠释放包若在波动中迟到，
    /// 某些观察端会一直拒绝后续普通位置包，表现为本人在走、别人看他原地走。
    /// 这里复用游戏原生 SendCatchupPose，把“服务端最后接受的位置”重播给观察端，
    /// 不推进 epoch、不改服务端顺序，也不把目标本人反复拉回旧位置。
    ///
    /// 只有本地角色可以请求重新发送自身姿态，等待网络同步时不会伪造抓捕释放。
    /// 坐姿、被抓、绑桩、床上、合法挂载和模组关押状态一律不恢复。
    /// </summary>
    internal static class SyncRecovery
    {
        const float WindowSeconds = 6f;
        static readonly Dictionary<ulong, Window> _windows = new Dictionary<ulong, Window>();

        static MethodInfo _sendCatchup;
        static FieldInfo _serverOrderField;
        static FieldInfo _awaitField;
        static FieldInfo _lastBodyField;
        static bool _initialized;
        static bool _missingLogged;
        static float _nextTick;
        static float _nextAwaitScan;
        static float _lastReplayLog;
        static float _lastRepairLog;

        sealed class Window
        {
            internal Unit Actor;
            internal float Until;
            internal float NextReplay;
            internal float NextAwaitRepair;
            internal int ReplayCount;
            internal int AwaitRepairs;
            internal string Reason;
        }

        internal static void Install()
        {
            EnsureInitialized();
            if (_sendCatchup != null && AwaitFieldReady())
                Debug.Log("[HardBan] 波动补同步已就绪：原生姿态重播 3 次 / 等待 anchor 最多修复 2 次");
            else
                Debug.LogWarning("[HardBan] 波动补同步不可用：原生补包或等待 anchor 字段未找到");
        }

        static void EnsureInitialized()
        {
            if (_initialized) return;
            _initialized = true;
            try
            {
                var type = typeof(SyncTransformComponet);
                var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                _sendCatchup = type.GetMethod("SendCatchupPose", flags);
                _serverOrderField = type.GetField("mServerPoseOrder", flags);
                _lastBodyField = type.GetField("mLastServerBody", flags);
                if (_serverOrderField != null)
                {
                    // 当前游戏为 mAwaitingAnchor；保留旧拼写回退，避免更新后静默失效。
                    _awaitField = _serverOrderField.FieldType.GetField("mAwaitingAnchor", flags)
                        ?? _serverOrderField.FieldType.GetField("mAweringAnchor", flags);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 波动补同步初始化异常：" + e.Message);
            }
        }

        static bool AwaitFieldReady()
        {
            return _serverOrderField != null && _awaitField != null;
        }

        /// <summary>真实释放后登记恢复窗口，连续事件延长现有窗口。</summary>
        internal static void NoteReleased(Unit u, string why)
        {
            try
            {
                EnsureInitialized();
                if (!Sw.Master || !HostGate.IsHost || !NetworkServer.active) return;
                if (u == null || !u.isPlayer || !u.isActived || u.IsDead) return;
                if (AiDecoy.IsDecoy(u.UID) || Core.IsLocked(u.UID)) return;

                float now = Time.unscaledTime;
                Window w;
                if (!_windows.TryGetValue(u.UID, out w) || now > w.Until || !ReferenceEquals(w.Actor, u))
                {
                    w = new Window
                    {
                        Actor = u,
                        NextReplay = now + 0.75f,
                        NextAwaitRepair = now + 0.75f,
                        AwaitRepairs = 0,
                        ReplayCount = 0
                    };
                    _windows[u.UID] = w;
                }
                w.Until = now + WindowSeconds;
                w.Reason = why ?? "释放";
            }
            catch { }
        }

        internal static void Tick()
        {
            try
            {
                if (!NetworkServer.active || !Sw.Master || !HostGate.IsHost) return;
                EnsureInitialized();
                float now = Time.unscaledTime;
                if (now < _nextTick) return;
                _nextTick = now + 0.2f;

                // 不只依赖“状态退出”那一帧：网络乱序或巡检错过状态边沿后，
                // 服务端仍会留下 mAwaitingAnchor，这里能重新发现。
                if (now >= _nextAwaitScan)
                {
                    _nextAwaitScan = now + 0.5f;
                    ScanAwaitingPlayers();
                }

                if (_windows.Count == 0) return;
                List<ulong> remove = null;
                foreach (var pair in _windows)
                {
                    Window w = pair.Value;
                    if (now > w.Until)
                    {
                        if (remove == null) remove = new List<ulong>();
                        remove.Add(pair.Key);
                        continue;
                    }

                    Unit u = Core.UnitOf(pair.Key);
                    if (!ReferenceEquals(u, w.Actor) || !CanRecover(u))
                    {
                        if (remove == null) remove = new List<ulong>();
                        remove.Add(pair.Key);
                        continue;
                    }

                    var sync = u.GetComponent<SyncTransformComponet>();
                    if (sync == null) continue;

                    if (u.isLocal && IsServerAwaiting(sync) && w.AwaitRepairs < 2 && now >= w.NextAwaitRepair)
                    {
                        w.AwaitRepairs++;
                        w.NextAwaitRepair = now + 1.5f;
                        LogRepair(u, w.AwaitRepairs, now);
                        SyncAnchorRepair.SendFor(u, "网络波动后重建目标姿态流", true);
                    }

                    if (w.ReplayCount < 3 && now >= w.NextReplay)
                    {
                        int sent = ReplayToObservers(u, sync);
                        w.ReplayCount++;
                        w.NextReplay = now + (w.ReplayCount == 1 ? 1.25f : 2f);
                        if (sent > 0 && now - _lastReplayLog >= 2f)
                        {
                            _lastReplayLog = now;
                            Debug.Log("[HardBan] 波动补同步：" + Core.NameOf(u) + "，向 " + sent
                                + " 个观察端重播服务端最后位置（第 " + w.ReplayCount + "/3 次，"
                                + w.Reason + "）");
                        }
                    }
                }
                if (remove != null)
                    for (int i = 0; i < remove.Count; i++) _windows.Remove(remove[i]);
            }
            catch { }
        }

        static void ScanAwaitingPlayers()
        {
            if (!AwaitFieldReady()) return;
            if (!MonoSingletonT<UnitManager>.IsSingletonActive()) return;
            var u = MonoSingletonT<UnitManager>.Instance?.localPlayer;
            if (!CanRecover(u) || !u.isLocal || !u.isLocalPlayer) return;
            var sync = u.GetComponent<SyncTransformComponet>();
            if (sync != null && IsServerAwaiting(sync)) NoteReleased(u, "等待本机位置起点");
        }

        static bool CanRecover(Unit u)
        {
            try
            {
                if (u == null || !u.isPlayer || !u.isActived || u.IsDead) return false;
                if (AiDecoy.IsDecoy(u.UID) || Core.IsLocked(u.UID)) return false;
                int state = u.CurState();
                if (state == 100 || state == 102 || state == 103 || state == 202) return false;
                if (u.IsSitting || u.IsOnBed) return false;
                var bc = u.GetComponent<BeCatchedComponent>();
                if (bc != null && bc.catcher != null) return false;
                var role = u.GetData<RoleData>();
                if (role != null)
                {
                    var mount = role.NetData.MountingPointNet;
                    if (mount.HaveValue && mount.MountingUID != 0UL) return false;
                }
                return true;
            }
            catch { return false; }
        }

        internal static bool TryGetRecentPosition(Unit u, out Vector3 position)
        {
            position = default;
            if (u == null || !u.isPlayer || u.isLocal || u.IsSitting || u.IsOnBed || u.IsDead || !u.isActived) return false;
            try
            {
                var sync = u.GetComponent<SyncTransformComponet>();
                if (sync == null || !AwaitFieldReady() || IsServerAwaiting(sync)
                    || !(_lastBodyField?.GetValue(sync) is SyncTransform_S2C last)
                    || last.UnitUID != u.UID || last.UnitID != (uint)u.ID) return false;
                int age = unchecked((int)NetRuntime.GetServerTick() - last.ServerTick);
                if (age < 0 || age > Mathf.Max(1, NetworkServer.tickRate / 2)) return false;
                position = last.Position;
                return true;
            }
            catch { return false; }
        }

        static bool IsServerAwaiting(SyncTransformComponet sync)
        {
            try
            {
                if (!AwaitFieldReady() || sync == null) return false;
                object order = _serverOrderField.GetValue(sync);
                return order != null && (bool)_awaitField.GetValue(order);
            }
            catch { return false; }
        }

        /// <summary>只发给观察端；目标本人不会收到一条可能打断移动的旧释放包。</summary>
        internal static bool HasBody(SyncTransformComponet sync, Unit u, uint epoch, uint? sequence)
        {
            if (_sendCatchup == null || _lastBodyField == null || sync == null || !ReferenceEquals(sync.owner,u)) return false;
            return _lastBodyField.GetValue(sync) is SyncTransform_S2C pose && pose.UnitUID == u.UID &&
                pose.UnitID == (uint)u.ID && pose.PoseEpoch == epoch && (!sequence.HasValue || pose.Sequence == sequence.Value);
        }

        internal static int ReplayToObservers(Unit u, SyncTransformComponet sync)
        {
            try
            {
                if (_sendCatchup == null || _lastBodyField == null) return 0;
                object lastBody = _lastBodyField.GetValue(sync);
                if (lastBody == null) return 0;

                var rm = MonoSingletonT<RoomManager>.IsSingletonActive()
                    ? MonoSingletonT<RoomManager>.Instance : null;
                if (rm == null || NetworkServer.connections == null) return 0;
                int sent = 0;
                foreach (var conn in NetworkServer.connections.Values)
                {
                    if (conn == null || !conn.isReady || conn == NetworkServer.localConnection) continue;
                    ulong viewerUid = 0UL;
                    try { viewerUid = rm.GetPlayerUIDByConnection(conn); } catch { }
                    if (viewerUid == u.UID) continue;
                    if (viewerUid == 0 || !conn.isAuthenticated ||
                        !ReferenceEquals(rm.CurrentRoom?.GetConnectByPlayerUID(viewerUid),conn)) continue;
                    try
                    {
                        _sendCatchup.Invoke(sync, new object[] { conn });
                        sent++;
                    }
                    catch (Exception ex)
                    {
                        if (_missingLogged) continue;
                        _missingLogged = true;
                        Debug.LogWarning("[HardBan] 已跳过无法接收位置同步的观察者 " + ex.GetType().Name);
                    }
                }
                return sent;
            }
            catch (Exception e)
            {
                if (!_missingLogged)
                {
                    _missingLogged = true;
                    Debug.LogWarning("[HardBan] 原生姿态重播失败：" + e.Message);
                }
                return 0;
            }
        }

        static void LogRepair(Unit u, int attempt, float now)
        {
            try
            {
                if (now - _lastRepairLog < 2f) return;
                _lastRepairLog = now;
                Debug.Log("[HardBan] 服务端仍等待姿态 anchor：" + Core.NameOf(u)
                    + "，请求本地姿态并重建（第 " + attempt + "/2 次）");
            }
            catch { }
        }

        internal static void ResetSession()
        {
            _windows.Clear();
            _nextTick = _nextAwaitScan = 0f;
        }
    }
}
