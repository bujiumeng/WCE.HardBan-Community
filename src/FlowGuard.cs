using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 校验松绑、关押与回合结算。正常木桩挣脱、近身救人和老师松绑保留游戏原有流程。
    /// 移动未同步时不以距离定罪。计分、制服和结束判断使用实际参局者。
    /// </summary>
    internal static class FlowGuard
    {
        static Harmony _h;
        static MethodInfo _targetScore;
        static MethodInfo _allPunished;

        internal static int SelfReleases;
        internal static int AutoEnds;

        static float _nextCheck;
        static float _neutralSince;

        // 自主挣脱计数窗口（10 秒）
        static float _winAt;
        static readonly Dictionary<ulong, int> _selfWin = new Dictionary<ulong, int>();

        // 1.1.14：第三方批量松绑（一键解封）计数窗口（1 秒）
        static float _relWinAt;
        static readonly Dictionary<ulong, HashSet<ulong>> _relTargets = new Dictionary<ulong, HashSet<ulong>>();
        static readonly Dictionary<ulong, int> _relCount = new Dictionary<ulong, int>();
        static readonly Dictionary<ulong, float> _relLog = new Dictionary<ulong, float>();
        internal static int BlockedReleases;
        internal static int RemoteReleases;

        // 1.1.62：第三方 1 秒内替 2 个不同目标松绑，按批量一键解封处理
        const int RelBanTargets = 2;

        internal static void Install()
        {
            if (_h != null) return;
            _h = new Harmony("wce.hardban.flow");

            // 1) 松绑包
            try
            {
                var m = Find(Type.GetType("WorstClassEver.Game.SkillMessageHandler, Assembly-CSharp")
                             ?? typeof(SkillMessageHandler), "OnStudentReleaseMessageRequest", 2);
                if (m != null)
                {
                    _h.Patch(m, prefix: new HarmonyMethod(typeof(FlowGuard).GetMethod("BeforeRelease",
                        BindingFlags.Static | BindingFlags.NonPublic)));
                    Debug.Log("[HardBan] 自主挣脱：已挂松绑包前缀");
                }
                else Debug.LogWarning("[HardBan] 找不到 OnStudentReleaseMessageRequest(conn, req)，自主挣脱未挂");
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 自主挣脱挂载失败：" + e.Message); }

            // 眩晕在 Detect.BeforeStun 统一验证，避免两个前缀按不同条件处罚同一请求。

            // 2) 全员制服判定 / 目标分
            try
            {
                var cm = typeof(ClassroomManager);
                _allPunished = cm.GetMethod("AreAllStudentsPunished",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (_allPunished != null)
                {
                    _h.Patch(_allPunished, postfix: new HarmonyMethod(typeof(FlowGuard).GetMethod("AfterAllPunished",
                        BindingFlags.Static | BindingFlags.NonPublic)));
                    Debug.Log("[HardBan] 制服计数：已挂 AreAllStudentsPunished 后置");
                }
                else Debug.LogWarning("[HardBan] 找不到 ClassroomManager.AreAllStudentsPunished");

                _targetScore = cm.GetMethod("GetStudentTargetScore",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                    new[] { typeof(int) }, null);
                var prop = cm.GetProperty("StudentTargetScore",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var getter = prop != null ? prop.GetGetMethod(true) : null;
                if (getter != null && _targetScore != null)
                {
                    _h.Patch(getter, postfix: new HarmonyMethod(typeof(FlowGuard).GetMethod("AfterTargetScore",
                        BindingFlags.Static | BindingFlags.NonPublic)));
                    Debug.Log("[HardBan] 目标分：已挂 StudentTargetScore 后置（剔除被锁玩家）");
                }
                else Debug.LogWarning("[HardBan] 找不到 StudentTargetScore / GetStudentTargetScore");
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 计数补挂载失败：" + e.Message); }
        }

        static MethodInfo Find(Type type, string name, int argc)
        {
            if (type == null) return null;
            foreach (var m in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (m.Name != name) continue;
                var ps = m.GetParameters();
                if (ps.Length != argc) continue;
                if (ps[0].ParameterType != typeof(NetworkConnectionToClient)) continue;
                return m;
            }
            return null;
        }

        // ---------- 1) 自主挣脱 ----------

        static float _rescueLogAt;
        static bool BeforeRelease(NetworkConnectionToClient __0, StudentReleaseMessageRequest_C2S __1)
        {
            try
            {
                if (!NetworkServer.active || !Sw.Master) return true;
                if (__0 == null) return true;                       // 服务端内部调用
                if (__0 == NetworkServer.localConnection) return true;   // 房主本机

                ulong uid = Core.UidOf(__0);
                if (uid == 0) return true;
                Unit sender = Core.UnitOf(uid);
                if (sender != null && Whitelist.Is(sender)) return true;   // 1.1.62：白名单优先
                bool teacherRelease = sender != null && sender.isPlayer && sender.IsTeacher;
                if (Core.IsLocked(uid)) return false;
                
                // 1.2.06：木桩上的学生自己按“挣脱”时，原生的
                // PunishPillarComponent.ReleaseStudent() 就是发送者=studentUID，
                // 这是正常玩法，不能当自主松绑。只有非木桩场景（被老师抓着等）
                // 的“自己给自己发松绑包”才继续判。
                bool pillarSelfRelease = __1.pillarUID != 0UL
                    && __1.teacherUID == 0UL
                    && __1.pliersUID == 0UL;

                // 被松绑的人自己发包：直接丢
                if (__1.studentUID != 0UL && __1.studentUID == uid && !pillarSelfRelease)
                {
                    // 1.1.80：这个开关只关「自主松绑」这一种；第三方批量松绑仍然照判。
                    if (!Sw.ReleaseCheck) return true;
                    SelfReleases++;
                    float now = Time.unscaledTime;
                    if (now - _winAt >= 10f) { _winAt = now; _selfWin.Clear(); }
                    int n;
                    _selfWin.TryGetValue(uid, out n);
                    _selfWin[uid] = ++n;

                    // 1.1.67：原生正常路径里没有「被抓学生自己给自己发松绑」，
                    // 服务端对 studentUID == rescuerUID 的钳子救援也会直接拒绝。
                    // 这次当场拉黑；以前要第 3 次才封，挂只发一两次就能自己挣脱。
                    return Detect.Hit(__0, uid, "自主挣脱：给自己发松绑包（第 " + n + " 次）");
                }

                // 已关押的目标只能由房主解除。游戏内救援按真实来源和当前位置校验。
                if (__1.pillarUID != 0UL && __1.studentUID != 0UL)
                {
                    var target = Core.UnitOf(__1.studentUID);
                    bool guarded = Core.IsLocked(__1.studentUID) || (target != null && Core.IsBanned(target));

                    // 1.4.42：远程单人松绑。原生服务端在 pillarUID != 0 时只校验
                    // 目标确实绑在木桩上，不校验发送者；非老师、且没有拿钳子的客户端
                    // 发一个包就能把普通学生放下来。正常路径只有：
                    // 学生本人挣脱、老师本人松绑、钳子救援、近身手动救援、服务器内部无人机救援。
                    bool noToolRemote = __1.pliersUID == 0UL
                        && __1.studentUID != uid
                        && !teacherRelease;

                    // 冒名老师：学生把 teacherUID 填成老师 UID，想绕过“无工具远程”判定。
                    // 发送者不是老师时，这个字段不可能是真的。
                    if (__1.teacherUID != 0UL && __1.teacherUID != uid && !teacherRelease)
                        return Detect.Hit(__0, uid, "松绑包：冒名老师（目标 "
                            + __1.studentUID + "，老师 " + __1.teacherUID + "）");

                    // 1.4.44：近身手动救援只适用于普通学生，不能绕过关押状态。
                    // 老师、钳子、近身徒手三种路径统一在这里挡已拉黑目标；正常目标继续走下面的原生流程。
                    if (guarded)
                    {
                        BlockedReleases++;
                        float guardedNow = Time.unscaledTime;
                        float guardedLast;
                        if (!_relLog.TryGetValue(uid, out guardedLast) || guardedNow - guardedLast >= 2f)
                        {
                            _relLog[uid] = guardedNow;
                            if (_relLog.Count > 256) _relLog.Clear();
                            Debug.Log("[HardBan] 丢弃解封包：" + Core.NameOf(Core.UnitOf(uid))
                                + " 试图替 " + Core.NameOf(target) + " 松绑（木桩 " + __1.pillarUID + "）");
                        }
                        return false;
                    }

                    if (noToolRemote)
                    {
                        // 普通玩家本来就可以不拿钳子、靠近被绑学生后长按手动救援。
                        // 先按服务端位置判断是不是近身救援；近身就放行，不参与 1 秒 2 目标统计。
                        if (IsManualRescueClose(uid, target, __1.pillarUID))
                            return true;

                        if (Sw.RemoteReleaseCheck)
                        {
                            // 单一距离样本无法区分同步滞后和异常请求，只拦本次交互。
                            RemoteReleases++;
                            if (Time.unscaledTime >= _rescueLogAt)
                            {
                                _rescueLogAt = Time.unscaledTime + 5f;
                                Debug.Log("[HardBan] 暂缓松绑，当前未能确认近身距离，等待位置同步。本房累计 " + RemoteReleases + " 次");
                            }
                            return false;
                        }
                    }

                    if (__1.pliersUID != 0UL && !guarded)
                        return true;

                    // 老师本人松绑是正常玩法。服务端没有松绑 CD，
                    // 老师连续放两个学生就会被 1 秒 2 目标误判成“一键解封”，这里直接放行。
                    // 被拉黑/被关押的目标已在前面的统一 guarded 分支拦截。
                    if (teacherRelease && !guarded) return true;

                    float now2 = Time.unscaledTime;
                    if (now2 - _relWinAt >= 1f)
                    {
                        _relWinAt = now2;
                        _relTargets.Clear();
                        _relCount.Clear();
                    }
                    HashSet<ulong> set;
                    if (!_relTargets.TryGetValue(uid, out set))
                    {
                        set = new HashSet<ulong>();
                        _relTargets[uid] = set;
                    }
                    set.Add(__1.studentUID);
                    int c;
                    _relCount.TryGetValue(uid, out c);
                    _relCount[uid] = ++c;

                    if (set.Count >= RelBanTargets)
                        return Detect.Hit(__0, uid, "一键解封：1 秒内尝试替 " + set.Count
                            + " 名被绑学生松绑（共 " + c + " 次）");

                }

                // 老师松手：必须老师本人发
                if (__1.pillarUID == 0UL && __1.teacherUID != 0UL && __1.teacherUID != uid)
                {
                    Debug.Log("[HardBan] 丢弃冒名松绑包：" + Core.NameOf(Core.UnitOf(uid))
                        + " 冒充老师 " + __1.teacherUID);
                    return false;
                }
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 松绑判定异常：" + e.Message);
                return true;
            }
        }

        // 使用同一角色最近半秒内被游戏接受的位置，减少动画插值的影响。
        // 以实际木桩为优先，并保留高度信息，防止把楼上、楼下误当成近身。
        static bool IsManualRescueClose(ulong uid, Unit target, ulong pillarUid)
        {
            try
            {
                Unit sender = Core.UnitOf(uid);
                if (sender == null || !sender.isPlayer || !sender.isActived || sender.IsDead ||
                    sender.IsSitting || sender.IsOnBed || target == null || !target.isActived || target.IsDead) return false;
                var pillar = Core.UnitOf(pillarUid);
                var component = pillar?.GetComponent<PunishPillarComponent>();
                if (component == null || component.bindStudent != target) return false;

                if (!SyncRecovery.TryGetRecentPosition(sender, out Vector3 position)) position = sender.Position;
                float best = Vector3.Distance(position, pillar.Position);
                // 部分地图的挂点偏离桩心。仅在同一木桩的有效挂点附近补用被绑者位置。
                if (Vector3.Distance(pillar.Position, target.Position) <= 2.5f)
                    best = Mathf.Min(best, Vector3.Distance(position, target.Position));
                return best <= 2.5f;
            }
            catch { return false; }
        }

        // ---------- 2) 计数剔除 ----------

        static void AfterAllPunished(ClassroomManager __instance, ref bool __result)
        {
            try
            {
                if (!NetworkServer.active || !Sw.Master) return;
                if (IdentityRefresh.Busy || MapRefresh.IsRefreshing || Core.InRoundGrace()) return;
                __result = AllNeutralized();
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 制服计数异常：" + e.Message); }
        }

        // 1.1.13：目标分回到原生口径——按「当前在场学生数」实时算，人走了就跟着降。
        // 拉黑 / 被关押的人不算人头（他们的份额不该让正常玩家去补），其余一律照原生。
        // 1.0.28 那版把开课瞬间的参赛名单锁死，中途退出/掉线都不减码，于是人只剩 5 个、
        // 上限还挂在 150，和原版行为不一致，这里改回实时。
        static float _lastTarget;

        static void AfterTargetScore(ClassroomManager __instance, ref float __result)
        {
            try
            {
                if (!NetworkServer.active || !Sw.Master || _targetScore == null) return;

                if (__instance.curState != EClassroomState.Classing) { _lastTarget = 0f; return; }

                var list = MonoSingletonT<UnitManager>.Instance != null
                    ? MonoSingletonT<UnitManager>.Instance.playerList : null;
                if (list == null) return;

                int live = 0;     // 在场且已激活
                int all = 0;      // 在场（含刚开局还没激活的）
                foreach (var u in list)
                {
                    if (u == null || !u.isPlayer || !u.IsStudent || AiDecoy.IsDecoy(u.UID)) continue;
                    if (Excluded(u)) continue;
                    all++;
                    if (u.isActived) live++;
                }
                // 1.1.19：刚开局那几帧学生单位还没激活，只数 live 会数成 1 甚至 0，
                // 目标分被算成 10/0，进度条直接满格。这里用「全部学生」兜底，活跃数只做说明。
                // 原生统计所有参与者。加载中临时失活不应降低目标分。
                int count = all;
                if (count <= 0) return;

                float fresh = (float)_targetScore.Invoke(__instance, new object[] { count });
                if (fresh <= 0f) return;

                if (Mathf.Abs(fresh - _lastTarget) > 0.01f)
                {
                    _lastTarget = fresh;
                    Debug.Log("[HardBan] 目标分：" + fresh.ToString("F0") + "（在场学生 激活/总 " + live + "/" + all
                        + " 人，已剔除拉黑/关押）");
                }
                __result = fresh;
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 目标分重算异常：" + e.Message); }
        }

        /// <summary>1.1.13：改成实时数人头，拉黑/解除只要记一条日志，下一次取值自然就跟上了。</summary>
        internal static void NoteBan(ulong uid)
        {
            var u = Core.UnitOf(uid);
            if (u != null) Debug.Log("[HardBan] 目标分：拉黑 " + Core.NameOf(u) + "，按剩余在场学生重算");
        }

        internal static void NoteUnban(ulong uid)
        {
            try
            {
                var u = Core.UnitOf(uid);
                if (u != null) Debug.Log("[HardBan] 目标分：解除 " + Core.NameOf(u) + "，按剩余在场学生重算");
            }
            catch { }
        }
        static bool Excluded(Unit u)
        {
            return !Whitelist.Is(u) && (Core.IsBanned(u) || Core.IsLocked(u.UID));
        }

        /// <summary>所有参与本局的学生是否都已被抓 / 被挂。全部学生都被拉黑时也算（否则永远不结算）。</summary>
        static bool AllNeutralized()
        {
            var list = MonoSingletonT<UnitManager>.Instance != null
                ? MonoSingletonT<UnitManager>.Instance.playerList : null;
            if (list == null) return false;
            int n = 0, total = 0;
            foreach (var u in list)
            {
                if (u == null || !u.isPlayer || !u.IsStudent || AiDecoy.IsDecoy(u.UID)) continue;
                total++;
                if (Excluded(u)) continue;
                if (!u.isActived) return false;
                n++;
                if (!Punished(u))
                {
                    Why("还有 " + Core.NameOf(u) + " 没被抓（状态 " + SafeState(u)
                        + "，激活=" + SafeAct(u) + "）");
                    return false;
                }
            }
            if (total > 0 && n == 0)
            {
                Why("在场学生全部被拉黑或关押，直接按抓完处理");
                return true;
            }
            return n > 0;
        }

        static string _why = "";
        static float _whyAt;

        /// <summary>结算卡住时，日志里能看到到底是谁没被算成「已抓」。</summary>
        static void Why(string s)
        {
            if (string.IsNullOrEmpty(s)) return;
            _why = s;
            float now = Time.unscaledTime;
            if (now - _whyAt < 3f) return;
            _whyAt = now;
            Debug.Log("[HardBan] 结算判定：" + s);
        }

        static int SafeState(Unit u) { try { return u.CurState(); } catch { return -1; } }
        static bool SafeAct(Unit u) { try { return u.isActived; } catch { return false; } }

        static bool Punished(Unit u)
        {
            try { if (u.CurState() == 103) return true; } catch { }
            try
            {
                var bc = u.GetComponent<BeCatchedComponent>();
                if (bc != null && bc.catcher != null) return true;
            }
            catch { }
            try
            {
                var mp = u.GetData<RoleData>().NetData.MountingPointNet;
                if (mp.HaveValue && mp.MountingUID != 0UL)
                {
                    var p = MonoSingletonT<UnitManager>.Instance.GetUnitByUID(mp.MountingUID);
                    var pillar = p != null ? p.GetComponent<PunishPillarComponent>() : null;
                    if (pillar != null && pillar.bindStudent == u) return true;
                }
            }
            catch { }
            return false;
        }

        // ---------- 3) 结算兜底 ----------

        internal static void Tick()
        {
            try
            {
                if (!NetworkServer.active || !Sw.Master) return;
                if (IdentityRefresh.Busy || MapRefresh.IsRefreshing || Core.InRoundGrace()) { _neutralSince = 0f; return; }   // 1.0.20：解控换身份期间不结算
                float now = Time.unscaledTime;
                if (now < _nextCheck) return;
                _nextCheck = now + 0.5f;

                var cm = MonoSingletonT<ClassroomManager>.Instance;
                if (cm == null || cm.curState != EClassroomState.Classing) { _neutralSince = 0f; return; }

                float target = cm.StudentTargetScore;
                if (target > 0f && cm.currentTrickCount >= target)
                {
                    End(cm, false, "学生分 " + cm.currentTrickCount.ToString("F0") + " 达到目标 " + target.ToString("F0"));
                    return;
                }

                if (AllNeutralized())
                {
                    if (_neutralSince <= 0f) _neutralSince = now;
                    else if (now - _neutralSince >= 1f) End(cm, true, "参与本局的学生全部被抓/被挂");
                }
                else _neutralSince = 0f;
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 结算兜底异常：" + e.Message); }
        }

        static void End(ClassroomManager cm, bool teacherWin, string why)
        {
            _neutralSince = 0f;
            AutoEnds++;
            Debug.Log("[HardBan] 结算兜底：房主主动结束本局（" + why + "）→ " + (teacherWin ? "老师胜" : "学生胜"));
            try { cm.ClassEnd(teacherWin); }
            catch (Exception e) { Debug.LogWarning("[HardBan] 主动结算失败：" + e.Message); }
        }

        internal static void Forget(ulong uid)
        {
            _selfWin.Remove(uid);
            _relTargets.Remove(uid);
            _relCount.Remove(uid);
            _relLog.Remove(uid);
        }

        internal static void ResetSession()
        {
            _selfWin.Clear(); _relTargets.Clear(); _relCount.Clear(); _relLog.Clear();
            _rescueLogAt = _winAt = _relWinAt = _neutralSince = _nextCheck = _lastTarget = 0f;
            RemoteReleases = BlockedReleases = SelfReleases = AutoEnds = 0;
        }
    }
}
