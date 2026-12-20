using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>连续生成单位和持续过量消息的短时保护。断线与发包排行只作诊断。</summary>
    internal static class AntiBomb
    {
        const float BornWin = 2f;
        const int BornLimit = 20;
        const float BornLongWin = 10f;
        const int BornLongLimit = 60;

        sealed class State
        {
            internal float BornAt;
            internal int BornN;
            internal float BornLongAt;
            internal int BornLongN;

            internal float BlockedUntil;
        }

        static readonly Dictionary<NetworkConnectionToClient, State> _map =
            new Dictionary<NetworkConnectionToClient, State>();

        static float _next;

        internal static int Kicks;
        internal static int BornKicks;
        internal static int PacketKicks;

        internal static void Reset()
        {
            _map.Clear();
            _next = 0f;
            Kicks = 0;
            BornKicks = 0;
            PacketKicks = 0;
        }

        static State Get(NetworkConnectionToClient c)
        {
            State s;
            if (!_map.TryGetValue(c, out s) || (s.BlockedUntil > 0f && Time.unscaledTime >= s.BlockedUntil))
            {
                s = new State { BornAt = Time.unscaledTime, BornLongAt = Time.unscaledTime };
                _map[c] = s;
            }
            return s;
        }

        /// <summary>出生包入口调用；返回 false 表示这次已经按炸房处理，调用方直接丢包。</summary>
        internal static bool NoteBorn(NetworkConnectionToClient c, ulong uid)
        {
            if (!Sw.AntiBomb || !Sw.Master) return true;
            if (!NetworkServer.active || c == null || c == NetworkServer.localConnection) return true;
            if (uid == 0UL) return true;

            State s = Get(c);
            if (s.BlockedUntil > Time.unscaledTime) return Sw.Gray;
            float now = Time.unscaledTime;

            if (now - s.BornAt >= BornWin) { s.BornAt = now; s.BornN = 0; }
            s.BornN++;
            if (now - s.BornLongAt >= BornLongWin) { s.BornLongAt = now; s.BornLongN = 0; }
            s.BornLongN++;

            if (s.BornN <= BornLimit && s.BornLongN <= BornLongLimit) return true;

            BornKicks++;
            s.BlockedUntil = now + PacketGuard.DropHold;
            Block(c, uid, "炸房：连续大量生成单位（" + s.BornN + " 个/2 秒，"
                + s.BornLongN + " 个/10 秒）");
            return Sw.Gray;
        }

        internal static void Tick()
        {
            if (!Sw.AntiBomb || !Sw.Master) return;
            if (!NetworkServer.active) return;

            float now = Time.unscaledTime;
            if (now < _next) return;
            _next = now + 1f;

            try
            {
                var conns = NetworkServer.connections;
                if (conns != null)
                {
                    foreach (var kv in conns)
                    {
                        var c = kv.Value;
                        if (c == null || c == NetworkServer.localConnection) continue;

                        State s = Get(c);
                        int rate = PacketGuard.RateOf(c);
                        if (PacketGuard.Sustained(c) && now >= s.BlockedUntil)
                        {
                            PacketKicks++;
                            s.BlockedUntil = now + PacketGuard.DropHold;
                            ulong uid = 0UL;
                            try { uid = Core.UidOf(c); } catch { }
                            Block(c, uid, "炸房：连续大量发包（约 " + rate + " 条/秒）");
                        }
                    }
                }

            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 反炸房检查异常：" + e.Message);
            }
        }

        /// <summary>1.1.62：炸房只丢包，不再踢出房间、不再拉黑。</summary>
        static void Block(NetworkConnectionToClient c, ulong uid, string why)
        {
            if (Sw.Gray)
            {
                _map.Remove(c);
                Debug.Log("[HardBan] 反炸房（灰度只记录）：" + why);
                return;
            }

            Kicks++;
            Debug.LogWarning("[HardBan] " + why + "，已短时静默该连接（不中断连接，累计 " + Kicks + " 次）");
            try { PacketGuard.DropAll(c); }
            catch (Exception e) { Debug.LogWarning("[HardBan] 转入丢包失败：" + e.Message); }
        }

        internal static void ForgetConnection(NetworkConnectionToClient connection)
        {
            if (connection != null) _map.Remove(connection);
        }
    }
}
