using System;
using System.Collections.Generic;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.2.01：一键刷新当前场景。
    ///
    /// 1.2.00 的房间场景走 LeaveLevelSceneResponse，而原生 OnLeaveLevelSceneResponse
    /// 写死了 ChangeScene(2001)。当前房间不是 2001 时就会黑屏，这是“刷新后地图全黑”
    /// 的直接原因。现在统一走 EnterLevelSceneResponse + 当前 SceneID，房间和关卡都能
    /// 原地重载，不再硬编码 2001。
    ///
    /// 场景重载时游戏会销毁并重建玩家单位，原生的 ApplyLevelPlayerInitData 又发生在
    /// ChangeScene 之前，位置会被新出生点覆盖。因此刷新前先拍位置快照，等场景加载完、
    /// CreatePlayersComplete 重新置真后再用服务端权威传送把每个人放回原位置。
    /// 老师位置如果落在地图外（向下找不到任何地面），回退到本层讲台出生点。
    /// </summary>
    internal static class MapRefresh
    {
        internal static int Count;
        internal static bool IsRefreshing { get { return _active; } }
        static float _nextAt;
        static float _startedAt;
        static float _checkAt;
        static bool _active;
        static Room _room;
        static int _roomId;
        static int _expectedScene;
        static string _expectedName;

        sealed class SavedPlayer
        {
            internal ulong Uid;
            internal object Connection;
            internal string Pid;
            internal Vector3 Pos;
            internal Vector3 Rot;
            internal int Floor;
            internal bool Teacher;
        }

        static readonly Dictionary<string, SavedPlayer> Saved = new Dictionary<string, SavedPlayer>();

        internal static bool Run(out string message)
        {
            message = "";
            try
            {
                if (!HostGate.CanToggleMaster || !MonoSingletonT<NetManager>.Instance.IsHost())
                {
                    message = "只有房主端可以刷新地图";
                    return false;
                }
                var sm = MonoSingletonT<SceneManager>.Instance;
                var rm = MonoSingletonT<RoomManager>.Instance;
                if (sm == null || rm == null || rm.CurrentRoom == null || !rm.CreatePlayersComplete)
                {
                    message = "房间还没准备好，等玩家单位全部生成后再刷新";
                    return false;
                }
                if (sm.IsChangingScene)
                {
                    message = "正在切换场景，等加载完再刷新";
                    return false;
                }
                if (IdentityRefresh.Busy) { message = "正在恢复角色身份，完成后才可刷新地图"; return false; }
                if (_active || Time.unscaledTime < _nextAt)
                {
                    message = "刷新过于频繁，请等几秒";
                    return false;
                }
                var scene = sm.CurrentScene;
                if (scene == null || scene.SceneData.ID <= 0 || scene.SceneKind == ESceneKind.Login)
                {
                    message = "当前不在房间或关卡场景，不能刷新";
                    return false;
                }

                _expectedScene = scene.SceneData.ID;
                _expectedName = scene.SceneData.Name;
                _room = rm.CurrentRoom;
                _roomId = _room.RoomID;
                _active = true;
                _startedAt = Time.unscaledTime;
                _checkAt = Time.unscaledTime + 0.5f;

                // 刷新前拍快照：场景重载会重建单位，UID 可能变化，优先用 PlayerID 对齐。
                Saved.Clear();
                foreach (var u in rm.CurrentRoom.GetPlayers().Values)
                {
                    if (u == null || !u.isPlayer || AiDecoy.IsDecoy(u.UID) || !u.isActived) continue;
                    var sp = new SavedPlayer();
                    sp.Uid = u.UID;
                    sp.Pid = Core.PlayerIdOf(u);
                    sp.Connection = rm.GetConnectByPlayerUID(u.UID);
                    if (string.IsNullOrEmpty(sp.Pid) && sp.Connection == null) continue;
                    sp.Pos = u.transform.position;
                    sp.Rot = u.transform.eulerAngles;
                    if (!Finite(sp.Pos) || !Finite(sp.Rot)) continue;
                    sp.Floor = Core.FloorOf(u);
                    try { sp.Teacher = u.IsTeacher; } catch { sp.Teacher = false; }
                    string key = !string.IsNullOrEmpty(sp.Pid) ? sp.Pid : ("u:" + sp.Uid);
                    Saved[key] = sp;
                }

                // 刷新期间清掉旧锚点，避免拿上一张图的坐标把老师/学生拉回地图外。
                Core.BeginTeleportGrace(18f);
                Core.BeginRoundGrace(6f, "地图刷新");
                Core.ResetPoseBaselines();
                try { AnchorGuard.ClearAll(); } catch { }

                SendEnter(rm, _expectedScene);

                Count++;
                _nextAt = Time.unscaledTime + 12f;
                message = "已下发全房刷新：" + _expectedName + "（场景 ID " + _expectedScene
                    + "）· 加载后恢复当前位置";
                return true;
            }
            catch (Exception e)
            {
                Cancel();
                message = "刷新失败：" + e.Message;
                return false;
            }
        }

        /// <summary>统一用 EnterLevelSceneResponse，传入当前真实场景 ID，不再走死写 2001 的 Leave。</summary>
        static void SendEnter(RoomManager rm, int sceneId)
        {
            var resp = default(EnterLevelSceneResponse);
            resp.SceneID = sceneId;
            var list = new List<LevelPlayerInitData>();
            foreach (var u in rm.CurrentRoom.GetPlayers().Values)
            {
                if (u == null || !u.isPlayer || AiDecoy.IsDecoy(u.UID)) continue;
                var item = default(LevelPlayerInitData);
                item.UID = u.UID;
                item.Position = u.transform.position;
                item.Rotation = u.transform.eulerAngles;
                if (!Finite(item.Position) || !Finite(item.Rotation)) continue;
                list.Add(item);
            }
            resp.PlayerInitData = list;
            rm.GetRoomMessageHandler().OnEnterLevelSceneResponse(resp);
            rm.BroadcastToAllExceptHost(resp);
        }

        /// <summary>场景加载完成后恢复位置；失败/超时就停，不再反复重载。</summary>
        static bool Finite(Vector3 pos)
        {
            return !float.IsNaN(pos.x) && !float.IsInfinity(pos.x)
                && !float.IsNaN(pos.y) && !float.IsInfinity(pos.y)
                && !float.IsNaN(pos.z) && !float.IsInfinity(pos.z);
        }

        static void Cancel()
        {
            _active = false;
            _room = null;
            Saved.Clear();
        }

        internal static void ResetSession() { Cancel(); _nextAt = 0f; }

        internal static void Tick()
        {
            if (!_active || Time.unscaledTime < _checkAt) return;
            _checkAt = Time.unscaledTime + 0.5f;
            try
            {
                var rm = MonoSingletonT<RoomManager>.Instance;
                if (rm == null || _room == null || !ReferenceEquals(_room, rm.CurrentRoom)
                    || _room.RoomID != _roomId || !MonoSingletonT<NetManager>.Instance.IsHost())
                { Cancel(); return; }
                if (Time.unscaledTime - _startedAt > 20f)
                {
                    Cancel();
                    Debug.LogWarning("[HardBan] 地图刷新等待超时，已放弃旧位置");
                    return;
                }
                var sm = MonoSingletonT<SceneManager>.Instance;
                if (sm == null || sm.IsChangingScene || sm.CurrentScene == null) return;
                int current = sm.CurrentScene.SceneData.ID;
                if (current <= 0) return;
                if (current != _expectedScene)
                {
                    Cancel();
                    Debug.LogWarning("[HardBan] 已切换到其他地图，不再重载或恢复上一张地图");
                    return;
                }
                if (!rm.CreatePlayersComplete || !HostGate.CanToggleMaster) return;
                RestorePositions(rm);
                Cancel();
            }
            catch (Exception e)
            {
                Cancel();
                Debug.LogWarning("[HardBan] 地图刷新恢复位置异常：" + e.Message);
            }
        }

        static void RestorePositions(RoomManager rm)
        {
            Core.ResetPoseBaselines();
            int moved = 0;
            foreach (var u in rm.CurrentRoom.GetPlayers().Values)
            {
                if (u == null || !u.isPlayer || !u.isActived) continue;
                string pid = Core.PlayerIdOf(u);
                SavedPlayer sp = null;
                if (!string.IsNullOrEmpty(pid)) Saved.TryGetValue(pid, out sp);
                if (sp == null) Saved.TryGetValue("u:" + u.UID, out sp);
                if (sp == null || AiDecoy.IsDecoy(u.UID) || u.IsTeacher != sp.Teacher) continue;
                if (string.IsNullOrEmpty(sp.Pid) && (sp.Connection == null ||
                    !ReferenceEquals(sp.Connection, rm.GetConnectByPlayerUID(u.UID)))) continue;

                Vector3 pos = sp.Pos;
                float yaw = sp.Rot.y;
                int floor = sp.Floor;

                // 老师如果落在场景外，回退到当前楼层讲台；普通玩家即使取不到地面也保留原快照。
                if (sp.Teacher && !HasGroundBelow(pos))
                {
                    Vector3 tp;
                    float ty;
                    int tf = floor > 0 ? floor : Core.RoomFloor();
                    if (tf > 0 && Core.TeacherSpawnOf(tf, out tp, out ty))
                    {
                        pos = tp;
                        yaw = ty;
                        floor = tf;
                        Debug.LogWarning("[HardBan] 地图刷新：老师原位置在地图外，已回退到第 " + tf + " 层讲台");
                    }
                }

                Core.PushTeleport(u, pos, yaw, floor);
                Core.NoteServerTeleport(u.UID);
                Core.BeginGrace(u.UID, 2f);
                moved++;
            }

            Core.BeginTeleportGrace(4f);
            Debug.Log("[HardBan] 地图刷新完成：场景 " + _expectedScene + "，已恢复 " + moved + " 人位置");
        }

        static bool HasGroundBelow(Vector3 pos)
        {
            if (float.IsNaN(pos.x) || float.IsNaN(pos.y) || float.IsNaN(pos.z)) return false;
            if (pos.y < -100f || pos.y > 10000f) return false;
            try
            {
                RaycastHit hit;
                return Physics.Raycast(pos + Vector3.up * 20f, Vector3.down, out hit, 80f,
                    ~0, QueryTriggerInteraction.Ignore);
            }
            catch { return true; }
        }
    }
}
