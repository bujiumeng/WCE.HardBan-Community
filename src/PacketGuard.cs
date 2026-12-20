using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 先检查消息完整性。短时集中抵达仅削峰，持续过载才暂时限制对应连接。
    /// 断线统计只用于诊断，不把同时在线、瞬时速率高的玩家直接判为责任人。
    /// </summary>
    internal static class PacketGuard
    {
        const int UnknownLimit = 3;
        const float Window = 10f;

        const int PktPerSec = 150;
        const int PktOverSecs = 3;

        // 1.1.79：传输层全量拦截。已知连接也可能用畸形包刷崩主线程，
        // 这种包在 UnpackAndInvoke 之前就失败，靠 Prefix 里的 DropAll 拦不住。
        const int TransportLimit = 128;     // 原始传输段/秒
        const float TransportWin = 1f;

        const int StormDrop = 3;
        const float StormWin = 2f;
        internal const float DropHold = 8f;   // 1.1.65：刷包只静音 8 秒，之后自动恢复收包

        // 普通消息与危险操作分开计数，保留独立的销毁保护。
        const int DestroyBurstLimit = 16;
        const float DestroyBurstWin = 0.25f;
        const int BurstLimit = 96;
        const float BurstWin = 0.1f;
        const int DestroyBatchBytes = 16384;

        sealed class TransportState
        {
            internal ReceiveWindow Traffic;
            internal NetworkConnectionToClient Peer;
            internal float DropUntil;
        }

        static readonly Dictionary<int, TransportState> TransportStates =
            new Dictionary<int, TransportState>();
        static readonly List<int> PrunedIds = new List<int>();

        internal static int Kicks;
        internal static int FloodKicks;
        internal static int Storms;
        internal static int UnknownDropped;
        internal static int UnknownKicks;
        internal static int TransportDrops;
        internal static int TransportBlocks;
        internal static int FirstWaveDrops;
        internal static int DestroyBursts;
        internal static int Incomplete;
        internal static int ShortBursts;
        static float _nextIssueLog, _nextBurstLog;
        static ushort _destroyId;

        internal static bool Ready;

        static readonly Dictionary<int, UnknownState> Unknown = new Dictionary<int, UnknownState>();
        static float _unknownLogAt;

        sealed class UnknownState
        {
            internal float At;
            internal int N;
            internal bool Kicked;
        }

        internal static int RateOf(NetworkConnectionToClient c)
        {
            if (c == null) return 0;
            State st;
            if (!Map.TryGetValue(c, out st)) return 0;
            return st.Traffic.LastRate(Time.unscaledTime);
        }

        internal static bool Sustained(NetworkConnectionToClient c)
        {
            return c != null && Map.TryGetValue(c, out var st) && !st.DropAll
                && st.Traffic.Consecutive >= 2 && st.Traffic.LastRate(Time.unscaledTime) > PktPerSec;
        }

        static void Rebase(NetworkConnectionToClient c)
        {
            try { AnchorGuard.Forget(Core.UidOf(c)); } catch { }
        }

        internal static void DropAll(NetworkConnectionToClient c)
        {
            if (c == null || ReferenceEquals(c, NetworkServer.localConnection)) return;
            var live = NetworkServer.connections;
            if (live == null || !live.TryGetValue(c.connectionId, out var current) || !ReferenceEquals(current, c)) return;
            float now = Time.unscaledTime;
            float until = now + DropHold;
            Rebase(c);
            State st;
            if (Map.TryGetValue(c, out st))
            {
                st.DropAll = true;
                st.DropUntil = until;
            }
            // 即使还没有进入解包回调，也将限制与当前连接对象绑定。重用编号时不得继承。
            TransportStates[c.connectionId] = new TransportState { Peer=c, DropUntil=until };
        }

        static void PruneTransport(float now)
        {
            var live = NetworkServer.connections;
            PrunedIds.Clear();
            foreach (var pair in TransportStates)
                if (live == null || !live.TryGetValue(pair.Key, out var peer) || !ReferenceEquals(peer, pair.Value.Peer))
                    PrunedIds.Add(pair.Key);
            foreach (int id in PrunedIds) TransportStates.Remove(id);
            PrunedIds.Clear();
            foreach (var pair in Unknown)
                if (now < pair.Value.At || now - pair.Value.At > 4f) PrunedIds.Add(pair.Key);
            foreach (int id in PrunedIds) Unknown.Remove(id);
            PrunedIds.Clear();
        }

        static void PruneMap()
        {
            if (Map.Count == 0) return;
            var live = NetworkServer.connections;
            if (live == null) { Map.Clear(); return; }

            List<NetworkConnectionToClient> dead = null;
            foreach (var kv in Map)
            {
                NetworkConnectionToClient c = kv.Key;
                bool gone = c == null;
                if (!gone)
                {
                    NetworkConnectionToClient cur;
                    gone = !live.TryGetValue(c.connectionId, out cur) || cur != c;
                }
                if (!gone) continue;
                if (dead == null) dead = new List<NetworkConnectionToClient>();
                dead.Add(c);
            }
            if (dead == null) return;
            for (int i = 0; i < dead.Count; i++)
            {
                NetworkConnectionToClient c = dead[i];
                if (c != null) Map.Remove(c);
            }
        }

        sealed class State
        {
            internal float At;
            internal int N;
            internal bool UnknownLogged;
            internal float NextBanCheck;

            internal ReceiveWindow Traffic;
            internal bool DropAll;      // 1.1.62：刷包/炸房只丢包，不再踢人
            internal float DropUntil;  // 1.1.65：DropAll 只持续到该时间点
            internal int ConnId;

            internal float DestroyAt;
            internal int DestroyN;
            internal bool Resume;
        }

        static readonly Dictionary<NetworkConnectionToClient, State> Map =
            new Dictionary<NetworkConnectionToClient, State>();

        static readonly List<KeyValuePair<float, int>> Hist = new List<KeyValuePair<float, int>>();
        static float _nextCheck;
        static bool _stormLogged;
        static float _stormAt;
        static int MissingHandlerDrops;
        static float _missingHandlerLogAt;
        static AccessTools.FieldRef<Dictionary<ushort, NetworkMessageDelegate>> _handlers;
        static FieldInfo _serverHandlers;
        static ushort _syncTransformId;
        static float _nextSyncRestore;

        static Harmony _h;

        internal static void Install()
        {
            if (_h != null) return;
            try
            {
                _h = new Harmony("wce.hardban.packets");
                MethodInfo target = typeof(NetworkServer).GetMethod(
                    "UnpackAndInvoke",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (target == null)
                {
                    Debug.LogWarning("[HardBan] 找不到 NetworkServer.UnpackAndInvoke，破损包守卫未安装");
                    return;
                }
                var prefix = typeof(PacketGuard).GetMethod(nameof(Prefix),
                    BindingFlags.Static | BindingFlags.NonPublic);
                _h.Patch(target, prefix: new HarmonyMethod(prefix));
                Ready = true;
                MessageIntegrity.Boot();
            try
            {
                _serverHandlers = AccessTools.Field(typeof(NetworkServer), "handlers");
                if (_serverHandlers != null)
                    _handlers = AccessTools.StaticFieldRefAccess<Dictionary<ushort, NetworkMessageDelegate>>(_serverHandlers);
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 使用兼容方式查询游戏消息处理器 " + e.GetType().Name); }
            try { _destroyId = NetworkMessages.GetId<UnitDestroyMessageRequest_C2S>(); }
                catch (Exception e) { Debug.LogWarning("[HardBan] 销毁包消息 id 获取失败：" + e.Message); }
                try { _syncTransformId = NetworkMessages.GetId<SyncTransform_C2S>(); }
                catch (Exception e) { Debug.LogWarning("[HardBan] SyncTransform 消息 id 获取失败：" + e.Message); }

                // 1.1.61：未知连接编号的包在 Mirror 入口就丢掉，不再刷原生 HandleData 错误日志。
                MethodInfo onData = typeof(NetworkServer).GetMethod(
                    "OnTransportData",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (onData != null)
                {
                    var onDataPrefix = typeof(PacketGuard).GetMethod(nameof(OnTransportDataPrefix),
                        BindingFlags.Static | BindingFlags.NonPublic);
                    _h.Patch(onData, prefix: new HarmonyMethod(onDataPrefix));
                }
                else Debug.LogWarning("[HardBan] 找不到 NetworkServer.OnTransportData，未知连接包守卫未安装");

                Debug.Log("[HardBan] 破损包守卫已安装：未知消息 " + UnknownLimit
                    + " 条/" + Window.ToString("F0") + " 秒后只丢包；单连接超 " + PktPerSec
                    + " 条/秒连续 " + PktOverSecs + " 秒改为只丢包不踢出；掉线风暴 " + StormDrop
                    + " 人/" + StormWin.ToString("F0") + " 秒记攻击；未知连接包直接丢弃");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 破损包守卫安装失败：" + e.Message);
            }
        }

        static bool HasServerHandler(ushort id)
        {
            try
            {
                var dict = _handlers != null ? _handlers() :
                    _serverHandlers?.GetValue(null) as Dictionary<ushort, NetworkMessageDelegate>;
                return dict == null || dict.ContainsKey(id);
            }
            catch { return true; }
        }

        /// <summary>
        /// 1.2.00：只补回 SyncTransform_C2S，不调用 UnitMessageHandler.RegisterServerMessageHandlers，
        /// 避免连带清空投掷物/无人机状态。换层空窗结束后，位置同步会自动恢复。
        /// </summary>
        static void TryRestoreSyncTransform()
        {
            if (_syncTransformId == 0) return;
            if (Time.unscaledTime < _nextSyncRestore) return;
            _nextSyncRestore = Time.unscaledTime + 0.5f;
            try
            {
                var rm = MonoSingletonT<RoomManager>.Instance;
                var uh = rm == null ? null : rm.GetUnitMessageHandler();
                if (uh == null) return;
                NetworkServer.RegisterHandler<SyncTransform_C2S>(uh.OnSyncTransformRequest);
                Debug.LogWarning("[HardBan] 检测到 SyncTransform_C2S 服务端 handler 缺失，已单独补回；不会清空投掷物/无人机状态。");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 补回 SyncTransform handler 失败：" + e.Message);
            }
        }

        /// <summary>
        /// 1.2.00：Prefix 里主动丢弃一条消息时必须让 UnpackAndInvoke 返回 true。
        /// 否则 Mirror 的 OnTransportData 会把“丢包”当成解包失败，直接 Disconnect，
        /// 表现就是普通玩家在换层/补发/第一次被限速时突然掉线退出。
        /// </summary>
        static bool Dropped(ref bool __result)
        {
            __result = true;
            return false;
        }

        static bool Prefix(NetworkConnectionToClient connection, NetworkReader reader, int channelId, ref bool __result)
        {
            if (connection == null || reader == null) return true;

            // 房主自己的连接不走任何断线守卫。
            try { if (connection == NetworkServer.localConnection) return true; } catch { }


            State st;
            if (!Map.TryGetValue(connection, out st))
            {
                st = new State { At = Time.unscaledTime, ConnId = connection.connectionId };
                Map[connection] = st;
            }

            // 1.1.65：DropAll 是临时静音。到点后恢复处理，否则一次换层突发会让这个连接
            // 永久丢包，表现就是「看不到人，过一会儿直接断开」。
            float now = Time.unscaledTime;
            if (st.DropAll)
            {
                if (now < st.DropUntil) return Dropped(ref __result);
                st.DropAll = false;
                st.UnknownLogged = false;
                st.NextBanCheck = 0f;
                st.N = 0;
                st.Traffic = default;
                st.DestroyN = 0;
                st.DestroyAt = now;
                st.Resume = true;
            }

            if (!MessageIntegrity.ReadHeader(reader, out ushort id))
            {
                Incomplete++;
                if (now >= _nextIssueLog)
                {
                    _nextIssueLog = now + 10f;
                    Debug.LogWarning("[HardBan] 忽略不完整消息，保留连接。本房累计 " + Incomplete + " 条");
                }
                return Dropped(ref __result);
            }

            if (Sw.AggressiveAntiBomb && _destroyId != 0 && id == _destroyId && !MapRefresh.IsRefreshing)
            {
                if (now - st.DestroyAt >= DestroyBurstWin)
                {
                    st.DestroyAt = now;
                    st.DestroyN = 0;
                }
                if (++st.DestroyN > DestroyBurstLimit)
                {
                    DropAll(connection);
                    DestroyBursts++;
                    FloodKicks++;
                    Debug.LogWarning("[HardBan] 销毁消息连续超限，暂时限制该连接。本房累计 " + DestroyBursts + " 次");
                    return Dropped(ref __result);
                }
            }

            bool grace = Core.InTeleportGrace() || Core.InRoundGrace();
            if (grace) st.Traffic = default;
            else
            {
                if (st.Traffic.Observe(now, PktPerSec, PktOverSecs))
                {
                    DropAll(connection);
                    FloodKicks++;
                    Debug.LogWarning("[HardBan] 消息持续超限，暂时限制该连接。累计 " + FloodKicks + " 次");
                    return Dropped(ref __result);
                }

                if (Sw.AggressiveAntiBomb && st.Traffic.BeyondBurst(now, BurstWin, BurstLimit, out bool first, channelId==Channels.Reliable))
                {
                    if (first)
                    {
                        ShortBursts++;
                        st.Resume = true;
                        if (now >= _nextBurstLog)
                        {
                            _nextBurstLog = now + 10f;
                            Debug.LogWarning("[HardBan] 瞬时补发削峰，保留下个时间段的同步。本房累计 " + ShortBursts + " 次");
                        }
                    }
                    return Dropped(ref __result);
                }

                // 已知处罚状态不依赖连接建立时间，不把新加入的正常玩家按处罚对象处理。
                if (st.Traffic.Count > 40 && now >= st.NextBanCheck)
                {
                    st.NextBanCheck = now + .25f;
                    ulong uid = Core.UidOf(connection);
                    if (uid != 0 && Core.IsBannedUid(uid))
                    {
                        DropAll(connection);
                        FloodKicks++;
                        return Dropped(ref __result);
                    }
                }
            }
            if (st.Resume)
            {
                Rebase(connection);
                st.Resume = false;
            }
            try
            {
                Type type;
                if (NetworkMessages.TryResolveMessageType(id, out type))
                {
                    // 1.2.00：消息类型存在、但服务端当前没注册 handler（典型是换层/重开房时
                    // SyncTransform_C2S 的注册空窗），原生 Mirror 会把它当“解包失败”直接断开。
                    // 这里改成静默丢弃，等 handler 恢复后继续正常处理，避免打到中途突然退出。
                    if (!HasServerHandler(id))
                    {
                        MissingHandlerDrops++;
                        if (id == _syncTransformId) TryRestoreSyncTransform();
                        if (now - _missingHandlerLogAt >= 1f)
                        {
                            _missingHandlerLogAt = now;
                            Debug.LogWarning("[HardBan] 消息 " + id + "（" + type.Name
                                + "）当前没有服务端 handler，已静默丢弃，不触发断线（累计 "
                                + MissingHandlerDrops + " 条）");
                        }
                        return Dropped(ref __result);
                    }
                    return true;
                }

                // 未知消息逐条跳过，单独限制日志频率。身份、速率检测不受该标记影响。
                if (now < st.At || now - st.At >= Window) { st.At = now; st.N = 0; st.UnknownLogged = false; }
                if (st.UnknownLogged) return Dropped(ref __result);
                st.N++;

                int limit = UnknownLimit;
                try { if (Core.UidOf(connection) == 0) limit = 1; } catch { }

                if (st.N < limit) return Dropped(ref __result);

                st.UnknownLogged = true;
                Kicks++;
                Debug.LogWarning("[HardBan] 连接 " + st.ConnId + " 未知消息（id " + id
                    + "，" + st.N + " 条/" + Window.ToString("F0") + " 秒），仅跳过未知消息（不踢出，累计 " + Kicks + " 次）");
                return Dropped(ref __result);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 破损包守卫异常：" + e.Message);
            }
            return true;
        }

        /// <summary>1.1.61：未知连接编号的包在 Mirror 入口就丢掉，避免原生每包打一条错误日志。
        /// 1.1.79：已知连接也在这里按原始传输段速率做全量拦截；畸形包不会再进 UnpackAndInvoke。</summary>
        /// <summary>读取 batch 第一条消息的 id，不改变原始数据。</summary>
        static bool TryFirstMessageId(ArraySegment<byte> data, out ushort id)
        {
            id = 0;
            try
            {
                var r = new NetworkReader(data);
                r.ReadDouble(); // Unbatcher: 8 字节远程时间戳
                int len = (int)Compression.DecompressVarUInt(r);
                if (len < 2 || r.Remaining < 2) return false;
                id = r.ReadUShort();
                return true;
            }
            catch { return false; }
        }

        static bool OnTransportDataPrefix(int connectionId, ArraySegment<byte> data, int channelId)
        {
            float now = Time.unscaledTime;

            NetworkConnectionToClient peer = null;
            bool known;
            try
            {
                known = NetworkServer.connections != null && NetworkServer.connections.TryGetValue(connectionId, out peer);
                if (peer != null && ReferenceEquals(peer, NetworkServer.localConnection)) return true;
            }
            catch { return true; }

            known &= peer != null;
            if (known && TransportStates.TryGetValue(connectionId, out var previous))
            {
                if (!ReferenceEquals(previous.Peer, peer)) TransportStates.Remove(connectionId);
                else if (previous.DropUntil > 0f)
                {
                    if (now < previous.DropUntil) { TransportDrops++; return false; }
                    TransportStates.Remove(connectionId);
                    if (!Map.ContainsKey(peer)) Rebase(peer);
                }
            }

            if (!known)
            {
                UnknownState st;
                if (!Unknown.TryGetValue(connectionId, out st))
                {
                    st = new UnknownState { At = now };
                    Unknown[connectionId] = st;
                }
                if (now < st.At || now - st.At > 2f) { st.At = now; st.N = 0; st.Kicked = false; }
                st.N++;

                // 1.1.62：同一未知连接持续刷包只丢包，不再请求中继踢出。
                if (!st.Kicked && st.N >= 20 && connectionId > 0)
                {
                    st.Kicked = true;
                    UnknownKicks++;
                    Debug.LogWarning("[HardBan] 未知连接持续刷包，后续包全部丢弃（不踢出）：连接 "
                        + connectionId + "（累计 " + UnknownKicks + " 次）");
                }

                // 新连接握手时可能先来两三个包，先让原生处理；连续刷才丢。
                if (st.N <= 4) return true;

                UnknownDropped++;
                if (now - _unknownLogAt >= 1f)
                {
                    _unknownLogAt = now;
                    Debug.LogWarning("[HardBan] 未知连接包已丢弃：连接 " + connectionId
                        + " 约 " + st.N + " 条/2秒，累计 " + UnknownDropped);
                }
                return false;
            }

            // 房主自己的本地连接不走全量拦截，避免测试选项/NPC 包被误伤。
            Unknown.Remove(connectionId);
            if (Sw.AggressiveAntiBomb && data.Count >= DestroyBatchBytes && _destroyId != 0 && !MapRefresh.IsRefreshing)
            {
                ushort firstId = 0;
                if (TryFirstMessageId(data, out firstId) && firstId == _destroyId)
                {
                    FirstWaveDrops++;
                    TransportDrops++;
                    Debug.LogWarning("[HardBan] 更激进的反炸房：连接 " + connectionId
                        + " 的销毁包 batch " + data.Count + " 字节，首条即销毁包，整批在解包前丢弃（累计 "
                        + FirstWaveDrops + " 批）");
                    return false;
                }
            }

            // 换层/进局/结算的正常补发期不计速，避免把一次场景载入当成炸房。
            if (!TransportStates.TryGetValue(connectionId, out var ts))
            {
                ts = new TransportState { Peer = peer };
                TransportStates[connectionId] = ts;
            }
            if (Core.InTeleportGrace() || Core.InRoundGrace())
            {
                ts.Traffic = default;
                return true;
            }
            if (ts.Traffic.Observe(now, TransportLimit, PktOverSecs))
            {
                DropAll(peer);
                TransportBlocks++;
                Debug.LogWarning("[HardBan] 传输层持续超限，暂时限制该连接。累计 " + TransportBlocks + " 次");
                return false;
            }
            if (ts.Traffic.BeyondBurst(now, TransportWin, TransportLimit * 2, out bool first, channelId==Channels.Reliable))
            {
                if (first && peer != null && Map.TryGetValue(peer, out var st)) st.Resume = true;
                TransportDrops++;
                return false;
            }
            return true;
        }

        internal static void Tick()
        {
            if (!NetworkServer.active)
            {
                if (Unknown.Count > 0 || Map.Count > 0 || TransportStates.Count > 0) ResetSession();
                return;
            }
            float now = Time.unscaledTime;
            if (now < _nextCheck) return;
            _nextCheck = now + 0.5f;

            int n = 0;
            try
            {
                if (NetworkServer.connections == null) return;
                n = NetworkServer.connections.Count;
            }
            catch { return; }

            PruneMap();
            PruneTransport(now);

            // 1.1.61：房主自己断线时，所有客户端会一起从列表里消失（7 → 0）。
            // 这是断线结果，不是「踢房攻击」的证据；以前会误报一条断线风暴。
            if (n == 0)
            {
                Hist.Clear();
                _stormLogged = false;
                return;
            }

            Hist.Add(new KeyValuePair<float, int>(now, n));
            while (Hist.Count > 0 && now - Hist[0].Key > StormWin) Hist.RemoveAt(0);
            if (Hist.Count < 2) return;

            int max = 0;
            for (int i = 0; i < Hist.Count; i++) if (Hist[i].Value > max) max = Hist[i].Value;
            int drop = max - n;
            if (drop >= StormDrop && !_stormLogged)
            {
                _stormLogged = true;
                _stormAt = now;
                Storms++;
                Debug.LogWarning("[HardBan] 断线风暴：" + StormWin.ToString("F0") + " 秒内掉线 " + drop
                    + " 人（" + max + " → " + n + "），疑似踢房攻击（第 " + Storms + " 次）。当时发包排行："
                    + TopSenders());
            }
            if (_stormLogged && now - _stormAt > 5f) _stormLogged = false;
        }

        static string TopSenders()
        {
            try
            {
                var list = new List<KeyValuePair<int, int>>();
                foreach (var kv in Map)
                {
                    if (kv.Key == null || kv.Key == NetworkServer.localConnection) continue;
                    int rate = RateOf(kv.Key);
                    if (rate <= 0) continue;
                    list.Add(new KeyValuePair<int, int>(rate, kv.Value.ConnId));
                }
                list.Sort((a, b) => b.Key.CompareTo(a.Key));
                string s = "";
                for (int i = 0; i < list.Count && i < 3; i++)
                {
                    if (i > 0) s += "，";
                    s += "连接 " + list[i].Value + "=" + list[i].Key + " 条/秒";
                }
                return s.Length == 0 ? "（无）" : s;
            }
            catch { return "（读取失败）"; }
        }

        internal static void ForgetConnection(NetworkConnectionToClient connection)
        {
            if (connection == null) return;
            Map.Remove(connection);
            int id = connection.connectionId;
            var live = NetworkServer.connections;
            if (live != null && live.TryGetValue(id, out var newer) && !ReferenceEquals(newer, connection)) return;
            TransportStates.Remove(id);
            Unknown.Remove(id);
        }

        internal static void ResetSession()
        {
            Map.Clear();
            TransportStates.Clear();
            PrunedIds.Clear();
            Unknown.Clear();
            Hist.Clear();
            _nextCheck = _stormAt = _unknownLogAt = _nextSyncRestore = 0f;
            _stormLogged = false;
            _nextIssueLog = _nextBurstLog = 0f;
            Incomplete = ShortBursts = DestroyBursts = 0;
            Kicks = FloodKicks = Storms = UnknownDropped = UnknownKicks = 0;
            TransportDrops = TransportBlocks = FirstWaveDrops = MissingHandlerDrops = 0;
            _missingHandlerLogAt = 0f;
        }
    }
}
