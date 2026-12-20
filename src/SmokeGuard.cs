using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 人造烟雾彻底丢弃。
    /// 服务端唯一生成点：SmokeComponent.ReleaseSmoke() 里的
    /// SingletonT&lt;FxManager&gt;.Instance.SpawnFxSync(100001, owner.Position, ...)，
    /// 房主和所有客户端看的都是这一次广播，所以只要在这里拦掉，全场都不会出现烟。
    /// 只针对烟雾组件，闪光弹 / 吹箭命中 / 其他特效走别的组件，不受影响。
    /// 拦下后把 isThrowing 置回 false，避免 OnFixedUpdate 每帧重复触发。
    /// </summary>
    internal static class SmokeGuard
    {
        internal static int Blocked;

        static Harmony _h;
        static FieldInfo _throwing;

        internal static void Install()
        {
            if (_h != null) return;
            _h = new Harmony("wce.hardban.smoke");

            MethodInfo m = null;
            try
            {
                m = typeof(SmokeComponent).GetMethod("ReleaseSmoke",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (m == null)
                    m = AccessTools.Method(typeof(SmokeComponent), "ReleaseSmoke");
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 烟雾守卫取方法失败：" + e.Message); }

            if (m == null) { Debug.LogWarning("[HardBan] 烟雾守卫找不到 SmokeComponent.ReleaseSmoke，未挂载"); return; }

            try
            {
                _throwing = typeof(SmokeComponent).GetField("isThrowing",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            }
            catch { }

            try
            {
                _h.Patch(m, prefix: new HarmonyMethod(typeof(SmokeGuard).GetMethod(
                    "PrefixReleaseSmoke", BindingFlags.Static | BindingFlags.NonPublic)));
                Debug.Log("[HardBan] 烟雾守卫：已挂载（人造烟雾整团丢弃，闪光弹/吹箭不受影响）");
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 烟雾守卫挂载失败：" + e.Message); }
        }

        static bool PrefixReleaseSmoke(SmokeComponent __instance)
        {
            // 1.0.12：不再无差别拦烟。正常烟雾弹（分发器/地图给的、房主自己扔的）产生的烟必须放行，
            // 原来在这里一律 return false，等于所有人的烟都被吞了。
            // 只拦「客户端凭空造出来的烟雾弹」抛出的烟：这类 UID 在出生包阶段已被拒绝并登记。
            ulong uid = 0UL;
            try { if (__instance != null && __instance.owner != null) uid = __instance.owner.UID; }
            catch { }

            if (uid == 0UL || !SpawnGuard.IsForged(uid)) return true;

            try { if (_throwing != null) _throwing.SetValue(__instance, false); }
            catch { }

            Blocked++;
            if (Blocked <= 5) Debug.Log("[HardBan] 已丢弃伪造烟雾弹的烟（第 " + Blocked + " 次，UID " + uid + "）");
            return false;
        }
    }
}