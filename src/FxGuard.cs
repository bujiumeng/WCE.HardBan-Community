using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 特效守卫（1.0.5 起只做洪泛保护，不再按 ID 删特效）：
    /// 1) OnSpawnFxSyncRequest：世界同步特效，每人 3 秒 40 条以外才丢。
    /// 2) OnSpawnFxEffectRequest：挂人身上的特效（吹箭命中、闪光脸白等），原来把 100005 之外全部丢弃，
    ///    直接导致吹箭命中、闪光、烟雾视觉全部消失；现在同样只限频，每人 3 秒 40 条以外才丢。
    /// 3) 一律静默丢弃，不拉黑——特效只是表现层，误判代价太大。
    /// 独立 Harmony 实例，与检测 / 霸体补丁互不影响。
    /// </summary>
    internal static class FxGuard
    {
        /// <summary>世界同步特效每人 3 秒内最多放这么多次。</summary>
        internal const int WorldFxPer3s = 40;
        /// <summary>身上特效每人 3 秒内最多放行这么多次。</summary>
        internal const int EffectPer3s = 40;

        internal static int Blocked;
        internal static int SpamBlocked;

        static Harmony _h;
        static readonly Dictionary<ulong, Win> _win = new Dictionary<ulong, Win>();

        sealed class Win { public float At; public int N; }

        internal static void Install()
        {
            if (_h != null) return;
            _h = new Harmony("wce.hardban.fx");

            Patch(typeof(UnitMessageHandler), "OnSpawnFxSyncRequest",
                new[] { typeof(NetworkConnectionToClient), typeof(SpawnFxSyncRequest_C2S) }, "PrefixSpawnFxSyncRequest");

            Patch(typeof(UnitMessageHandler), "OnSpawnFxEffectRequest",
                new[] { typeof(NetworkConnectionToClient), typeof(SpawnFxEffectRequest_C2S) }, "PrefixSpawnFxEffectRequest");

            // 1.0.2：这里原来挂了 FxManager.SpawnFxSync 的前缀，把 100001 一律拦掉，
            // 结果连房主自己的烟雾都没发出去——房主路径 SpawnFxSync 是「直接调 OnSpawnFxSyncRequest 再广播」，
            // 拦掉就等于全场烟雾消失。本地 SpawnFxSync 只是自己屏幕上的视觉，改包也只能骗自己，
            // 所以不拦；真正要防的客户端 C2S 已经由上面 PrefixSpawnFxSyncRequest 挡住。

            Debug.Log("[HardBan] 特效守卫：已挂载（不按 ID 拦，只做洪泛保护 " + WorldFxPer3s
                + "/3s 与 " + EffectPer3s + "/3s）");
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
                if (m == null) { Debug.LogWarning("[HardBan] 特效守卫找不到 " + type.Name + "." + method); return; }
                var pm = typeof(FxGuard).GetMethod(prefix, BindingFlags.Static | BindingFlags.NonPublic);
                _h.Patch(m, prefix: new HarmonyMethod(pm));
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 特效守卫挂载失败 " + type.Name + "." + method + "：" + e.Message); }
        }

        static void PatchByName(Type type, string method, int argCount, string prefix)
        {
            try
            {
                MethodInfo m = null;
                var flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                foreach (var cand in type.GetMethods(flags))
                {
                    if (cand.Name != method) continue;
                    if (cand.GetParameters().Length != argCount) continue;
                    m = cand;
                    break;
                }
                if (m == null) { Debug.LogWarning("[HardBan] 特效守卫找不到 " + type.Name + "." + method + "/" + argCount); return; }
                var pm = typeof(FxGuard).GetMethod(prefix, BindingFlags.Static | BindingFlags.NonPublic);
                _h.Patch(m, prefix: new HarmonyMethod(pm));
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 特效守卫挂载失败 " + type.Name + "." + method + "：" + e.Message); }
        }

        /// <summary>房主本机连接（含 null、本地连接 id=0、NetworkServer.localConnection）。</summary>
        static bool HostSide(NetworkConnectionToClient c)
        {
            if (c == null) return true;
            try
            {
                if (c.connectionId == 0) return true;
                var local = NetworkServer.localConnection;
                if (local != null && ReferenceEquals(c, local)) return true;
            }
            catch { }
            return false;
        }

        static bool Rate(Dictionary<ulong, Win> table, ulong uid, int cap, float window)
        {
            Win w;
            if (!table.TryGetValue(uid, out w)) { w = new Win { At = Time.unscaledTime }; table[uid] = w; }
            float now = Time.unscaledTime;
            if (now - w.At >= window) { w.At = now; w.N = 0; }
            w.N++;
            return w.N <= cap;
        }

        static readonly Dictionary<ulong, Win> _fxEffWin = new Dictionary<ulong, Win>();

        // 1.0.5：不再按效果 ID 拦截。原来这里把 100005 之外的特效全丢，结果吹箭命中、闪光、烟雾视觉全都消失。
        // 现在只做「洪泛保护」：同一个人 3 秒内超过上限才丢，正常放技能/道具碰不到这个数。
        static bool PrefixSpawnFxSyncRequest(NetworkConnectionToClient __0, SpawnFxSyncRequest_C2S __1)
        {
            // 1.0.12：房主本机（含本地连接）先放行——房主自己扔烟雾弹时走的是本地直调再广播，
            // 原来先判 100001 会把房主自己的烟也吞掉。
            if (HostSide(__0)) return true;

            // 100001 是人造烟雾：客户端主动要求广播烟雾一律丢弃（正常投掷由服务端 SmokeComponent 广播）。
            if (__1.EffectId == 100001) { Blocked++; return false; }

                        ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            if (!Rate(_win, uid, WorldFxPer3s, 3f)) { SpamBlocked++; return false; }
            return true;
        }

        static bool PrefixSpawnFxEffectRequest(NetworkConnectionToClient __0, SpawnFxEffectRequest_C2S __1)
        {
                        if (HostSide(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            if (!Rate(_fxEffWin, uid, EffectPer3s, 3f)) { SpamBlocked++; return false; }
            return true;
        }

        internal static void Forget(ulong uid) { _win.Remove(uid); _fxEffWin.Remove(uid); }

        internal static void ResetSession()
        {
            _win.Clear();
            _fxEffWin.Clear();
        }
    }
}
