using System;
using System.Collections.Generic;
using System.Text;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.1.1：把「服务端手里的 SteamID64」挖出来，给共享名单当键。
    ///
    /// 来源不是客户端自报的 NetData.SteamID（那玩意儿随便改），而是登录层已经核验过的那一份：
    ///   LoginMessageHandler.GetKickIdentity(conn)
    ///     - Steam 传输（FizzySteamworks）：就是 connection.address，Steam 网络层认证过的 SteamID64；
    ///     - UOS：VerifyUOSLoginAsync 拿 claimedSteamId 去云函数 verifyRoomPlayer 核过，
    ///            通过后写成 "steam:&lt;id&gt;" 存在 ServerLoginState.KickIdentity 里；
    ///     - Edgegap：中继身份。
    /// 拿不到时返回的是 PlayerID 或 null，这里只认 "steam:" 前缀和 17 位纯数字，其余一律当没有。
    ///
    /// 对外只给哈希（Shared.HashSid），明文只在内存里，写板、写日志都不带明文。
    /// </summary>
    internal static class SteamId
    {
        static readonly Dictionary<string, string> _byPid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<ulong, string> _byUid = new Dictionary<ulong, string>();
        static float _next;
        static float _nextRecordRefresh;
        static int _bound;
        static string _note = "未开始";

        internal static int Bound { get { return _bound; } }
        internal static string Note { get { return _note; } }

        internal static void Tick()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 2f;
            Refresh();
        }

        internal static void Invalidate()
        {
            Shared.ClearSessionKeys();
            _byPid.Clear();
            _byUid.Clear();
            _bound = 0;
            _next = _nextRecordRefresh = 0f;
        }

        static void Refresh()
        {
            if (!NetworkServer.active)
            {
                if (_bound != 0) { _byPid.Clear(); _byUid.Clear(); _bound = 0; }
                _note = "非房主";
                return;
            }

            var byPid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var byUid = new Dictionary<ulong, string>();
            int n = 0;
            string fail = null;

            try
            {
                var rm = MonoSingletonT<RoomManager>.Instance;
                var lm = rm != null ? rm.GetLoginMessageHandler() : null;
                if (lm == null) { _byPid.Clear(); _byUid.Clear(); _bound = 0; _note = "登录处理器未就绪"; return; }

                var conns = NetworkServer.connections;
                var seen = new HashSet<NetworkConnectionToClient>();
                Action<NetworkConnectionToClient> add = c =>
                {
                    if (c == null || !seen.Add(c)) return;

                    string sid;
                    try { sid = Norm(lm.GetKickIdentity(c)); }
                    catch { return; }
                    if (sid.Length == 0) return;

                    string pid = null;
                    try { pid = lm.GetPlayerID(c); } catch { }
                    if (!string.IsNullOrEmpty(pid)) byPid[pid.Trim()] = sid;

                    ulong uid = Core.UidOf(c);
                    if (uid != 0) byUid[uid] = sid;
                    n++;
                };

                if (conns != null)
                {
                    foreach (var kv in conns) add(kv.Value);
                }
                // 1.1.54：房主自己不一定在 NetworkServer.connections 里。
                // 以前只遍历远程连接，房主自己的 SteamID 一直绑不上，共享上报就永远被跳过。
                add(NetworkServer.localConnection);
            }
            catch (Exception e) { fail = e.Message; }

            if (fail != null) { _byPid.Clear(); _byUid.Clear(); _bound = 0; _note = "读取失败：" + fail; return; }

            _byPid.Clear();
            foreach (var kv in byPid) _byPid[kv.Key] = kv.Value;
            _byUid.Clear();
            foreach (var kv in byUid) _byUid[kv.Key] = kv.Value;
            _bound = n;
            _note = n > 0 ? ("已绑定 " + n + " 人") : "尚未拿到 SteamID";
        }

        /// <summary>只认 17 位 SteamID64；"steam:" 前缀剥掉，其它身份（PlayerID、Edgegap 串）一律丢弃。</summary>
        static string Norm(string kick)
        {
            if (string.IsNullOrEmpty(kick)) return "";
            string s = kick.Trim();
            if (s.StartsWith("steam:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(6);
            if (s.Length != 17) return "";
            for (int i = 0; i < s.Length; i++) if (s[i] < '0' || s[i] > '9') return "";
            if (s[0] == '0') return "";
            return s;
        }

        /// <summary>给进房准入用：把 "steam:765..." 规范成 17 位 SteamID64，拿不到返回空串。</summary>
        internal static string FromKick(string kick)
        {
            return Norm(kick);
        }

        /// <summary>按 PlayerID 优先、UID 兜底取 SteamID64；取不到返回空串。</summary>
        internal static string Of(string pid, ulong uid)
        {
            string sid;
            // 有 PlayerID 就不回退到可能已复用的 UID。
            if (!string.IsNullOrEmpty(pid)) return _byPid.TryGetValue(pid.Trim(), out sid) ? sid : "";
            if (uid != 0 && _byUid.TryGetValue(uid, out sid)) return sid;
            return "";
        }

        internal static string Of(Unit u)
        {
            if (u == null) return "";
            string pid = Core.PlayerIdOf(u);
            return Of(pid, u.UID);
        }

        /// <summary>确认封禁时补取一次已核验的登录身份，供违规台账在玩家离线后显示完整 SteamID。</summary>
        internal static string ForRecord(Unit u)
        {
            string sid = Of(u);
            if (sid.Length > 0 || u == null || !NetworkServer.active) return sid;
            float now = Time.unscaledTime;
            if (now >= _nextRecordRefresh)
            {
                _nextRecordRefresh = now + 1f;
                try { Refresh(); } catch { }
            }
            return Of(u);
        }

        /// <summary>界面上给房主核对用：只露后 4 位。</summary>
        internal static string TailOf(string sid)
        {
            if (string.IsNullOrEmpty(sid) || sid.Length < 4) return "----";
            return sid.Substring(sid.Length - 4);
        }
    }
}
