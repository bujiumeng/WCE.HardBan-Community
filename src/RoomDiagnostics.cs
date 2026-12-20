using System;
using System.Collections.Generic;
using HarmonyLib;
using Mirror;
using UnityEngine;
using FrameClock = System.Diagnostics.Stopwatch;

namespace WceHardBan
{
    // 每帧仅更新数字。进房、断线和长帧写入游戏本地日志，不采集名字或账号。
    internal static class RoomDiagnostics
    {
        struct Evidence
        {
            internal float At;
            internal bool Teacher, HasRole, Leave, Kicked, HasError;
            internal TransportError Error;
            internal string Stage;
        }

        static readonly Dictionary<NetworkConnectionToClient, Evidence> Events =
            new Dictionary<NetworkConnectionToClient, Evidence>();
        static readonly List<NetworkConnectionToClient> Old = new List<NetworkConnectionToClient>();
        static Harmony _hooks;
        static float _elapsed, _lastJoin, _samplePeak, _nextSpike, _nextPrune;
        static int _frames, _sampleSlow, _sampleJoin;
        static bool _joined;
        internal static float JoinMs { get; private set; }
        internal static float PeakMs { get; private set; }
        internal static float JoinPeakMs { get; private set; }
        internal static int Slow { get; private set; }
        internal static int Joins { get; private set; }
        internal static string LastExit { get; private set; } = "";
        internal static string TeacherExit { get; private set; } = "";

        internal static void Install()
        {
            if (_hooks != null) return;
            _hooks = new Harmony("wce.hardban.localdiagnostics");
            Hook(typeof(RoomMessageHandler), "OnJoinRoomRequest", nameof(JoinStart), nameof(JoinEnd));
            Hook(typeof(RoomMessageHandler), "OnLeaveRoomRequest", nameof(Leave));
            Hook(typeof(NetManager), "OnServerError", nameof(Error));
        }

        static void Hook(Type type, string method, string prefix, string postfix = null)
        {
            try
            {
                var target = AccessTools.DeclaredMethod(type, method);
                if (target == null) throw new MissingMethodException(method);
                _hooks.Patch(target, prefix: new HarmonyMethod(typeof(RoomDiagnostics), prefix),
                    postfix: postfix == null ? null : new HarmonyMethod(typeof(RoomDiagnostics), postfix));
            }
            catch (Exception ex) { Debug.LogWarning("[HardBan] 本房诊断跳过 " + method + " " + ex.GetType().Name); }
        }

        static bool Remote(NetworkConnectionToClient conn) => conn != null && NetworkServer.active &&
            !ReferenceEquals(conn, NetworkServer.localConnection);

        static void JoinStart(out long __state) { __state = FrameClock.GetTimestamp(); }
        static void JoinEnd(NetworkConnectionToClient __0, long __state)
        {
            try
            {
                long ticks = FrameClock.GetTimestamp() - __state;
                if (!Remote(__0) || __state == 0 || Core.UidOf(__0) == 0) return;
                _joined = true;
                _lastJoin = Time.unscaledTime;
                Joins++;
                _sampleJoin++;
                JoinMs = (float)(ticks * 1000.0 / FrameClock.Frequency);
                Debug.Log("[HardBan] 进房处理 " + JoinMs.ToString("F1") + " 毫秒，阶段 " + Stage()
                    + "，当前远端连接 " + (NetworkServer.connections?.Count ?? 0));
            }
            catch { }
        }

        static string Stage()
        {
            try
            {
                if (!MonoSingletonT<ClassroomManager>.IsSingletonActive()) return "阶段未知";
                switch (MonoSingletonT<ClassroomManager>.Instance.curState)
                {
                    case EClassroomState.BeforeClass: return "课前";
                    case EClassroomState.Prepare: return "准备中";
                    case EClassroomState.Classing: return "上课中";
                    case EClassroomState.ClassFinish: return "结算";
                }
            }
            catch { }
            return "阶段未知";
        }

        static Evidence Recent(NetworkConnectionToClient c)
        {
            float t = Time.unscaledTime;
            if (!Events.TryGetValue(c, out Evidence e) || t < e.At || t-e.At > 12f) e = default;
            if (!e.HasRole)
            {
                Unit actor = Core.UnitOf(Core.UidOf(c));
                if (actor != null && actor.isPlayer) { e.HasRole = true; e.Teacher = actor.IsTeacher; }
            }
            if (string.IsNullOrEmpty(e.Stage)) e.Stage = Stage();
            e.At = t;
            return e;
        }

