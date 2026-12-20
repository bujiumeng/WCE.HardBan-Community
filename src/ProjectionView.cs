using System;
using System.Collections.Generic;
using UnityEngine;
using Mirror;

namespace WceHardBan
{
    internal static partial class AiDecoy
    {
        // 一条连接可以落后于别的连接。出生、名字、首个可靠位置按投影独立记录。
        sealed class Receipt
        {
            internal bool Born, Native, Anchored;
            internal bool? NamedForTeacher;
        }

        sealed class Viewer
        {
            internal NetworkConnectionToClient Link;
            internal ulong Id;
            internal Unit Player;
            internal bool Teacher, Active;
            internal readonly Dictionary<ulong, Receipt> Seen = new Dictionary<ulong, Receipt>();
        }

        static readonly Dictionary<NetworkConnectionToClient, Viewer> Viewers =
            new Dictionary<NetworkConnectionToClient, Viewer>();
        static readonly List<Viewer> Recipients = new List<Viewer>();
        static readonly List<NetworkConnectionToClient> Gone = new List<NetworkConnectionToClient>();
        internal static int ViewerCount => Recipients.Count;

        internal static void ForgetConnection(NetworkConnectionToClient connection)
        {
            if (connection == null || !Viewers.TryGetValue(connection, out var viewer)) return;
            viewer.Active = false;
            Viewers.Remove(connection);
            _nextCheck = 0;
        }

        static void ResetViewers()
        {
            Viewers.Clear();
            Gone.Clear();
            Recipients.Clear();
        }

        internal static bool IsTeacherViewer(Unit u)
        {
            return u != null && u.isPlayer && u.IsTeacher && !u.IsDead;
        }

        internal static void NoteRoleChanged() { _nextCheck = 0; }

        static bool Live(Viewer v)
        {
            if (!v.Active || v.Link == null || v.Link == NetworkServer.localConnection || !v.Link.isReady
                || v.Player == null || v.Player.UID != v.Id || !v.Player.isPlayer || !v.Player.isActived
                || v.Player.IsDead || _room == null || !ReferenceEquals(_room.GetConnectByPlayerUID(v.Id), v.Link)) return false;
            return _room.GetPlayers().TryGetValue(v.Id, out var player) && ReferenceEquals(player, v.Player);
        }

        static void RefreshViewers()
        {
            var room = _room;
            if (room == null || !NetworkServer.active || !ReferenceEquals(CurrentRoom(), room)) return;
            var roster = room.GetPlayers();
            if (roster == null) return;
            Recipients.Clear();
            Gone.Clear();
            foreach (var v in Viewers.Values) v.Active = false;
            foreach (var pair in roster)
            {
                var u = pair.Value;
                if (u == null || !u.isPlayer || u.UID != pair.Key) continue;
                var conn = room.GetConnectByPlayerUID(pair.Key);
                if (conn == null || conn == NetworkServer.localConnection) continue;
                if (!Viewers.TryGetValue(conn, out var v) || v.Id != pair.Key)
                {
                    v = new Viewer { Id = pair.Key, Link = conn };
                    Viewers[conn] = v;
                }
                if (!ReferenceEquals(v.Player, u) || !conn.isReady || !u.isActived || u.IsDead)
                    foreach (var r in v.Seen.Values) r.Anchored = false;
                v.Player = u;
                v.Teacher = IsTeacherViewer(u);
                v.Active = true;
                if (conn.isReady && u.isActived && !u.IsDead) Recipients.Add(v);
            }
            foreach (var pair in Viewers) if (!pair.Value.Active) Gone.Add(pair.Key);
            foreach (var connection in Gone) Viewers.Remove(connection);

            // 补齐中途加入者，分批加载模型，避免同一帧创建几十个对象。
            bool newProjection = _allowNew && CanStart();
            for (int i = 0; i < Recipients.Count; i++)
            {
                var viewer = Recipients[i];
                if (!Live(viewer)) continue;
                int budget = 8;
                foreach (var a in Units.Values)
                {
                    if (!Matches(a) || !a.Unit.isActived || a.Unit.IsDead || a.Unit.backNextFrame) continue;
                    if (!viewer.Seen.TryGetValue(a.Id, out var receipt))
                    {
                        receipt = new Receipt();
                        viewer.Seen[a.Id] = receipt;
                    }
                    if (!receipt.Born && budget <= 0)
                    {
                        _nextCheck = Mathf.Min(_nextCheck, Time.unscaledTime + 0.15f);
                        continue;
                    }
                    if (receipt.Born && receipt.Anchored && (receipt.Native || receipt.NamedForTeacher == viewer.Teacher)) continue;
                    try
                    {
                        if (!receipt.Born)
                        {
                            bool native = !newProjection;
                            SendBirth(viewer, a, native);
                            receipt.Native = native;
                            receipt.Born = true;
                            budget--;
                        }
                        if (!receipt.Native && receipt.NamedForTeacher != viewer.Teacher)
                        {
                            viewer.Link.Send(new SetNameResponse_S2C { UID = a.Id, Name = viewer.Teacher ? a.Data.Name : "" });
                            receipt.NamedForTeacher = viewer.Teacher;
                        }
                        if (!receipt.Anchored) SendDirectPose(a.Unit, true, viewer.Link);
                    }
                    catch (Exception e) { Warn("待补发学生投影", e); }
                }
            }
        }

