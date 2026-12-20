using System;
using System.Reflection;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.4.05：AI 假玩家只是补位投影，不再进入原生「已抓捕名单」。
    ///
    /// 原版 ClassroomManager.OnStudentGetCatched 会把任何 IsStudent 的单位塞进
    /// catchedPlayerList，AI 被老师抓住后也会占一个抓捕名额，右上角进度和
    /// CalculateProgressGap 都会把假玩家算成真人。这里在入表前直接拦掉 AI，
    /// 同时每次发布抓捕名单前再清一遍历史残留，避免旧版本留下的 AI UID 继续占位。
    /// </summary>
    internal static class AiCaptureGuard
    {
        internal static bool Ready { get; private set; }
        static Harmony _h;

        internal static void Install()
        {
            if (_h != null) return;
            try
            {
                _h = new Harmony("wce.hardban.aicapture");

                var catchMi = typeof(ClassroomManager).GetMethod("OnStudentGetCatched",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (catchMi == null)
                    Debug.LogWarning("[HardBan] 找不到 ClassroomManager.OnStudentGetCatched，AI 抓捕名单过滤未挂");
                else
                    _h.Patch(catchMi, prefix: new HarmonyMethod(
                        typeof(AiCaptureGuard).GetMethod("BeforeCatch", BindingFlags.Static | BindingFlags.NonPublic)));

                var publishMi = typeof(ClassroomManager).GetMethod("PublishCaughtStudents",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (publishMi == null)
                    Debug.LogWarning("[HardBan] 找不到 ClassroomManager.PublishCaughtStudents，AI 抓捕名单残留清理未挂");
                else
                    _h.Patch(publishMi, prefix: new HarmonyMethod(
                        typeof(AiCaptureGuard).GetMethod("BeforePublish", BindingFlags.Static | BindingFlags.NonPublic)));

                Ready = catchMi != null && publishMi != null;
                if (Ready) Debug.Log("[HardBan] AI 假玩家抓捕名单过滤已安装");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] AI 假玩家抓捕名单过滤安装失败：" + e);
            }
        }

        /// <summary>AI 被老师抓住时只保留原生的物理抓捕表现，不写入抓捕名单。</summary>
        static bool BeforeCatch(ClassroomManager __instance, Unit student)
        {
            try
            {
                if (student != null && AiDecoy.IsDecoy(student.UID))
                {
                    // 跳过名单登记，但仍要补一次“全部制服”判定：
                    // 如果最后被抓住的是 AI，原生不会因为跳过本方法而漏掉老师胜利结算。
                    try { if (NetworkServer.active && __instance != null) __instance.CheckIfAllStudengPunished(); } catch { }
                    return false;
                }
            }
            catch { }
            return true;
        }

        /// <summary>发布前清掉历史残留的 AI UID，兼容旧版本已经写进 catchedPlayerList 的条目。</summary>
        static void BeforePublish(ClassroomManager __instance)
        {
            try
            {
                if (!NetworkServer.active || __instance == null || __instance.catchedPlayerList == null) return;
                if (AiDecoy.Count == 0) return;
                int removed = 0;
                for (int i = __instance.catchedPlayerList.Count - 1; i >= 0; i--)
                {
                    ulong uid = __instance.catchedPlayerList[i];
                    if (AiDecoy.IsDecoy(uid))
                    {
                        __instance.catchedPlayerList.RemoveAt(i);
                        removed++;
                    }
                }
                if (removed > 0)
                    Debug.Log("[HardBan] 已从抓捕名单剔除 AI 假玩家 " + removed + " 个（剩 "
                        + __instance.catchedPlayerList.Count + " 人）");
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 清理 AI 抓捕名单异常：" + e.Message); }
        }
    }
}
