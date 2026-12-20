using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 保留游戏的释放广播及其原始坐标。只在成功释放后登记短期追帧，
    /// 不替远端角色改变位置序号或发送释放。离座由 SyncObserverGuard 单独处理。
    /// </summary>
    internal static class SyncReleaseBroadcastPatch
    {
        static Harmony _h;

        internal static void Install()
        {
            if (_h != null) return;
            try
            {
                MethodInfo broadcast = null;
                foreach (var m in typeof(RoomManager).GetMethods(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (m.Name != "BroadcastToAllExceptHost" || !m.IsGenericMethodDefinition) continue;
                    var ps = m.GetParameters();
                    if (ps.Length == 2 && ps[1].ParameterType == typeof(int)) { broadcast = m; break; }
                }
                if (broadcast == null)
                {
                    Debug.LogWarning("[HardBan] 释放同步补丁跳过：找不到 BroadcastToAllExceptHost");
                    return;
                }

                _h = new Harmony("wce.hardban.syncrelease.broadcast");
                try
                {
                    _h.CreateClassProcessor(typeof(SuccessfulPillarReleasePatch)).Patch();
                    Debug.Log("[HardBan] 成功木桩释放补丁已挂：优先采用游戏确认的释放位置");
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[HardBan] 成功木桩释放补丁安装失败：" + e.Message);
                }
                var closed = broadcast.MakeGenericMethod(typeof(StudentReleaseMessageResponse_S2C));
                var postfix = typeof(SyncReleaseBroadcastPatch).GetMethod(
                    "AfterRelease", BindingFlags.Static | BindingFlags.NonPublic);
                _h.Patch(closed, postfix: new HarmonyMethod(postfix));
                Debug.Log("[HardBan] 释放同步补丁已挂：保留原生广播，重播已确认的姿态");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 释放同步补丁安装失败：" + e.Message);
            }
        }

        static void AfterRelease(StudentReleaseMessageResponse_S2C __0)
        {
            try
            {
                if (!Sw.Master || !HostGate.IsHost) return;
                if (__0.releaseBlocked) return;
                Unit u = Core.UnitOf(__0.studentUID);
                if (u != null && u.isPlayer)
                {
                    SyncAnchorRepair.SendFor(u, "原生释放广播");
                    SyncRecovery.NoteReleased(u, "原生释放广播");
                }
            }
            catch { }
        }
    }

    /// <summary>仅在游戏确认木桩释放成功时清理移动检测基准，本机角色补发自己的姿态。</summary>
    [HarmonyPatch(typeof(SkillMessageHandler), "ReleaseStudentOnServer")]
    static class SuccessfulPillarReleasePatch
    {
        static void Postfix(bool __result, StudentReleaseMessageRequest_C2S request)
        {
            if (!__result || request.pillarUID == 0UL || !Sw.Master || !HostGate.IsHost) return;
            try
            {
                Unit u = Core.UnitOf(request.studentUID);
                if (u == null || !u.isPlayer || AiDecoy.IsDecoy(u.UID) || Core.IsLocked(u.UID)) return;
                AnchorGuard.Forget(u.UID);
                SyncAnchorRepair.SendFor(u, "木桩释放成功后的权威位置", true);
                SyncRecovery.NoteReleased(u, "木桩释放成功");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 木桩释放后同步失败：" + e.Message);
            }
        }
    }
}


