using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 仅维护本机学生做短时动作时的趴下视角。远端姿态及移动时的可用状态由原版更新。
    /// </summary>
    internal static class CrawlCameraGuard
    {
        internal static int Kept;
        internal static bool On = true;

        static Harmony _h;

        internal static void Install()
        {
            if (_h != null) return;
            try
            {
                var m = typeof(StudentCrawlComponent).GetMethod("OnMainStateChanged",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (m == null) { Debug.LogWarning("[HardBan] 找不到 StudentCrawlComponent.OnMainStateChanged"); return; }
                var p = typeof(CrawlCameraGuard).GetMethod("BeforeStateChanged",
                    BindingFlags.Static | BindingFlags.NonPublic);
                _h = new Harmony("wce.hardban.crawlcam");
                _h.Patch(m, prefix: new HarmonyMethod(p));
                Debug.Log("[HardBan] 躺趴相机保持：已挂 OnMainStateChanged 前缀");
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 躺趴相机保持挂载失败：" + e.Message); }
        }

        static bool BeforeStateChanged(StudentCrawlComponent __instance, int __0)
        {
            if (!On || __instance == null) return true;
            try
            {
                var u = __instance.owner;
                if (u == null || !u.isLocalPlayer || !u.isPlayer || !u.IsStudent || !u.isActived ||
                    u.IsDead || !__instance.IsCrawling || u.IsOnBed || u.IsSitting) return true;
                if (__0 != (int)EUnitFsmStateType.StudentActive && __0 != (int)EUnitFsmStateType.StudentCrouch) return true;
                Kept++;
                return false;
            }
            catch { return true; }
        }
    }
}
