using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 服务器保留原生学生 NPC 和行为树。远端投影共用该 NPC 的位置和生命周期。
    /// 不登记房员，不占真人名额，不给投影绑定 Steam 账号。
    /// </summary>
    internal static partial class AiDecoy
    {
        static readonly string[] Names = {
            "林小舟", "陈雨桐", "周子墨", "许安然", "沈嘉树", "唐可欣", "李想", "陈晨", "王乐", "赵琪",
            "刘洋", "周舟", "林悦", "徐安", "孙可", "吴桐", "郑一", "何欢", "郭宁", "高远",
            "罗欣", "梁辰", "宋佳", "唐宇", "张梓涵", "王雨萱", "李思远", "刘子轩", "陈嘉怡", "杨浩然",
            "黄诗涵", "赵宇航", "吴佳琪", "徐子豪", "孙梦瑶", "马俊杰", "朱雨欣", "胡明轩", "郭子涵", "何欣怡",
            "高梓豪", "林诗雅", "罗天宇", "郑雨萌", "梁子谦", "谢欣妍", "宋子豪", "唐雨琪", "韩梓萱", "曹俊熙",
            "许佳宁", "邓子墨", "冯雨彤", "曾浩然", "彭思琪", "吕子轩", "苏梦洁", "蒋宇轩", "蔡欣怡", "贾子涵",
            "丁雨泽", "魏佳琪", "薛子豪", "叶诗涵", "阎俊宇", "余欣悦", "潘子轩", "杜雨萱", "戴浩然", "夏思远",
            "钟雨桐", "汪子豪", "田佳怡", "任宇轩", "姜梦琪", "范子涵", "方雨欣", "石俊杰", "姚佳宁", "谭子豪",
            "廖诗琪", "邹宇轩", "熊雨萱", "金梓涵", "陆浩然", "郝思琪", "孔佳怡", "白子轩", "崔雨桐", "康俊宇",
            "毛欣怡", "邱子涵", "秦雨泽", "江佳琪", "史子豪", "顾雨萱", "侯思远", "邵宇轩", "孟佳怡", "龙雨欣",
            "万子涵", "段俊杰"
        };

        internal const int MaxSeats = 64;
        const int StudentId = 2001, NativeNpcId = 2002;
        static readonly System.Random Rng = new System.Random();
        static readonly Dictionary<ulong, Actor> Units = new Dictionary<ulong, Actor>();
        static readonly HashSet<int> Reserved = new HashSet<int>();
        static readonly HashSet<string> TakenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static readonly List<ulong> Stale = new List<ulong>();
        static Harmony _h;
        static FieldInfo _entries, _creating, _lastJoin;
        static StudentNPCManager _manager;
        static Room _room;
        static int _planned;
        static float _nextCheck, _nextPose, _logAt;
        static bool _installed, _allowNew;
        [ThreadStatic] static Attempt _pending;

        sealed class Actor
        {
            internal ulong Id;
            internal Unit Unit;
            internal int Seat;
            internal uint Join;
            internal UnitDataNet Data;
            internal bool IgnoreBefore, Moving, HasPose;
            internal Vector3 LastPosition, LastRotation;
            internal uint Sequence;
            internal float Pulse;
        }

        sealed class Attempt
        {
            internal Attempt Parent;
            internal Room Room;
            internal Vector3 Position;
            internal ulong Id;
            internal int Seat;
            internal uint Join;
            internal bool Assigned, Held, Finished;
            internal StudentNpcBorn_S2C Message;
        }

        internal static int Count => Units.Count;
        internal static int TargetCount => Math.Max(_planned, Units.Count);
        internal static int RealCount => RealRoomPlayerCount(_room);
        internal static bool Ready => _installed && AiCaptureGuard.Ready && NetCull.Ready;
        internal static string LastError = "";
        internal static string Status
        {
            get
            {
                if (!Ready) return "组件未就绪，使用普通 NPC";
                if (Count > 0 && (!Sw.Master || !Sw.AiDecoy)) return "已停用新增，本轮投影随 NPC 退场";
                if (!Sw.AiDecoy) return "已关闭";
                if (!HostGate.IsHost) return "等待开房";
                if (!Sw.Master) return "等待开启检测";
                if (Count == 0) return "等待下一批学生 NPC";
                return Count + " 个投影  ·  " + ViewerCount + " 个远端";
            }
        }

        internal static bool IsDecoy(ulong uid)
        {
            return uid != 0 && Units.TryGetValue(uid, out var actor) && Matches(actor);
        }

        static bool Matches(Actor actor)
        {
            Unit u = actor.Unit;
            if (u == null || u.isPlayer || u.UID != actor.Id) return false;
            var mapped = Core.UnitOf(actor.Id);
            return mapped == null || ReferenceEquals(mapped, u);
        }

        static Room CurrentRoom()
        {
            return MonoSingletonT<RoomManager>.IsSingletonActive() ? MonoSingletonT<RoomManager>.Instance.CurrentRoom : null;
        }

        static void Warn(string detail, Exception error = null)
        {
            LastError = error == null ? detail : detail + " " + error.Message;
            if (Time.unscaledTime < _logAt) return;
            _logAt = Time.unscaledTime + 8f;
            Debug.LogWarning("[HardBan] 投影 " + LastError);
        }

        internal static void Install()
        {
            if (_h != null) return;
            try
            {
                _h = new Harmony("wce.hardban.aidecoy");
                _entries = AccessTools.Field(typeof(StudentNPCManager), "npcEntries");
                _creating = AccessTools.Field(typeof(StudentNPCManager), "isCreating");
                _lastJoin = AccessTools.Field(typeof(Room), "mLastJoinId");
                if (_entries == null || _creating == null || _creating.FieldType != typeof(bool)
                    || _lastJoin == null || _lastJoin.FieldType != typeof(uint) || _lastJoin.IsInitOnly)
                    throw new MissingFieldException("StudentNPCManager");
                foreach (var type in new[] { typeof(CreateNpcsPatch), typeof(SpawnCountPatch),
                    typeof(SpawnNpcPatch), typeof(UnitDataPatch), typeof(NpcPosePatch), typeof(SeatTargetPatch) })
                {
                    var result = _h.CreateClassProcessor(type).Patch();
                    if (result == null || result.Count == 0) throw new MissingMethodException(type.Name);
                }
                MethodInfo broadcast = null;
                foreach (var m in typeof(RoomManager).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (m.Name != "BroadcastToAllExceptHost" || !m.IsGenericMethodDefinition) continue;
                    var p = m.GetParameters();
                    if (p.Length == 2 && p[1].ParameterType == typeof(int)) { broadcast = m; break; }
                }
                if (broadcast == null) throw new MissingMethodException("BroadcastToAllExceptHost");
                _h.Patch(broadcast.MakeGenericMethod(typeof(StudentNpcBorn_S2C)),
                    prefix: new HarmonyMethod(typeof(AiDecoy), nameof(BeforeNpcBorn)));
                _h.Patch(broadcast.MakeGenericMethod(typeof(UnitBornMessageResponse_S2C)),
                    prefix: new HarmonyMethod(typeof(AiDecoy), nameof(BeforeUnitBorn)));
                _installed = true;
                Debug.Log("[HardBan] 防透视投影已安装，保留原生 NPC 和真人同步");
            }
            catch (Exception e) { Warn("安装失败，使用原生 NPC", e); }
        }

        static bool ClassOpen()
        {
            if (!MonoSingletonT<ClassroomManager>.IsSingletonActive()) return false;
            var cm = MonoSingletonT<ClassroomManager>.Instance;
            return cm != null && (cm.curState == EClassroomState.Prepare || cm.curState == EClassroomState.Classing);
        }

        static bool InBatch()
        {
            return _manager != null && _creating != null && (bool)_creating.GetValue(_manager);
        }

        static bool CanStart()
        {
            return Ready && Sw.AiDecoy && Sw.Master && NetworkServer.active && HostGate.IsHost;
        }

        internal static void Tick()
        {
            if (_room == null) return;
            try
            {
                var current = CurrentRoom();
                if (!NetworkServer.active || !ReferenceEquals(_room, current)) { ClearTracking(false); return; }
                if (!ClassOpen()) { ClearTracking(true); return; }

                // 同一 UID 回收后，游戏不接受把它重新生成为原生实体。
                // 关闭时立即停止新投影，已出生的对象随原生 NPC 自然退场。
                if (!Sw.AiDecoy || !Sw.MasterWanted) _allowNew = false;
                float now = Time.unscaledTime;
                if (now >= _nextCheck)
                {
                    _nextCheck = now + 0.5f;
                    if (_manager != null && !InBatch()) { _planned = Units.Count; _manager = null; }
                    Stale.Clear();
                    foreach (var item in Units)
                    {
                        var a = item.Value;
                        if (!Matches(a) || !a.Unit.isActived || a.Unit.backNextFrame || a.Unit.IsDead) Stale.Add(item.Key);
                    }
                    foreach (ulong id in Stale) Retire(Units[id], true);
                    if (Units.Count > 0) RefreshViewers();
                    else if (_manager == null) ClearTracking(false);
                }
                if (Units.Count > 0 && now >= _nextPose)
                {
                    _nextPose = now + 0.1f;
                    SyncProjectionPoses(now);
                }
            }
            catch (Exception e) { Warn("刷新失败", e); }
        }

        static void Retire(Actor actor, bool notify)
        {
            var u = actor.Unit;
            var mapped = Core.UnitOf(actor.Id);
            bool replaced = mapped != null && (!ReferenceEquals(mapped, u) || mapped.isPlayer);
            if (notify && !replaced && ReferenceEquals(CurrentRoom(), _room)
                && !_room.GetPlayers().ContainsKey(actor.Id))
            {
                ReleaseProjection(actor);
                if (u != null && !u.isPlayer && u.UID == actor.Id)
                    u.ignoreJoinRoomInit = actor.IgnoreBefore;
            }
            Reserved.Remove(actor.Seat);
            Units.Remove(actor.Id);
            _planned = Math.Max(Units.Count, _planned - 1);
        }

        static void ClearTracking(bool notify)
        {
            if (notify)
            {
                Stale.Clear();
                Stale.AddRange(Units.Keys);
                foreach (var id in Stale) Retire(Units[id], true);
            }
            Units.Clear();
            Reserved.Clear();
            TakenNames.Clear();
            Stale.Clear();
            ResetViewers();
            _pending = null;
            _manager = null;
            _room = null;
            _planned = 0;
            _allowNew = false;
            _nextCheck = _nextPose = 0;
        }

        internal static void ResetSession()
        {
            ClearTracking(false);
        }

        internal static int DesiredCount(int nativeCount, int maxPlayers, int playerLimit)
        {
            return Math.Max(0, Math.Min(nativeCount, MaxSeats));
        }

        // 游戏 1.3.0 的房规和平台房间容量都读取 Room.MaxPlayers。投影不应改写这个上限。
        // 在主线程沿用原生的递增序号分配器，只消耗一个唯一序号，不登记房员、座位或语音。
        static bool ReserveJoin(Room room, out uint join, out ulong uid)
        {
            join = 0;
            uid = 0;
            if (room == null || room.RoomID < 0 || _lastJoin == null) return false;
            uint last = (uint)_lastJoin.GetValue(room);
            if (!UnitUID.TryNextJoinId(ref last, out join) || join == 0) return false;
            uid = UnitUID.Compose(join, 1u);
            if (uid == 0 || Units.ContainsKey(uid) || Core.UnitOf(uid) != null || room.GetPlayers().ContainsKey(uid)) return false;
            _lastJoin.SetValue(room, last);
            return true;
        }

        [HarmonyPatch(typeof(StudentNPCManager), "CreateNPCsAsync")]
        static class CreateNpcsPatch
        {
            static void Prefix(StudentNPCManager __instance, IList<StudentNPCSpawner> spawners)
            {
                try
                {
                    if (!Ready || !NetworkServer.active || !Sw.MasterWanted || !Sw.AiDecoy || !ClassOpen()
                        || spawners == null || spawners.Count == 0) return;
                    var current = CurrentRoom();
                    if (current == null) return;
                    if ((bool)_creating.GetValue(__instance)) return;
                    var entries = _entries.GetValue(__instance) as System.Collections.ICollection;
                    if (entries == null || entries.Count != 0) return;
                    ClearTracking(ReferenceEquals(current, _room));
                    _room = current;
                    _manager = __instance;
                    _allowNew = true;
                    LastError = "";
                    foreach (var p in current.GetPlayers().Values)
                        if (p != null && p.isPlayer) TakenNames.Add(p.GetPlayerUnitName() ?? "");
                }
                catch (Exception e) { Warn("批次初始化失败", e); }
            }
        }

        [HarmonyPatch(typeof(StudentNPCSpawner), "SpawnCount", MethodType.Getter)]
        static class SpawnCountPatch
        {
            static void Postfix(int __result)
            {
                // 原生提供多少就生成多少。清洁教室走另一条数量路径，按实际出生累计。
                if (!_allowNew || _room == null) return;
                _planned = Math.Max(_planned, DesiredCount(__result, _room.MaxPlayers, _room.PlayerLimit));
            }
        }

        [HarmonyPatch(typeof(StudentNPCManager), "SpawnStudentNpc")]
        static class SpawnNpcPatch
        {
            static void Prefix(Vector3 position, out Attempt __state)
            {
                __state = new Attempt { Parent = _pending, Position = position, Seat = -1 };
                _pending = __state;
                try
                {
                    if (!CanStart() || !_allowNew || !InBatch() || !ClassOpen() || _room == null
                        || !ReferenceEquals(CurrentRoom(), _room) || _room.MaxPlayers > int.MaxValue - MaxSeats
                        || Units.Count >= MaxSeats || __state.Parent != null) return;
                    for (int slot = 0; slot < MaxSeats; slot++)
                    {
                        int seat = _room.MaxPlayers + slot;
                        if (Reserved.Contains(seat)) continue;
                        if (!ReserveJoin(_room, out var join, out var uid)) break;
                        __state.Room = _room;
                        __state.Id = uid;
                        __state.Seat = seat;
                        __state.Join = join;
                        return;
                    }
                    Warn("无法分配独立序号，保留普通 NPC");
                }
                catch (Exception e) { Warn("分配座位失败，保留普通 NPC", e); }
            }

            static void Postfix(Unit __result, Attempt __state)
            {
                if (__state == null || __state.Finished) return;
                __state.Finished = true;
                _pending = __state.Parent;
                if (!__state.Held || __result == null || __result.UID != __state.Id
                    || !ReferenceEquals(CurrentRoom(), __state.Room)) return;
                try
                {
                    if (!CanStart() || !_allowNew || __result.isPlayer || __result.ID != NativeNpcId
                        || !ReferenceEquals(_room, __state.Room) || !ClassOpen()) return;
                    var role = __result.GetData<RoleData>();
                    if (role == null) return;
                    var a = new Actor
                    {
                        Unit = __result, Id = __state.Id, Join = __state.Join, Seat = __state.Seat,
                        Data = MakeProjection(__result, role.NetData, __state.Position),
                        IgnoreBefore = __result.ignoreJoinRoomInit,
                        Pulse = Time.unscaledTime + 2f + (__state.Seat % 20) * 0.1f
                    };
                    __result.ignoreJoinRoomInit = true;
                    Units.Add(a.Id, a);
                    Reserved.Add(a.Seat);
                    _planned = Math.Max(Units.Count, _planned);
                    _nextCheck = 0;
                    RefreshViewers();
                }
                catch (Exception e) { Warn("创建投影失败", e); }
                finally
                {
                    // 已保留的出生消息只在当前 NPC 未转换时原样归还一次。
                    if (!Units.ContainsKey(__state.Id) && !__result.isPlayer && __result.UID == __state.Id)
                        RestoreNative(__state);
                }
            }

            static Exception Finalizer(Exception __exception, Attempt __state)
            {
                if (__state != null && !__state.Finished && ReferenceEquals(_pending, __state))
                    _pending = __state.Parent;
                return __exception;
            }
        }

        static void RestoreNative(Attempt pending)
        {
            try
            {
                if (pending.Room != null && ReferenceEquals(CurrentRoom(), pending.Room) && NetworkServer.active)
                    MonoSingletonT<RoomManager>.Instance.BroadcastToAllExceptHost(pending.Message);
            }
            catch (Exception e) { Warn("恢复原生出生消息失败", e); }
        }

        [HarmonyPatch(typeof(UnitManager), "CreateUnitNetData")]
        static class UnitDataPatch
        {
            static void Prefix(int id, Vector3 pos, ref ulong uid, bool syncMsg, bool fromPool)
            {
                var p = _pending;
                if (p == null || p.Id == 0 || p.Assigned || id != NativeNpcId || uid != 0
                    || syncMsg || !fromPool || !pos.Equals(p.Position)) return;
                p.Assigned = true;
                uid = p.Id;
            }
        }

        static bool BeforeNpcBorn(StudentNpcBorn_S2C message)
        {
            if (message.UnitUID == 0) return true;
            var p = _pending;
            if (p != null && p.Assigned && p.Id == message.UnitUID && ReferenceEquals(p.Room, _room))
            {
                if (p.Held) return false;
                p.Message = message;
                p.Held = true;
                return false;
            }
            return !IsDecoy(message.UnitUID);
        }

        static bool BeforeUnitBorn(UnitBornMessageResponse_S2C message)
        {
            return !IsDecoy(message.unitUID);
        }

        static string NextName()
        {
            int start = Rng.Next(Names.Length);
            for (int i = 0; i < Names.Length; i++)
            {
                var n = Names[(start + i) % Names.Length];
                if (TakenNames.Add(n)) return n;
            }
            return "同学" + (Units.Count + 1);
        }

        static UnitDataNet MakeProjection(Unit npc, UnitDataNet original, Vector3 spawnPos)
        {
            Vector3 pos = spawnPos;
            // 使用游戏实际的远端学生类型。房主始终保留 2002 原生 NPC。
            var data = MonoSingletonT<UnitManager>.Instance.CreateUnitNetData(StudentId, pos, npc.Rotation,
                null, npc.UID, false, false);
            data.BodyMeshIndex = original.BodyMeshIndex >= 1 && original.BodyMeshIndex <= 4
                ? original.BodyMeshIndex : Rng.Next(1, 5);
            data.Name = NextName();
            data.SteamID = 0;
            data.UnitCurState = original.UnitCurState;
            data.FromPool = false;
            data.IsInteraction = true;
            return data;
        }

        [HarmonyPatch(typeof(Room), "BroadcastNpcPose")]
        static class NpcPosePatch
        {
            static bool Prefix(SyncTransformComponet sync)
            {
                return sync == null || sync.owner == null || !IsDecoy(sync.owner.UID);
            }
        }

        [HarmonyPatch(typeof(StudentNPCComponent), "SetTargetSeat")]
        static class SeatTargetPatch
        {
            static void Postfix(StudentNPCComponent __instance, ChairComponent chair)
            {
                try
                {
                    var owner = __instance?.owner;
                    if (owner == null || chair == null || !IsDecoy(owner.UID)) return;
                    SendDirectPose(owner, true, null);
                }
                catch (Exception e) { Warn("座位姿态刷新失败", e); }
            }
        }

        internal static int RealRoomPlayerCount(Room room)
        {
            if (room == null) return 0;
            int count = 0;
            foreach (var pair in room.GetPlayers())
                if (pair.Value != null && pair.Value.isPlayer && !IsDecoy(pair.Key)) count++;
            return count;
        }
    }
}
