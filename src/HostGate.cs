using System;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.1.84：总开关的房主资格锁。
    ///
    /// 只锁客户端，不锁房主。房主判定只用服务端运行态：
    ///   NetworkServer.active
    ///   + NetworkServer.localConnection != null
    ///   + NetManager.IsHost() 且不是 IsClientOnly()
    ///   + NetRuntime.IsServer / IsConnected
    ///
    /// 不再把「连接表非空 / 本地连接已认证/就绪 / 已有 CurrentRoom」当硬条件：
    /// 这些状态在开服、换场、进房瞬间会短暂为空或 false，旧版因此把房主误锁成客户端。
    /// 连续 3 次通过才解锁；服务端停止或确认是客户端立即锁死。
    /// 房间/连接/场景变化立即重验，常规检查每 0.25 秒一次。
    /// </summary>
    internal static class HostGate
    {
        const float FastCheck = 0.25f;
        const int NeedStreak = 3;

        static bool _host;
        static bool _locked = true;
        static int _pos;
        static int _checks;
        static int _fails;
        static float _nextFast;
        static bool _forced = true;

        static bool _lastActive;
        static string _lastRoom = "";
        static int _lastLocalId = -1;
        static object _lastLocalRef;

        static string _why = "启动待验证";
        static bool _lastLoggedLock = true;
        static string _lastLoggedWhy = "";

        internal static bool IsHost
        {
            get { Ensure(); return _host; }
        }

        internal static bool Locked
        {
            get { Ensure(); return _locked; }
        }

        internal static bool CanToggleMaster
        {
            get { Ensure(); return _host && !_locked; }
        }

        internal static string Why
        {
            get { Ensure(); return _why; }
        }

        /// <summary>锁定块上的短标签：客户端锁定 / 开服/验证中 / 等待开房。</summary>
        internal static string LockTag
        {
            get
            {
                Ensure();
                if (HostIntegrity.Compromised) return "外挂锁定";
                if (_host) return "房主可用";

                bool clientOnly = false;
                try
                {
                    var nm = MonoSingletonT<NetManager>.IsSingletonActive()
                        ? MonoSingletonT<NetManager>.Instance
                        : null;
                    clientOnly = nm != null && nm.IsClientOnly();
                }
                catch { }

                if (clientOnly) return "客户端锁定";

                bool active = false;
                try { active = NetworkServer.active; } catch { }
                if (active && SafeLocal() != null) return "验证中";
                return "等待开房";
            }
        }

        internal static int Checks { get { return _checks; } }
        internal static int Fails { get { return _fails; } }

        static bool SafeActive()
        {
            try { return NetworkServer.active; }
            catch { return false; }
        }

        static NetworkConnectionToClient SafeLocal()
        {
            try { return NetworkServer.localConnection; }
            catch { return null; }
        }

        internal static void Ensure()
        {
            // 先做最便宜的硬失败：服务端不在了，不等到定时器，当前帧直接锁死。
            if (!SafeActive())
            {
                LockNow(IsClientOnlySafe() ? "客户端（无服务端）" : "服务端未启动");
                return;
            }
            if (_forced || Time.unscaledTime >= _nextFast) Tick();
        }

        static bool IsClientOnlySafe()
        {
            try
            {
                var nm = MonoSingletonT<NetManager>.IsSingletonActive()
                    ? MonoSingletonT<NetManager>.Instance
                    : null;
                return nm != null && nm.IsClientOnly();
            }
            catch { return false; }
        }

        static void LockNow(string why)
        {
            _host = false;
            _locked = true;
            _pos = 0;
            _why = why;
            if (_locked != _lastLoggedLock || !string.Equals(_why, _lastLoggedWhy, StringComparison.Ordinal))
            {
                _lastLoggedLock = true;
                _lastLoggedWhy = _why;
                Debug.Log("[HardBan] 总开关房主锁：锁死 · " + _why);
            }
        }

        internal static void Tick()
        {
            float now = Time.unscaledTime;
            bool changed = Transition();

            if (!changed && !_forced && now < _nextFast) return;

            _nextFast = now + FastCheck;
            if (changed)
            {
                _pos = 0;
                _host = false;
                _locked = true;
                _why = "房间/连接变化，重新验证";
            }

            // 同一帧的定时复验和常规检查共用一次结果，不能凑两次连续通过。
            Evaluate();

            _forced = false;
        }

        internal static void Force(string why)
        {
            _forced = true;
            _pos = 0;
            _host = false;
            _locked = true;
            _why = why;
            _nextFast = 0f;
            Tick();
        }

        static bool Transition()
        {
            bool changed = false;
            try
            {
                bool active = NetworkServer.active;
                if (active != _lastActive) { changed = true; _lastActive = active; }

                var nm = MonoSingletonT<NetManager>.IsSingletonActive()
                    ? MonoSingletonT<NetManager>.Instance
                    : null;
                string room = nm != null ? nm.UOSRoomCode : "";
                if (!string.Equals(room, _lastRoom, StringComparison.Ordinal))
                {
                    changed = true;
                    _lastRoom = room;
                }

                var local = NetworkServer.localConnection;
                int lid = local != null ? local.connectionId : -1;
                if (lid != _lastLocalId) { changed = true; _lastLocalId = lid; }
                if (!ReferenceEquals(local, _lastLocalRef))
                {
                    changed = true;
                    _lastLocalRef = local;
                }
            }
            catch
            {
                changed = true;
            }
            return changed;
        }

        static void Evaluate()
        {
            _checks++;
            string fail = null;
            try
            {
                if (HostIntegrity.Compromised)
                {
                    fail = "房主进程完整性失败：" + HostIntegrity.Reason;
                }
                else if (!NetworkServer.active)
                {
                    fail = "服务端未启动";
                }
                else
                {
                    var nm = MonoSingletonT<NetManager>.IsSingletonActive()
                        ? MonoSingletonT<NetManager>.Instance
                        : null;
                    if (nm == null) fail = "NetManager 未激活";
                    else if (nm.IsClientOnly()) fail = "仅客户端";
                    else if (!nm.IsHost()) fail = "非 Host";
                    else
                    {
                        // 主机的本机玩家连接是唯一权威落点。连接表、isReady、CurrentRoom
                        // 都可能比它晚一帧出现，不能拿来把房主锁在门外。
                        var local = NetworkServer.localConnection;
                        if (local == null) fail = "无本机房主连接";
                        else if (!NetRuntime.IsConnected) fail = "会话未连接";
                        else if (!NetRuntime.IsServer) fail = "非服务端";
                    }
                }
            }
            catch (Exception e)
            {
                fail = "验证异常：" + e.GetType().Name;
            }

            if (fail == null)
            {
                if (_pos < NeedStreak) _pos++;
                _fails = 0;
                if (_pos >= NeedStreak)
                {
                    _host = true;
                    _locked = false;
                    _why = "房主验证通过（连续 3 次）";
                }
                else
                {
                    // 验证未满 3 次时仍算“待验证”，不要把它写成客户端。
                    _host = false;
                    _locked = true;
                    _why = "房主验证 " + _pos + "/" + NeedStreak;
                }
            }
            else
            {
                _pos = 0;
                _host = false;
                _locked = true;
                _fails++;
                _why = fail;
            }

            // 1.1.84-test：只在锁定状态变化或锁定原因变化时写日志。
            // 旧写法把“连续 N 次通过”也当原因变化，房主稳定在线时每 0.25 秒刷一行。
            bool log = _locked != _lastLoggedLock
                || (_locked && !string.Equals(_why, _lastLoggedWhy, StringComparison.Ordinal));
            if (log)
            {
                _lastLoggedLock = _locked;
                _lastLoggedWhy = _why;
                Debug.Log("[HardBan] 总开关房主锁：" + (_locked ? "锁死" : "解锁") + " · " + _why);
            }
        }
    }
}
