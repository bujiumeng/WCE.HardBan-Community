using System;
using System.Reflection;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 离座时只应用本次座位定位。让真正拥有角色的客户端继续产生位置序列。
    /// 非座位的房主传送、抓捕、受罚仍走游戏原有的顺序检查。
    /// </summary>
    internal static class SyncObserverGuard
    {
        static Harmony _h;
        static MethodInfo _applySnapshot;
        [ThreadStatic] static Unit _seatActor;
        internal static int SeatTransitions { get; private set; }
        internal static bool SeatHookReady { get; private set; }

        static void BeforeSeat(UnitStateStudentSit __instance, out Unit __state)
        {
            __state = _seatActor;
            _seatActor = __instance?.owner;
        }

        static void AfterSeat(Unit __state) { _seatActor = __state; }

        static void ObserveSeat(string method)
        {
            var target = AccessTools.DeclaredMethod(typeof(UnitStateStudentSit), method);
            if (target == null) throw new MissingMethodException("UnitStateStudentSit", method);
            _h.Patch(target, prefix: new HarmonyMethod(typeof(SyncObserverGuard), nameof(BeforeSeat)),
                finalizer: new HarmonyMethod(typeof(SyncObserverGuard), nameof(AfterSeat)));
        }

        internal static void Install()
        {
            if (_h != null) return;
            try
            {
                _applySnapshot = typeof(SyncTransformComponet).GetMethod(
                    "ApplySnapshotImmediately",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (_applySnapshot == null)
                {
                    Debug.LogWarning("[HardBan] 观察端姿态保护跳过：找不到 ApplySnapshotImmediately");
                    return;
                }

                var target = typeof(SyncTransformComponet).GetMethod(
                    "ApplyTransformImmediately",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null,
                    new[] { typeof(Vector3), typeof(Vector3) },
                    null);
                if (target == null)
                {
                    Debug.LogWarning("[HardBan] 观察端姿态保护跳过：找不到 ApplyTransformImmediately");
                    return;
                }

                _h = new Harmony("wce.hardban.syncobserver");
                var prefix = typeof(SyncObserverGuard).GetMethod(
                    "Prefix",
                    BindingFlags.Static | BindingFlags.NonPublic);
                _h.Patch(target, prefix: new HarmonyMethod(prefix));
                ObserveSeat("OnActive");
                ObserveSeat("OnExit");
                SeatHookReady = true;
                Debug.Log("[HardBan] 观察端与房主离座位置同步保护已就绪");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 观察端姿态保护安装失败：" + e.Message);
            }
        }

        static bool Prefix(SyncTransformComponet __instance, Vector3 position, Vector3 rotation)
        {
            try
            {
                Unit actor = __instance?.owner;
                if (actor == null || actor.isLocal || !actor.isPlayer) return true;
                if (NetworkServer.active)
                {
                    if (!ReferenceEquals(actor, _seatActor) || !Sw.Master || !HostGate.IsHost
                        || Core.IsLocked(actor.UID)) return true;
                    SeatRelay.SeatTransition(actor.UID);
                    AnchorGuard.Forget(actor.UID);
                    SeatTransitions++;
                }
                _applySnapshot.Invoke(__instance, new object[] { position, rotation });
                return false;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 观察端姿态保护异常：" + e.Message);
                return true;
            }
        }
    }
}
