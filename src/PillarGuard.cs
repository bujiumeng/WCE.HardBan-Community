using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 拉黑者默认学生 + 开局绑木桩。
    /// 巡检（0.5 秒）：在线拉黑玩家若为教师，走 RoomManager.ChangePlayerIdentifyOnServer
    /// 转学生（PlayerID 保留，连接改挂新单位）；进入上课状态后把学生绑到空闲木桩，
    /// 绑定序列与原生 OnTeacherBindStudentMessageResponse 完全一致。
    /// </summary>
    internal static class PillarGuard
    {
        // 1.4.17：2 秒一次在“老师刚松绑”后会留下最多 2 秒的本地预测窗口，
        // 客户端能走出很远、服务端还停在木桩。收紧到 0.5 秒，发现没绑就立刻补回。
        const float Interval = 0.5f;
        static float _next;
        static float _lastNoPillarLog;

        internal static int Bound;
        internal static int Demoted;
        internal static int Rebound;
        static readonly HashSet<ulong> _boundOnce = new HashSet<ulong>();

        internal static void Forget(ulong uid) { _boundOnce.Remove(uid); }

        internal static void ResetSession() { _boundOnce.Clear(); _next = 0f; }

        internal static void Tick()
        {
            if (Core.InRoundGrace()) return;   // 1.0.2：局开始/结束 5 秒内不跑木桩复核
            if (!NetworkServer.active) return;
            float now = Time.unscaledTime;
            if (now < _next) return;
            _next = now + Interval;
            // 非上课状态视为换局，重新记「第一次绑桩」，免得下一局把正常绑桩当成被松绑
            try
            {
                if (MonoSingletonT<ClassroomManager>.Instance.curState != EClassroomState.Classing && _boundOnce.Count > 0)
                    _boundOnce.Clear();
            }
            catch { }
            Sweep();
        }

        static void Sweep()
        {
            var live = Core.PlayerList();
            if (live == null) return;
            // 快照后再枚举：Demote 会销毁/重建单位并改动 UnitManager.playerList，
            // 直接 foreach 活列表会在枚举途中抛 Collection was modified
            var pl = new List<Unit>(live);

            bool classing;
            try { classing = MonoSingletonT<ClassroomManager>.Instance.curState == EClassroomState.Classing; }
            catch { classing = false; }

            foreach (var u in pl)
            {
                if (u == null || !u.isPlayer || !u.isActived || u.IsDead) continue;
                if (!Core.IsBanned(u)) continue;
                if (Whitelist.Is(u)) continue;

                // 教师身份先转学生：该方法销毁旧单位、创建新单位并把连接改挂新单位，
                // 黑名单按 PlayerID 持续生效，下一轮巡检按新单位继续处理
                bool teacher;
                try { teacher = u.IsTeacher; } catch { teacher = false; }
                if (teacher)
                {
                    Demote(u);
                    continue;
                }

                if (!classing) continue;
                if (IsBound(u)) continue;

                PunishPillarComponent pillar = FindFreePillar();
                if (pillar == null)
                {
                    // 无空闲木桩：该学生仍在拉黑管控中，下一轮（2 秒）继续尝试，节流日志避免刷屏
                    if (Time.unscaledTime - _lastNoPillarLog > 5f)
                    {
                        _lastNoPillarLog = Time.unscaledTime;
                        Debug.LogWarning("[HardBan] 拉黑玩家 " + Core.NameOf(u) + " 暂无空闲木桩，保留管控并持续重试绑桩");
                    }
                    continue;
                }
                if (Bind(u, pillar)) Bound++;
            }
        }

        static void Demote(Unit teacher)
        {
            // 1.9.11：转学生之前先确认转完还有老师（优先合法学生顶上，最后房主顶上）
            if (!TeacherGuard.EnsureTeacher(teacher)) return;
            try
            {
                var rm = MonoSingletonT<RoomManager>.Instance;
                Unit nu = rm.GetRoomMessageHandler().ChangePlayerIdentifyOnServer(teacher, false, default, 1001, false);
                if (nu != null)
                {
                    Demoted++;
                    Debug.Log("[HardBan] 拉黑教师已转学生：" + Core.NameOf(teacher) + " → 新单位 " + nu.UID);
                }
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 教师转学生失败：" + e.Message); }
        }

        /// <summary>给 TeacherGuard 用的公开包装：这个学生是不是正被木桩绑着。</summary>
        internal static bool IsBoundPublic(Unit student) { return IsBound(student); }

        static bool IsBound(Unit student)
        {
            try
            {
                var um = MonoSingletonT<UnitManager>.Instance;
                if (um == null || um.unitsDict == null) return false;
                foreach (var x in um.unitsDict.Values)
                {
                    var p = x?.GetComponent<PunishPillarComponent>();
                    if (p != null && p.BoundStudentUID == student.UID) return true;
                }
            }
            catch { }
            return false;
        }

        static PunishPillarComponent FindFreePillar()
        {
            try
            {
                var um = MonoSingletonT<UnitManager>.Instance;
                if (um == null || um.unitsDict == null) return null;
                foreach (var x in um.unitsDict.Values)
                {
                    if (x == null || !x.isActived) continue;
                    var p = x.GetComponent<PunishPillarComponent>();
                    if (p != null && p.bindStudent == null && p.BoundStudentUID == 0UL) return p;
                }
            }
            catch { }
            return null;
        }

        /// <summary>复现原生 OnTeacherBindStudentMessageResponse 的客户端绑定序列：
        /// releaseFromPillar 清零 → 状态 103 → OnGetCatched → 权威位置 → 木桩登记 → 课堂计数登记。</summary>
        static bool Bind(Unit student, PunishPillarComponent pillar)
        {
            try
            {
                Unit pillarUnit = pillar.owner;
                if (pillarUnit == null) return false;

                // 1.4.17：记录原抓捕者。原生绑桩会先让学生挂到木桩，再释放老师手里的
                // CatchComponent；以前只改服务端 BindStudent，老师客户端还抱着一个“幽灵”，
                // 学生客户端也没收到 103/挂载，才会出现“人已经走远、老师眼里还在原地”。
                Unit oldCatcher = null;
                try
                {
                    var oldBc = student.GetComponent<BeCatchedComponent>();
                    if (oldBc != null) oldCatcher = oldBc.catcher;
                }
                catch { }

                student.releaseFromPillar = false;

                if (student.CurState() != 103)
                    student.GetComponent<FsmComponent>()?.ForceRestoreState(103);

                student.GetComponent<BeCatchedComponent>()?.OnGetCatched(pillarUnit, EUnitPartType.Part1, true);

                Transform partRoot = pillarUnit.GetPartRoot(EUnitPartType.Part1);
                if (partRoot != null)
                    student.GetComponent<SyncTransformComponet>()?.ApplyTransformImmediately(partRoot.position, partRoot.eulerAngles);

                pillar.OnResponseBindStudent(student, pillar.BindingVersion + 1);

                // 与服务端原生 OnTeacherBindStudentMessageResponse 一致：释放老师手里的抓捕。
                if (oldCatcher != null && oldCatcher.IsTeacher)
                {
                    try
                    {
                        oldCatcher.GetComponent<CatchComponent>()?.ReleaseUnit(false, false);
                        if (oldCatcher.CurState() == 202)
                            oldCatcher.GetComponent<FsmComponent>()?.ForceRestoreState(0);
                    }
                    catch (Exception e) { Debug.LogWarning("[HardBan] 释放原抓捕老师失败：" + e.Message); }
                }

                // 与原生一致登记到课堂捕获列表，保证整局计数/通关判定把该学生算成已捕获
                try { MonoSingletonT<ClassroomManager>.Instance.OnStudentGetCatched(student); }
                catch { }

                // 1.4.17：把绑桩 S2C 补发给客户端，目标端会执行 103 + OnGetCatched + 站木桩，
                // 并因 mount.isSync=false 进入 StopSync；否则客户端还在本地预测走路，服务端却
                // 因关押丢包/StopSync 停在原地，老师端就会看到“人走远了还站在原地”的幽灵。
                SendBindToClients(student, pillar, oldCatcher);

                if (!_boundOnce.Add(student.UID))
                {
                    Rebound++;
                    Debug.LogWarning("[HardBan] 拉黑玩家被松绑，已重新绑回：" + Core.NameOf(student)
                        + " → 木桩 " + pillarUnit.UID);
                    return true;
                }

                Debug.Log("[HardBan] 拉黑玩家已绑木桩：" + Core.NameOf(student) + " → " + pillarUnit.UID);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 绑木桩失败：" + e.Message);
                return false;
            }
        }

        /// <summary>把服务端的绑桩结果补发给客户端，复制原生 OnTeacherBindStudentMessageResponse_S2C 的效果。</summary>
        static void SendBindToClients(Unit student, PunishPillarComponent pillar, Unit oldCatcher)
        {
            try
            {
                var rm = MonoSingletonT<RoomManager>.Instance;
                if (rm == null || student == null || pillar == null || pillar.owner == null) return;

                // 客户端处理器只要求 teacherUID 能查到单位；若这次是从老师手里转绑，
                // 就传原老师，让老师客户端能 ReleaseUnit。没有老师时用木桩自身占位，
                // 避免客户端因为 teacherUID=0 直接 return，导致 103/挂接状态又不同步。
                ulong teacherUid = (oldCatcher != null && oldCatcher.IsTeacher)
                    ? oldCatcher.UID : pillar.owner.UID;

                TeacherBindStudentMessageResponse_S2C msg = default(TeacherBindStudentMessageResponse_S2C);
                msg.teacherUID = teacherUid;
                msg.studentUID = student.UID;
                msg.pillarUID = pillar.owner.UID;
                msg.recoveredEnergy = 0;              // 不是老师真实抓到的，不能给技能能量
                msg.pillarBindingVersion = pillar.BindingVersion;
                rm.BroadcastToAllExceptHost(msg);
                // 原生会先在本机执行 OnTeacherBindStudentMessageResponse，再广播给非房主。
                // 房主自己就是被抓学生时，BroadcastToAllExceptHost 会漏掉本机客户端，
                // 造成服务端已 103/StopSync、房主客户端还在走路。补发本地连接。
                try
                {
                    var um = MonoSingletonT<UnitManager>.Instance;
                    if (um != null && um.localPlayer == student && NetworkServer.localConnection != null)
                        NetworkServer.localConnection.Send(msg);
                }
                catch { }

                Debug.Log("[HardBan] 绑桩状态已广播：student=" + Core.NameOf(student)
                    + " pillar=" + pillar.owner.UID + " teacher=" + teacherUid
                    + " v=" + pillar.BindingVersion);
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 广播绑桩状态失败：" + e.Message); }
        }
    }
}