        static void SendBirth(Viewer viewer, Actor actor, bool native)
        {
            var u = actor.Unit;
            var data = actor.Data;
            if (!actor.HasPose)
            {
                actor.HasPose = true;
                actor.LastPosition = u.Position;
                actor.LastRotation = u.Rotation;
            }
            if (native)
            {
                viewer.Link.Send(new StudentNpcBorn_S2C {
                    UnitUID = actor.Id, Position = u.Position, Rotation = u.Rotation, BodyMeshIndex = data.BodyMeshIndex
                });
                return;
            }
            // 中途加入者以 NPC 的当前位置为准。走廊初始点仍保留在 BornPosition。
            data.Position = u.Position;
            data.Rotation = u.Rotation;
            data.UnitCurState = u.CurState();
            if (!viewer.Teacher) data.Name = "";
            var info = new RoomPlayerInfo
            {
                NetData = data, SeatIndex = actor.Seat, JoinId = actor.Join,
                AutoSyncUIDOffset = UnitManager.UNIT_UID_INSTANCE_AUTOSYNC,
                dissonanceUUID = "", currentFloor = MonoSingletonT<ClassroomManager>.Instance.currentFloor
            };
            viewer.Link.Send(new OtherPlayerComing_S2C { RoomPlayerInfo = info });
        }

        static void ReleaseProjection(Actor a)
        {
            // 已出局的查看者也可能持有投影，回收时按实际接收记录而非当前视角清理。
            var receivers = new List<Viewer>(Viewers.Values);
            for (int i = 0; i < receivers.Count; i++)
            {
                var v = receivers[i];
                if (!v.Seen.TryGetValue(a.Id, out var r) || !r.Born || !v.Link.isReady
                    || v.Link == NetworkServer.localConnection || !ReferenceEquals(v.Link, _room.GetConnectByPlayerUID(v.Id))) continue;
                try
                {
                    if (r.Native) v.Link.Send(new UnitDestroyMessageResponse_S2C { unitUID = a.Id });
                    else v.Link.Send(new LeaveRoom_S2C { UID = a.Id, IsHost = false });
                }
                catch (Exception e) { Warn("远端投影清理失败", e); }
            }
            foreach (var v in Viewers.Values) v.Seen.Remove(a.Id);
        }

