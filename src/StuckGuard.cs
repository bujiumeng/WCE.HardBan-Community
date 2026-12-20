using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 脱离卡死（走廊归位）守卫：
    /// ① 只允许玩家把自己送回本层走廊点，任何“替别人回位”的包直接丢，杜绝拿归位当传送；
    /// ② 单人 5 秒内重复请求直接丢包；
    /// ③ 高频自我归位只丢包，不拉黑；它只是回到本层走廊，影响小且正常卡住也可能反复操作。
    /// 正常玩家偶尔卡住按一次不受影响。
    /// </summary>
    internal static class StuckGuard
    {
        internal static int Blocked;   // 被丢弃的归位包（限频 / 冒用别人）

        static Harmony _h;
        static readonly Dictionary<ulong, float> _last = new Dictionary<ulong, float>();
        static readonly Dictionary<ulong, Win> _win = new Dictionary<ulong, Win>();

        sealed class Win { public float At; public int N; }

        internal static void Install()
        {
            if (_h != null) return;
            _h = new Harmony("wce.hardban.stuck");
            Patch(typeof(UnitMessageHandler), "OnCorridorReturn",
                new[] { typeof(NetworkConnectionToClient), typeof(CorridorReturn_C2S) }, "PrefixCorridorReturn");
            PatchAfter(typeof(CorridorReturnComponent), "ApplyReturn",
                new[] { typeof(CorridorReturn_S2C) }, "AfterApplyReturn");
            Debug.Log("[HardBan] 脱离卡死守卫：已挂载（只认自己归位 / 5 秒冷却 / 高频只丢不封 / 移速豁免 2 秒）");
        }

        static void Patch(Type type, string method, Type[] args, string prefix)
        {
            try
            {
                MethodInfo m = null;
                var flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                foreach (var cand in type.GetMethods(flags))
                {
                    if (cand.Name != method) continue;
                    var ps = cand.GetParameters();
                    if (ps.Length != args.Length) continue;
                    bool ok = true;
                    for (int i = 0; i < ps.Length; i++)
                    {
                        if (ps[i].ParameterType != args[i]) { ok = false; break; }
                    }
                    if (!ok) continue;
                    m = cand;
                    break;
                }
                if (m == null) { Debug.LogWarning("[HardBan] 脱离卡死守卫找不到 " + type.Name + "." + method); return; }
                var pm = typeof(StuckGuard).GetMethod(prefix, BindingFlags.Static | BindingFlags.NonPublic);
                _h.Patch(m, prefix: new HarmonyMethod(pm));
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 脱离卡死守卫挂载失败 " + type.Name + "." + method + "：" + e.Message); }
        }

        static void PatchAfter(Type type, string method, Type[] args, string postfix)
        {
            try
            {
                MethodInfo m = null;
                var flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                foreach (var cand in type.GetMethods(flags))
                {
                    if (cand.Name != method) continue;
                    var ps = cand.GetParameters();
                    if (ps.Length != args.Length) continue;
                    bool ok = true;
                    for (int i = 0; i < ps.Length; i++)
                    {
                        if (ps[i].ParameterType != args[i]) { ok = false; break; }
                    }
                    if (!ok) continue;
                    m = cand;
                    break;
                }
                if (m == null) { Debug.LogWarning("[HardBan] 脱离卡死守卫找不到 " + type.Name + "." + method); return; }
                var pm = typeof(StuckGuard).GetMethod(postfix, BindingFlags.Static | BindingFlags.NonPublic);
                _h.Patch(m, postfix: new HarmonyMethod(pm));
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 脱离卡死守卫挂载失败 " + type.Name + "." + method + "：" + e.Message); }
        }

        static bool PrefixCorridorReturn(NetworkConnectionToClient __0, CorridorReturn_C2S __1)
        {
                        if (!Sw.Master) return true;
            ulong target = __1.playerUID;
            if (target == 0) return true;

            ulong sender = __0 != null ? Core.UidOf(__0) : Core.SelfUid();
            // 只允许“我把我自己送回走廊”，别人的归位包一律丢
            if (sender != 0 && sender != target)
            {
                Blocked++;
                Debug.Log("[HardBan] 脱离卡死：丢弃替别人归位的包（发送 " + sender + " → 目标 " + target + "）");
                return false;
            }

            float now = Time.unscaledTime;
            float last;
            if (_last.TryGetValue(target, out last) && now - last < 5f)
            {
                Blocked++;
                return false;
            }
            _last[target] = now;

            Win w;
            if (!_win.TryGetValue(target, out w)) { w = new Win { At = now }; _win[target] = w; }
            if (now - w.At > 60f) { w.At = now; w.N = 0; }
            w.N++;

            // 1.4.44：本人高频归位也只丢多余请求，不再进黑名单。
            // 它只能回到本层走廊，已有 5 秒冷却；正常玩家反复卡住不应因此被封。
            if (w.N > 3)
            {
                Blocked++;
                if (w.N == 4)
                    Debug.Log("[HardBan] 脱离卡死请求较频繁：后续只限频丢包，不拉黑（目标 " + target + "）");
                return false;
            }

            // 真正成功的归位在 ApplyReturn 后登记，避免「请求被拒但先拿到豁免」的漏洞。
            return true;
        }

        static void AfterApplyReturn(CorridorReturn_S2C __0)
        {
            try
            {
                if (!Sw.Master || !__0.success || __0.playerUID == 0) return;
                // 只给移速判定 2 秒豁免；不登记 ServerTpAt，因此飞行和位置拉回仍照常判。
                Core.NoteCorridorReturn(__0.playerUID);
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 脱离卡死移速豁免登记失败：" + e.Message); }
        }

        internal static void Forget(ulong uid) { _last.Remove(uid); _win.Remove(uid); }

        internal static void ResetSession()
        {
            _last.Clear(); _win.Clear();
        }
    }
}
