using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 结算剔除拉黑玩家。
    ///
    /// 原生 CreateClassFinishResult 把 UnitManager.playerList 里所有 IsStudent 的单位都算进去：
    /// 学生数 studentCount 决定目标分 GetStudentTargetScore，teacherScore / 抓捕数按
    /// BeCatchedComponent.CapturingTeacherUID 累加，playerScores 里也保留他们的分数。
    /// 被拉黑的玩家绑在木桩上，既拉高了目标分、又白送抓捕数与分数，正常玩家越打越吃亏。
    ///
    /// 处理：结算前把拉黑玩家从学生数、抓捕数、学生总分与个人分数中剔除，并按剩余人数重算目标分。
    /// </summary>
    internal static class ClassEndGuard
    {
        internal static int CutTotal;
        static Harmony _h;
        static MethodInfo _targetScore;
        static float _lastArmorTip = -99f;   // 1.1.34：同一局只排一条霸体状态播报

        internal static void Install()
        {
            if (_h != null) return;
            try
            {
                var m = typeof(ClassroomManager).GetMethod("CreateClassFinishResult",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (m == null) { Debug.LogWarning("[HardBan] 找不到 ClassroomManager.CreateClassFinishResult"); return; }
                _targetScore = typeof(ClassroomManager).GetMethod("GetStudentTargetScore",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var p = typeof(ClassEndGuard).GetMethod("AfterFinish",
                    BindingFlags.Static | BindingFlags.NonPublic);
                _h = new Harmony("wce.hardban.classend");
                _h.Patch(m, postfix: new HarmonyMethod(p));

                // 1.9.18：每局结束给「冒用教师身份」类规则 5 秒豁免（见 Core.BeginIdentityGrace）
                var st = typeof(ClassroomManager).GetMethod("ChangeState",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                    new[] { typeof(EClassroomState) }, null);
                if (st != null)
                {
                    var ps = typeof(ClassEndGuard).GetMethod("AfterState",
                        BindingFlags.Static | BindingFlags.NonPublic);
                    _h.Patch(st, postfix: new HarmonyMethod(ps));
                    Debug.Log("[HardBan] 局末身份豁免：已挂 ChangeState 后置");
                }
                else Debug.LogWarning("[HardBan] 找不到 ClassroomManager.ChangeState(EClassroomState)，局末身份豁免未挂");

                Debug.Log("[HardBan] 结算剔除：已挂 CreateClassFinishResult 后置");
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 结算剔除挂载失败：" + e.Message); }
        }

        /// <summary>
        /// 局开始 / 局末：整局状态切换会把人传送一次，之后 5 秒内全量豁免（1.0.2），
        /// 结算窗口再叠加位置与身份豁免，防止传送动画包被当成外挂。
        /// </summary>
        static void AfterState(EClassroomState __0)
        {
            try
            {
                if (!NetworkServer.active) return;
                if (__0 == EClassroomState.Classing)
                {
                    Detect.ResetSoundRound();
                    // 开局：老师被抓进教室、学生落位都是服务端传送，传送落地后 5 秒内不检测
                    Core.BeginRoundGrace(6f, "开局传送后");
                    // 1.1.61：选老师阶段丢出的粉笔，会在开局换学生后才命中。
                    // 换身份后的飞行时间和同学报到时间都要算进去，否则命中包带着旧 TeacherUID，
                    // 会被「冒用教师身份」误拉黑。
                    Core.BeginIdentityGrace(6f);
                    // 1.1.51：教室是整场景重载，出生传送要等加载完才发生，2.5 秒盖不住（实测被拉回 8~11 米）
                    Core.BeginTeleportGrace(10f);
                    Core.ResetPoseBaselines();
                    try { AnchorGuard.ClearAll(); } catch { }
                    // 1.1.20：正式开始上课就默认关掉霸体（本来就是关的不动）
                    // 1.1.40：受面板「自动霸体」开关控制
                    if (Armor.Auto && Armor.Wanted) Armor.Set(false, true);
                    // 1.1.50：新一局开始，穿墙探针计数归零
                    WallCross.Reset();
                    // 1.1.36：开局立刻重申所有关押，别等被关的人自己动
                    Core.ReassertLocks();
                    Core.EnforceNow();
                }
                if (__0 == EClassroomState.ClassFinish || __0 == EClassroomState.BeforeClass || __0 == EClassroomState.Prepare)
                {
                    Core.BeginRoundGrace(2f, "本局结束");
                    Core.BeginTeleportGrace(5f);
                    Core.BeginIdentityGrace(1.5f);
                    // 1.1.50：结算 / 准备阶段一律打开霸体（自动霸体开着时），不等 BeforeClass 那一下
                    if (Armor.Auto && !Armor.Wanted) Armor.Set(true, true);
                }
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 结算豁免异常：" + e.Message); }
        }

        static void AfterFinish(ClassroomManager __instance, ref ClassEndMessageResponse_S2C __result)
        {
            try
            {
                if (!NetworkServer.active || !Sw.Master) return;

                // 1.2.01：结算结果生成后、状态机切到 ClassFinish 之前，客户端已经在播
                // 结算/传送动画。提前给 6 秒位置与动画豁免，避免动画包在切换空窗里被误判。
                Core.BeginRoundGrace(6f, "结算动画");
                Core.BeginTeleportGrace(5f);

                // 1.1.34：结算提示先出来，隔 2.5 秒再补一条当前全员霸体状态
                // 1.1.37：状态必须在结算这一刻就抓下来。之前是延迟 2.5 秒时才读 Armor.On，
                // 那会儿状态机已经走到开局，1.1.20 的「开局自动关霸体」先执行了一次，
                // 于是整局明明开着霸体，结算却播成「房主关闭了全员霸体」。
                float now = Time.unscaledTime;
                // 1.1.50：结算这一刻就把霸体打开（自动霸体开着时），播报再读打开后的状态。
                // 以前结算时霸体还是「上课关掉的那个状态」，所以永远播成「房主关闭了全员霸体」。
                if (Armor.Auto && !Armor.On) Armor.Set(true, true);
                if (now - _lastArmorTip > 5f)
                {
                    _lastArmorTip = now;
                    bool armorAtEnd = Armor.On;
                    Announce.Delay(2.5f, delegate
                    {
                        return armorAtEnd ? "房主开启了全员霸体" : "房主关闭了全员霸体";
                    });
                }

                var list = MonoSingletonT<UnitManager>.Instance?.playerList;
                if (list == null) return;

                int cut = 0;
                bool hasAi = false;
                var banned = new HashSet<ulong>();
                var perTeacher = new Dictionary<ulong, int>();

                foreach (var u in new List<Unit>(list))
                {
                    if (u == null || !u.isPlayer || !u.IsStudent) continue;
                    if (AiDecoy.IsDecoy(u.UID))
                    {
                        banned.Add(u.UID);
                        hasAi = true;
                        continue;
                    }
                    if (!Core.IsBanned(u) && !Core.IsLocked(u.UID)) continue;
                    if (Whitelist.Is(u)) continue;

                    banned.Add(u.UID);
                    cut++;
                }
                if (cut == 0 && !hasAi)
                {
                    // 1.1.19：没有拉黑玩家也把结算数值打出来，方便对「进度条一下满格」这类投诉
                    Debug.Log("[HardBan] 结算：学生数 " + __result.studentCount
                        + " / 抓捕数 " + __result.teacherScore
                        + " / 学生分 " + __result.studentScore.ToString("F0")
                        + " / 目标分 " + __result.studentTargetScore.ToString("F0"));
                    return;
                }
                CutTotal += cut;

                // 1.1.50：按原生 CreateClassFinishResult 的同一套条件重算，不做「总数减人头」的估算。
                // 原生：学生数 = playerList 里全部 IsStudent；抓捕数 = 当前正好被老师拿着的人数；
                //       学生分 = currentTrickCount（全局累计）；老师个人分 = 他的抓捕数。
                int alive = 0;
                int captures = 0;
                foreach (var u in new List<Unit>(list))
                {
                    if (u == null || !u.isPlayer || !u.IsStudent) continue;
                    if (banned.Contains(u.UID)) continue;
                    alive++;
                    try
                    {
                        var bc = u.GetComponent<BeCatchedComponent>();
                        if (bc == null || bc.catcher == null) continue;
                        var rd0 = u.GetData<RoleData>();
                        if (rd0 == null) continue;
                        MountingPointDataNet mp = rd0.NetData.MountingPointNet;
                        if (!mp.HaveValue || mp.MountingUID == 0L || mp.MountingUID != bc.catcher.UID) continue;
                        captures++;
                        // 木桩也是 catcher。抓捕积分必须归原生记录的老师。
                        ulong tid = bc.CapturingTeacherUID;
                        int tn;
                        perTeacher[tid] = perTeacher.TryGetValue(tid, out tn) ? tn + 1 : 1;
                    }
                    catch { }
                }

                float cutScore = 0f;
                var arr = __result.playerScores;
                if (arr != null)
                {
                    for (int i = 0; i < arr.Length; i++)
                    {
                        var e = arr[i];
                        if (banned.Contains(e.uid))
                        {
                            // 已经被别处清零的条目回查一次实时累计分，别漏扣
                            float s = e.score;
                            if (s <= 0f)
                            {
                                try { s = __instance.playerScoreList.GetValueOrDefault(e.uid); } catch { }
                            }
                            cutScore += s;
                            e.score = 0f;
                            arr[i] = e;
                        }
                        else if (e.isTeacher)
                        {
                            // 老师的个人分在原生里就是抓捕数，直接对齐重算值，不再做减法叠加误差
                            int tn;
                            perTeacher.TryGetValue(e.uid, out tn);
                            e.score = tn;
                            arr[i] = e;
                        }
                    }
                    Array.Sort(arr, (left, right) =>
                    {
                        int order = right.isTeacher.CompareTo(left.isTeacher);
                        if (order == 0) order = right.score.CompareTo(left.score);
                        return order != 0 ? order : left.uid.CompareTo(right.uid);
                    });
                    __result.playerScores = arr;
                }

                // 中途退出/单位重建、已经不在 playerScores 里的被拉黑玩家，按实时累计分补扣
                try
                {
                    foreach (ulong uid in banned)
                    {
                        bool inArr = false;
                        if (arr != null)
                        {
                            for (int i = 0; i < arr.Length; i++) if (arr[i].uid == uid) { inArr = true; break; }
                        }
                        if (!inArr) cutScore += __instance.playerScoreList.GetValueOrDefault(uid);
                    }
                }
                catch { }

                __result.studentScore = Mathf.Max(0f, __result.studentScore - cutScore);
                __result.teacherScore = captures;
                __result.studentCount = Mathf.Max(1, alive);
                if (_targetScore != null)
                {
                    try
                    {
                        __result.studentTargetScore = (float)_targetScore.Invoke(__instance, new object[] { __result.studentCount });
                    }
                    catch { }
                }

                Debug.Log("[HardBan] 结算剔除拉黑玩家 " + cut + " 人：学生数 " + __result.studentCount
                    + "（原 " + (alive + cut) + "）"
                    + " / 抓捕数 " + __result.teacherScore
                    + " / 学生分 " + __result.studentScore.ToString("F0")
                    + "（扣 " + cutScore.ToString("F0") + "）"
                    + " / 目标分 " + __result.studentTargetScore.ToString("F0"));
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 结算剔除异常：" + e.Message); }
        }
    }
}



