using System;
using System.Reflection;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.4.51：房主手动开启的全房声音包静音。
    /// 上行在 AudioMessageHandler.OnPlaySoundRequest 最前面直接丢弃；下发同时封住
    /// RoomManager.BroadcastToAllExceptHost&lt;PlaySoundResponse&gt; 与
    /// BroadcastToAllExcept&lt;PlaySoundResponse&gt;，覆盖客户端转发和房主本地直接广播。
    /// 这是明确的人工房间控制，不进入反作弊判责，也不影响本地 BGM/UI 音。
    /// </summary>
    internal static class SoundMuteGuard
    {
        static Harmony _h;
        static bool _installAttempted;

        internal static bool Enabled { get; private set; }
        internal static int DroppedIncoming;
        internal static int DroppedOutgoing;
        internal static int PatchedPaths;

        internal static void Install()
        {
            if (_installAttempted) return;
            _installAttempted = true;
            try
            {
                var prefix = typeof(SoundMuteGuard).GetMethod("BeforeBroadcast",
                    BindingFlags.Static | BindingFlags.NonPublic);
                if (prefix == null) return;
                _h = new Harmony("wce.hardban.soundmute");
                foreach (var method in typeof(RoomManager).GetMethods(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (!method.IsGenericMethodDefinition) continue;
                    var ps = method.GetParameters();
                    bool exceptHost = method.Name == "BroadcastToAllExceptHost"
                        && ps.Length == 2 && ps[1].ParameterType == typeof(int);
                    bool exceptConnection = method.Name == "BroadcastToAllExcept"
                        && ps.Length == 4 && ps[1].ParameterType == typeof(NetworkConnectionToClient)
                        && ps[2].ParameterType == typeof(bool) && ps[3].ParameterType == typeof(int);
                    if (!exceptHost && !exceptConnection) continue;
                    try
                    {
                        _h.Patch(method.MakeGenericMethod(typeof(PlaySoundResponse)),
                            prefix: new HarmonyMethod(prefix));
                        PatchedPaths++;
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning("[HardBan] 声音包下发静音挂载失败：" + method.Name + "：" + e.Message);
                    }
                }
                if (PatchedPaths == 2)
                    Debug.Log("[HardBan] 全房一键静音已覆盖上行丢弃与两条原生声音下发路径");
                else
                    Debug.LogWarning("[HardBan] 一键静音仅挂到 " + PatchedPaths + "/2 条下发路径，请检查游戏更新");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 一键静音安装失败：" + e.Message);
            }
        }

        /// <summary>必须在 Detect 的房主连接、身份、道具和频率判断之前调用，保证全部请求直接丢弃。</summary>
        internal static bool DropRequest()
        {
            if (!Enabled) return false;
            DroppedIncoming++;
            return true;
        }

        static bool BeforeBroadcast(PlaySoundResponse message)
        {
            if (!Enabled) return true;
            DroppedOutgoing++;
            return false;
        }

        internal static bool Toggle(out string message)
        {
            message = "";
            try
            {
                if (!NetworkServer.active || !HostGate.IsHost || HostGate.Locked)
                {
                    message = "只有已确认身份的房主才能使用全房一键静音。";
                    return false;
                }

                bool next = !Enabled;
                if (next && PatchedPaths != 2)
                {
                    message = "当前游戏的两条声音下发接口未全部挂载成功，已拒绝开启，避免界面显示静音却仍有声音漏出。";
                    return false;
                }
                if (next)
                {
                    // 先清场再开启拦截：让这一次权威 Stop 能到达客户端，之后所有发声包完全不再下发。
                    NetworkSoundGuard.PurgeForMute();
                    Enabled = true;
                    message = "一键静音已开启：所有玩家声音请求将在服务端直接丢弃，所有发声包不再下发给客户端；"
                        + "当前已跟踪的联网声音已清理。再次点击按钮即可恢复。此提示会保留 25 秒。";
                }
                else
                {
                    Enabled = false;
                    message = "一键静音已关闭：声音包恢复正常校验与下发。此提示会保留 25 秒。";
                }
                Debug.Log("[HardBan] " + message);
                return true;
            }
            catch (Exception e)
            {
                message = "一键静音操作失败：" + e.Message;
                Debug.LogWarning("[HardBan] " + message);
                return false;
            }
        }

        /// <summary>离开服务端后自动复位，防止下一间房意外延续静音；场景/地图刷新不会复位。</summary>
        internal static void Tick()
        {
            if (!Enabled || NetworkServer.active) return;
            Enabled = false;
            Debug.Log("[HardBan] 已离开房主房间，一键静音自动关闭");
        }

        internal static void ResetSession()
        {
            Enabled = false;
            DroppedIncoming = DroppedOutgoing = 0;
        }
    }
}