        static void Leave(NetworkConnectionToClient __0, LeaveRoom_C2S __1)
        {
            try
            {
                if (!Remote(__0) || __1.UID == 0 || Core.UidOf(__0) != __1.UID) return;
                Evidence e = Recent(__0);
                e.Leave = true;
                Events[__0] = e;
                Debug.Log("[HardBan] 收到本人退房请求，" + Role(e) + "，" + e.Stage);
            }
            catch { }
        }

        static void Error(NetworkConnectionToClient __0, TransportError __1)
        {
            try
            {
                if (!Remote(__0)) return;
                Evidence e = Recent(__0);
                e.HasError = true;
                e.Error = __1;
                Events[__0] = e;
            }
            catch { }
        }

        internal static void KickRequested(NetworkConnectionToClient c)
        {
            try
            {
                if (!Remote(c)) return;
                Evidence e = Recent(c);
                e.Kicked = true;
                Events[c] = e;
            }
            catch { }
        }

        static string Role(Evidence e) => !e.HasRole ? "连接" : e.Teacher ? "老师" : "学生";

        internal static void Disconnect(NetworkConnectionToClient c)
        {
            try
            {
                if (!Remote(c)) return;
                Evidence e = Recent(c);
                string reason = e.Kicked ? "模组请求踢出" : e.Leave ? "收到本人退房请求" :
                    e.HasError ? (e.Error == TransportError.Timeout ? "连接超时" : "传输层报告 " + e.Error) :
                    "断开，原因未确认";
                string stage = Stage();
                LastExit = Role(e) + " · " + (e.Stage == stage ? stage : e.Stage + " → " + stage) + " · " + reason;
                if (e.Teacher) TeacherExit = LastExit;
                Debug.Log("[HardBan] 连接结束 " + LastExit);
            }
            catch { }
            finally { if (c != null) Events.Remove(c); }
        }

        internal static void Tick()
        {
            if (!NetworkServer.active || !HostGate.IsHost) return;
            float now = Time.unscaledTime;
            float dt = Time.unscaledDeltaTime;
            if (dt <= 0 || float.IsInfinity(dt) || float.IsNaN(dt)) return;
            float ms = dt * 1000f;
            if (ms > PeakMs) PeakMs = ms;
            if (ms > _samplePeak) _samplePeak = ms;
            bool joining = _joined && now >= _lastJoin && now - _lastJoin <= 3f;
            if (joining && ms > JoinPeakMs) JoinPeakMs = ms;
            if (ms >= 100f)
            {
                Slow++;
                _sampleSlow++;
                if (now >= _nextSpike)
                {
                    _nextSpike = now+5f;
                    Debug.Log("[HardBan] 长帧 " + ms.ToString("F0") + " 毫秒，阶段 " + Stage()
                        + "，近 3 秒有进房 " + joining + "，已过滤不完整消息 " + PacketGuard.Incomplete);
                }
            }
            if (Events.Count != 0 && now >= _nextPrune)
            {
                _nextPrune = now+4f;
                Old.Clear();
                foreach (var pair in Events)
                    if (now < pair.Value.At || now-pair.Value.At > 12f) Old.Add(pair.Key);
                foreach (var key in Old) Events.Remove(key);
                Old.Clear();
            }
            _elapsed += dt;
            _frames++;
            if (_elapsed < 30f) return;
            Debug.Log("[HardBan] 性能采样：平均FPS=" + (_frames / _elapsed).ToString("F1")
                + "，最长帧=" + _samplePeak.ToString("F0") + "ms，长帧=" + _sampleSlow
                + "，进房=" + _sampleJoin + "，AI=" + AiDecoy.Count + "，真人列表=" + Core.RoomPlayerCount()
                + "，Mono已用=" + UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong()/1048576 + "MB"
                + "，本房不完整消息=" + PacketGuard.Incomplete + "，本房暂缓松绑=" + FlowGuard.RemoteReleases);
            _frames = _sampleSlow = _sampleJoin = 0;
            _elapsed = _samplePeak = 0f;
        }

        internal static void ResetSession()
        {
            Events.Clear();
            Old.Clear();
            LastExit = TeacherExit = "";
            PeakMs = JoinMs = JoinPeakMs = _elapsed = _samplePeak = _lastJoin = _nextSpike = _nextPrune = 0f;
            Joins = Slow = _frames = _sampleSlow = _sampleJoin = 0;
            _joined = false;
        }
    }
}