        static void SendDirectPose(Unit unit, bool forceCritical, NetworkConnectionToClient onlyConn = null, bool checkedViewers = false)
        {
            if (!NetworkServer.active || _room == null || !ReferenceEquals(_room, CurrentRoom()) || unit == null
                || !unit.isActived || unit.IsDead || unit.backNextFrame || !Units.TryGetValue(unit.UID, out var actor)
                || !ReferenceEquals(actor.Unit, unit) || !Matches(actor)) return;
            if (++actor.Sequence == 0) ++actor.Sequence;
            var msg = new SyncTransform_S2C
            {
                UnitUID = actor.Id, Sequence = actor.Sequence, PoseEpoch = 1,
                ServerTick = (int)NetRuntime.GetServerTick(), ServerTime = NetworkTime.localTime,
                Position = unit.Position, Rotation = unit.Rotation, RigidVelocity = Vector3.zero,
                IsCritical = forceCritical
            };
            if (onlyConn != null)
            {
                if (Viewers.TryGetValue(onlyConn, out var single) && Live(single))
                    WritePose(single, actor, msg);
                return;
            }
            for (int i = 0; i < Recipients.Count; i++)
            {
                var v = Recipients[i];
                if (!v.Active || !v.Link.isReady || v.Link == NetworkServer.localConnection || !v.Player.isActived
                    || v.Player.IsDead || v.Player.UID != v.Id) continue;
                if (!checkedViewers && !Live(v)) continue;
                WritePose(v, actor, msg);
            }
        }

        static void WritePose(Viewer viewer, Actor actor, SyncTransform_S2C msg)
        {
            if (!viewer.Seen.TryGetValue(actor.Id, out var r) || !r.Born || (!msg.IsCritical && !r.Anchored)) return;
            msg.UnitID = (uint)(r.Native ? NativeNpcId : actor.Data.ID);
            try
            {
                // 与游戏一致，首帧、停稳和周期校准走可靠通道，连续运动只发送最新值。
                viewer.Link.Send(msg, msg.IsCritical ? Channels.Reliable : Channels.Unreliable);
                if (msg.IsCritical) r.Anchored = true;
            }
            catch (Exception e)
            {
                r.Anchored = false;
                Warn("姿态暂时无法发送", e);
            }
        }

        static void SyncProjectionPoses(float now)
        {
            if (Recipients.Count == 0) return;
            for (int i = 0; i < Recipients.Count; i++)
            {
                var v = Recipients[i];
                if (Live(v)) continue;
                v.Active = false;
                _nextCheck = 0;
            }
            foreach (var a in Units.Values)
            {
                var u = a.Unit;
                if (!Matches(a) || !u.isActived || u.IsDead || u.backNextFrame) continue;
                Vector3 pos = u.Position, rot = u.Rotation;
                if (!a.HasPose)
                {
                    a.HasPose = true;
                    a.LastPosition = pos;
                    a.LastRotation = rot;
                    continue;
                }
                bool moved = (a.LastPosition - pos).sqrMagnitude > 0.0004f
                    || Quaternion.Angle(Quaternion.Euler(a.LastRotation), Quaternion.Euler(rot)) > 1f;
                bool pulse = now >= a.Pulse;
                bool stop = a.Moving && !moved;
                if (!moved && !stop && !pulse) continue;
                SendDirectPose(u, stop || pulse, null, true);
                if (pulse) a.Pulse = now + 4f;
                a.Moving = moved;
                a.LastPosition = pos;
                a.LastRotation = rot;
            }
        }

        internal static bool ShareState(UnitStateMessageResponse_S2C message, NetworkConnectionToClient skip, int channel)
        {
            if (!NetworkServer.active || !IsDecoy(message.UnitUID)) return true;
            if (!ReferenceEquals(_room, CurrentRoom())) return true;
            for (int i = 0; i < Recipients.Count; ++i)
            {
                var v = Recipients[i];
                if (v.Link == skip || !Live(v) || !v.Seen.TryGetValue(message.UnitUID, out var r) || !r.Born) continue;
                try { v.Link.Send(message, channel); }
                catch (Exception e) { Warn("学生状态同步失败", e); }
            }
            return false;
        }
    }
}
