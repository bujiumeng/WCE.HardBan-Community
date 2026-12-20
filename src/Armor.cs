using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 全房间霸体：由本机霸体升级为全房间保护，房主开启后对房间内所有玩家生效。
    /// 服务端组件补丁不限 owner，网络消息对任意目标拦截，两个泵遍历全场：
    /// 持续清零所有人的眩晕，并对所有被老师抓住 / 绑在木桩上的玩家自动发权威脱离请求。
    /// 独立 Harmony 实例，与检测补丁互不影响。
    /// </summary>
    internal static class Armor
    {
        static bool _wanted;
        // 只有通过当前房间的房主验证后，才允许修改战局。
        internal static bool On { get { return _wanted && NetworkServer.active && Sw.Master; } }
        internal static bool Wanted { get { return _wanted; } }
        internal static void ResetSession() { _wanted = false; _nextZero = _nextEscape = 0f; }
        /// <summary>1.1.40：自动开关。开着时准备阶段自动开、正式上课自动关；关掉就完全手动。</summary>
        internal static bool Auto = true;
        internal static int Blocks;
        internal static int StunZeroed;
        internal static int Escapes;

        static string _autoPath;

        /// <summary>读/存「自动霸体」开关，放在 Mods\Config\wce.hardban\armor-auto.txt。</summary>
        internal static void Boot(string dir)
        {
            try
            {
                if (string.IsNullOrEmpty(dir)) return;
                _autoPath = System.IO.Path.Combine(dir, "armor-auto.txt");
                if (!System.IO.File.Exists(_autoPath)) return;
                string t = System.IO.File.ReadAllText(_autoPath).Trim();
                if (t == "0" || t.Equals("false", StringComparison.OrdinalIgnoreCase)) Auto = false;
                else if (t == "1" || t.Equals("true", StringComparison.OrdinalIgnoreCase)) Auto = true;
                Debug.Log("[HardBan] 自动霸体：" + (Auto ? "开" : "关") + "（读自 armor-auto.txt）");
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 读取自动霸体开关失败：" + e.Message); }
        }

        internal static void SetAuto(bool v)
        {
            Auto = v;
            if (v && NetworkServer.active && Sw.Master)
            {
                var cm = MonoSingletonT<ClassroomManager>.Instance;
                if (cm != null) Set(cm.curState != EClassroomState.Classing, true);
            }
            try
            {
                if (!string.IsNullOrEmpty(_autoPath))
                    LocalFile.WriteAllText(_autoPath, v ? "1" : "0");
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 保存自动霸体开关失败：" + e.Message); }
            Debug.Log("[HardBan] 自动霸体：" + (v ? "开（准备阶段开、上课自动关）" : "关（只手动切换）"));
            try { Announce.Tip(v ? "房主开启了自动霸体" : "房主关闭了自动霸体"); } catch { }
        }

        // 1.3.0 将滑倒与果皮消耗移到了共用基类，旧版仍由 BananaComponent 声明。
        internal static readonly Type PeelType = typeof(BananaComponent).Assembly.GetType("ThrowablePeelFoodComponent")
            ?? typeof(BananaComponent);
        static int _installed, _requested;
        static Harmony _h;
        static float _nextZero;
        static float _nextEscape;

        internal static void Install()
        {
            if (_h != null) return;
            _h = new Harmony("wce.hardban.armor");

            // 服务端组件：老师 / 学生眩晕入口，对所有人生效
            Patch(typeof(TeacherStunComponent), "GetStun", Type.EmptyTypes, "PrefixTeacherStun");
            Patch(typeof(TeacherStunComponent), "GetSlip", Type.EmptyTypes, "PrefixTeacherStun");
            Patch(typeof(TeacherStunComponent), "TryGetProjectileStun", new[] { typeof(float) }, "PrefixTeacherProj");
            Patch(typeof(StudentStunComponent), "TryGetProjectileStun", new[] { typeof(float) }, "PrefixStudentProj");
            Patch(typeof(StudentStunComponent), "GetStun", new[] { typeof(EStunType), typeof(float) }, "PrefixStudentGetStun");

            // 消息处理器：学生眩晕请求、吹箭冲击、眩晕响应
            Patch(typeof(UnitMessageHandler), "OnStudentGetStunRequest",
                new[] { typeof(NetworkConnectionToClient), typeof(StudentGetStunRequest_C2S) }, "PrefixStunRequest");
            Patch(typeof(UnitMessageHandler), "OnTaserImpact",
                new[] { typeof(NetworkConnectionToClient), typeof(TaserImpact_C2S) }, "PrefixTaserImpact");
            Patch(typeof(UnitMessageHandler), "OnStudentGetStunResponse",
                new[] { typeof(StudentGetStunResponse_S2C) }, "PrefixStunResponse");

            // 果皮：使用实际声明方法的类型，覆盖香蕉和共用果皮食物。
            Patch(PeelType, "TryConsume", new[] { typeof(Unit), typeof(uint) }, "PrefixTryConsume");
            Patch(PeelType, "ApplySlip", new[] { typeof(BananaSlip_S2C) }, "PrefixBanana", true);

            // 闪光：只挡本地致盲，不再把引信掐掉（1.9.16 起霸体下闪光弹照常爆炸、照常有声光，只是不刺眼）
            Patch(typeof(FlashBlindComponent), "BeginExplosionFlash", null, "PrefixFlash");

            // 墨屏：中继入口 + 本地墨屏
            Patch(typeof(InkComponent), "TryRelayHit",
                new[] { typeof(ulong), typeof(InkHitMessage) }, "PrefixRelayInk");
            Patch(typeof(InkScreenComponent), "ApplyInk", null, "PrefixInk");

            // 吹箭静态处理（第二道保险）
            Patch(typeof(TaserProjectile), "ApplyHit", new[] { typeof(TaserHit_S2C) }, "PrefixTaserHit", true);

            // 1.0.23：霸体期间闪光弹整颗丢弃（不点引信、不爆炸、不上报被闪），
            // 老师的粉笔命中包也一并丢弃；粉笔投射物的出生包在 Detect.BeforeBorn 里拦。
            Patch(typeof(UnitMessageHandler), "OnFlashbangThrow",
                new[] { typeof(NetworkConnectionToClient), typeof(FlashbangThrow_C2S) }, "PrefixFlashThrow");
            Patch(typeof(UnitMessageHandler), "OnFlashbangBlinded",
                new[] { typeof(NetworkConnectionToClient), typeof(FlashbangBlinded_C2S) }, "PrefixFlashBlinded");
            Patch(typeof(UnitMessageHandler), "OnChalkHitRequest",
                new[] { typeof(NetworkConnectionToClient), typeof(ChalkHitRequest_C2S) }, "PrefixChalkHit");
            Debug.Log("[HardBan] 霸体入口：已挂 " + _installed + "/" + _requested + " 条，果皮组件 " + PeelType.Name);
        }

        static void Patch(Type type, string method, Type[] args, string prefix, bool forceStatic = false)
        {
            _requested++;
            try
            {
                MethodInfo m = null;
                var flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                foreach (var cand in type.GetMethods(flags))
                {
                    if (cand.Name != method || (forceStatic && !cand.IsStatic)) continue;
                    if (args == null) { m = cand; break; }
                    var ps = cand.GetParameters();
                    if (ps.Length != args.Length) continue;
                    bool ok = true;
                    for (int i = 0; i < ps.Length; i++)
                    {
                        if (ps[i].ParameterType != args[i]) { ok = false; break; }
                    }
                    if (!ok) continue;
                    m = cand;
                    break;
                }
                if (m == null) { Debug.LogWarning("[HardBan] 霸体找不到 " + type.Name + "." + method); return; }
                var pm = typeof(Armor).GetMethod(prefix, BindingFlags.Static | BindingFlags.NonPublic);
                _h.Patch(m, prefix: new HarmonyMethod(pm));
                _installed++;
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 霸体挂载失败 " + type.Name + "." + method + "：" + e.Message); }
        }

        internal static void Set(bool v, bool silent = false)
        {
            if (v && (!NetworkServer.active || (!silent && !Sw.Master))) return;
            _wanted = v;
            _nextZero = 0f;
            _nextEscape = 0f;
            if (v)
            {
                if (On) ClearAllStun();
                // 1.1.18：只在开关切换时弹一条，不再每秒循环提示
                // 1.1.20：准备阶段自动开启时不播报，避免每局都刷一条
                if (!silent) Announce.Tip("房主开启了全员霸体");
                Debug.Log("[HardBan] 全房间霸体开启：保护房间内全部玩家");
            }
            else
            {
                if (!silent) Announce.Tip("房主关闭了全员霸体");
                Debug.Log("[HardBan] 全房间霸体关闭");
            }
        }

        // ---------------- 每帧泵 ----------------

        internal static void Tick()
        {
            if (!On) return;
            float now = Time.unscaledTime;

            if (now >= _nextZero)
            {
                _nextZero = now + 0.2f;
                EnforceZeroStun();
            }
            if (now >= _nextEscape)
            {
                _nextEscape = now + 0.4f;
                AutoEscape();
            }
        }

        /// <summary>组件保护判定：全房间模式下不限 owner，只看开关。</summary>
        static bool Protected(UnitComponent c)
        {
            return On && c != null && c.owner != null && !AiDecoy.IsDecoy(c.owner.UID);
        }

        static List<Unit> Players()
        {
            return Core.PlayerList();
        }

        // ---------------- 持续清零（全场） ----------------

        static void EnforceZeroStun()
        {
            var pl = Players();
            if (pl == null) return;
            foreach (var u in pl)
            {
                if (u == null || !u.isActived) continue;
                try
                {
                    ZeroIfStunned(u.GetComponent<TeacherStunComponent>(), "老师");
                    ZeroIfStunned(u.GetComponent<StudentStunComponent>(), "学生");
                }
                catch { }
            }
        }

        static void ClearAllStun()
        {
            var pl = Players();
            if (pl == null) return;
            foreach (var u in pl)
            {
                if (u == null) continue;
                try
                {
                    ClearStunOn(u.GetComponent<TeacherStunComponent>());
                    ClearStunOn(u.GetComponent<StudentStunComponent>());
                }
                catch { }
            }
        }

        static void ZeroIfStunned(object c, string side)
        {
            if (c == null) return;
            float left = 0f;
            try
            {
                var p = c.GetType().GetProperty("RemainingStunTime");
                if (p == null) return;
                var v = p.GetValue(c, null);
                if (v is float) left = (float)v;
            }
            catch { return; }
            if (left <= 0.05f) return;
            if (!ClearStunOn(c)) return;
            StunZeroed++;
            string who = "";
            try
            {
                var owner = ((UnitComponent)c).owner;
                if (owner != null) who = Core.NameOf(owner) + " ";
            }
            catch { }
            Debug.Log("[HardBan] 霸体清零：" + who + side + "侧眩晕 " + Mathf.CeilToInt(left)
                + " 秒已清（累计 " + StunZeroed + " 次）");
        }

        static bool ClearStunOn(object c)
        {
            if (c == null) return false;
            try
            {
                var t = c.GetType();
                var im = t.GetMethod("InterruptStun",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null, Type.EmptyTypes, null);
                if (im != null) { im.Invoke(c, null); return true; }
                var m = t.GetMethod("ClearStun",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (m == null) return false;
                var ps = m.GetParameters();
                if (ps.Length == 0) m.Invoke(c, null);
                else m.Invoke(c, new object[] { false });
                return true;
            }
            catch { return false; }
        }

        // ---------------- 自动脱离（全场） ----------------

        static void AutoEscape()
        {
            var pl = Players();
            if (pl == null) return;
            foreach (var u in pl)
            {
                if (u == null || !u.isPlayer || !u.isActived) continue;

                ulong pillar, teacher;
                if (!HeldBy(u, out pillar, out teacher)) continue;

                var req = default(StudentReleaseMessageRequest_C2S);
                req.studentUID = u.UID;
                req.pillarUID = pillar;
                req.teacherUID = teacher;
                req.pliersUID = 0UL;
                req.pillarBindingVersion = 0U;

                try
                {
                    var rm = MonoSingletonT<RoomManager>.Instance;
                    if (rm == null) continue;
                    rm.GetSkillMessageHandler().OnStudentReleaseMessageRequest(null, req);
                    Escapes++;
                }
                catch (Exception e) { Debug.LogWarning("[HardBan] 霸体脱离请求失败：" + e.Message); }
            }
        }

        static bool HeldBy(Unit u, out ulong pillarUid, out ulong teacherUid)
        {
            pillarUid = 0UL;
            teacherUid = 0UL;
            if (u == null) return false;

            Unit catcher = null;
            try { var be = u.GetComponent<BeCatchedComponent>(); catcher = be != null ? be.catcher : null; } catch { }

            ulong mount = 0UL;
            try
            {
                var rd = u.GetData<RoleData>();
                if (rd != null && rd.NetData.MountingPointNet.HaveValue)
                    mount = rd.NetData.MountingPointNet.MountingUID;
            }
            catch { }

            if (catcher != null)
            {
                bool isPillar = false;
                try { isPillar = catcher.GetComponent<PunishPillarComponent>() != null; } catch { }
                if (isPillar) pillarUid = catcher.UID;
                else teacherUid = catcher.UID;
                return true;
            }
            if (mount != 0UL) { pillarUid = mount; return true; }
            return false;
        }

        // ---------------- Harmony 前缀 ----------------

        static bool PrefixTeacherStun(TeacherStunComponent __instance)
        {
                        if (!Protected(__instance)) return true;
            Blocks++;
            return false;
        }

        static bool PrefixTeacherProj(TeacherStunComponent __instance, ref bool __result)
        {
                        if (!Protected(__instance)) return true;
            __result = false;
            Blocks++;
            return false;
        }

        static bool PrefixStudentProj(StudentStunComponent __instance, ref bool __result)
        {
                        if (!Protected(__instance)) return true;
            __result = false;
            Blocks++;
            return false;
        }

        static bool PrefixStudentGetStun(StudentStunComponent __instance)
        {
                        if (!Protected(__instance)) return true;
            Blocks++;
            return false;
        }

        static bool PrefixStunRequest()
        {
                        if (!On) return true;
            Blocks++;
            return false;
        }

        static bool PrefixTaserImpact(NetworkConnectionToClient __0, ref TaserImpact_C2S __1)
        {
                        if (On)
            {
                __1.collided = false;   // 任意目标都改未命中
                Blocks++;
            }
            return true;
        }

        static bool PrefixTaserHit(ref TaserHit_S2C __0)
        {
                        if (On)
            {
                __0.stunDuration = 0f;
                Blocks++;
            }
            return true;
        }

        static bool PrefixTryConsume()
        {
                        if (!On) return true;
            Blocks++;
            return false;
        }

        static bool PrefixBanana(ref BananaSlip_S2C __0)
        {
                        if (On)
            {
                Blocks++;
                return false;
            }
            return true;
        }


        static bool PrefixFlash(FlashBlindComponent __instance)
        {
                        if (!Protected(__instance)) return true;
            Blocks++;
            return false;
        }

        static bool PrefixRelayInk()
        {
                        if (!On) return true;
            Blocks++;
            return false;
        }

        static bool PrefixInk(InkScreenComponent __instance)
        {
                        if (!Protected(__instance)) return true;
            Blocks++;
            return false;
        }

        static bool PrefixFlashThrow()
        {
                        if (!On) return true;
            Blocks++;
            return false;
        }

        static bool PrefixFlashBlinded()
        {
                        if (!On) return true;
            Blocks++;
            return false;
        }

        static bool PrefixChalkHit()
        {
                        if (!On) return true;
            Blocks++;
            return false;
        }

        static bool PrefixStunResponse(ref StudentGetStunResponse_S2C __0)
        {
                        if (On && __0.isStun)
            {
                Blocks++;
                return false;
            }
            return true;
        }
    }
}



