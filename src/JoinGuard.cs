using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 进房容错：外挂用销毁包把玩家单位回收后，Room 的内部字典里会残留 RoleData 为空的引用，
    /// 原生进房遍历玩家列表时对空 RoleData 抛 NullReferenceException，导致全房无法进人。
    /// 每次进房处理前扫描当前房间，剔除坏引用（mPlayers / mPlayerConnections /
    /// mPlayerSeats / mSeatJoinIds / mCacheConnecntion），只动数据、不碰网络设置。
    /// </summary>
    internal static class JoinGuard
    {
        internal static int Cleaned;

        static FieldInfo Field(Type t, string name)
        {
            return t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        }

        internal static void Clean()
        {
            Room room;
            try { room = MonoSingletonT<RoomManager>.Instance.CurrentRoom; }
            catch { return; }
            if (room == null) return;

            Type rt = room.GetType();
            var fPlayers = Field(rt, "mPlayers");
            var fConns = Field(rt, "mPlayerConnections");
            var fReverse = Field(rt, "mPlayerUIDByConnection");
            var fSeats = Field(rt, "mPlayerSeats");
            var fJoinIds = Field(rt, "mSeatJoinIds");
            var fCache = Field(rt, "mCacheConnecntion");
            if (fPlayers == null || !typeof(IDictionary).IsAssignableFrom(fPlayers.FieldType)) return;

            var players = fPlayers.GetValue(room) as IDictionary;
            if (players == null) return;

            // 直接枚举 IDictionary：其 IDictionaryEnumerator 的 Current 是 DictionaryEntry。
            // 不能用 new ArrayList(players) 再 foreach(DictionaryEntry)——Dictionary 的 CopyTo
            // 往 object[] 里装的是装箱 KeyValuePair 而非 DictionaryEntry，unbox 会抛 InvalidCast。
            // 本循环只读、只收集坏键到独立列表，不改字典，可直接枚举。
            List<ulong> bad = null;
            foreach (DictionaryEntry e in players)
            {
                // 键类型不符（非 ulong）直接跳过，不做硬转换
                if (!(e.Key is ulong)) continue;
                ulong pid = (ulong)e.Key;
                Unit u = e.Value as Unit;
                if (u == null || u.GetData<RoleData>() == null)
                {
                    if (bad == null) bad = new List<ulong>();
                    bad.Add(pid);
                }
            }
            if (bad == null) return;

            IDictionary conns = DictOrNull(fConns, room);
            IDictionary reverse = DictOrNull(fReverse, room);
            IDictionary seats = DictOrNull(fSeats, room);
            IDictionary joinIds = DictOrNull(fJoinIds, room);
            IList cache = (fCache != null && typeof(IList).IsAssignableFrom(fCache.FieldType))
                ? fCache.GetValue(room) as IList : null;

            foreach (ulong pid in bad)
            {
                int seat = -1;
                if (seats != null && seats.Contains(pid) && seats[pid] is int)
                {
                    seat = (int)seats[pid];
                    seats.Remove(pid);
                }
                var stale = conns?[pid] as NetworkConnectionToClient;
                players.Remove(pid);
                conns?.Remove(pid);
                if (seat >= 0) joinIds?.Remove(seat);

                // mCacheConnecntion 也包含还在等待进房的正常连接，只清本条已失效的映射。
                if (stale != null && !ConnectionAlive(conns, stale))
                {
                    if (reverse != null && reverse[stale] is ulong mapped && mapped == pid)
                        reverse.Remove(stale);
                    cache?.Remove(stale);
                }
                Cleaned++;
                Debug.LogWarning("[HardBan] 进房容错：已剔除坏玩家引用 UID " + pid
                    + "（累计 " + Cleaned + " 个）");
            }
        }

        static IDictionary DictOrNull(FieldInfo f, Room room)
        {
            if (f == null || !typeof(IDictionary).IsAssignableFrom(f.FieldType)) return null;
            return f.GetValue(room) as IDictionary;
        }

        static bool ConnectionAlive(IDictionary conns, NetworkConnectionToClient c)
        {
            foreach (DictionaryEntry e in conns)
            {
                if (ReferenceEquals(e.Value, c)) return true;
            }
            return false;
        }
    }
}
