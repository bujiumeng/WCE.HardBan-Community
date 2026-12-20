using System;
using System.Reflection;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>本机真人释放后恢复自己的位置同步。保留有效挂载和正在确认的传送。</summary>
    internal static class HostSyncRepair
    {
        static Harmony _h;
        static FieldInfo _stopField;
        static FieldInfo _blockField;
        static FieldInfo _serverOrderField;
        static FieldInfo _awaitField;
        static PropertyInfo _teleportProp;
        static float _next;
        static float _lastLog;

        internal static void Install()
        {
            if (_h != null) return;
            try
            {
                _stopField = typeof(SyncTransformComponet).GetField("mStopSync",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                _blockField = typeof(SyncTransformComponet).GetField("mBlockSyncEnt",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                _serverOrderField = typeof(SyncTransformComponet).GetField("mServerPoseOrder",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                _teleportProp = typeof(SyncTransformComponet).GetProperty("AwaitingTeleportAck",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (_serverOrderField != null)
                    _awaitField = _serverOrderField.FieldType.GetField("mAwaitingAnchor",
                        BindingFlags.Instance | BindingFlags.NonPublic)
                        ?? _serverOrderField.FieldType.GetField("mAweringAnchor",
                        BindingFlags.Instance | BindingFlags.NonPublic);

                _h = new Harmony("wce.hardban.hostsyncrepair");

                var released = typeof(BeCatchedComponent).GetMethod("OnGetReleased",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (released != null)
                {
                    var post = typeof(HostSyncRepair).GetMethod("ReleasePostfix",
                        BindingFlags.Static | BindingFlags.NonPublic);
                    _h.Patch(released, postfix: new HarmonyMethod(post));
                }

                var stop = typeof(SyncTransformComponet).GetMethod("SetStopSyncState",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (stop != null)
                {
                    var post = typeof(HostSyncRepair).GetMethod("StopPostfix",
                        BindingFlags.Static | BindingFlags.NonPublic);
                    _h.Patch(stop, postfix: new HarmonyMethod(post));
                }

                Debug.Log("[HardBan] 房主姿态兜底已安装：释放后补 anchor，巡检 StopSync/等待 anchor");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 房主姿态兜底安装失败：" + e.Message);
            }
        }

        static void ReleasePostfix(BeCatchedComponent __instance)
        {
            try { RepairLocal(__instance != null ? __instance.owner : null, "释放"); }
            catch { }
        }

        static void StopPostfix(SyncTransformComponet __instance, bool isStop, bool poseChanged)
        {
            try
            {
                if (isStop) return;
                if (__instance == null || !CanResume(__instance.owner, __instance)) return;
                if (!poseChanged && !Awaiting(__instance)) return;
                __instance.ForceSendTransformSync();
            }
            catch { }
        }

        static bool CanResume(Unit u, SyncTransformComponet sync)
        {
            if (u == null || sync == null || !u.isPlayer || !u.isLocalPlayer || !u.isLocal ||
                !u.isActived || u.IsDead || u.IsSitting || u.IsOnBed || Core.IsLocked(u.UID)) return false;
            if (u.GetComponent<BeCatchedComponent>()?.catcher != null) return false;
            var role = u.GetData<RoleData>();
            if (role == null) return false;
            var mount = role.NetData.MountingPointNet;
            if (mount.HaveValue && mount.MountingUID != 0UL) return false;
            if (_teleportProp != null && (bool)_teleportProp.GetValue(sync)) return false;
            return true;
        }

        static void RepairLocal(Unit u, string why)
        {
            if (u == null || !u.isLocal || !u.isActived || u.IsDead) return;
            var sync = u.GetComponent<SyncTransformComponet>();
            if (!CanResume(u, sync)) return;
            try { sync.SetStopSyncState(false, false); } catch { }
            try { sync.SetBlockSyncEnt(false); } catch { }
            try { sync.ForceSendTransformSync(); } catch { }
            Log(u, why + "后补 anchor");
        }

        internal static void Tick()
        {
            try
            {
                if (!NetworkServer.active || !Sw.Master || !HostGate.IsHost) return;
                float now = Time.unscaledTime;
                if (now < _next) return;
                _next = now + 0.5f;

                var um = MonoSingletonT<UnitManager>.IsSingletonActive()
                    ? MonoSingletonT<UnitManager>.Instance : null;
                Unit u = um != null ? um.localPlayer : null;
                if (u == null || !u.isActived || u.IsDead) return;

                int state = 0;
                try { state = u.CurState(); } catch { }
                if (state == 100 || state == 102 || state == 103 || state == 202) return;
                var sync = u.GetComponent<SyncTransformComponet>();
                if (!CanResume(u, sync)) return;

                bool stop = ReadBool(_stopField, sync);
                bool block = ReadBool(_blockField, sync);
                bool awaiting = Awaiting(sync);
                if (!stop && !block && !awaiting) return;

                try { if (stop) sync.SetStopSyncState(false, false); } catch { }
                try { if (block) sync.SetBlockSyncEnt(false); } catch { }
                try { sync.ForceSendTransformSync(); } catch { }
                Log(u, "房主位置同步已恢复，StopSync=" + stop + "，BlockEnt=" + block
                    + "，等待起点=" + awaiting + "，状态=" + state);
            }
            catch { }
        }

        static bool Awaiting(SyncTransformComponet sync)
        {
            try
            {
                if (_serverOrderField == null || _awaitField == null) return false;
                object order = _serverOrderField.GetValue(sync);
                return order != null && (bool)_awaitField.GetValue(order);
            }
            catch { return false; }
        }

        static bool ReadBool(FieldInfo f, object obj)
        {
            try { return f != null && obj != null && (bool)f.GetValue(obj); }
            catch { return false; }
        }

        static void Log(Unit u, string text)
        {
            try
            {
                float now = Time.unscaledTime;
                if (now - _lastLog < 3f) return;
                _lastLog = now;
                Debug.Log("[HardBan] 同步修复：" + Core.NameOf(u) + "：" + text);
            }
            catch { }
        }
    }
}
