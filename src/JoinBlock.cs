using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.1.61：把模组名单接到原生进房准入上。
    /// 以前拉黑只做关押/踢线，对方换个连接还能重新进；现在进房请求一到，
    /// 先按 PlayerID 和已核验的 Steam 身份查名单，命中直接返回 Kicked。
    /// </summary>
    internal static class JoinBlock
    {
        static Harmony _h;
        static readonly Dictionary<string, string> KickByPid =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static FieldInfo _kickedField;

        internal static void Install()
        {
            if (_h != null) return;
            try
            {
                _h = new Harmony("wce.hardban.joinblock");
                MethodInfo target = typeof(LoginMessageHandler).GetMethod(
                    "GetCurrentRoomAdmissionError",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (target == null)
                {
                    Debug.LogWarning("[HardBan] 找不到进房准入检查，门口拦截未安装");
                    return;
                }
                var post = typeof(JoinBlock).GetMethod(nameof(Postfix),
                    BindingFlags.Static | BindingFlags.NonPublic);
                _h.Patch(target, postfix: new HarmonyMethod(post));

                // 1.4.14：OnServerDisconnect 实际在 NetManager 上，不在 RoomManager；
                // 之前补丁目标写错，断线诊断日志从未挂上。
                var disconnect = typeof(NetManager).GetMethod("OnServerDisconnect",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (disconnect != null)
                {
                    var beforeDisconnect = typeof(JoinBlock).GetMethod(nameof(BeforeDisconnect),
                        BindingFlags.Static | BindingFlags.NonPublic);
                    _h.Patch(disconnect, prefix: new HarmonyMethod(beforeDisconnect));
                }

                _kickedField = typeof(RoomManager).GetField("mKickedPlayerIDs",
                    BindingFlags.Instance | BindingFlags.NonPublic);

                Debug.Log("[HardBan] 进房门口拦截已安装：名单内的 PlayerID/Steam 身份直接拒绝");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 进房门口拦截安装失败：" + e.Message);
            }
        }

        internal static void ResetSession() { KickByPid.Clear(); }

        static void BeforeDisconnect(NetworkConnectionToClient connectionToClient)
        {
            if (connectionToClient == null) return;
            try
            {
                RoomDiagnostics.Disconnect(connectionToClient);
                Core.ForgetConnection(connectionToClient);
                AiDecoy.ForgetConnection(connectionToClient);
                var room = MonoSingletonT<RoomManager>.Instance.CurrentRoom;
                if (room == null) return;
                foreach (var pair in room.GetPlayers())
                {
                    var unit = pair.Value;
                    if (unit == null || AiDecoy.IsDecoy(pair.Key)) continue;
                    if (!ReferenceEquals(room.GetConnectByPlayerUID(pair.Key), connectionToClient)) continue;
                    SeatRelay.Forget(pair.Key);
                    SyncSanitizer.Forget(pair.Key);
                    Detect.Forget(pair.Key);
                    RoleWatch.Forget(pair.Key);
                    StuckGuard.Forget(pair.Key);
                    VictimGuard.Forget(pair.Key);
                    FxGuard.Forget(pair.Key);
                    PillarGuard.Forget(pair.Key);
                    AnchorGuard.Forget(pair.Key);
                    SpeedBuffGuard.Forget(pair.Key);
                    return;
                }
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 断线身份记录失败：" + e.Message); }
        }

        static void Postfix(string playerID, string kickIdentity, ref ELoginErrorCode __result)
        {
            if (__result != ELoginErrorCode.None) return;
            try
            {
                // 1.1.62：白名单优先。共享名单可能在本地 IdBans 之外继续命中，
                // 只解本地名单不够，这里按 PlayerID 再放一次。
                if (Whitelist.ContainsPid(playerID)) return;
                if (!Core.IsBannedJoin(playerID, kickIdentity)) return;
                __result = ELoginErrorCode.Kicked;
                Debug.LogWarning("[HardBan] 进房拦截：命中名单，已拒绝本次加入");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 进房拦截判定异常：" + e.Message);
            }
        }

        /// <summary>原生踢人成功后记住 PlayerID → 原生 kickIdentity，方便房主手动解除时一起放行。</summary>
        internal static void Remember(string pid, string kick)
        {
            if (string.IsNullOrEmpty(pid) || string.IsNullOrEmpty(kick)) return;
            KickByPid[pid.Trim()] = kick;
        }

        /// <summary>房主手动解除拉黑时，把原生踢人名单里的同一条也删掉，避免解除后仍进不来。</summary>
        internal static void Forget(string pid)
        {
            if (string.IsNullOrEmpty(pid)) return;
            string kick;
            if (!KickByPid.TryGetValue(pid.Trim(), out kick)) return;
            try
            {
                if (_kickedField != null)
                {
                    var set = _kickedField.GetValue(MonoSingletonT<RoomManager>.Instance) as HashSet<string>;
                    if (set != null) set.Remove(kick);
                }
            }
            catch { }
            KickByPid.Remove(pid.Trim());
            Debug.Log("[HardBan] 已解除原生进房拦截：" + pid);
        }
    }
}
