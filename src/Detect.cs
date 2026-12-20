using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 服务端按发送连接核对玩家和道具。具体规则决定放行、丢弃、重新采样或登记判定。
    /// 处罚另受房主权限、单项设置和观察模式约束。
    /// </summary>
    internal static class Detect
    {
        static Harmony _h;
        internal static int Hooks;
        internal static int Missing;

        static readonly Dictionary<ulong, Win> _skill = new Dictionary<ulong, Win>();
        static readonly Dictionary<ulong, Win> _useItem = new Dictionary<ulong, Win>();
        static readonly Dictionary<ulong, Win> _useDone = new Dictionary<ulong, Win>();
        static readonly Dictionary<ulong, Win> _dispenser = new Dictionary<ulong, Win>();
        static readonly Dictionary<ulong, Win> _drawer = new Dictionary<ulong, Win>();
        static readonly Dictionary<ulong, Win> _banana = new Dictionary<ulong, Win>();
        static readonly Dictionary<ulong, Win> _ink = new Dictionary<ulong, Win>();
        static readonly Dictionary<ulong, Win> _flash = new Dictionary<ulong, Win>();
        static readonly Dictionary<ulong, Win> _smoke = new Dictionary<ulong, Win>();
        static readonly Dictionary<ulong, Win> _fx = new Dictionary<ulong, Win>();
        static readonly Dictionary<ulong, Win> _board = new Dictionary<ulong, Win>();
        static readonly Dictionary<ulong, Win> _chalk = new Dictionary<ulong, Win>();
        static readonly Dictionary<ulong, Win> _score = new Dictionary<ulong, Win>();
        static readonly Dictionary<ulong, ScoreWin> _scoreBook = new Dictionary<ulong, ScoreWin>();
        static readonly Dictionary<ulong, Win> _scoreAbuse = new Dictionary<ulong, Win>();

        /// <summary>捣蛋值 1 秒累计窗口。</summary>
        sealed class ScoreWin
        {
            internal float SecAt, SecSum;
        }
        static readonly Dictionary<ulong, Win> _stun = new Dictionary<ulong, Win>();
        static readonly Dictionary<ulong, Win> _taserFire = new Dictionary<ulong, Win>();
        static readonly Dictionary<ulong, Win> _taserImpact = new Dictionary<ulong, Win>();
        static readonly Dictionary<ulong, Win> _slash = new Dictionary<ulong, Win>();
        static readonly Dictionary<ulong, Win> _born = new Dictionary<ulong, Win>();
        // 1.9.20：抓人包
        static readonly Dictionary<ulong, Win> _catchRate = new Dictionary<ulong, Win>();
        static readonly Dictionary<string, Win> _catchPair = new Dictionary<string, Win>();
        static float _catchLogAt;
        /// <summary>被拒绝创建的伪造物品 UID → 时间；用于识别随后用它们开火的作弊者。</summary>
        static readonly Dictionary<ulong, float> _forged = new Dictionary<ulong, float>();
        // 1.1.15：远程出生包（在自己 4 米外凭空造单位）计次
        static readonly Dictionary<ulong, float> _farAt = new Dictionary<ulong, float>();
        static readonly Dictionary<ulong, int> _farN = new Dictionary<ulong, int>();
        static readonly Dictionary<ulong, float> _forgeLog = new Dictionary<ulong, float>();

        /// <summary>道具类单位（TbUnit.Type 5/6），家具与容器不算。</summary>
        static bool IsItemUnit(int id)
        {
            try
            {
                var u = cfg.Tables.TbUnit != null ? cfg.Tables.TbUnit.GetOrDefault(id) : null;
                return u != null && (u.Type == 5 || u.Type == 6);
            }
            catch { return false; }
        }

        /// <summary>老师手电筒：游戏客户端自己生成并挂到老师手上，不是刷物。4012 普通老师，4016 老师二号。</summary>
        static bool IsTeacherFlashlight(int id)
        {
            return id == 4012 || id == 4016;
        }

        /// <summary>NPC / 玩家单位（TbUnit.Type 1/2），客户端永远不该能生成。</summary>
        static bool IsNpcUnit(int id)
        {
            try
            {
                var u = cfg.Tables.TbUnit != null ? cfg.Tables.TbUnit.GetOrDefault(id) : null;
                return u != null && (u.Type == 1 || u.Type == 2);
            }
            catch { return false; }
        }

        /// <summary>
        /// 1.1.62：只有真正的“容器下料”才允许走 fromContainer。
        /// 原逻辑只要 MountingUID 指向任意非玩家单位就跳过全部检查，
        /// 外挂把挂载点填成椅子/桌子/木桩就能凭空生成家具、体育器材、闪光弹等。
        /// 现在收窄到火锅 + 火锅料/盘子，其它容器一律按正常出生包检查。
        /// </summary>
        static bool IsAllowedBirthContainer(Unit container, int bornId)
        {
            if (container == null || container.isPlayer) return false;
            try
            {
                switch (container.UnitSubType)
                {
                    case EUnitSubType.HotPot:
                        return bornId == 608 || bornId == 610;   // 火锅料 / 盘子
                    default:
                        return false;
                }
            }
            catch { return false; }
        }

        /// <summary>记账：伪造物品 UID 与时间，顺手清理 5 分钟前的旧条目。</summary>
        static void Q(Dictionary<ulong, float> book, ulong key)
        {
            float now = Time.unscaledTime;
            if (book.Count > 256)
            {
                var dead = new List<ulong>();
                foreach (var kv in book) if (now - kv.Value > 300f) dead.Add(kv.Key);
                foreach (var k in dead) book.Remove(k);
                if (book.Count > 2048) book.Clear();
            }
            book[key] = now;
        }

        /// <summary>同一发送者的丢包日志每 2 秒最多一条。</summary>
        static bool ForgeLog(ulong uid)
        {
            float now = Time.unscaledTime, last;
            if (_forgeLog.TryGetValue(uid, out last) && now - last < 2f) return false;
            if (_forgeLog.Count > 256) _forgeLog.Clear();
            _forgeLog[uid] = now;
            return true;
        }
        static readonly Dictionary<ulong, Win> _sound = new Dictionary<ulong, Win>();

        // 1.0.18：粉笔投掷攻速记账（按服务端收到的粉笔投射物出生包间隔判，不依赖音效）
        static readonly Dictionary<ulong, ChalkWin> _chalkThrow = new Dictionary<ulong, ChalkWin>();

        // 1.4.35：学生刷粉笔记账。原生只有任课老师的技能会生成 4002 粉笔投射物；
        // 学生客户端凭空发 4002 出生包，无论挂在自己手上还是直接发射，都是刷粉笔。
        static readonly Dictionary<ulong, Win> _studentChalk = new Dictionary<ulong, Win>();

        sealed class ChalkWin { internal float Last; internal float At; internal int Bad; }

        sealed class Win { internal float At; internal int N; }

        const int SkillPerSec = 10;
        const int UseItemPerSec = 8;
        const int UseDonePerSec = 8;
        const int DispenserPerSec = 3;
        const int DrawerPerSec = 3;
        const int BananaPerSec = 5;
        const int InkPerSec = 5;
        const int FlashPerSec = 5;
        const int SmokePerSec = 5;
        const int FxPerSec = 8;
        const int BoardPerSec = 12;
        const int ChalkPerSec = 6;
        // 1.9.19：捣蛋值不再按客户端上报的数值累加。只认正常单次增量，
        // 超过就直接丢包（刷分无效），连续超限才拉黑。
        const int ScorePerSec = 3;
        const float ScorePacketCap = 3f;     // 单包增量上限
        const float ScoreSecCap = 8f;        // 1 秒累计上限
        const int ScoreAbuseBan = 10;        // 10 秒内超限次数达到此值 → 拉黑

        // 1.9.0 新增通道的基础频率（每秒），最终阈值仍走 Tune.Limit 随房间规则放大
        const int StunPerSec = 3;
        const int TaserFirePerSec = 8;
        const int TaserImpactPerSec = 8;
        const int SlashPerSec = 8;
        const int SlashFastBan = 3;      // 1.0.21：连续第 3 次「卡冷却」才判超攻速（普攻+技能可零间隔）

        // 1.9.1：出生包硬上限（不随规则放大、不加余量，超限即封）；声音包基础频率
        const int BornHardCap = 8;
        const int SoundPerSec = 5;

        // 1.0.18：粉笔攻速——按粉笔投射物（ID 4002）出生包的间隔判，
        // 间隔低于房间规则「使用粉笔CD」的 60% 记一次，5 秒内累计 3 次才拉黑。
        // 1.0.20：香蕉（EUnitSubType.Food + BananaComponent 的唯一 ID），凭空生成即刷香蕉皮。
        const int BananaItemId = 6020;
        const float StunTol = 1.25f;      // 吹箭眩晕时长上限：道具 Effect[0] × 该容差

        const int ChalkProjectileId = 4002;
        const float ChalkGapRatio = 0.6f;
        const float ChalkWinSpan = 5f;
        const int ChalkBadBan = 3;
        const float ChalkDefaultCD = 0.5f;

        // 1.4.35：学生刷粉笔——非教师身份生成 4002 出生包。
        // 第一次就丢包，10 秒内第 3 次直接拉黑；正常学生没有任何生成粉笔投射物的入口。
        const float StudentChalkWinSpan = 10f;
        const int StudentChalkBan = 3;

        // 1.9.2：出生包挂载点 LocalScale 的合法分量范围（正常手持比例接近 1，缩小药水只减不增）
        const float ScaleMin = 0.05f;
        const float ScaleMax = 2f;

        // 1.9.3：挂载点通道收紧。手持笔的合法 LocalScale 是「物品世界尺寸 / 手骨 lossyScale」，
        // 实测约 0.01，所以不再按局部值卡区间，只按换算后的世界尺寸判（超过即视为放大攻击）
        const float WorldScaleBan = 4f;

        // 1.9.20：抓人（skillID 3）——服务端原生零距离、零阶段、零冷却校验，
        // 客户端才是唯一挡距离的地方，改包即可全场瞬抓。这里按服务端位置权威复算。
        const float CatchStartGrace = 8f;        // 开局保护：上课开始后这几秒内不许抓
        const float CatchDistanceScale = 2f;   // 1.4.18：4→2，原 4 倍等于允许 10 米以上隔空抓
        const float CatchRateSpan = 3f;          // 同一老师抓人频率窗口（秒）
        // 1.0.26：木桩旁「一下打三个人、2 秒挂三个」是正常操作，原 3 次/3 秒正好把第 4 个判违规。
        // 频率只做限流（丢包、不拉黑），阈值抬到 8 次/3 秒；真正的拉黑看「目标是否眩晕」和距离。
        const int CatchRateLimit = 16;           // 窗口内最多几次（只限流，不拉黑）
        const float PairSpan = 10f;              // 同一老师对同一学生的窗口（秒）
        const int PairLimit = 6;                 // 窗口内最多几次，超出视为抓放刷体力（只丢包）
        const float CatchStunMemory = 1.5f;      // 眩晕刚结束的容差：眩晕标志清了但仍可被抱起
        const float NoStunSpan = 10f;            // 未眩晕抓人的观察窗口（秒）
        const int NoStunCatchLimit = 3;          // 已停用（保留常量避免改动其他引用）
        const float FarCatchSpan = 5f;           // 隔空抓观察窗口（秒）
        const int FarCatchLimit = 2;             // 窗口内第几次才算隔空抓

        internal static void Install()
        {
            if (_h != null) return;
            _h = new Harmony("wce.hardban.detect");

            Patch(typeof(SkillMessageHandler), "OnUseSkillMessageRequest", "BeforeSkill");
            Patch(typeof(UnitMessageHandler), "OnUseItemMessageRequest", "BeforeUseItem");
            Patch(typeof(UnitMessageHandler), "OnItemUseCompleted", "BeforeUseDone");
            Patch(typeof(UnitMessageHandler), "OnItemDispenserRequest", "BeforeDispenser");
            Patch(typeof(UnitMessageHandler), "OnDrawerAddItemRequest", "BeforeDrawer");
            Patch(typeof(UnitMessageHandler), "OnBananaPeel", "BeforeBanana");
            Patch(typeof(UnitMessageHandler), "OnInkThrow", "BeforeInk");
            Patch(typeof(UnitMessageHandler), "OnFlashbangThrow", "BeforeFlash");
            Patch(typeof(UnitMessageHandler), "OnSmokeActiveRequest", "BeforeSmoke");
            Patch(typeof(UnitMessageHandler), "OnBubbleGumScaleRequest", "BeforeBubbleScale");
            // 1.0.5：OnSpawnFxSyncRequest 交给 FxGuard 做纯限频处理（原先这里 8 条/秒就拉黑，
            // 正常连放几个道具或一轮吹箭就会踩线，直接把人的特效判成外挂）。

            Patch(typeof(UnitMessageHandler), "OnPlayerInvisibilityRequest", "BeforeInvisible");
            Patch(typeof(UnitMessageHandler), "OnBlackboardWritingRequest", "BeforeBoard");
            Patch(typeof(UnitMessageHandler), "OnChalkHitRequest", "BeforeChalkHit");
            Patch(typeof(ClassroomMessageHandler), "OnTrickCountChangeMessageRequest", "BeforeScore");
            Patch(typeof(ClassroomMessageHandler), "OnClassroomStateChangeMessageRequest", "BeforeClassState");

            // 名单内玩家的走动 / 生成包直接丢
            Patch(typeof(UnitMessageHandler), "OnSyncTransformRequest", "BeforeMove");
            Patch(typeof(UnitMessageHandler), "OnSyncPlayerPoseRequest", "BeforePose");
            Patch(typeof(UnitMessageHandler), "OnSyncHeadTransformRequest", "BeforeHead");
            Patch(typeof(UnitMessageHandler), "OnUnitTeleportPositionMessageRequest", "BeforeTeleport");
            PatchPost(typeof(UnitMessageHandler), "OnUnitTeleportPositionMessageResponse", "AfterTeleport");
            Patch(typeof(UnitMessageHandler), "OnCreateUnitMessageRequest", "BeforeBorn");

            // 1.9.0：眩晕 / 电击 / 攻速
            Patch(typeof(UnitMessageHandler), "OnStudentGetStunRequest", "BeforeStun");
            Patch(typeof(UnitMessageHandler), "OnTaserFire", "BeforeTaserFire");
            Patch(typeof(UnitMessageHandler), "OnTaserImpact", "BeforeTaserImpact");
            Patch(typeof(UnitMessageHandler), "OnTeacherSlashFire", "BeforeSlash");

            // 1.9.1：声音包
            Patch(typeof(UnitMessageHandler), "OnHotPotRequest", "BeforeHotPot");
            Patch(typeof(AudioMessageHandler), "OnPlaySoundRequest", "BeforePlaySound");

            // 1.9.3：挂载点定身/压扁、销毁玩家、进房容错
            Patch(typeof(UnitMessageHandler), "OnUnitMountingPointChangeRequest", "BeforeMountChange");
            Patch(typeof(UnitMessageHandler), "OnUnitDestroyMessageRequest", "BeforeDestroy");
            Patch(typeof(RoomMessageHandler), "OnSetNameRequest", "BeforeName");
            Patch(typeof(RoomMessageHandler), "OnJoinRoomRequest", "BeforeJoin");
            PatchPost2(typeof(RoomMessageHandler), "OnJoinRoomRequest", "AfterJoin");

            // 1.9.4：状态冒用、受力玩家、口中泡泡、身份（选老师）、动画冒用
            Patch(typeof(UnitMessageHandler), "OnUnitStateMessageRequest", "BeforeState");
            Patch(typeof(UnitMessageHandler), "OnUnitAddForceMessageRequest", "BeforeAddForce");
            Patch(typeof(UnitMessageHandler), "OnBubbleInMouseRequest", "BeforeBubbleInMouse");
            Patch(typeof(RoomMessageHandler), "OnPlayerChangeIdentifyRequest", "BeforeIdentify");
            Patch(typeof(AnimationMessageHandler), "OnChangeAnimationRequest", "BeforeAnim");
            Patch(typeof(AnimationMessageHandler), "OnChangeAnimCrossFadeMessageRequest", "BeforeAnimCross");
            Patch(typeof(AnimationMessageHandler), "OnChangeAnimSpeedMessageRequest", "BeforeAnimSpeed");

            Debug.Log("[HardBan] 检测入口：已挂 " + Hooks + " 条，缺失 " + Missing + " 条");
        }

        static void Patch(Type type, string method, string prefix)
        {
            try
            {
                MethodInfo m = null;
                foreach (var cand in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (cand.Name != method) continue;
                    var ps = cand.GetParameters();
                    if (ps.Length == 2 && ps[0].ParameterType == typeof(NetworkConnectionToClient)) { m = cand; break; }
                }
                if (m == null) { Missing++; Debug.LogWarning("[HardBan] 找不到 " + type.Name + "." + method); return; }
                var p = typeof(Detect).GetMethod(prefix, BindingFlags.Static | BindingFlags.NonPublic);
                if (p == null) { Missing++; return; }
                _h.Patch(m, prefix: new HarmonyMethod(p));
                Hooks++;
            }
            catch (Exception e)
            {
                Missing++;
                Debug.LogWarning("[HardBan] 挂载失败 " + type.Name + "." + method + "：" + e.Message);
            }
        }

        /// <summary>只挂后置：用于传送响应落地之后登记锁位。</summary>
        static void PatchPost(Type type, string method, string postfix)
        {
            try
            {
                MethodInfo m = null;
                foreach (var cand in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (cand.Name != method) continue;
                    var ps = cand.GetParameters();
                    if (ps.Length == 1) { m = cand; break; }
                }
                if (m == null) { Missing++; Debug.LogWarning("[HardBan] 找不到 " + type.Name + "." + method); return; }
                var p = typeof(Detect).GetMethod(postfix, BindingFlags.Static | BindingFlags.NonPublic);
                if (p == null) { Missing++; return; }
                _h.Patch(m, postfix: new HarmonyMethod(p));
                Hooks++;
            }
            catch (Exception e)
            {
                Missing++;
                Debug.LogWarning("[HardBan] 后置挂载失败 " + type.Name + "." + method + "：" + e.Message);
            }
        }

        /// <summary>只挂后置：用于进房请求原生逻辑跑完、单位为建好之后落实处罚。</summary>
        static void PatchPost2(Type type, string method, string postfix)
        {
            try
            {
                MethodInfo m = null;
                foreach (var cand in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (cand.Name != method) continue;
                    var ps = cand.GetParameters();
                    if (ps.Length == 2 && ps[0].ParameterType == typeof(NetworkConnectionToClient)) { m = cand; break; }
                }
                if (m == null) { Missing++; Debug.LogWarning("[HardBan] 找不到 " + type.Name + "." + method); return; }
                var p = typeof(Detect).GetMethod(postfix, BindingFlags.Static | BindingFlags.NonPublic);
                if (p == null) { Missing++; return; }
                _h.Patch(m, postfix: new HarmonyMethod(p));
                Hooks++;
            }
            catch (Exception e)
            {
                Missing++;
                Debug.LogWarning("[HardBan] 后置挂载失败 " + type.Name + "." + method + "：" + e.Message);
            }
        }

        // ---------- 公共 ----------

        static bool ServerOnly()
        {
            try { return NetworkServer.active; } catch { return false; }
        }

        static bool IsHostConn(NetworkConnectionToClient c)
        {
            if (c == null) return true;
            try { return c == NetworkServer.localConnection; } catch { return false; }
        }

        /// <summary>判定不通过：当场拉黑，请求丢弃。</summary>
        internal static bool Hit(NetworkConnectionToClient c, ulong uid, string why)
        {
            if (!Sw.Master || AiDecoy.IsDecoy(uid)) return true;
            // 1.1.62：白名单统一兜底，所有检测入口都不再对白名单玩家落黑名单。
            if (uid != 0)
            {
                Unit wu = Core.UnitOf(uid);
                if (wu != null && Whitelist.Is(wu)) return true;
            }
            // 1.1.44：Hit 不再吃任何时间豁免。以前这里同时放行「开局/结算 5 秒」和「解除拉黑 6 秒」，
            // 等于给挂一个合法的免死窗口：卡着换局连发攻击包，处罚全被吞掉。
            // 换局期间确实可能误判的包，改成调用处的 Soft（只丢包不拉黑），不再在处罚入口整体放行。
            if (Sw.Gray) { Debug.Log("[HardBan] 灰度命中（不处罚）：" + why); return true; }
            if (uid == 0)
            {
                // 1.1.59：还没进房、没有单位/名字，先把违规记在连接上；
                // 等进房建好玩家单位后再按名字拉黑，头顶标签才有东西可写。
                if (!IsHostConn(c)) Core.RecordPreJoin(c, why);
                return false;
            }
            try { Core.Kill(c, uid, why); } catch (Exception e) { Debug.LogWarning("[HardBan] 拉黑失败：" + e.Message); }
            return false;
        }

        /// <summary>
        /// 1.1.44：豁免窗内的降级处罚——包照样丢，但不拉黑。
        /// 用于换局 2 秒里确实可能出现的正常包（单位回收、身份短暂错位、频率抖动），
        /// 窗外的同样行为仍然直接拉黑，所以不再有「豁免期整段放行」的口子。
        /// </summary>
        internal static bool Soft(NetworkConnectionToClient c, ulong uid, string why)
        {
            if (!Sw.Master || AiDecoy.IsDecoy(uid)) return true;
            if (Core.InRoundGrace())
            {
                if (ForgeLog(uid))
                    Debug.Log("[HardBan] 豁免窗内已丢包（不拉黑）：" + why);
                return false;
            }
            return Hit(c, uid, why);
        }

        static bool Rate(Dictionary<ulong, Win> table, ulong uid, int limit)
        {
            Win w;
            if (!table.TryGetValue(uid, out w)) { w = new Win { At = Time.unscaledTime }; table[uid] = w; }
            float now = Time.unscaledTime;
            if (now - w.At >= 1f) { w.At = now; w.N = 0; }
            w.N++;
            return w.N <= Tune.Limit(limit);
        }

        static bool Blocked(NetworkConnectionToClient c)
        {
            if (IsHostConn(c)) return false;
            ulong uid = Core.UidOf(c);
            if (Core.InGrace(uid)) return false;
            if (!Sw.DropMove) return false;
            return Core.IsLocked(uid);
        }

        /// <summary>
        /// 1.1.47：严重包专用——不吃「解除拉黑 3 秒」这类个人豁免。
        /// 洪水/销毁/传送/挤压（挂载压扁）这四类包只要发出来就该被挡，
        /// 以前这里走 Blocked()，命中 InGrace 就直接放行，等于刚解除拉黑就能白删白搬 3 秒。
        /// </summary>
        static bool BlockedHard(NetworkConnectionToClient c)
        {
            if (IsHostConn(c)) return false;
            ulong uid = Core.UidOf(c);
            // 1.1.62：白名单优先。以前这里先看 IsLocked，白名单玩家一旦被共享名单
            // 重新锁上，走动/出生/挂载包还是会整段被丢，白名单等于没生效。
            Unit wu = Core.UnitOf(uid);
            if (wu != null && Whitelist.Is(wu)) return false;
            // 只保留「关押中丢包」这一层，不再看 InGrace/InRoundGrace 之类的时间窗。
            if (!Sw.DropMove) return false;
            return Core.IsLocked(uid);
        }

        // ---------- 走动 / 生成拦截 ----------

        static bool BeforeMove(NetworkConnectionToClient __0, SyncTransform_C2S __1)
        {
            ulong uid = Core.UidOf(__0);
            Unit me = Core.UnitOf(uid);
            if (me != null && Whitelist.Is(me)) return true;   // 1.1.62：白名单优先
            // 1.1.36：关押中只认服务端权威位置，客户端自己的移动包一律丢（防止自己挪出走廊）
            if (uid != 0 && Core.IsLocked(uid)) return false;
            // 1.1.50：关押记录万一没跟上重建后的单位（UID 变了），按身份照样锁死移动，
            // 否则黑名单玩家第二局会像正常玩家一样满图跑。
            if (uid != 0 && Core.IsBanned(Core.UnitOf(uid))) return false;
            // 1.1.42：豁免只覆盖「自己单位的走动包」。替别人同步坐标（__1.UnitUID != uid）
            // 一律按正常规则处理，结算窗里也一样，不再被 5 秒豁免整段放行。
            if (Core.InRoundGrace() && (__1.UnitUID == 0 || __1.UnitUID == uid) && Core.GraceQuota(uid)) return true;
            if (!ServerOnly()) return true;
            // 1.9.20：位置包不再接受「替别人同步坐标」。原生只认包里的 UnitUID，
            // 不校验发送者，改包即可把任意单位（含房主）瞬移到别处。
            // 1.0.25：改成和原生 IsUnitPoseSender 同口径，只认「玩家身体被别人代理」才拉黑。
            // 原逻辑是「目标 UID 存在就拉黑」，玩家推椅子/搬桌子/拿道具发的位置包也命中，
            // 天天误封；而且换身份、重进房后旧单位还在字典里，自己的旧 UID 包同样被当成冒用。
            if (uid != 0 && __1.UnitUID != 0 && __1.UnitUID != uid && !IsHostConn(__0))
            {
                Unit t = Core.UnitOf(__1.UnitUID);
                if (t == null) return false;                       // 目标已不存在：丢包
                if (t.isPlayer)
                {
                    if (IdentityRefresh.Busy || Core.InIdentityGrace()) return false;   // 换身份期间 UID 会短暂对不上
                    return PoseSpoof(__0, uid, __1.UnitUID, "位置包");
                }
                // 非玩家单位：原生按 join 前缀判归属，同 join 的道具/家具归他，合法放行
                if (SameJoin(uid, t.UID)) { Core.NoteMove(uid); return !Blocked(__0); }
                return false;                                      // 别人的道具：丢包，不拉黑
            }
            if (TeleportHold.Held(__1.UnitUID)) return false;
            Core.NoteMove(uid);
            return !Blocked(__0);
        }

        static bool BeforePose(NetworkConnectionToClient __0, SyncPlayerPose_C2S __1)
        {
            ulong uid = Core.UidOf(__0);
            Unit me = Core.UnitOf(uid);
            if (me != null && Whitelist.Is(me)) return true;   // 1.1.62：白名单优先
            if (uid != 0 && Core.IsLocked(uid)) return false;   // 1.1.36：关押中姿势也由服务端接管
            // 1.1.42：豁免只覆盖自己的姿势包，替别人发姿势照样判
            if (Core.InRoundGrace() && (__1.UnitUID == 0 || __1.UnitUID == uid) && Core.GraceQuota(uid)) return true;
            if (!ServerOnly()) return true;
            if (uid != 0 && __1.UnitUID != 0 && __1.UnitUID != uid && !IsHostConn(__0))
            {
                Unit t = Core.UnitOf(__1.UnitUID);
                if (t == null) return false;
                if (t.isPlayer)
                {
                    if (IdentityRefresh.Busy || Core.InIdentityGrace()) return false;
                    return PoseSpoof(__0, uid, __1.UnitUID, "姿势包");
                }
                if (SameJoin(uid, t.UID)) { Core.NoteMove(uid); return !Blocked(__0); }
                return false;
            }
            if (TeleportHold.Held(__1.UnitUID)) return false;
            Core.NoteMove(uid);
            return !Blocked(__0);
        }

        /// <summary>UID 高 32 位是加入批次（joinId），同一批次里的道具/家具归同一个客户端。</summary>
        static bool SameJoin(ulong a, ulong b)
        {
            return (uint)(a >> 32) == (uint)(b >> 32);
        }

        // 1.0.30：位置/姿势包「替别人同步玩家坐标」不再一次就拉黑。
        // 换老师、换学生、一键解控、重进房这些时刻连接与单位的对应关系会短暂错位，
        // 正常客户端也会发出一条目标对不上的包，之前一次即封就是误封来源。现在一律先丢包
        // （改包瞬移本身已经被挡住），只有同一发送者反复替同一目标发，才当作改包证据拉黑。
        static readonly Dictionary<string, Win> _poseSpoof = new Dictionary<string, Win>();
        const float SpoofSpan = 10f;
        const int SpoofBan = 5;

        // 1.1.73：道具传送包的真实用途是“道具回到创建点”（ReturnToCreateMountPos）。
        // 正常流程会先把 MountingPoint 清掉再发包，所以服务端看到的 holder 是 0；
        // 旧逻辑把它当成“holder=0 的公共道具”累计，厕所 Plunger 每用一次归位就被记一次。
        // 这里不再按距离/持有人猜，直接和 Unit.createPosition 对比：只有落点就是创建点才放行。
        static readonly Dictionary<string, Win> _propMove = new Dictionary<string, Win>();
        const float PropMoveSpan = 10f;
        const int PropMoveBan = 3;             // 1.1.73：2→3，给网络抖动/归位留一次余量
        const float CreatePosTol = 0.75f;      // 创建点比对容差（客户端/服务端同源，实际误差远小于此）

        static bool PoseSpoof(NetworkConnectionToClient c, ulong uid, ulong target, string what)
        {
            string key = uid + ":" + target + ":" + what;
            if (!WindowKey(_poseSpoof, key, SpoofSpan, SpoofBan))
                return Hit(c, uid, what + "：反复替 " + target + " 同步坐标（" + SpoofSpan.ToString("F0")
                    + " 秒内超过 " + SpoofBan + " 次）");
            if (ForgeLog(uid))
                Debug.Log("[HardBan] " + what + "目标对不上，已丢包（不拉黑）："
                    + Core.NameOf(Core.UnitOf(uid)) + " → " + target);
            return false;
        }

        static bool PropMoveSpoof(NetworkConnectionToClient c, ulong uid, Unit t, string why)
        {
            string key = uid + ":" + t.UID;
            if (!WindowKey(_propMove, key, PropMoveSpan, PropMoveBan))
                return Hit(c, uid, why + "：同一件道具 " + PropMoveSpan.ToString("F0")
                    + " 秒内超过 " + PropMoveBan + " 次远距离搬运");
            if (ForgeLog(uid))
                Debug.Log("[HardBan] 丢弃道具传送包（落点不是创建点）："
                    + Core.NameOf(Core.UnitOf(uid)) + " → " + UnitKind.Describe(t) + "（" + t.UID + "）");
            return false;
        }

        /// <summary>1.1.73：落点是否就是这件道具的创建点。正常归位包就是 SendUnitTeleportPos(UID, createPosition, createRotation)。</summary>
        static bool AtCreatePos(Unit t, Vector3 dest)
        {
            if (t == null) return false;
            try
            {
                Vector3 c = t.createPosition;
                // createPosition 未初始化时是 zero；不要因此把“传送到世界原点”放行。
                if (Mathf.Abs(c.x) < 0.001f && Mathf.Abs(c.y) < 0.001f && Mathf.Abs(c.z) < 0.001f)
                    return false;
                return Vector3.Distance(dest, c) <= CreatePosTol;
            }
            catch { return false; }
        }

        static bool BeforeHead(NetworkConnectionToClient __0, SyncHeadTransform_C2S __1)
        {
            // 1.1.44：换局窗口只放行「自己单位的头部包」，替别人转脑袋照样按锁位判。
            ulong hu = Core.UidOf(__0);
            if (Core.InRoundGrace() && (__1.UnitUID == 0 || __1.UnitUID == hu) && Core.GraceQuota(hu)) return true;
            return !TeleportHold.Held(__1.UnitUID);
        }

        /// <summary>服务端刚把某个真人单位传到位：登记 1 秒锁位，挡住他客户端马上发回来自的旧坐标/姿势。</summary>
        static void AfterTeleport(UnitTeleportPositionMessageResponse_S2C __0)
        {
            try
            {
                if (!NetworkServer.active) return;
                // 1.0.2：任何服务端传送都登记一次（校车 boarding、上课/结算、电梯、我们自己的拉回），
                // 移速与飞行判定据此重新起锚，别把「系统传送」算成每秒二十米。
                Core.NoteServerTeleport(__0.unitUID);
                if (TeleportHold.Suppress) return;             // 锁位补发自己发的，不续期
                Unit u = Core.UnitOf(__0.unitUID);
                if (u == null || !u.isPlayer) return;          // NPC 没有客户端，压一次就到位
                if (u.UID == Core.SelfUid()) return;           // 房主自己不动
                TeleportHold.Arm(u.UID, __0.position, __0.rotation.y, __0.floor);
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 传送锁位登记失败：" + e.Message); }
        }
        static bool IsNormalClassRingReturn(Unit t, Vector3 dest)
        {
            if (t == null || t.ID != 4007 || t.UnitSubType != EUnitSubType.StartClassRing) return false;
            try { if (t.GetComponent<StartClassRingComponent>() == null) return false; } catch { return false; }
            return AtCreatePos(t, dest);
        }

        static bool BeforeTeleport(NetworkConnectionToClient __0, UnitTeleportPositionMessageRequest_C2S __1)
        {
            // 1.1.42：传送包不吃豁免。搬别人（玩家/设施/木桩）在任何时刻都直接判。
            if (BlockedHard(__0)) return false;
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            Unit me = Core.UnitOf(uid);
            if (me != null && Whitelist.Is(me)) return true;   // 1.1.62：白名单优先
            if (Core.IsLocked(uid)) return false;   // 1.1.36：关押中不接受他自己的传送包
            Vector3 p = __1.position;
            if (float.IsNaN(p.x) || float.IsInfinity(p.x)
                || float.IsNaN(p.y) || float.IsInfinity(p.y)
                || float.IsNaN(p.z) || float.IsInfinity(p.z))
                return Hit(__0, uid, "传送包：非有限坐标");
            // 带楼层传送是房主/电梯权威，客户端合法传送（物品回创建位）floor 恒为 0
            if (__1.floor > 0)
                return Hit(__0, uid, "传送包：客户端带楼层传送（楼层 " + __1.floor + "）");
            // 1.0.9：客户端只能搬自己的单位或实物道具。
            // 搬别人的模型（玩家 / 木桩 / 桌椅柜门 / 黑板 / 教学物）一律拉黑 —— 原生服务端这条包零校验，
            // 改包就能把任意单位挪走，木桩被搬走等于罚站系统直接失效。
            Unit t = Core.UnitOf(__1.unitUID);
            if (t == null) return true;
            if (t.UID == uid)
            {
                // 1.0.11：自己的传送包只登记「自报位移」，不再当作系统传送重新起锚；
                // 移速判定仍按真实位移走，改包瞬移不再免疫测速。
                Core.NoteSelfTeleport(uid);
                return true;
            }
            if (t.isPlayer)
            {
                // 1.0.25：全房换身份期间单位 UID 会整批重发，旧 UID 的传送包不是冒用
                if (IdentityRefresh.Busy) return false;
                return Hit(__0, uid, "传送包：传送玩家单位（目标 " + __1.unitUID + "）");
            }
            if (!UnitKind.IsProp(t))
            {
                // 1.4.44：原生 ReturnToCreateMountPos 也会作用于场景单位。
                // 只放行上课铃回到服务端记录的创建点；搬到任何其他位置仍然硬判。
                if (IsNormalClassRingReturn(t, p)) return true;
                return Hit(__0, uid, "传送包：搬动非道具模型（" + UnitKind.Describe(t) + "，目标 " + __1.unitUID + "）");
            }
            // 1.1.67：道具归属不再只看创建批次。玩家 A 拿玩家 B 生成的道具（包括两个人
            // 同时抢同一个 Plunger）时，服务端当前持有者已经是 A；只看 join/创建者会把
            // A 的正常持有/使用判成「搬动别人的道具」。
            ulong holder = HolderOf(t);
            if (t.UID == uid || SameJoin(uid, t.UID) || Core.CreatorOf(t) == uid || holder == uid)
                return true;
            if (holder != 0UL && holder != uid)
            {
                // 道具现在确实在别人手里：正常抢拿失败/网络延迟也会发这条旧预测包，
                // 只丢包不拉黑；真正反复搬同一件才在 PropMoveSpoof 里累计。
                if (ForgeLog(uid))
                    Debug.Log("[HardBan] 丢弃道具传送包（当前持有者 " + holder + "）："
                        + Core.NameOf(Core.UnitOf(uid)) + " → " + UnitKind.Describe(t) + "（" + t.UID + "）");
                return false;
            }

            // 1.1.73：正常归位包（落点=创建点）一律放行。它会把 MountingPoint 清掉，
            // 所以 holder 往往是 0；旧版在这里把它当“搬动不属于自己的道具”累计，造成厕所 Plunger 误封。
            if (AtCreatePos(t, p))
                return true;

            return PropMoveSpoof(__0, uid, t, "传送包：搬动不属于自己的道具（"
                + UnitKind.Describe(t) + "，目标 " + __1.unitUID + "）");
        }

        // ---------- 1.9.3：挂载点 / 销毁 / 进房 ----------

        /// <summary>挂载点变更：外挂用它挂载玩家（含房主）与恶意 LocalScale 压扁；isSync=false 是原生合法值，不封。</summary>
        static bool BeforeMountChange(NetworkConnectionToClient __0, UnitMountingPointChange_C2S __1)
        {
            if (BlockedHard(__0)) return false;
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            Unit me = Core.UnitOf(uid);
            if (me != null && Whitelist.Is(me)) return true;   // 1.1.62：白名单优先

            Unit target = Core.UnitOf(__1.UnitUID);
            MountingPointDataNet mp = __1.MountingPointDataNet;

            // 玩家单位没有被客户端挂载的合法流程，挂载变更只针对物品
            if (target != null && target.isPlayer)
            {
                RestoreMount(target);   // 先复原受害单位（含房主自己），再处罚发送者
                VictimGuard.Mark(target.UID);
                return HitHard(__0, uid, "挂载点包：目标为玩家单位（" + __1.UnitUID + "）");
            }
            // 1.1.42：把非道具模型（门/黑板/桌椅/设施/木桩）挂到玩家身上 = 改非道具模型，
            // 不管在不在豁免窗里都硬拦。正常玩法里没有「设施挂人」这条流程。
            if (target != null && !UnitKind.IsProp(target) && mp.HaveValue && mp.MountingUID != 0UL)
            {
                Unit holder = Core.UnitOf(mp.MountingUID);
                if (holder != null && holder.isPlayer)
                {
                    // 1.1.54：扫帚（Broom 621）是正常手持物，之前被当成「设施」，
                    // 玩家自己拿扫帚扫地也会被这条判成「挂到玩家身上」。已在 UnitKind 归为道具。
                    VictimGuard.Mark(holder.UID);
                    return HitHard(__0, uid, "挂载点包：把非道具模型挂到玩家身上（"
                        + UnitKind.Describe(target) + " → " + mp.MountingUID + "）");
                }
            }

            // 1.1.62：道具挂到别人身上也算改包。正常只有“自己拿自己的道具”，
            // 挂到其他玩家身上会被用来卡模型、挡视野、把道具粘在别人身上。
            if (target != null && UnitKind.IsProp(target) && mp.HaveValue && mp.MountingUID != 0UL)
            {
                Unit holder = Core.UnitOf(mp.MountingUID);
                if (holder != null && holder.isPlayer && holder.UID != uid)
                {
                    VictimGuard.Mark(holder.UID);
                    try { RestoreMount(holder); } catch { }
                    return HitHard(__0, uid, "挂载点包：把道具挂到别的玩家身上（"
                        + UnitKind.Describe(target) + " → " + mp.MountingUID + "）");
                }
            }
            // 挂载缩放：合法手持的 LocalScale = 物品世界尺寸 / 手骨 lossyScale（实测手持笔约 0.01），
            // 所以不能按局部值判断大小，只能换算成世界尺寸再比。
            if (mp.HaveValue && mp.UseLocalPose)
            {
                string why = BadMountScale(mp);
                if (why != null) return HitHard(__0, uid, "挂载点包：" + why);
            }
            if (!mp.HaveValue || mp.MountingUID != uid) SoundPolicy.BeforeRelease(uid, target);
            return true;
        }

        /// <summary>把挂载后的世界尺寸换算出来再判：非有限、零负、明显超出物品正常体积才拦。</summary>
        static string BadMountScale(MountingPointDataNet mp)
        {
            Vector3 sc = mp.LocalScale;
            string val = sc.x.ToString("F3") + ", " + sc.y.ToString("F3") + ", " + sc.z.ToString("F3");
            if (float.IsNaN(sc.x) || float.IsInfinity(sc.x)
                || float.IsNaN(sc.y) || float.IsInfinity(sc.y)
                || float.IsNaN(sc.z) || float.IsInfinity(sc.z))
                return "缩放含非有限值（" + val + "）";
            if (sc.x <= 0f || sc.y <= 0f || sc.z <= 0f)
                return "缩放含零或负分量（" + val + "）";

            // 没有挂点父级时无法换算世界尺寸，只保留最基本的分量上限，避免误封正常手持
            Unit holder = Core.UnitOf(mp.MountingUID);
            if (holder == null) return null;

            Transform part = null;
            try { part = holder.GetPartRoot(mp.MountingPoint); } catch { }
            if (part == null) return null;

            Vector3 parent = part.lossyScale;
            if (Mathf.Abs(parent.x) < 1e-6f || Mathf.Abs(parent.y) < 1e-6f || Mathf.Abs(parent.z) < 1e-6f) return null;

            Vector3 world = new Vector3(sc.x * parent.x, sc.y * parent.y, sc.z * parent.z);
            string w = world.x.ToString("F2") + ", " + world.y.ToString("F2") + ", " + world.z.ToString("F2");
            float mx = Mathf.Max(Mathf.Abs(world.x), Mathf.Abs(world.y), Mathf.Abs(world.z));
            if (mx > WorldScaleBan)
                return "世界尺寸被放大到 " + w + "（局部 " + val + "）";
            return null;
        }

        /// <summary>
        /// 改名包：被拉黑的人不允许再改名字。以前只靠每 2~5 秒重写头顶标签，
        /// 对方循环改名的速度比刷新快，标签就会一直被他盖掉。这里直接丢包，
        /// 名单匹配仍按 PlayerID / SteamID，改不改名都不影响封禁。
        /// </summary>
        static bool BeforeName(NetworkConnectionToClient __0, SetNameRequest_C2S __1)
        {
            if (!ServerOnly() || IsHostConn(__0)) return true;
            Unit u = Core.UnitOf(__1.UID);
            if (u == null || !u.isPlayer) return true;
            if (!Core.IsLocked(u.UID) && !Core.IsBanned(u)) return true;

            // 1.1.59：还没记到真名时放行第一次改名。
            // 不然「进房前就被拉黑」的人在名字同步这一步就被挡掉，服务端永远不知道他叫什么，
            // 头顶标签只能写「未知玩家」，更没法显示违规原因。
            string known = Rename.RealName(u.UID, Core.RawNameOf(u));
            if (string.IsNullOrEmpty(known))
            {
                Debug.Log("[HardBan] 首次名字同步放行（名单内，等真名记下后再锁）");
                return true;
            }

            ulong uid = Core.UidOf(__0);
            if (ForgeLog(uid))
                Debug.Log("[HardBan] 丢弃改名包：" + Core.NameOf(u) + "（名单内，名字已锁定）");
            try { Rename.Apply(u.UID, Core.NameOf(u), Core.ReasonOf(u.UID), Core.KickLeftOf(u.UID)); } catch { }
            return false;
        }

        // ---------- 1.1.41：销毁包硬拦 ----------

        static readonly Dictionary<ulong, Win> _destroyWin = new Dictionary<ulong, Win>();
        static float _destroyLogAt;
        internal static int DestroyBlocked;

        static int DestroyCount(ulong key)
        {
            Win w;
            if (!_destroyWin.TryGetValue(key, out w)) { w = new Win { At = Time.unscaledTime }; _destroyWin[key] = w; }
            float now = Time.unscaledTime;
            if (now - w.At >= 4f) { w.At = now; w.N = 0; }
            w.N++;
            return w.N;
        }

        static ulong DestroyKey(NetworkConnectionToClient c, ulong uid)
        {
            if (uid != 0) return uid;
            int id = -1;
            try { id = c != null ? c.connectionId : -1; } catch { }
            return (1UL << 63) | (ulong)(uint)(id + 2);
        }

        static ulong HolderOf(Unit u)
        {
            try
            {
                RoleData rd = u.GetData<RoleData>();
                if (rd == null) return 0UL;
                MountingPointDataNet mp = rd.NetData.MountingPointNet;
                return mp.HaveValue ? mp.MountingUID : 0UL;
            }
            catch { return 0UL; }
        }

        /// <summary>
        /// 不受「开局/结算豁免」影响的处罚。统治性破坏（删单位、删设施）必须当场断：
        /// 走普通 Hit 的话，这一秒撞上全量豁免就会被放行，而且连日志都不会留。
        /// </summary>
        internal static bool HitHard(NetworkConnectionToClient c, ulong uid, string why, bool kickNow = false)
        {
            DestroyBlocked++;
            if (!Sw.Master) return true;
            if (uid != 0)
            {
                Unit wu = Core.UnitOf(uid);
                if (wu != null && Whitelist.Is(wu)) return true;
            }
            if (Sw.Gray) { Debug.Log("[HardBan] 灰度命中（不处罚）：" + why); return true; }
            if (uid == 0)
            {
                if (!IsHostConn(c)) Core.RecordPreJoin(c, why);
                Debug.LogWarning("[HardBan] 硬拦（认不出发送者，已记录待进房处理）：" + why);
                return false;
            }
            try
            {
                Core.Kill(c, uid, why);
                // 1.1.68：销毁/状态冒用这类会直接造成卡顿或定身的包，不再等 30 秒倒计时，
                // 命中当场断开并写入进房拦截；普通命中仍走原来的关押 + 倒计时。
                if (kickNow) Core.KickAndBlock(c, uid, why + "（当场断开）");
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 拉黑失败：" + e.Message); }
            return false;
        }

        /// <summary>销毁包：客户端销毁玩家单位会让房间残留空引用，卡死后续全部进房。
        /// 1.0.9 起除实物道具外，任何模型（设施 / 门 / 黑板 / 教学物 / 处罚木桩）都不许客户端删。
        /// 1.1.41：不再受任何豁免。1.1.40 及以前本函数第一行 `InRoundGrace()` 直接放行，
        /// 加上 Hit() 内部也放行，于是挂只要卡在结算/开局的 5 秒豁免窗里连发销毁包，
        /// 就能把整房的门、黑板、桌椅、木桩全删干净，而且一条日志都不留下。</summary>
        static bool BeforeDestroy(NetworkConnectionToClient __0, UnitDestroyMessageRequest_C2S __1)
        {
            if (!ServerOnly()) return true;        // 客户端侧这条消息不归我们管
            if (IsHostConn(__0)) return true;      // 房主自己（ItemUI 清物品等）

            ulong uid = Core.UidOf(__0);
            int n = DestroyCount(DestroyKey(__0, uid));

            // 身份切换时正常消耗品也可能先到。未知来源始终丢弃，不单凭缺少身份记黑。
            Unit t = Core.UnitOf(__1.unitUID);
            if (uid == 0)
            {
                if (n > 25 || (t != null && (t.isPlayer || !UnitKind.IsProp(t))))
                    HitHard(__0, 0UL, n > 25 ? "销毁洪泛：4 秒内 " + n + " 条销毁包"
                        : "销毁包：请求删除玩家或场景单位（目标 " + __1.unitUID + "）", true);
                return false;
            }

            if (t == null)
            {
                // 目标不存在时原生仍然会 OnUnitDestroyMessageResponse + 全房广播，
                // 这才是卡顿来源。1.1.68 直接丢给原生之前挡住；1.1.69 连轰炸也不再断开，
                // 因为包已经被 prefix 吃掉，不会产生广播，没有断开的必要。
                return false;
            }

            if (t.isPlayer)
                return HitHard(__0, uid, "销毁包：销毁玩家单位（目标 " + __1.unitUID + "）", true);

            if (!UnitKind.IsProp(t))
                return HitHard(__0, uid, "销毁包：删除非道具模型（" + UnitKind.Describe(t)
                    + "，目标 " + __1.unitUID + "）", true);

            // 道具：只能删自己手里 / 自己身上的，别人的一律挡。
            ulong holder = HolderOf(t);
            if (holder != 0UL && holder != uid)
            {
                if (Time.unscaledTime - _destroyLogAt > 2f)
                {
                    _destroyLogAt = Time.unscaledTime;
                    Debug.Log("[HardBan] 丢弃销毁包：删除别人的道具（" + UnitKind.Describe(t)
                        + "，目标 " + __1.unitUID + "，持有者 " + holder + "）");
                }
                return false;
            }

            // 洪泛：4 秒 25 条以上，按销毁包判掉（正常扔粉笔、用道具碰不到这个数）
            if (n > 25)
                return HitHard(__0, uid, "销毁洪泛：4 秒内 " + n + " 条销毁包", true);

            SoundPolicy.BeforeRelease(uid, t);
            return true;
        }

        // ---------- 1.1.41：房间结构巡检 ----------

        static int _structLast = -1;
        static float _structAt;
        static float _structWarnAt;

        /// <summary>每秒数一次「非玩家、非道具」的结构物件。1 秒掉 10 个以上就报警。
        /// 结算/开局豁免期间直接重置基准，避免正常换局误报。</summary>
        internal static void WatchStructure()
        {
            if (!ServerOnly()) return;
            float now = Time.unscaledTime;
            if (now - _structAt < 1f) return;
            _structAt = now;
            if (Core.InRoundGrace()) { _structLast = -1; return; }   // 换局本来就会重建场景
            try
            {
                var um = MonoSingletonT<UnitManager>.Instance;
                if (um == null || um.unitsDict == null) { _structLast = -1; return; }
                int n = 0;
                foreach (Unit u in um.unitsDict.Values)
                {
                    if (u == null || u.isPlayer) continue;
                    if (!UnitKind.IsProp(u)) n++;
                }
                if (_structLast > 0 && n + 10 <= _structLast)
                {
                    int lost = _structLast - n;
                    Debug.LogWarning("[HardBan] 房间结构 1 秒内少 " + lost + " 个（" + _structLast + " → " + n + "），可能有销毁包穿透");
                    if (now - _structWarnAt > 20f)
                    {
                        _structWarnAt = now;
                        try
                        {
                            Toasts.Notice("房间物件数量变化",
                                "1 秒内少了 " + lost + " 个物件（" + _structLast + " → " + n + "）。\n请先核对场景或地图是否发生变化。");
                        }
                        catch { }
                    }
                }
                _structLast = n;
            }
            catch { _structLast = -1; }
        }

        /// <summary>进房前容错：清理房间内 RoleData 为空的坏引用，已污染房间也能恢复进人。</summary>
        static bool BeforeJoin(NetworkConnectionToClient __0, JoinRoom_C2S __1)
        {
            if (!ServerOnly()) return true;
            try { Core.RememberPreJoinName(__0, __1.RoomPlayerInfo.NetData.Name); } catch { }
            try { JoinGuard.Clean(); }
            catch (Exception e) { Debug.LogWarning("[HardBan] 进房容错清理异常：" + e); }
            return true;
        }

        /// <summary>1.1.59：进房请求原生逻辑跑完、单位为建好之后，落实进房前的违规记录。</summary>
        static void AfterJoin(NetworkConnectionToClient __0, JoinRoom_C2S __1)
        {
            try { Core.ApplyPreJoin(__0); } catch (Exception e) { Debug.LogWarning("[HardBan] 进房后落实违规失败：" + e.Message); }
        }

        /// <summary>受害单位挂载复原：恢复同步、缩放归 1、解除父级。</summary>
        static void RestoreMount(Unit victim)
        {
            try
            {
                MountingPointDataNet fix = default(MountingPointDataNet);
                fix.HaveValue = true;
                fix.isSync = true;
                fix.UseLocalPose = false;
                fix.resetLocalScale = true;
                fix.MountingUID = 0UL;
                fix.MountingPoint = EUnitPartType.None;
                victim.SetMountingPoint(fix, false);
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 挂载复原失败：" + e.Message); }
        }

        // ---------- 1.9.4：状态 / 受力 / 泡泡 / 身份 / 动画 ----------

        static bool Finite(Vector3 v)
        {
            return !float.IsNaN(v.x) && !float.IsInfinity(v.x)
                && !float.IsNaN(v.y) && !float.IsInfinity(v.y)
                && !float.IsNaN(v.z) && !float.IsInfinity(v.z);
        }

        /// <summary>
        /// 状态包：合法客户端只发自己单位的状态。1.9.7 起不再一票拉黑：
        /// 目标解析不到 → 放行（原生自己会忽略）；同一玩家换身份后的旧/新单位（PlayerID 相同）
        /// → 放行；非玩家单位 → 只丢弃；真人冒用 → 首次丢弃并记，10 秒内复发才拉黑。
        /// </summary>
        static bool BeforeState(NetworkConnectionToClient __0, UnitStateMessageRequest_C2S __1)
        {
            // 1.1.42：豁免只覆盖「改自己的状态」。冒用别人身份改状态在任何时刻都判。
            if (BlockedHard(__0)) return false;
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong sender = Core.UidOf(__0);
            if (sender == 0) return true;
            if (Core.InRoundGrace() && __1.UnitUID == sender && Core.GraceQuota(sender)) return true;
            // 1.1.36：被关押的人不能自己改状态（含发 0 解抓、发别的状态挣脱），只认服务端发的 102
            if (Core.IsLocked(__1.UnitUID) && __1.StateID != 102)
            {
                Debug.Log("[HardBan] 丢弃状态包：被关押者想改自己的状态 "
                    + Core.NameOf(Core.UnitOf(__1.UnitUID)) + " → " + __1.StateID);
                return false;
            }
            if (__1.UnitUID == sender) return true;

            Unit v = Core.UnitOf(__1.UnitUID);
            if (v == null) return true;              // 单位已回收/延迟解析：交给原生忽略
            if (SameOwner(sender, v)) return true;   // 换身份留下的旧单位仍属本人
            if (!v.isPlayer) return false;           // 指向 NPC：丢弃，不封

            // 1.1.68：原生 OnUnitStateMessageRequest 不校验发送者是不是目标本人，
            // 学生端可以直接发老师的 UnitUID + StateID（0/1）让老师原地播放走路动画。
            // 正常客户端没有任何替别人改状态的调用点，首次命中直接复原并断开。
            Core.RestoreIdle(v);
            VictimGuard.Mark(v.UID);
            return HitHard(__0, sender, "状态包：对其他玩家改状态（目标 " + __1.UnitUID
                + "，状态 " + __1.StateID + "）", true);
        }

        /// <summary>目标单位与发送者是否同一玩家（换身份会新建单位，PlayerID 保持不变）。</summary>
        static bool SameOwner(ulong sender, Unit target)
        {
            try
            {
                string a = Core.PlayerIdOf(Core.UnitOf(sender));
                string b = Core.PlayerIdOf(target);
                return a.Length > 0 && a == b;
            }
            catch { return false; }
        }

        /// <summary>受力包：玩家目标无合法流程（含强制上跳）；非有限力/坐标即封。</summary>
        static bool BeforeAddForce(NetworkConnectionToClient __0, UnitAddForceMessageRequest_C2S __1)
        {
            // 1.1.42：受力包不吃豁免（对玩家施力 = 把人吹飞/拽走，结算窗里同样拦）
            if (BlockedHard(__0)) return false;
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong sender = Core.UidOf(__0);
            if (sender == 0) return true;

            if (!Finite(__1.force) || !Finite(__1.startPos))
                return Hit(__0, sender, "受力包：力或坐标含非有限值");

            Unit t = Core.UnitOf(__1.unitUID);
            if (t != null && t.isPlayer)
            {
                try { t.GetComponent<ForceComponent>()?.SetVelocity(Vector3.zero); } catch { }
                // 每个攻击包都刷新保护窗口，持续攻击期间受害者不会被飞行检测误判
                VictimGuard.Mark(t.UID);
                return Hit(__0, sender, "受力包：对玩家施加力（目标 " + __1.unitUID + "）");
            }
            return true;
        }

        /// <summary>口中泡泡：unitUID 是口香糖物品自身 UID（BubbleGumComponent 挂在物品上），不是玩家。
        /// 能解析到、却不带 BubbleGumComponent 才是伪造；正常口香糖放行。</summary>
        static bool BeforeBubbleInMouse(NetworkConnectionToClient __0, BubbleInMouseRequest_C2S __1)
        {
            if (BlockedHard(__0)) return false;
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong sender = Core.UidOf(__0);
            if (sender == 0) return true;

            Unit gum = Core.UnitOf(__1.unitUID);
            if (gum != null && gum.GetComponent<BubbleGumComponent>() == null)
                return HitHard(__0, sender, "口中泡泡：目标非口香糖单位（伪造，目标 " + __1.unitUID + "）");
            return true;
        }

        /// <summary>身份请求：拉黑玩家选老师直接丢包；归属不一致丢包。</summary>
        static bool BeforeIdentify(NetworkConnectionToClient __0, PlayerChangeIdentifyRequest_C2S __1)
        {
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong sender = Core.UidOf(__0);
            if (sender == 0) return true;
            if (__1.UID != sender) return false;

            if (__1.isTeacher)
            {
                Unit u = Core.UnitOf(sender);
                if (u != null && Core.IsBanned(u)) return false;
            }
            return true;
        }

        static bool BeforeAnim(NetworkConnectionToClient __0, ChangeAnimationRequest_C2S __1)
        {
            return AnimOwnership(__0, __1.UnitUID);
        }

        static bool BeforeAnimCross(NetworkConnectionToClient __0, ChangeAnimCrossFadeMessageRequest_C2S __1)
        {
            return AnimOwnership(__0, __1.unitUID);
        }

        static bool BeforeAnimSpeed(NetworkConnectionToClient __0, ChangeAnimSpeedMessageRequest_C2S __1)
        {
            return AnimOwnership(__0, __1.unitUID);
        }

        /// <summary>动画冒用：目标为其他玩家即封发送者并保护受害者；物品/NPC 目标放行。</summary>
        static bool AnimOwnership(NetworkConnectionToClient c, ulong targetUid)
        {
            if (Blocked(c)) return false;
            if (!ServerOnly() || IsHostConn(c)) return true;
            ulong sender = Core.UidOf(c);
            if (sender == 0) return true;
            if (targetUid == sender) return true;

            Unit v = Core.UnitOf(targetUid);
            if (v == null || !v.isPlayer) return true;

            // 1.2.01：结算/准备阶段游戏自己会给其他玩家播结算、开场、传送动画，
            // 这些是原生 S2C 行为，不能再当成“强放动画”拉黑。只在正式上课中判。
            bool classing = true;
            try
            {
                var cm = MonoSingletonT<ClassroomManager>.Instance;
                if (cm != null) classing = cm.curState == EClassroomState.Classing;
            }
            catch { classing = true; }
            if (!classing || Core.InRoundGrace()) return true;

            Unit me = Core.UnitOf(sender);
            if (me != null && Whitelist.Is(me)) return true;

            VictimGuard.Mark(v.UID);
            return HitHard(c, sender, "动画包：对其他玩家强放动画（目标 " + targetUid + "）");
        }

        static readonly Dictionary<ulong, Win> _bornWin = new Dictionary<ulong, Win>();

        // 1.1.46：同一发送者、同一个物品 ID 的凭空生成计数（30 秒窗口）。
        // 有人往自己背后连续堆同一件道具（转圈挂件）就是这样刷出来的。
        static readonly Dictionary<ulong, int> _sameBornId = new Dictionary<ulong, int>();
        static readonly Dictionary<ulong, float> _sameBornAt = new Dictionary<ulong, float>();
        static readonly Dictionary<ulong, int> _sameBornN = new Dictionary<ulong, int>();

        static int SameItemBump(ulong uid, int id)
        {
            float now = Time.unscaledTime;
            float at; int cur; int n;
            _sameBornAt.TryGetValue(uid, out at);
            _sameBornId.TryGetValue(uid, out cur);
            _sameBornN.TryGetValue(uid, out n);
            if (now - at >= 30f || cur != id) { at = now; n = 0; }
            n++;
            _sameBornAt[uid] = at;
            _sameBornId[uid] = id;
            _sameBornN[uid] = n;
            return n;
        }

        /// <summary>凭空生成计数（30 秒窗口），返回本次是第几次。</summary>
        static int SpawnBump(ulong uid)
        {
            Win w;
            if (!_bornWin.TryGetValue(uid, out w)) { w = new Win { At = Time.unscaledTime }; _bornWin[uid] = w; }
            float now = Time.unscaledTime;
            if (now - w.At >= 30f) { w.At = now; w.N = 0; }
            w.N++;
            return w.N;
        }
        static bool BeforeBorn(NetworkConnectionToClient __0, UnitBornMessageRequest_C2S __1)
        {
            // 1.0.2：出生包不放行「局开始 5 秒豁免」——原生物品/单位全部由服务端出生并走 S2C，
            // 客户端 C2S 出生包在开局也只会是外挂，豁免期里放进来等于白送一个刷物窗口。
            if (BlockedHard(__0)) return false;
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            Unit me = Core.UnitOf(uid);
            if (me != null && Whitelist.Is(me)) return true;   // 1.1.62：白名单优先
            if (!AntiBomb.NoteBorn(__0, uid)) return false;
            Unit who = Core.UnitOf(uid);
            MountingPointDataNet mp = __1.netData.MountingPointNet;
            if (mp.HaveValue && mp.MountingUID != 0UL && mp.MountingUID != uid)
                return Hit(__0, uid, "出生包：物品直接挂到他人手上（目标 " + mp.MountingUID + "）");

            // 1.9.19：不再按 Type 5/6 白名单判断。粉笔 4002 / 教案 4004 / 手电筒 4012、4016 都是 Type 4，
            // 家具 Type 3、布局 Type 7、NPC Type 1/2 同样能由客户端出生包生成，原写法把这些整段跳过。
            // 新规则：客户端发的出生包只允许「挂到既有非玩家容器」（火锅下料这类），
            // 其余一律丢包；生成 NPC / 玩家单位直接拉黑。
            int bornId = __1.netData.ID;
            if (IsNpcUnit(bornId))
                return Hit(__0, uid, "出生包：客户端生成 NPC/玩家（ID " + bornId + "）");

            {
                ulong mountUid = mp.HaveValue ? mp.MountingUID : 0UL;
                Unit mountUnit = mountUid != 0UL ? Core.UnitOf(mountUid) : null;
                bool fromContainer = IsAllowedBirthContainer(mountUnit, bornId);

                if (!fromContainer)
                {
                    // 1.0.18：粉笔投射物（4002）每投一次必发一个出生包，用它的间隔判老师投掷攻速。
                    // 手持粉笔/捡起粉笔的出生包会把 MountingUID 指向自己，那种不算一次投掷。
                    // 1.0.23：霸体期间老师的粉笔投射物直接丢弃（不生成、不命中）
                    if (Armor.On && bornId == ChalkProjectileId)
                    {
                        Armor.Blocks++;
                        return false;
                    }
                    bool heldBySelf = mp.HaveValue && mp.MountingUID == uid;
                    bool teacherFlashlight = IsTeacherFlashlight(bornId);

                    // 1.4.35：学生身份生成粉笔投射物（ID 4002）。
                    // 原生 ShootChalk 只挂在任课老师的攻击组件上，学生客户端发 4002 出生包必为刷粉笔；
                    // 服务端已知 UID 的是正常捡起/手持的既有粉笔，放行给后面的通用校验。
                    if (bornId == ChalkProjectileId && who != null && !who.IsTeacher)
                    {
                        Unit existingChalk = Core.UnitOf(__1.netData.UID);
                        if (existingChalk == null)
                            return StudentChalk(__0, uid, heldBySelf);
                    }

                    if (bornId == ChalkProjectileId && !heldBySelf)
                        return ChalkThrow(__0, uid);

                    // 1.0.12：服务端已经知道这个 UID 的，是客户端对既有单位的本地重建（正常拾取/手持），
                    // 一律放行；只有服务端从没见过的 UID 才是凭空造物。
                    Unit exist = Core.UnitOf(__1.netData.UID);
                    bool knownUnit = exist != null;

                    // 1.1.43：既有 UID 也要校验，否则拿一个真实 UID 重发出生包就能「换模型 / 换尺寸 / 搬走别人东西」。
                    if (knownUnit)
                    {
                        int eid = 0;
                        try { eid = exist.ID; } catch { }
                        if (eid != 0 && bornId != 0 && bornId != eid)
                            return HitHard(__0, uid, "出生包：拿既有 UID " + __1.netData.UID
                                + " 换成另一个模型（" + eid + " → " + bornId + "）");

                        bool mine = exist.UID == uid || SameJoin(uid, exist.UID);
                        if (!mine)
                        {
                            try
                            {
                                RoleData rd = exist.GetData<RoleData>();
                                if (rd != null && rd.NetData.CreaterUID == uid) mine = true;
                            }
                            catch { }
                        }
                        if (!mine)
                            return HitHard(__0, uid, "出生包：改写别人的单位（UID " + __1.netData.UID + "）");

                        // 重建时把模型改大/改小：拿现有单位的真实 localScale 做基准比
                        if (mp.HaveValue && mp.UseLocalPose)
                        {
                            Vector3 cs = Vector3.one;
                            bool haveCs = false;
                            try { cs = exist.transform.localScale; haveCs = true; } catch { }
                            if (haveCs && Mathf.Abs(cs.x) > 1e-4f && Mathf.Abs(cs.y) > 1e-4f && Mathf.Abs(cs.z) > 1e-4f)
                            {
                                Vector3 ns = mp.LocalScale;
                                float rx = ns.x / cs.x, ry = ns.y / cs.y, rz = ns.z / cs.z;
                                if (rx > 2.5f || rx < 0.4f || ry > 2.5f || ry < 0.4f || rz > 2.5f || rz < 0.4f)
                                    return HitHard(__0, uid, "出生包：重建时改模型尺寸（"
                                        + rx.ToString("F2") + "x / " + ry.ToString("F2") + "y / " + rz.ToString("F2")
                                        + "z 倍，目标 " + __1.netData.UID + "）");
                            }
                        }
                    }
                    else if (!teacherFlashlight)
                    {
                        // 1.1.43：凭空生成只允许「道具类」。家具 / 门 / 黑板 / 布局 / NPC 一律不可能是客户端合法出生。
                        // 1.1.57：老师手电筒（4012/4016）已由外层分支单独放行。
                        if (!IsItemUnit(bornId) && !teacherFlashlight)
                            return HitHard(__0, uid, "刷物：客户端生成非道具模型（ID " + bornId + "）");

                        // 凭空造道具按次数记账：30 秒 4 条以上先丢包，8 条以上按刷物洪泛判掉。
                        // 1.1.46：原来的 6/15 太松，挂往身后堆一串道具（转圈挂件）正好卡在阈值下。
                        int bornN = SpawnBump(uid);
                        if (bornN > 8)
                            return HitHard(__0, uid, "刷物洪泛：30 秒内 " + bornN + " 次凭空生成物品");
                        if (bornN > 4)
                        {
                            if (ForgeLog(uid))
                                Debug.LogWarning("[HardBan] 丢弃凭空生成的物品：" + Core.NameOf(who)
                                    + " 物品 " + bornId + "，30 秒内第 " + bornN + " 次");
                            return false;
                        }

                        // 1.1.46：同一物品 ID 反复凭空生成。正常拾取/丢下/手持都是「服务端已知 UID」，
                        // 走不到这条分支；同一个 ID 连续造出来只可能是刷物。
                        // 第 2 次丢包，第 3 次直接拉黑（身后挂一排同款道具就是这么来的）。
                        int sameN = SameItemBump(uid, bornId);
                        if (sameN >= 3)
                            return HitHard(__0, uid, "刷物：反复凭空生成同一个物品（ID " + bornId
                                + "，" + sameN + " 次/30 秒）");
                        if (sameN >= 2)
                        {
                            if (ForgeLog(uid))
                                Debug.LogWarning("[HardBan] 丢弃重复凭空生成的物品：" + Core.NameOf(who)
                                    + " 物品 " + bornId + "，30 秒内第 " + sameN + " 次");
                            return false;
                        }
                    }

                    // 夹子 / 吹箭筒这类装备本局只能从分发器或固定刷新点拿到，凭空造一个出来即拉黑。
                    string forgeLabel;
                    if (!knownUnit && SpawnGuard.IsForgeOnly(bornId, out forgeLabel))
                    {
                        SpawnGuard.Bans++;
                        // 1.0.15：把被拒的这个 UID 记账，否则 BeforeTaserFire 里「用被拒绝生成的吹箭开火」
                        // 这条分支永远查不到（_forged 之前没有任何写入点，属于死代码）。
                        Q(_forged, __1.netData.UID);
                        return Hit(__0, uid, "刷物：凭空生成「" + forgeLabel + "」");
                    }

                    // 1.1.15：闪光弹（SubType 606）正常只从分发器/地图拿，客户端凭空造一颗出来就是伪造。
                    // 这是「在别人脚底刷闪光弹」的第一步：先造一颗在对方脚下，再发投掷包点燃。
                    string flashLabel;
                    if (!knownUnit && SpawnGuard.IsFlashbangItem(bornId, out flashLabel))
                    {
                        SpawnGuard.MarkForged(__1.netData.UID);
                        bool ban = SpawnGuard.NoteFlashForged(uid);
                        if (ForgeLog(uid))
                            Debug.LogWarning("[HardBan] 丢弃伪造闪光弹：" + Core.NameOf(Core.UnitOf(uid))
                                + " 物品 " + flashLabel + "，UID " + __1.netData.UID
                                + "，位置 " + __1.netData.Position);
                        if (ban) return Hit(__0, uid, "刷物：反复凭空生成「" + flashLabel + "」");
                        return false;
                    }

                    // 1.1.15：出生包自带坐标，原生完全不看这个坐标离发送者多远，
                    // 于是可以在别人脚底下凭空造单位。正常本地新建（捡起/丢下/手持）都在自己身上或脚边，
                    // 离自己超过 4 米一律丢包；同一人 10 秒内第 3 次再拉黑。
                    if (!knownUnit && !heldBySelf && who != null)
                    {
                        Vector3 bp = __1.netData.Position;
                        if (bp == Vector3.zero) bp = __1.netData.BornPosition;
                        if (bp != Vector3.zero)
                        {
                            Vector3 dd = bp - who.Position;
                            dd.y = 0f;
                            float far = dd.magnitude;
                            if (far > 4f)
                            {
                                float nowF = Time.unscaledTime;
                                float atF; int nF = 0;
                                _farAt.TryGetValue(uid, out atF);
                                _farN.TryGetValue(uid, out nF);
                                if (nowF - atF > 10f) { atF = nowF; nF = 0; }
                                nF++;
                                _farAt[uid] = atF;
                                _farN[uid] = nF;
                                if (ForgeLog(uid))
                                    Debug.LogWarning("[HardBan] 丢弃远程出生包：" + Core.NameOf(who)
                                        + " 物品 " + bornId + " 生成在自己 " + far.ToString("F1") + " 米外（第 " + nF + " 次）");
                                if (nF >= 3)
                                    return Hit(__0, uid, "刷物：反复在自己 " + far.ToString("F0") + " 米外生成单位（物品 " + bornId + "）");
                                return false;
                            }
                        }
                    }


                    if (!knownUnit && bornId == BananaItemId)
                    {
                        Q(_forged, __1.netData.UID);
                        return Hit(__0, uid, "刷物：凭空生成香蕉（香蕉皮）");
                    }

                    // 烟雾弹：凭空生成的只丢包并登记，它后面抛出来的烟由 SmokeGuard 拦；
                    // 正常获取的烟雾弹是服务端分发器造出来的，根本不会走到这里。
                    string smokeLabel;
                    if (!knownUnit && SpawnGuard.IsSmokeItem(bornId, out smokeLabel))
                    {
                        SpawnGuard.MarkForged(__1.netData.UID);
                        bool ban = SpawnGuard.NoteSmokeForged(uid);
                        if (ForgeLog(uid))
                            Debug.LogWarning("[HardBan] 丢弃伪造烟雾弹：" + Core.NameOf(Core.UnitOf(uid))
                                + " 物品 " + smokeLabel + "，UID " + __1.netData.UID);
                        if (ban) return Hit(__0, uid, "刷物：反复凭空生成「" + smokeLabel + "」");
                        return false;
                    }

                    // 1.4.44：服务端没见过的 UID 第一次就丢包，不能再让“挂自己手上”绕过。
                    // 普通道具首次/第二次只丢不封；同款第 3 次、洪泛和明确限定装备在前面的分支判封。
                    // 已知 UID 的本地重建、老师手电筒仍保留原生流程，不误伤正常拾取与教师表现。
                    if (!knownUnit && !teacherFlashlight)
                    {
                        Q(_forged, __1.netData.UID);
                        if (ForgeLog(uid))
                            Debug.LogWarning("[HardBan] 丢弃未知 UID 的客户端生成物品（暂不拉黑）："
                                + Core.NameOf(Core.UnitOf(uid)) + " 物品 " + bornId
                                + "，挂载 " + (mp.HaveValue ? mp.MountingUID.ToString() : "无"));
                        return false;
                    }
                }
            }

            // 模型放大：UseLocalPose 时 LocalScale 才生效；非有限值、零或任一分量越界即封
            if (mp.HaveValue && mp.UseLocalPose)
            {
                Vector3 sc = mp.LocalScale;
                bool bad = float.IsNaN(sc.x) || float.IsInfinity(sc.x)
                        || float.IsNaN(sc.y) || float.IsInfinity(sc.y)
                        || float.IsNaN(sc.z) || float.IsInfinity(sc.z)
                        || sc.x < ScaleMin || sc.x > ScaleMax
                        || sc.y < ScaleMin || sc.y > ScaleMax
                        || sc.z < ScaleMin || sc.z > ScaleMax;
                if (bad)
                    return Hit(__0, uid, "模型放大：出生包携带异常缩放（"
                        + sc.x.ToString("F2") + ", " + sc.y.ToString("F2") + ", " + sc.z.ToString("F2")
                        + "，合法范围 " + ScaleMin + "~" + ScaleMax + "）");
            }

            // 1.0.6：超频只丢包不拉黑。原先 3 个/秒就封，本地预测连续生成几个道具（开门、捡东西、
            // 开局发牌）就会踩线；改成 8 个/秒以上丢弃，并且只记日志。
            if (!HardRate(_born, uid, BornHardCap))
            {
                if (ForgeLog(uid))
                    Debug.Log("[HardBan] 出生包超频：" + Core.NameOf(Core.UnitOf(uid))
                        + " 超过 " + BornHardCap + " 个/秒，多余包已丢（不拉黑）");
                return false;
            }
            return true;
        }

        // ---------- 1.9.0：眩晕 / 电击 / 攻速 ----------

        static bool BeforeStun(NetworkConnectionToClient __0, StudentGetStunRequest_C2S __1)
        {
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0 || __1.unitUID == 0 || Core.IsLocked(uid)) return false;
            if (__1.unitUID != uid)
            {
                Unit victim = Core.UnitOf(__1.unitUID);
                if (victim == null || !victim.isPlayer || !victim.isActived || AiDecoy.IsDecoy(victim.UID))
                    return false;
                VictimGuard.Mark(victim.UID);
                if (Sw.StunBan && !Core.InIdentityGrace() && !IdentityRefresh.Busy)
                    HitHard(__0, uid, "跨目标眩晕（受害者 " + __1.unitUID + "）");
                return false;
            }
            if (!__1.isStun)
            {
                Hit(__0, uid, "眩晕包：自行解除眩晕（" + __1.stunType + "）");
                return false;
            }
            if (!Rate(_stun, uid, StunPerSec)) return HitHard(__0, uid, "眩晕包超频");
            return true;
        }

        static bool BeforeTaserFire(NetworkConnectionToClient __0, TaserFire_C2S __1)
        {
            // 1.1.42：吹箭不吃豁免（伪造弹道 / 超频都直接拦）
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            if (Core.IsLocked(uid)) return false;

            TaserFired_S2C shot = __1.shot;
            // 用服务端明确拒绝创建的吹箭开火：出生包已被丢，这条弹道只可能是作弊端伪造
            float forgedAt;
            if (_forged.TryGetValue(shot.itemUID, out forgedAt) && Time.unscaledTime - forgedAt < 300f)
                return HitHard(__0, uid, "吐剑：使用被拒绝生成的吹箭（" + shot.itemUID + "）");
            // 1.9.17：itemUID 解析不到（用完被回收 / 复制体延迟）、参数越界（原生会拒发并回 S2C）
            // 都交给原生处理，我们不再二次加码。1.9.7 额外加的 stunDuration > 12 秒上限把正常
            // 吹箭当成「只发声无实体」拉黑过，已删除。这里只保留频率与本条顶部的伪造出生检查。
            // 1.0.20：眩晕时长由客户端填（TaserComponent.TryBuildShot 取道具 Effect[0]，缺省 5 秒），
            // 服务端原生只校验 >0 且非无穷，所以可以塞任意长。按该吹箭道具自身配置 × 1.25 做上限。
            try
            {
                Unit item = Core.UnitOf(shot.itemUID);
                if (item != null)
                {
                    float legit = 5f;
                    try
                    {
                        var cfgItem = cfg.Tables.TbItem.GetOrDefault(item.ID);
                        if (cfgItem != null && cfgItem.Effect != null && cfgItem.Effect.Count > 0 && cfgItem.Effect[0] > 0f)
                            legit = cfgItem.Effect[0];
                    }
                    catch { }
                    if (shot.stunDuration > legit * StunTol + 0.05f)
                        return Hit(__0, uid, "异常眩晕时长：吹箭 " + shot.stunDuration.ToString("F1")
                            + " 秒（该道具配置 " + legit.ToString("F1") + " 秒）");
                }
            }
            catch { }

            if (!Rate(_taserFire, uid, TaserFirePerSec)) return Hit(__0, uid, "电击枪开火超频");
            return true;
        }

        /// <summary>仅供日志参考：对齐原生 IsValidTaserShot（25931），不参与处罚。</summary>
        static bool ValidTaserShot(TaserFired_S2C s)
        {
            if (!Finite(s.origin) || !Finite(s.direction)) return false;
            if (s.direction.sqrMagnitude <= 0.01f) return false;
            if (!(s.speed > 0f) || s.speed > 200f) return false;
            if (!(s.range > 0f) || s.range > 100f) return false;
            if (!(s.radius > 0f) || s.radius > 0.2f) return false;
            if (!(s.stunDuration > 0f) || float.IsInfinity(s.stunDuration)) return false;
            return true;
        }

        static bool BeforeTaserImpact(NetworkConnectionToClient __0, TaserImpact_C2S __1)
        {
            // 1.1.42：电击命中不吃豁免
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            if (Core.IsLocked(uid)) return false;
            if (!Rate(_taserImpact, uid, TaserImpactPerSec)) return HitHard(__0, uid, "电击枪命中超频");
            return true;
        }

        // 1.0.11：挥砍冷却按秒记账。原生服务端 OnTeacherSlashFire 完全无冷却校验，
        // 冷却只在客户端读 ERoomRuleId.UseSwordCD；原来这里用「每秒次数上限 + Tune.Limit(+2)」
        // 兜底，1.4 倍宽容后实际允许到 8 次/秒，老师超攻速等于没判。
        static readonly Dictionary<ulong, float> _slashAt = new Dictionary<ulong, float>();
        static readonly Dictionary<ulong, int> _slashFast = new Dictionary<ulong, int>();

        static bool BeforeSlash(NetworkConnectionToClient __0, TeacherSlashFire_C2S __1)
        {
            // 1.1.42：刷剑不吃豁免
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            if (Core.IsLocked(uid)) return false;

            // 房间规则里的挥砍冷却（秒），客户端就是按它卡间隔的
            float cd = 0.35f;
            try
            {
                var m = SingletonT<RoomRuleDataManager>.Instance;
                if (m != null)
                {
                    float v = m.GetCurrentFloatValue(ERoomRuleId.UseSwordCD);
                    if (v > 0.01f && v < 10f) cd = v;
                }
            }
            catch { }

            float min = Mathf.Max(0.2f, cd * 0.8f);   // 留 20% 网络抖动余量
            float now = Time.unscaledTime;
            // 1.0.21：老师普攻与技能之间可以没有间隔（技能起手常紧跟一次挥砍包）。
            // 单次「间隔不足」只记录不处罚，只有短时间内连续第 3 次卡冷却才判超攻速。
            float last;
            int fast;
            _slashFast.TryGetValue(uid, out fast);
            if (_slashAt.TryGetValue(uid, out last))
            {
                float gap = now - last;
                if (gap < min)
                {
                    fast++;
                    _slashAt[uid] = now;
                    _slashFast[uid] = fast;
                    if (fast >= SlashFastBan)
                        return HitHard(__0, uid, "刷剑（超攻速）：连续 " + fast + " 次挥砍间隔不足 "
                            + min.ToString("F2") + " 秒（冷却 " + cd.ToString("F2") + " 秒）");
                    if (ForgeLog(uid))
                        Debug.Log("[HardBan] 挥砍间隔偏短（普攻+技能允许零间隔，本次仅记录）："
                            + gap.ToString("F2") + " 秒，连续 " + fast + " 次");
                    return true;
                }
                fast = 0;
            }
            _slashAt[uid] = now;
            _slashFast[uid] = fast;

            // 兜底：极端连发（同一秒内多次绕过冷却的时间戳）仍然按频率上限拦
            if (!Rate(_slash, uid, SlashPerSec)) return Hit(__0, uid, "刷剑（超攻速）：挥砍频率超限");
            return true;
        }

        /// <summary>
        /// 1.0.11：解除拉黑时清掉这个人的限流窗口与冷却记账。
        /// 否则关押期间堆下的计数会让他在被放出的第一秒又被判一次超频/超攻速。
        /// </summary>
        internal static void Forget(ulong uid)
        {
            if (uid == 0) return;
            SoundPolicy.Forget(uid);
            _sound.Remove(uid); _soundEvidence.Remove(uid); _muteSaid.Remove(uid);
            _skill.Remove(uid); _useItem.Remove(uid); _useDone.Remove(uid); _dispenser.Remove(uid);
            _drawer.Remove(uid); _banana.Remove(uid); _ink.Remove(uid); _flash.Remove(uid);
            _smoke.Remove(uid); _fx.Remove(uid); _board.Remove(uid); _chalk.Remove(uid);
            _score.Remove(uid); _scoreBook.Remove(uid); _scoreAbuse.Remove(uid); _stun.Remove(uid);
            _taserFire.Remove(uid); _taserImpact.Remove(uid); _slash.Remove(uid); _born.Remove(uid);
            _catchRate.Remove(uid); _farAt.Remove(uid); _farN.Remove(uid); _forgeLog.Remove(uid);
            _chalkThrow.Remove(uid); _studentChalk.Remove(uid); _destroyWin.Remove(uid); _bornWin.Remove(uid);
            _sameBornId.Remove(uid); _sameBornAt.Remove(uid); _sameBornN.Remove(uid); _slashAt.Remove(uid);
            _slashFast.Remove(uid); _farCatch.Remove(uid); _stunSeen.Remove(uid); _noStunCatch.Remove(uid);
            string prefix = uid + ":";
            RemoveSenderKeys(_soundName, prefix);
            RemoveSenderKeys(_poseSpoof, prefix);
            RemoveSenderKeys(_propMove, prefix);
            RemoveSenderKeys(_catchPair, prefix);
            SpawnGuard.Forget(uid);
            FlowGuard.Forget(uid);
            TeleportHold.ClearFor(uid);
        }

        static void RemoveSenderKeys(Dictionary<string, Win> book, string prefix)
        {
            List<string> remove = null;
            foreach (var key in book.Keys)
            {
                if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
                if (remove == null) remove = new List<string>();
                remove.Add(key);
            }
            if (remove != null) foreach (var key in remove) book.Remove(key);
        }

        internal static void ForgetConnection(NetworkConnectionToClient c)
        {
            if (c == null) return;
            _soundUnknown.Remove(c.connectionId);
            _destroyWin.Remove(DestroyKey(c, 0UL));
        }

        static bool BeforeSkill(NetworkConnectionToClient __0, UseSkillMessageRequest_C2S __1)
        {
            if (!ServerOnly()) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            bool host = IsHostConn(__0);

            if (!host && __1.userUID != 0UL && __1.userUID != uid)
                return Hit(__0, uid, "技能包：替别人放技能");

            // 1.9.20：抓人（skillID 3）服务端原本只校验身份，没有距离、阶段、冷却、体力。
            // 这些规则对房主也生效（只丢包不拉黑），否则房主当老师时开局就能抓。
            // 1.0.2：抓人规则不放行「局开始 5 秒豁免」——开局保护期必须继续生效，否则又会出现开局抓人。
            if (__1.skillID == 3 && !CatchAllowed(__0, uid, host, __1)) return false;

            // 1.1.44：技能包不再整段放行豁免。换局 2 秒里超频只丢包（Soft），窗外照旧直接拉黑。
            if (host) return true;
            if (!Rate(_skill, uid, SkillPerSec)) return Soft(__0, uid, "刷技能：技能包超频（skillID " + __1.skillID + "）");
            return true;
        }

        /// <summary>
        /// 1.0.30：抓人校验大幅放宽。原生的抓人包服务端确实不验距离不验眩晕，但正常客户端在
        /// 「贴脸打晕→顺手抱走」时也会连发几条，之前按眩晕/频率/配对去判就是一封一个正常老师。
        /// 现在的口径：
        ///   · 非上课阶段、开局保护期 → 只丢包，不拉黑；
        ///   · 距离超过 4 倍抓捕距离才算隔空抓，而且同一老师 5 秒内第 2 次才拉黑，第一次只丢包；
        ///   · 贴身范围内的抓人（不管目标晕没晕）一律放行，眩晕只写日志；
        ///   · 频率只做极宽的限流（3 秒 16 次以上才丢包），不参与拉黑。
        /// </summary>
        static bool CatchAllowed(NetworkConnectionToClient c, ulong uid, bool host, UseSkillMessageRequest_C2S req)
        {
            try
            {
                var cm = MonoSingletonT<ClassroomManager>.Instance;
                if (cm == null) return true;

                if (cm.curState != EClassroomState.Classing)
                    return CatchDrop(uid, "非上课阶段（" + cm.curState + "），抓人包已丢");

                if (cm.ClassDuration > 0f)
                {
                    float elapsed = cm.ClassDuration - cm.classTimeCount;
                    if (elapsed >= 0f && elapsed < CatchStartGrace)
                        return CatchDrop(uid, "开局 " + CatchStartGrace.ToString("F0") + " 秒保护期内（已过 "
                            + elapsed.ToString("F1") + " 秒），抓人包已丢");
                }

                Unit t = Core.UnitOf(req.userUID);
                Unit s = Core.UnitOf(req.targetUID);
                if (t == null || s == null) return true;   // 原生会拒，这里不下判断

                float cap = 3f;
                try { cap = ConfigManager.GameSetting.TeacherArrestDistance * CatchDistanceScale; } catch { }
                float d = Vector3.Distance(t.Position, s.Position);
                bool calm = IsCatchable(s);
                LogCatchState(s, d, cap, calm);

                if (d > cap)
                {
                    int n = FarCatchTick(uid);
                    if (n >= FarCatchLimit)
                        return CatchDeny(c, uid, host, "隔空抓人：距离 " + d.ToString("F1") + " 米（上限 "
                            + cap.ToString("F1") + " 米），" + FarCatchSpan.ToString("F0") + " 秒内第 " + n + " 次");
                    CatchNote(uid, "距离偏大 " + d.ToString("F1") + " 米，第一次只丢包观察");
                    return false;
                }

                // 1.4.18：老师端如果还停留在旧位置，服务端距离判定已经按真实坐标挡住；
                // 不再额外做视线校验，避免课桌/矮墙挡住胸口时把正常贴身抓捕误丢。

                // 贴身范围内：不判眩晕、不判配对，只做一条极宽的限流防止包刷屏
                if (!Window(_catchRate, uid, CatchRateSpan, CatchRateLimit))
                    return CatchDrop(uid, "抓人包过密（" + CatchRateSpan.ToString("F0") + " 秒内超过 "
                        + CatchRateLimit + " 次），已丢包");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 抓人校验异常：" + e.Message);
                return true;
            }
        }

        static readonly Dictionary<ulong, Win> _farCatch = new Dictionary<ulong, Win>();

        static int FarCatchTick(ulong uid)
        {
            Win w;
            if (!_farCatch.TryGetValue(uid, out w)) { w = new Win { At = Time.unscaledTime }; _farCatch[uid] = w; }
            float now = Time.unscaledTime;
            if (now - w.At >= FarCatchSpan) { w.At = now; w.N = 0; }
            w.N++;
            if (_farCatch.Count > 256) _farCatch.Clear();
            return w.N;
        }
        static readonly Dictionary<ulong, float> _stunSeen = new Dictionary<ulong, float>();
        static float _stunScanAt;

        /// <summary>全房眩晕采样：记下每个玩家最后一次处于眩晕的时刻，用于「刚晕完就被抱」的容差。</summary>
        internal static void WatchStun()
        {
            try
            {
                float now = Time.unscaledTime;
                if (now - _stunScanAt < 0.2f) return;
                _stunScanAt = now;
                var um = MonoSingletonT<UnitManager>.Instance;
                if (um == null || um.playerList == null) return;
                for (int i = 0; i < um.playerList.Count; i++)
                {
                    var u = um.playerList[i];
                    if (u == null || !u.isActived || AiDecoy.IsDecoy(u.UID)) continue;
                    if (u.IsStun) _stunSeen[u.UID] = now;
                }
                if (_stunSeen.Count > 128)
                {
                    var drop = new List<ulong>();
                    foreach (var kv in _stunSeen)
                        if (now - kv.Value > 30f) drop.Add(kv.Key);
                    for (int i = 0; i < drop.Count; i++) _stunSeen.Remove(drop[i]);
                }
            }
            catch { }
        }

        /// <summary>可被抓状态：正在眩晕、刚结束眩晕（1.5 秒容差）、已被抱起或已在木桩上。</summary>
        static bool IsCatchable(Unit s)
        {
            try
            {
                if (s.IsStun) return true;
                float at;
                if (_stunSeen.TryGetValue(s.UID, out at) && Time.unscaledTime - at <= CatchStunMemory) return true;
                try { if (s.CurState() == 103) return true; } catch { }
                var bc = s.GetComponent<BeCatchedComponent>();
                if (bc != null && bc.catcher != null) return true;
            }
            catch { }
            return false;
        }

        static readonly Dictionary<ulong, Win> _noStunCatch = new Dictionary<ulong, Win>();

        /// <summary>未眩晕抓人计数：窗口内累加，返回本次是第几次。</summary>
        static int NoStunTick(ulong uid)
        {
            Win w;
            if (!_noStunCatch.TryGetValue(uid, out w)) { w = new Win { At = Time.unscaledTime }; _noStunCatch[uid] = w; }
            float now = Time.unscaledTime;
            if (now - w.At >= NoStunSpan) { w.At = now; w.N = 0; }
            w.N++;
            if (_noStunCatch.Count > 256) _noStunCatch.Clear();
            return w.N;
        }

        static void CatchNote(ulong uid, string what)
        {
            float now = Time.unscaledTime;
            if (now - _catchLogAt >= 1f)
            {
                _catchLogAt = now;
                Debug.Log("[HardBan] 抓人观察：" + what + "（" + Core.NameOf(Core.UnitOf(uid)) + "）");
            }
        }

        static bool CatchDrop(ulong uid, string why)
        {
            float now = Time.unscaledTime;
            if (now - _catchLogAt >= 1f)
            {
                _catchLogAt = now;
                Debug.Log("[HardBan] 抓人限流：" + why + "，已丢包（不拉黑）");
            }
            return false;
        }

        static float _catchDbgAt;

        /// <summary>每秒最多打一条：抓不到的时候能直接从日志看出是哪一项不满足。</summary>
        static void LogCatchState(Unit s, float d, float cap, bool calm)
        {
            try
            {
                float now = Time.unscaledTime;
                if (now - _catchDbgAt < 1f) return;
                _catchDbgAt = now;

                bool stun = false, shield = false, held = false, act = false;
                int state = -1;
                try { stun = s.IsStun; } catch { }
                try { act = s.isActived; } catch { }
                try { state = s.CurState(); } catch { }
                try
                {
                    var bc = s.GetComponent<BeCatchedComponent>();
                    if (bc != null) { shield = bc.IsNpcShield; held = bc.catcher != null; }
                }
                catch { }

                Debug.Log("[HardBan] 抓人请求：目标 " + Core.NameOf(s) + " 距离 " + d.ToString("F1") + "/"
                    + cap.ToString("F1") + " 晕=" + stun + " 可抓=" + calm + " 已被抱=" + held + " 护盾=" + shield
                    + " 状态=" + state + " 激活=" + act);
            }
            catch { }
        }

        static bool CatchDeny(NetworkConnectionToClient c, ulong uid, bool host, string why)
        {
            float now = Time.unscaledTime;
            if (now - _catchLogAt >= 1f)
            {
                _catchLogAt = now;
                Debug.LogWarning("[HardBan] 抓人违规：" + why + (host ? "（房主，只丢包不拉黑）" : ""));
            }
            if (host) return false;                 // 房主只拦，不封自己
            return Hit(c, uid, "抓人违规：" + why);  // 1.9.21：一次即拉黑
        }

        static bool Window(Dictionary<ulong, Win> table, ulong uid, float span, int limit)
        {
            Win w;
            if (!table.TryGetValue(uid, out w)) { w = new Win { At = Time.unscaledTime }; table[uid] = w; }
            float now = Time.unscaledTime;
            if (now - w.At >= span) { w.At = now; w.N = 0; }
            w.N++;
            return w.N <= limit;
        }

        static bool WindowKey(Dictionary<string, Win> table, string key, float span, int limit)
        {
            Win w;
            if (!table.TryGetValue(key, out w)) { w = new Win { At = Time.unscaledTime }; table[key] = w; }
            float now = Time.unscaledTime;
            if (now - w.At >= span) { w.At = now; w.N = 0; }
            w.N++;
            if (table.Count > 256) table.Clear();
            return w.N <= limit;
        }

        static bool BeforeUseItem(NetworkConnectionToClient __0, UseItemMessageRequest_C2S __1)
        {
            // 1.1.42：超频计数不吃结算豁免
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            if (!Rate(_useItem, uid, UseItemPerSec)) return HitHard(__0, uid, "道具使用超频");
            return true;
        }

        static bool BeforeUseDone(NetworkConnectionToClient __0, ItemUseCompleted_C2S __1)
        {
            // 1.1.42：超频计数不吃结算豁免
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            if (!Rate(_useDone, uid, UseDonePerSec)) return HitHard(__0, uid, "道具完成包超频");
            return true;
        }

        static bool BeforeDispenser(NetworkConnectionToClient __0, ItemDispenserRequest_C2S __1)
        {
            // 1.1.42：超频计数不吃结算豁免
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            if (!Rate(_dispenser, uid, DispenserPerSec)) return HitHard(__0, uid, "出货机请求超频");
            return true;
        }

        static bool BeforeDrawer(NetworkConnectionToClient __0, DrawerAddItemRequest_C2S __1)
        {
            // 1.1.42：超频计数不吃结算豁免
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            if (!Rate(_drawer, uid, DrawerPerSec)) return HitHard(__0, uid, "抽屉奖励请求超频");
            return true;
        }

        static bool BeforeBanana(NetworkConnectionToClient __0, BananaPeel_C2S __1)
        {
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            if (__1.userUID != uid)
            {
                Unit other = Core.UnitOf(__1.userUID);
                if (other != null && other.isPlayer && other.isActived && !AiDecoy.IsDecoy(other.UID)
                    && !IdentityRefresh.Busy && !Core.InIdentityGrace())
                    HitHard(__0, uid, "香蕉皮：冒用他人身份剥皮（" + __1.userUID + "）");
                return false;
            }
            // 耐久耗尽的迟到消息仍须拦截，缺少已回收的道具本身不能证明作弊。
            Unit item = Core.UnitOf(__1.itemUID);
            if (item == null || !item.isActived || !Armor.PeelType.IsInstanceOfType(item.GetComponent<FoodComponent>()))
                return false;
            if (!Rate(_banana, uid, BananaPerSec)) return Soft(__0, uid, "香蕉皮连发");
            return true;
        }

        static bool BeforeInk(NetworkConnectionToClient __0, InkThrow_C2S __1)
        {
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            if (!Rate(_ink, uid, InkPerSec)) return Soft(__0, uid, "墨水连发");
            return true;
        }

        static bool BeforeFlash(NetworkConnectionToClient __0, FlashbangThrow_C2S __1)
        {
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;

            // 引信只该由投掷者在自己脚边那颗闪光弹上点亮：物品必须带闪组件、且离投掷者不超过 6 米，
            // 否则就是远程点燃别人的闪光弹（外挂常拿它隔空放闪）。只丢包，不处罚，避免网络抖动误伤。
            Unit who = Core.UnitOf(uid);
            Unit item = Core.UnitOf(__1.itemUID);

            // 1.1.15：刚才被拒掉的「凭空闪光弹」又拿同样的 UID 来点燃 —— 说明是在拿它打人，直接拉黑。
            if (SpawnGuard.IsForged(__1.itemUID))
                return HitHard(__0, uid, "刷物：点燃凭空生成的闪光弹（UID " + __1.itemUID + "）");
            if (who != null && item != null && item.GetComponent<FlashbangComponent>() != null)
            {
                Vector3 d = item.Position - who.Position;
                d.y = 0f;
                float dist = d.magnitude;
                if (dist > 6f)
                {
                    Debug.LogWarning("[HardBan] 丢弃闪光点燃包：玩家 " + Core.NameOf(who) + " 与闪光弹相距 "
                        + dist.ToString("F1") + " 米（疑似远程点燃）");
                    return false;
                }
            }

            if (!Rate(_flash, uid, FlashPerSec)) return HitHard(__0, uid, "闪光弹连发");
            return true;
        }

        static bool BeforeBubbleScale(NetworkConnectionToClient __0, BubbleGumScaleRequest_C2S __1)
        {
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;

            // unitUID 是口香糖物品自身 UID（BubbleGumComponent 用 base.owner.UID），不是玩家。
            // 能解析到、却不带 BubbleGumComponent 才是伪造；单位已回收（延迟）不封。
            Unit gum = Core.UnitOf(__1.unitUID);
            if (gum != null && gum.GetComponent<BubbleGumComponent>() == null)
                return HitHard(__0, uid, "模型缩放：目标非口香糖单位（伪造，目标 UID " + __1.unitUID + "）");

            // 合法吹气次数从 1 开始，上限 bubbleMaxBlowCount；越界（含 0、负数、超大）即违规
            int max = 99;
            try { max = ConfigManager.PlayerEffectSetting.bubbleMaxBlowCount; } catch { }
            if (__1.curScale < 1 || __1.curScale > max)
                return Soft(__0, uid, "模型缩放：吹气次数越界 " + __1.curScale + "（上限 " + max + "）");
            return true;
        }

        static bool BeforeSmoke(NetworkConnectionToClient __0, SmokeActiveRequest_C2S __1)
        {
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            if (Core.IsLocked(uid)) return false;

            // unitUID 是烟雾弹自身 UID（SmokeComponent.OnItemUseSuccess 用 base.owner.UID），不是玩家。
            // 单位能解析到、却不带 SmokeComponent 才是伪造；单位已回收（延迟）导致解析不到时不封，避免误判。
            Unit grenade = Core.UnitOf(__1.unitUID);
            if (grenade != null && grenade.GetComponent<SmokeComponent>() == null)
                return HitHard(__0, uid, "烟雾包：目标非烟雾弹单位（伪造，目标 " + __1.unitUID + "）");

            if (!Rate(_smoke, uid, SmokePerSec)) return HitHard(__0, uid, "烟雾连发");
            return true;
        }

        static bool BeforeFx(NetworkConnectionToClient __0, SpawnFxSyncRequest_C2S __1)
        {
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            if (!Rate(_fx, uid, FxPerSec)) return HitHard(__0, uid, "特效同步超频（洪水包）");
            return true;
        }

        static bool BeforeInvisible(NetworkConnectionToClient __0, PlayerInvisibilityRequest_C2S __1)
        {
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            if (__1.Invisible) return HitHard(__0, uid, "直接开关隐身");
            return true;
        }

        static bool BeforeBoard(NetworkConnectionToClient __0, BlackboardWritingRequest_C2S __1)
        {
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            Unit u = Core.UnitOf(uid);
            if (u == null) return true;
            // 1.9.18：每局结束后 5 秒内身份类规则豁免（换身份 / 结算传送时单位状态会短暂错位）
            if (Core.InIdentityGrace() || IdentityRefresh.Busy) return true;
            // 正常停止书写可能在换身份后才到达。
            if (!__1.writing && !u.IsTeacher) return false;
            try { if (!u.IsTeacher) return HitHard(__0, uid, "非教师提交黑板书写"); } catch { }
            if (float.IsNaN(__1.progress) || float.IsInfinity(__1.progress) || __1.progress < 0f || __1.progress > 1f)
                return HitHard(__0, uid, "黑板进度越界 " + __1.progress.ToString("F3"));
            if (__1.progressOnly && !__1.writing) return HitHard(__0, uid, "黑板进度包非法");
            if (!Rate(_board, uid, BoardPerSec)) return HitHard(__0, uid, "黑板书写超频");
            return true;
        }

        static bool BeforeChalkHit(NetworkConnectionToClient __0, ChalkHitRequest_C2S __1)
        {
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            // 1.9.18：每局结束后 5 秒内身份类规则豁免，期间不判「冒用教师身份」也不丢包
            if (Core.InIdentityGrace()) return true;
            if (__1.TeacherUID != 0UL && __1.TeacherUID != uid)
            {
                // 1.1.61：开局选老师时丢出的粉笔，会在换学生后才命中，TeacherUID 仍是旧的老师。
                // 只有当这个 TeacherUID 现在仍是「活着的老师」时，才按冒用身份处罚；
                // 旧老师已经变成学生/已经重建的，说明是换身份前的飞行粉笔，丢包但不拉黑。
                Unit t = Core.UnitOf(__1.TeacherUID);
                bool liveTeacher = false;
                try { liveTeacher = t != null && t.isPlayer && t.isActived && t.IsTeacher; } catch { }
                if (liveTeacher) return Hit(__0, uid, "粉笔命中：冒用教师身份");
                return false;
            }
            // 目标为空不再拉黑：命中眩晕中的玩家、玩家退出房间都会出现空目标，属于正常情况
            if (__1.UnitUID == 0UL) return true;
            if (!Rate(_chalk, uid, ChalkPerSec)) return Hit(__0, uid, "粉笔命中超频");
            return true;
        }

        /// <summary>
        /// 捣蛋值（得分）包 1.9.19：不再信任客户端给的数值。
        /// 单包 &gt;3、1 秒累计 &gt;8、上报超频、或本局分数已经到目标 → 直接丢包不累加；
        /// 10 秒内超限 10 次视为刷分并拉黑。
        /// 学生胜利的收尾不靠这个包：FlowGuard 每 0.5 秒自己核对分数与目标，到点主动结算。
        /// </summary>
        static bool BeforeScore(NetworkConnectionToClient __0, TrickCountChangeMessageRequest_C2S __1)
        {
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            Unit me = Core.UnitOf(uid);
            if (me != null && Whitelist.Is(me)) return true;   // 1.1.62：白名单优先
            if (Core.IsLocked(uid)) return false;   // 拉黑玩家不再产生任何捣蛋值
            // 1.1.50：同上，按身份兜底，关押记录断了也不让黑名单玩家继续加分
            if (Core.IsBanned(Core.UnitOf(uid))) return false;
            if (Sw.ScoreDrop) return false;         // flags.txt: scoredrop=1 → 客户端得分一律丢

            float d = __1.changedCount;
            if (float.IsNaN(d) || float.IsInfinity(d)) return Hit(__0, uid, "捣蛋值：非有限值");

            float a = Mathf.Abs(d);
            float now = Time.unscaledTime;

            // 本局分数已经封顶：后续包一律丢弃，避免无限累加
            try
            {
                var cm = MonoSingletonT<ClassroomManager>.Instance;
                if (cm != null && cm.StudentTargetScore > 0f && cm.currentTrickCount >= cm.StudentTargetScore)
                    return false;
            }
            catch { }

            ScoreWin b;
            if (!_scoreBook.TryGetValue(uid, out b) || b == null)
            {
                if (_scoreBook.Count > 128) _scoreBook.Clear();
                b = new ScoreWin { SecAt = now };
                _scoreBook[uid] = b;
            }
            if (now - b.SecAt >= 1f) { b.SecAt = now; b.SecSum = 0f; }
            b.SecSum += a;

            bool over = a > ScorePacketCap || b.SecSum > ScoreSecCap || !Rate(_score, uid, ScorePerSec);
            if (!over) return true;

            // 超限只丢包，不结算；连续超限才当作刷分处理
            if (ScoreAbuse(uid, now)) return Soft(__0, uid, "捣蛋值：持续上报非法增量（单包 " + a.ToString("F1")
                + "，1 秒累计 " + b.SecSum.ToString("F1") + "）");
            return false;
        }

        /// <summary>刷分滥用窗口：10 秒内超限次数。</summary>
        static bool ScoreAbuse(ulong uid, float now)
        {
            Win w;
            if (!_scoreAbuse.TryGetValue(uid, out w) || w == null)
            {
                if (_scoreAbuse.Count > 128) _scoreAbuse.Clear();
                w = new Win { At = now };
                _scoreAbuse[uid] = w;
            }
            if (now - w.At >= 10f) { w.At = now; w.N = 0; }
            w.N++;
            return w.N >= ScoreAbuseBan;
        }

        static bool BeforeClassState(NetworkConnectionToClient __0, ClassroomStateChangeMessageRequest_C2S __1)
        {
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            if (uid == 0) return true;
            ulong host = Core.SelfUid();   // 房主端本机就是房主
            if (host != 0 && uid != host) return Hit(__0, uid, "伪造课堂状态切换（非房主）");
            return true;
        }

        // ---------- 1.9.1：硬频率 / 声音 ----------

        /// <summary>固定上限的频率窗口：不随房间规则放大、不加抖动余量，超限即返回 false。</summary>
        static bool HardRate(Dictionary<ulong, Win> table, ulong uid, int cap)
        {
            Win w;
            if (!table.TryGetValue(uid, out w)) { w = new Win { At = Time.unscaledTime }; table[uid] = w; }
            float now = Time.unscaledTime;
            if (now - w.At >= 1f) { w.At = now; w.N = 0; }
            w.N++;
            return w.N <= cap;
        }

        // ---------- 声音包：只拦异常包，不自动禁言 ----------
        // 原生 OnPlaySoundRequest 不校验发送者，异常 BGM/全局音效可以只丢这一条包；
        // 1.1.53 起不再因为一条声音包自动给玩家挂 10 分钟禁言（旧规则把正常的
        // UserUID 归属和远距离音效误判成作弊，日志里已经出现过大量误伤）。
        // 手动「一键静音」仍然会同时静声音包和原生房间语音。
        static readonly Dictionary<ulong, float> _muteSaid = new Dictionary<ulong, float>();
        // 1.1.52：记录哪些人的「原生房间语音」是我们这边静音的，取消时只恢复自己动过的，不误伤房主原本的手动静音
        static readonly HashSet<string> _voiceMutedByUs = new HashSet<string>();
        // 声音和语音使用同一到期时间，优先按玩家身份绑定，绝不按昵称关联另一个人。
        static readonly Dictionary<string, float> _voiceWantUntil = new Dictionary<string, float>();
        static readonly Dictionary<string, float> _voiceWarnAt = new Dictionary<string, float>();
        static readonly Dictionary<ulong, Unit> _voicePending = new Dictionary<ulong, Unit>();
        static float _nextVoiceTick;
        static readonly Dictionary<string, Win> _soundName = new Dictionary<string, Win>();
        const float MuteSec = 600f;

        // 1.4.49：声音来源只在本局内存中聚合。普通定位音效仅用于溯源，不算违规；
        // 确认异常的次数、日志和提示分开记录，不写磁盘。SoundPolicy 只对明确伪造且无对应玩法状态的包调用 Hit。
        sealed class SoundEvidence
        {
            internal int Seen;
            internal int Bad;
            internal string Audio = "";
            internal EPlaySoundType Kind;
            internal string Reason = "";
            internal string TraceText = "";
            internal string BadText = "";
            internal float LastAt;
            internal float LastBadAt;
            internal float NextTextAt;
            internal float NextBadTextAt;
            internal float NextTraceLogAt;
            internal float NextBadLogAt;
            internal float NextToastAt;
            internal float NextMutedLogAt;
        }
        static readonly Dictionary<ulong, SoundEvidence> _soundEvidence = new Dictionary<ulong, SoundEvidence>();
        static readonly Dictionary<int, Win> _soundUnknown = new Dictionary<int, Win>();

        internal static void ResetSoundRound()
        {
            SoundPolicy.Reset();
            _sound.Clear();
            _soundName.Clear();
            _soundEvidence.Clear();
            _soundUnknown.Clear();
        }

        static string SoundIdentity(ulong uid)
        {
            try
            {
                var u = Core.UnitOf(uid);
                string name = Core.NameOf(u);
                if (string.IsNullOrEmpty(name)) name = "UID " + uid;
                string sid = SteamId.Of(u);
                string pid = Core.PlayerIdOf(u);
                return name + "（SteamID=" + (string.IsNullOrEmpty(sid) ? "未获取" : sid)
                    + "，UID=" + uid + "，PlayerID=" + (string.IsNullOrEmpty(pid) ? "未获取" : pid) + "）";
            }
            catch { return "UID " + uid; }
        }

        static SoundEvidence SoundState(ulong uid)
        {
            SoundEvidence s;
            if (_soundEvidence.TryGetValue(uid, out s)) return s;
            if (_soundEvidence.Count >= 256) _soundEvidence.Clear();
            s = new SoundEvidence();
            _soundEvidence[uid] = s;
            return s;
        }

        static void SoundSeen(ulong uid, string audio, EPlaySoundType kind)
        {
            var s = SoundState(uid);
            float now = Time.unscaledTime;
            if (s.Seen < int.MaxValue) s.Seen++;
            s.Audio = audio ?? "";
            s.Kind = kind;
            s.LastAt = now;
            // 高频包只更新值；界面文本最多每 0.5 秒重建一次，避免刷包制造 GC。
            if (now >= s.NextTextAt)
            {
                s.NextTextAt = now + 0.5f;
                s.TraceText = "声音溯源（不代表违规）：" + s.Audio + " · " + kind + " · 本局收到 " + s.Seen + " 次";
            }
            if (now >= s.NextTraceLogAt)
            {
                s.NextTraceLogAt = now + 5f;
                Debug.Log("[HardBan] 声音溯源（不代表违规）：" + SoundIdentity(uid)
                    + "，音效=" + s.Audio + "，类型=" + kind + "，本局累计收到=" + s.Seen);
            }
        }

        static void SoundViolation(ulong uid, string reason, string audio, EPlaySoundType kind, bool ban = false)
        {
            var s = SoundState(uid);
            float now = Time.unscaledTime;
            if (s.Bad < int.MaxValue) s.Bad++;
            s.Reason = reason;
            s.LastBadAt = now;
            if (s.BadText.Length == 0 || now >= s.NextBadTextAt || ban)
            {
                s.NextBadTextAt = now + 0.5f;
                s.BadText = "确认异常声音包：" + reason + " · " + audio + " · 累计拦截 " + s.Bad + " 次";
            }
            if (now >= s.NextBadLogAt)
            {
                s.NextBadLogAt = now + 3f;
                Debug.LogWarning("[HardBan] 异常声音包已拦截：" + SoundIdentity(uid)
                    + "，规则=" + reason + "，音效=" + audio + "，类型=" + kind
                    + "，本局累计拦截=" + s.Bad + (ban ? "；命中直接封禁规则" : "；只丢包，不自动拉黑"));
            }
            if (now >= s.NextToastAt)
            {
                s.NextToastAt = now + 5f;
                try
                {
                    var u = Core.UnitOf(uid);
                    string name = Core.NameOf(u);
                    if (string.IsNullOrEmpty(name)) name = "UID " + uid;
                    string sid = SteamId.Of(u);
                    string shownSid = string.IsNullOrEmpty(sid) ? "未获取" : sid;
                    Toasts.Notice("发现异常声音包：" + name + " · " + shownSid,
                        "Steam ID：" + shownSid
                        + "\n规则：" + reason + "\n音效：" + audio + "（" + kind + "）"
                        + "\n本局累计拦截 " + s.Bad + " 次；" + (ban ? "命中直接封禁规则" : "未自动拉黑"));
                }
                catch { }
            }
        }

        static void SoundMutedAttempt(ulong uid, bool locked)
        {
            var s = SoundState(uid);
            float now = Time.unscaledTime;
            if (now < s.NextMutedLogAt) return;
            s.NextMutedLogAt = now + 5f;
            Debug.Log("[HardBan] 声音包仍被静音规则拦截（不代表违规）：" + SoundIdentity(uid)
                + "，原因=" + (locked ? "关押中" : "已静音") + "，最近音效=" + s.Audio);
        }

        static void SoundUnknown(NetworkConnectionToClient conn, string audio, EPlaySoundType kind)
        {
            int id;
            try { id = conn != null ? conn.connectionId : -1; } catch { id = -1; }
            Win w;
            if (!_soundUnknown.TryGetValue(id, out w)) { w = new Win { At = Time.unscaledTime - 3f }; _soundUnknown[id] = w; }
            float now = Time.unscaledTime;
            if (now - w.At < 3f) return;
            w.At = now;
            Debug.LogWarning("[HardBan] 声音包尚未映射到玩家：connection=" + id
                + "，音效=" + audio + "，类型=" + kind + "；保持原流程，不臆测身份");
        }

        /// <summary>玩家行只读内存快照；确认异常整局保留，普通声音来源只在最近 4 秒显示。</summary>
        internal static string SoundStatus(ulong uid, out bool confirmed)
        {
            confirmed = false;
            SoundEvidence s;
            if (uid == 0 || !_soundEvidence.TryGetValue(uid, out s)) return "";
            if (s.Bad > 0)
            {
                confirmed = true;
                return s.BadText;
            }
            return Time.unscaledTime - s.LastAt <= 4f ? s.TraceText : "";
        }

        static string MuteName(ulong uid)
        {
            try { return Core.NameOf(Core.UnitOf(uid)) ?? ""; } catch { return ""; }
        }

        internal static bool Muted(ulong uid)
        {
            if (uid == 0 || _voiceWantUntil.Count == 0) return false;
            return _voiceWantUntil.TryGetValue(VoiceKey(uid), out float until) && Time.unscaledTime < until;
        }

        internal static int MutedCount()
        {
            float now = Time.unscaledTime;
            int n = 0;
            foreach (var kv in _voiceWantUntil) if (kv.Value > now) n++;
            return n;
        }

        static void Mute(ulong uid)
        {
            string nm = MuteName(uid);
            Unit actor = Core.UnitOf(uid);
            if (actor == null || !actor.isPlayer) return;
            string key = VoiceKey(uid);
            if (key.StartsWith("u:", StringComparison.Ordinal)) _voicePending[uid] = actor;
            _voiceWantUntil[key] = Time.unscaledTime + MuteSec;
            VoiceMute(uid, true);
            Debug.Log("[HardBan] 手动静音已登记，有效期 " + MuteSec.ToString("F0") + " 秒");
            float said;
            if (!_muteSaid.TryGetValue(uid, out said) || Time.unscaledTime - said > 30f)
            {
                _muteSaid[uid] = Time.unscaledTime;
                try
                {
                    Toasts.Notice("已登记静音：" + (nm.Length > 0 ? nm : ("UID " + uid)),
                        "音效静音 10 分钟，房间语音就绪后同步静音。");
                }
                catch { }
            }
        }

        // 临时 UID 只与当时选中的 Unit 配对。登录完成后可以迁移到稳定身份，换人则清理。
        static string VoiceKey(ulong uid)
        {
            Unit unit = Core.UnitOf(uid);
            string pid = Core.PlayerIdOf(unit);
            string key = string.IsNullOrEmpty(pid) ? "" : "p:" + pid;
            if (key.Length == 0 || _voicePending.ContainsKey(uid))
            {
                string tmp = "u:" + uid;
                if (_voicePending.TryGetValue(uid, out var actor) &&
                    (!ReferenceEquals(unit, actor) || key.Length != 0))
                {
                    _voicePending.Remove(uid);
                    if (ReferenceEquals(unit, actor) && _voiceWantUntil.TryGetValue(tmp, out float until))
                    {
                        if (!_voiceWantUntil.TryGetValue(key, out float newer) || until > newer)
                            _voiceWantUntil[key] = until;
                        if (_voiceMutedByUs.Contains(tmp)) _voiceMutedByUs.Add(key);
                    }
                    _voiceWantUntil.Remove(tmp);
                    _voiceMutedByUs.Remove(tmp);
                    _voiceWarnAt.Remove(tmp);
                }
                if (key.Length == 0) return tmp;
            }
            return key;
        }

        /// <summary>
        /// 1.1.52：原生房间语音静音。
        /// 只动游戏自己的「房间语音」状态，不碰 PlaySoundRequest 的声音包——
        /// 声音包有 BeforePlaySound 单独拦，语音走的是 Dissonance/房间语音，必须单独关。
        /// </summary>
        static void VoiceMute(ulong uid, bool on)
        {
            if (uid == 0) return;
            try
            {
                var rm = MonoSingletonT<RoomManager>.Instance;
                if (rm == null) return;
                string key = VoiceKey(uid);
                bool already = rm.IsPlayerVoiceMuted(uid);
                string who = MuteName(uid);
                if (who.Length == 0) who = "UID " + uid;

                if (on)
                {
                    if (already) return;                    // 房主原本就静音了，不重复点，也不记成我们做的
                    if (!rm.CanMuteRoomPlayer(uid))
                    {
                        float warned;
                        if (!_voiceWarnAt.TryGetValue(key, out warned) || Time.unscaledTime - warned > 60f)
                        {
                            _voiceWarnAt[key] = Time.unscaledTime;
                            Debug.LogWarning("[HardBan] 语音静音失败：" + who + " 还没有注册房间语音（或不是房主可静音的对象）");
                        }
                        return;
                    }
                    rm.TogglePlayerVoiceMute(uid);
                    if (rm.IsPlayerVoiceMuted(uid)) _voiceMutedByUs.Add(key);
                    _voiceWarnAt.Remove(key);
                    Debug.Log("[HardBan] 语音静音：" + who + "（原生房间语音）");
                }
                else
                {
                    string uidKey = "u:" + uid;
                    if (!_voiceMutedByUs.Contains(key) && !_voiceMutedByUs.Contains(uidKey)) return;   // 不是我们静音的，取消时不动房主原来的设置
                    if (rm.IsPlayerVoiceMuted(uid)) rm.TogglePlayerVoiceMute(uid);
                    if (rm.IsPlayerVoiceMuted(uid)) return;
                    _voiceMutedByUs.Remove(key);
                    _voiceMutedByUs.Remove(uidKey);
                    _voiceWarnAt.Remove(key);
                    Debug.Log("[HardBan] 取消语音静音：" + who);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 语音静音异常：" + e.Message);
            }
        }

        /// <summary>每 2 秒把挂起的一键语音静音补上：对方语音注册晚、换 UID、重进房间都能续上。</summary>
        internal static void TickVoice()
        {
            if (!ServerOnly() || _voiceWantUntil.Count == 0 || !HostGate.CanToggleMaster) return;
            float now = Time.unscaledTime;
            if (now < _nextVoiceTick) return;
            _nextVoiceTick = now + 2f;

            var alive = new HashSet<string>();
            try
            {
                var pl = Core.PlayerList();
                if (pl != null)
                {
                    foreach (var u in pl)
                    {
                        if (u == null || !u.isPlayer) continue;
                        string key = VoiceKey(u.UID);
                        alive.Add(key);
                        float until;
                        if (!_voiceWantUntil.TryGetValue(key, out until)) continue;
                        if (now >= until)
                        {
                            VoiceMute(u.UID, false);
                            if (!_voiceMutedByUs.Contains(key))
                            {
                                _voiceWantUntil.Remove(key);
                                _voicePending.Remove(u.UID);
                                _voiceWarnAt.Remove(key);
                            }
                            continue;
                        }
                        VoiceMute(u.UID, true);   // 已静音会直接返回；没注册好下轮再试
                    }
                }
            }
            catch { }

            // 人已经走了的过期挂起项：只清记录，原生语音状态随房间/语音会话一起没了
            List<string> dead = null;
            foreach (var kv in _voiceWantUntil)
            {
                if (now < kv.Value || alive.Contains(kv.Key)) continue;
                if (dead == null) dead = new List<string>();
                dead.Add(kv.Key);
            }
            if (dead != null)
            {
                foreach (var k in dead)
                {
                    _voiceWantUntil.Remove(k);
                    _voiceMutedByUs.Remove(k);
                    _voiceWarnAt.Remove(k);
                    if (k.StartsWith("u:", StringComparison.Ordinal) && ulong.TryParse(k.Substring(2), out var uid))
                        _voicePending.Remove(uid);
                }
            }
        }

        /// <summary>
        /// 1.1.51：玩家列表里的「一键静音」。
        /// 声音包走 Detect 的 10 分钟禁言；语音走游戏原生的房间语音静音，两条都要关。
        /// </summary>
        internal static void MuteManual(ulong uid)
        {
            if (uid == 0 || !HostGate.CanToggleMaster || uid == Core.SelfUid()) return;
            Mute(uid);
        }

        /// <summary>取消手动/自动禁言，立刻恢复转发他的声音包。</summary>
        internal static void Unmute(ulong uid)
        {
            if (uid == 0 || !HostGate.CanToggleMaster) return;
            _muteSaid.Remove(uid);
            string nm = MuteName(uid);
            string key = VoiceKey(uid);
            VoiceMute(uid, false);
            if (_voiceMutedByUs.Contains(key)) _voiceWantUntil[key] = 0f;
            else { _voiceWantUntil.Remove(key); _voicePending.Remove(uid); _voiceWarnAt.Remove(key); }
            Debug.Log("[HardBan] 取消静音：" + (nm.Length > 0 ? nm : ("UID " + uid)));
        }

        static void BeforeHotPot(NetworkConnectionToClient __0, HotPotRequest_C2S __1)
        {
            if (ServerOnly() && !IsHostConn(__0) && __1.Operation == HotPotOperation.Eat)
                SoundPolicy.BeforeHotPotEat(Core.UidOf(__0), __1);
        }

        static bool BeforePlaySound(NetworkConnectionToClient __0, PlaySoundRequest __1)
        {
            // 1.4.51：全房人工静音优先于房主连接、身份、道具、频率与封禁判断，所有声音请求直接抛弃。
            if (SoundMuteGuard.DropRequest()) return false;
            if (!ServerOnly() || IsHostConn(__0)) return true;
            ulong uid = Core.UidOf(__0);
            string nm = __1.AudioName.ToString();
            EPlaySoundType kind = __1.PlaySoundType;
            if (uid == 0)
            {
                SoundUnknown(__0, nm, kind);
                return true;
            }
            if (AiDecoy.IsDecoy(uid)) return true;
            SoundSeen(uid, nm, kind);

            // 先按原生源码核对道具/设施/身份状态。只有明确伪造的组合才直接 Hit；
            // 持有对应无人机但发送原生不会上行的包，仍只丢包，不扩大处罚。
            var policy = SoundPolicy.Check(uid, __1);
            if (policy.Block)
            {
                // 普通动作的收尾、换手和加载不同步保留在普通溯源，不建立违规记录。
                if (policy.Unconfirmed) return false;
                SoundViolation(uid, policy.Reason, nm, kind, policy.Ban);
                if (policy.Ban) return Hit(__0, uid, policy.Reason + "（音效 " + nm + "）");
                return false;
            }

            // 普通包被手动静音只记“仍被静音规则拦截”，不会增加违规次数。
            bool locked = Core.IsLocked(uid);
            if (locked || Muted(uid))
            {
                SoundMutedAttempt(uid, locked);
                return false;
            }
            string why = null;
            if (nm.StartsWith("bgm_") || nm.StartsWith("abient_"))
                why = "BGM/环境音播放";
            else if (kind == EPlaySoundType.Global
                || (kind == EPlaySoundType.RepeatPosition && __1.AudioName != AudioEvents.sfx_keyUnlockDoor_sfx))
                why = "全局或异常循环位置播放";
            else if (!Rate(_sound, uid, SoundPerSec))
                why = "声音包频率超过房规阈值";
            else if (!WindowKey(_soundName, uid + ":" + nm, 2f, 6))
                why = "同一音效 2 秒内超过 6 次";

            if (why != null)
            {
                SoundViolation(uid, why, nm, kind);
                return false;   // 频率/播放类型异常只丢包，不自动禁言、不自动拉黑
            }

            return true;
        }

        // ---------- 1.4.35：学生刷粉笔 ----------

        /// <summary>
        /// 非教师身份生成 4002 粉笔投射物：第一次丢包并记录，10 秒内第 3 次直接拉黑。
        /// 只统计服务端不存在的 UID，正常捡起/手持既有粉笔不会触发。
        /// </summary>
        static bool StudentChalk(NetworkConnectionToClient __0, ulong uid, bool held)
        {
            float now = Time.unscaledTime;
            Win w;
            if (!_studentChalk.TryGetValue(uid, out w)) { w = new Win { At = now }; _studentChalk[uid] = w; }
            if (now - w.At >= StudentChalkWinSpan) { w.At = now; w.N = 0; }
            w.N++;

            string form = held ? "手持粉笔" : "发射粉笔";
            if (w.N >= StudentChalkBan)
                return Hit(__0, uid, "学生刷粉笔：非教师连续生成粉笔（" + form
                    + "，" + StudentChalkWinSpan.ToString("F0") + " 秒内第 " + w.N + " 次）");

            if (ForgeLog(uid))
                Debug.LogWarning("[HardBan] 学生刷粉笔：" + Core.NameOf(Core.UnitOf(uid))
                    + " 非教师生成粉笔（" + form + "，" + StudentChalkWinSpan.ToString("F0")
                    + " 秒内第 " + w.N + " 次），本次出生包已丢弃（不拉黑）");
            return false;
        }

        // ---------- 1.0.18：粉笔投掷攻速 ----------

        /// <summary>房间规则「使用粉笔CD」（秒）。读不到时按 0.5 秒兜底。</summary>
        static float ChalkCD()
        {
            try
            {
                var m = SingletonT<RoomRuleDataManager>.Instance;
                if (m != null)
                {
                    float v = m.GetCurrentFloatValue(ERoomRuleId.UseFBCD);
                    if (v > 0.01f && v < 10f) return v;
                }
            }
            catch { }
            return ChalkDefaultCD;
        }

        /// <summary>
        /// 粉笔投射物出生包 = 一次投掷（原生 ShootChalk 在投掷者本地建单位后必发 C2S 出生包）。
        /// 手持粉笔的出生包带 MountingUID 指向自己，不算投掷，调用方已排除。
        /// 间隔低于规则冷却的 60% 记为一次超速：先丢这次投射物，5 秒内累计 3 次才拉黑。
        /// </summary>
        static bool ChalkThrow(NetworkConnectionToClient __0, ulong uid)
        {
            Unit thrower = Core.UnitOf(uid);
            if (thrower == null || !thrower.IsTeacher || !thrower.isActived) return true;   // 只有任课老师的投掷算攻速

            float cd = ChalkCD();
            float min = Mathf.Max(0.08f, cd * ChalkGapRatio);
            float now = Time.unscaledTime;

            ChalkWin w;
            if (!_chalkThrow.TryGetValue(uid, out w)) { w = new ChalkWin(); _chalkThrow[uid] = w; }
            float gap = w.Last > 0f ? now - w.Last : float.MaxValue;
            w.Last = now;
            if (gap >= min) { w.Bad = 0; return true; }

            if (now - w.At >= ChalkWinSpan) { w.At = now; w.Bad = 0; }
            w.Bad++;
            if (w.Bad >= ChalkBadBan)
                return Hit(__0, uid, "超攻速：粉笔投掷间隔 " + gap.ToString("F2")
                    + " 秒（冷却 " + cd.ToString("F2") + " 秒，最小 " + min.ToString("F2") + " 秒，"
                    + ChalkWinSpan.ToString("F0") + " 秒内第 " + w.Bad + " 次）");

            if (ForgeLog(uid))
                Debug.LogWarning("[HardBan] 粉笔投掷过快：" + Core.NameOf(Core.UnitOf(uid))
                    + " 间隔 " + gap.ToString("F2") + " 秒 < " + min.ToString("F2")
                    + " 秒，本次投射物已丢弃（不拉黑）");
            return false;
        }

        internal static void ResetSession()
        {
            ResetSoundRound();
            _skill.Clear(); _useItem.Clear(); _useDone.Clear(); _dispenser.Clear();
            _drawer.Clear(); _banana.Clear(); _ink.Clear(); _flash.Clear();
            _smoke.Clear(); _fx.Clear(); _board.Clear(); _chalk.Clear();
            _score.Clear(); _scoreBook.Clear(); _scoreAbuse.Clear(); _stun.Clear();
            _taserFire.Clear(); _taserImpact.Clear(); _slash.Clear(); _born.Clear();
            _catchRate.Clear(); _catchPair.Clear(); _forged.Clear(); _farAt.Clear();
            _farN.Clear(); _forgeLog.Clear(); _chalkThrow.Clear(); _studentChalk.Clear();
            _poseSpoof.Clear(); _propMove.Clear(); _destroyWin.Clear(); _bornWin.Clear();
            _sameBornId.Clear(); _sameBornAt.Clear(); _sameBornN.Clear(); _slashAt.Clear();
            _slashFast.Clear(); _farCatch.Clear(); _stunSeen.Clear(); _noStunCatch.Clear();
            _muteSaid.Clear(); _voiceMutedByUs.Clear();
            _voiceWantUntil.Clear(); _voiceWarnAt.Clear(); _voicePending.Clear();
            _nextVoiceTick = _structAt = 0f;
            _structLast = -1;
        }
    }
}
