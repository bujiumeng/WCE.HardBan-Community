using System;
using System.Reflection;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    // 投影与离座按不同路径处理。真人只在坐姿定位与状态交错时调整原生补帧顺序。
    internal static class NetCull
    {
        internal static bool Ready { get; private set; }
        static Harmony _h;

        internal static void Install()
        {
            if (_h != null) return;
            try
            {
                _h = new Harmony("wce.hardban.netcull");
                var pose = FindPoseDef();
                var bulk = FindBroadcastDef();
                if (pose == null || bulk == null) throw new MissingMethodException("Room.BroadcastPlayerPose / BroadcastAllExcept");
                foreach (var method in new[] { pose, bulk })
                {
                    PatchGeneric(method, typeof(SyncPlayerPose_S2C), nameof(BeforePlayerPose));
                    PatchGeneric(method, typeof(SyncTransform_S2C), method == pose ? nameof(BeforeRemoteTransform) : nameof(BeforeTransform));
                    PatchGeneric(method, typeof(SyncHeadTransform_S2C), nameof(BeforeHead));
                }
                PatchGeneric(bulk, typeof(UnitStateMessageResponse_S2C), nameof(BeforeState));
                var catchup = AccessTools.DeclaredMethod(typeof(SyncTransformComponet), "SendCatchupPose",
                    new[] { typeof(NetworkConnectionToClient) });
                if (catchup != null)
                    _h.Patch(catchup, prefix: new HarmonyMethod(typeof(SeatRelay),nameof(SeatRelay.AllowCatchup)));
                Ready = true;
                Debug.Log("[HardBan] 投影同步已安装，保留真人原生广播");
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 投影同步安装失败 " + e.Message); }
        }

        static MethodInfo FindPoseDef()
        {
            foreach (var m in typeof(Room).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (m.Name != "BroadcastPlayerPose" || !m.IsGenericMethodDefinition) continue;
                var p = m.GetParameters();
                if (p.Length == 3 && p[1].ParameterType == typeof(NetworkConnectionToClient)
                    && p[2].ParameterType == typeof(int))
                    return m;
            }
            return null;
        }

        static MethodInfo FindBroadcastDef()
        {
            foreach (var m in typeof(Room).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (m.Name != "BroadcastAllExcept" || !m.IsGenericMethodDefinition) continue;
                var p = m.GetParameters();
                if (p.Length == 4 && p[1].ParameterType == typeof(NetworkConnectionToClient)
                    && p[2].ParameterType == typeof(bool) && p[3].ParameterType == typeof(int))
                    return m;
            }
            return null;
        }

        static void PatchGeneric(MethodInfo def, Type arg, string name)
        {
            _h.Patch(def.MakeGenericMethod(arg), prefix: new HarmonyMethod(typeof(NetCull), name));
        }

        static bool BeforeRemoteTransform(Room __instance, SyncTransform_S2C __0, NetworkConnectionToClient __1, int __2)
        {
            return BeforeTransform(__0) && SeatRelay.SendNow(__instance, __0, __1, __2);
        }

        static bool BeforePlayerPose(SyncPlayerPose_S2C __0) => !AiDecoy.IsDecoy(__0.Pose.UnitUID);
        static bool BeforeTransform(SyncTransform_S2C __0) => !AiDecoy.IsDecoy(__0.UnitUID);
        static bool BeforeHead(SyncHeadTransform_S2C __0) => !AiDecoy.IsDecoy(__0.UnitUID);

        static bool BeforeState(UnitStateMessageResponse_S2C __0, NetworkConnectionToClient __1, int __3)
        {
            try { return AiDecoy.ShareState(__0, __1, __3); }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 投影状态已交给原生同步 " + e.Message);
                return true;
            }
        }
    }
}
