using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 老师位守卫。
    ///
    /// 原生开局按铃时由 ClassroomManager.AssignClassTeacher 随机抽老师：
    /// 候选是房间内所有 isPlayer && isActived && !IsDead 的单位，ClassTeacherCount 默认 1。
    /// 已绑木桩的拉黑玩家依旧在这个候选池里，一旦被抽中，PillarGuard 会立刻把他转回学生，
    /// 这局就没有老师了。客户端自己点“选老师”那条路有 Detect.BeforeIdentify 拦截，
    /// 但主机强制分配走 OnForceChangeIndentifyMessageRequest，完全绕开它。
    ///
    /// 处理：
    /// 1) AddRandomTeachers 前缀把拉黑（白名单除外）从候选里剔掉，源头不让抽中；
    /// 2) PillarGuard 转学生前确认还有别的老师，没有就先补位：优先非拉黑学生，其次房主；
    /// 3) 整局状态切到结算 / 回大厅时给全房 2.5 秒传送豁免，系统把大家传去走廊时不回拉。
    /// </summary>
    internal static class TeacherGuard
    {
        const float StateGrace = 1.5f;
        static Harmony _h;
        static float _lastStateLog;

        /// <summary>1.0.20：解控（全房身份互换）期间置真，避免中途「没有老师」被判成需要补位。</summary>
        internal static bool Suspend;

        internal static int Filtered;
        internal static int Promoted;

        internal static void Install()
        {
            if (_h != null) return;
            try
            {
                var add = FindStatic("AddRandomTeachers", 3);
                var apply = typeof(ClassroomManager).GetMethod("ApplyClassroomState",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (add == null) Debug.LogWarning("[HardBan] 找不到 ClassroomManager.AddRandomTeachers，老师候选过滤未挂");
                if (apply == null) Debug.LogWarning("[HardBan] 找不到 ClassroomManager.ApplyClassroomState，整局传送豁免未挂");

                _h = new Harmony("wce.hardban.teacher");
                if (add != null)
                    _h.Patch(add, prefix: new HarmonyMethod(typeof(TeacherGuard).GetMethod(
                        "PrefixAddRandomTeachers", BindingFlags.Static | BindingFlags.NonPublic)));
                if (apply != null)
                    _h.Patch(apply, postfix: new HarmonyMethod(typeof(TeacherGuard).GetMethod(
                        "PostfixApplyClassroomState", BindingFlags.Static | BindingFlags.NonPublic)));
                Debug.Log("[HardBan] 老师位守卫：候选过滤 " + (add != null) + " / 整局传送豁免 " + (apply != null));
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 老师位守卫挂载失败：" + e.Message); }
        }

        static MethodInfo FindStatic(string name, int argc)
        {
            foreach (var m in typeof(ClassroomManager).GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (m.Name != name) continue;
                if (m.GetParameters().Length == argc) return m;
            }
            return null;
        }

        /// <summary>候选池剔除拉黑玩家：拉黑者不参与老师抽取，正常玩家人数够时老师照样抽满。</summary>
        static void PrefixAddRandomTeachers(ref List<Unit> __0)
        {
            try
            {
                if (__0 == null || __0.Count == 0) return;
                if (!Sw.Master || Suspend) return;

                ulong self = Core.SelfUid();
                int cut = __0.RemoveAll(delegate (Unit u)
                {
                    if (u == null || !u.isPlayer) return false;
                    // 1.0.22：房主永远不参与随机抽老师，只有他自己主动选老师才算
                    if (self != 0UL && u.UID == self) return true;
                    if (!Core.IsBanned(u)) return false;
                    return !Whitelist.Is(u);
                });
                if (cut <= 0) return;
                Filtered += cut;
                Debug.Log("[HardBan] 开局候选剔除拉黑/房主 " + cut + " 人（累计 " + Filtered + "）");
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 老师候选过滤异常：" + e.Message); }
        }

        /// <summary>结算 / 回大厅：全房会被系统传送到走廊，给位置守卫一段豁免，避免被拉回原地。</summary>
        static void PostfixApplyClassroomState(EClassroomState __0)
        {
            try
            {
                if (__0 != EClassroomState.ClassFinish && __0 != EClassroomState.BeforeClass) return;
                Core.BeginTeleportGrace(StateGrace);
                float now = Time.unscaledTime;
                if (now - _lastStateLog < 2f) return;
                _lastStateLog = now;
                Debug.Log("[HardBan] 整局切换 " + __0 + "：全房传送豁免 " + StateGrace.ToString("F1") + " 秒");
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 整局传送豁免异常：" + e.Message); }
        }

        /// <summary>房间里除 except 之外还有没有活跃老师。</summary>
        internal static bool HasOtherTeacher(Unit except)
        {
            try
            {
                var pl = Core.PlayerList();
                if (pl == null) return false;
                foreach (var u in pl)
                {
                    if (u == null || ReferenceEquals(u, except)) continue;
                    if (!u.isPlayer || !u.isActived || u.IsDead) continue;
                    if (u.IsTeacher) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 现在是不是需要老师位的阶段：只有准备阶段（Prepare）和上课中（Classing）。
        /// 没开局（BeforeClass，大厅/自由漫游）和结算（ClassFinish）都不需要老师，
        /// 这时老师违规被转学生不补位，等真正开局时由原生 AddRandomTeachers 重新抽。
        /// </summary>
        internal static bool NeedTeacherSlot()
        {
            try
            {
                var cm = MonoSingletonT<ClassroomManager>.Instance;
                if (cm == null) return false;
                return cm.curState == EClassroomState.Prepare || cm.curState == EClassroomState.Classing;
            }
            catch { return false; }
        }

        /// <summary>
        /// 保证老师位不空：先找一个非拉黑学生顶上，没有就让房主当老师。
        /// 返回是否已经有别的老师（false 表示补位也失败，调用方不要转掉当前老师）。
        /// </summary>
        internal static bool EnsureTeacher(Unit bannedTeacher)
        {
            if (Suspend) return true;
            // 1.1.62：没开局不补位。以前在任何状态都会抽一个学生升老师，
            // 结果大厅里老师一违规，房间就凭空多出一个老师，开局时身份还对不上。
            if (!NeedTeacherSlot()) return true;
            if (HasOtherTeacher(bannedTeacher)) return true;

            Unit pick = null;
            try
            {
                var pl = Core.PlayerList();
                if (pl != null)
                {
                    foreach (var u in pl)
                    {
                        if (u == null || ReferenceEquals(u, bannedTeacher)) continue;
                        if (!u.isPlayer || !u.isActived || u.IsDead) continue;
                        if (!u.IsStudent) continue;
                        if (u.UID == Core.SelfUid()) continue;   // 1.0.22：房主不当老师
                        if (Core.IsBanned(u) && !Whitelist.Is(u)) continue;
                        if (PillarGuard.IsBoundPublic(u)) continue;
                        pick = u;
                        break;
                    }
                }
            }
            catch { }

            // 1.0.22：房主明确不代课。没有别的学生可补就保持现状（返回 false，调用方不转掉当前老师）
            if (pick == null) return false;

            try
            {
                var rm = MonoSingletonT<RoomManager>.Instance;

                // 1.1.78：先把讲台出生点算出来，再让游戏用 overridePos 直接创建新老师。
                // 旧写法先用学生旧坐标创建单位、随后再 PushTeleport，准备阶段新单位
                // 和传送包会抢时序：老师客户端停在教室中央，服务端已经在讲台，位置
                // 守卫再把客户端上报当成 9 米跳变拉回讲台，表现就是老师一直不能动。
                int floor = Core.RoomFloor();
                if (floor <= 0) floor = Core.FloorOf(pick);
                Vector3 tp = default(Vector3);
                float yw = 0f;
                bool hasSpawn = floor > 0 && Core.TeacherSpawnOf(floor, out tp, out yw);
                // 1.2.01：讲台坐标必须落在地面上。配表楼层错位时，硬用讲台会把新老师
                // 创建到地图外，表现就是“老师莫名被传送出地图”。这种情况保留学生原位。
                if (hasSpawn && !HasGroundBelow(tp))
                {
                    hasSpawn = false;
                    Debug.LogWarning("[HardBan] 第 " + floor + " 层讲台坐标不在地面上，补位老师改为保留原位");
                }
                Vector3 oldPos = pick.transform != null ? pick.transform.position : default(Vector3);
                Vector3 oldRot = pick.transform != null ? pick.transform.eulerAngles : default(Vector3);

                Unit nu = rm.GetRoomMessageHandler().ChangePlayerIdentifyOnServer(
                    pick, true, hasSpawn ? tp : default(Vector3), 1001, false);
                if (nu == null) return false;
                Promoted++;

                if (nu.transform != null && !HasGroundBelow(nu.transform.position))
                {
                    Core.PushTeleport(nu, oldPos, oldRot.y, floor > 0 ? floor : Core.FloorOf(nu));
                    Core.NoteServerTeleport(nu.UID);
                    Debug.LogWarning("[HardBan] 补位老师创建后不在地面上，已拉回原位置");
                }

                if (hasSpawn)
                {
                    Core.NoteServerTeleport(nu.UID);
                    Core.BeginGrace(nu.UID, 2f);
                    Debug.Log("[HardBan] 补位老师已按第 " + floor + " 层讲台出生点创建："
                        + Core.NameOf(pick) + "（" + tp.x.ToString("F1") + ", "
                        + tp.z.ToString("F1") + "）");
                }
                else
                {
                    Debug.LogWarning("[HardBan] 补位老师没拿到第 " + floor + " 层讲台出生点，保留原位");
                }

                bool isHost = false;
                try { isHost = pick.UID == Core.SelfUid(); } catch { }
                Debug.Log("[HardBan] 老师位空缺，已补位：" + Core.NameOf(pick) + (isHost ? "（房主）" : "") + " → 新单位 " + nu.UID);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 老师补位失败：" + e.Message);
                return false;
            }
        }
        /// <summary>1.2.01：坐标下方必须有场景地面，否则视为地图外。</summary>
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


