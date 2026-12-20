using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 每次采样核对角色、地图楼层和已知的移动状态。正常网络波动只重建基准。
    /// 固定移速与房规允许的最大候选速度加容差取较大值。连续两段独立测速超限才判定。
    /// 高空、悬停、连续离地和滑动窗口另行检测，各自的阈值与采样数见下方常量。
    /// </summary>
    internal static class AnchorGuard
    {
        internal static int SpeedHits;
        internal static int FlyHits;
        internal static float LastThreshold;
        internal static int Tracked;
        internal static string ThresholdSummary = "等待移速采样";

        const float Interval = 0.5f;
        const float TeacherMargin = 1.10f; // 教师跑动/转向的帧间误差余量，避免正常跑被误判
        const float RunwayMargin = 1.10f;  // 跑道边缘/上下跑道的候选倍率再留 10% 余量
        const float SpeedAllowance = 1.0f; // 房间最大合法候选速度之上固定再加 1 米/秒
        const float SpeedWindow = 1.0f;    // 移速按最近 1 秒的平均速度判，不看单个 0.5 秒尖峰
        const float SpeedMinSpan = 0.8f;   // 采样抖动时允许略短于 1 秒，但至少覆盖约 1 秒
        const float SpeedKeep = SpeedWindow + 0.4f;  // 多留 0.4 秒，避免刚好把 1 秒前的点裁掉
        const int Warmup = 1;              // 第 1 个采样点只建基准
        const float BigY = 3f;             // 垂直位移超过该值视为坠落/电梯，重置

        const float GroundedH = 0.5f;      // 离地小于该值视为落地
        const float FlyHeight = 2.2f;      // 高飞离地阈值（米），配合 FlyNeed 计数
        const int FlyNeed = 2;             // 高飞连续采样点数
        const float HoverDy = 0.3f;        // 每秒垂直位移小于该值视为悬停
        const float HoverMinH = 2f;        // 高空悬停判定要求的最低离地高度（贴地台阶、站桌上不算）
        const float LowHoverMinH = 0.45f;  // 1.1.16：低空悬浮的最低离地高度
        const float LowHoverDy = 0.12f;    // 低空悬浮的垂直位移容差（比高空更严，避开走楼梯）
        const int LowHoverNeed = 4;        // 低空悬浮连续采样点数（0.5 秒一点 → 2 秒）
        const int HoverNeed = 3;           // 悬停连续采样点数
        const int RingSize = 10;           // 滑动窗口采样点数
        const int RingNeed = 8;            // 窗口内离地点数阈值
        const float RingMinH = 0.8f;       // 计入窗口的最低离地高度（普通起跳不到这个高度）
        const float AirMinH = 0.65f;       // 1.3.03：持续离地判定的最低高度（上下小幅晃动也算）
        const int AirNeed = 6;             // 1.3.03：连续离地采样点数（0.5 秒一点 → 3 秒；原 4 秒抓不住短时悬停）
        const float FloorRayDist = 40f;    // 1.3.03：找脚下真实地面的向下射线长度
        const int SpeedNeed = 2;           // 连续两段测速同时超限
        const int FlightWarmup = 1;        // 第 1 个采样点只建基准，之后立刻判飞行
        const float GapReset = 1.2f;       // 采样间隔超时（服务端卡顿/掉帧）就重置，别把长间隔当 1 秒位移
        const float ClimbOnce = 2.2f;      // 1 秒内向上窜这么高且脚下无支撑 = 垂直起飞，一次即判
        const float ServerTpGuard = 1.2f;  // 服务端刚传送过的单位，这段时间内不判移速/飞行（校车 boarding 等）

        // 地面支撑射线：从单位略向上处向下打，命中即视为有支撑（参照游戏自身 IsOnGround）
        const float RayUp = 0.05f;
        const float RayDist = 0.50f;   // 1.1.62：0.30 → 0.50，床垫/地毯这类软表面也打得到
        const float RayNormalY = 0.5f;

        sealed class Anchor
        {
            internal Unit Actor;
            internal bool WasBoosted;
            internal Vector3 Prev;
            internal bool HasPrev;
            internal int Samples;
            internal int Floor;

            // 最近 1 秒的位置历史，用来算平均移速。
            internal readonly List<SpeedPoint> SpeedHist = new List<SpeedPoint>();
            internal bool HasLegalFloor;
            internal float LegalFloor;

            internal float GroundY;
            internal bool HasGround;
            internal float LastY;
            internal bool HasLast;
            internal float LastAt;

            internal int SpeedTicks;
            internal float FirstSpeed;
            internal int HighTicks;
            internal int HoverTicks;
            internal int LowHoverTicks;
            internal int AirTicks;
            internal int ClimbTicks;

            internal readonly bool[] Ring = new bool[RingSize];
            internal int RingIdx;
            internal int RingAir;
            internal bool RingFilled;
        }

        struct SpeedPoint
        {
            internal float T;
            internal Vector3 P;
            internal int Floor;
        }

        static readonly Dictionary<ulong, Anchor> Map = new Dictionary<ulong, Anchor>();
        static float _next;
        static readonly MethodInfo SprintMi = FindSprintMethod();
        static readonly Dictionary<string, int> SkipStats = new Dictionary<string, int>();
        static float _nextDiag;
        static int _validSpeedSamples;
        static int _ruleMissingSamples;
        static int _boostedSamples;
        static float _diagMaxSpeed;
        static ulong _diagMaxUid;
        static string _teacherSprintSource = "尚未读取";

        static MethodInfo FindSprintMethod()
        {
            try
            {
                var type = typeof(Unit).Assembly.GetType("LevelBalanceConfig");
                var methods = type != null ? type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static) : null;
                if (methods == null) return null;
                foreach (var method in methods)
                {
                    if (method.Name != "GetSprintSpeedMultiplier" || method.ReturnType != typeof(float)) continue;
                    var ps = method.GetParameters();
                    if (ps.Length == 1 && ps[0].ParameterType.IsAssignableFrom(typeof(Unit))) return method;
                }
            }
            catch { }
            return null;
        }

        static void Skip(string reason)
        {
            int n;
            SkipStats.TryGetValue(reason, out n);
            SkipStats[reason] = n + 1;
        }

        static void FlushDiagnostics(float now)
        {
            if (now < _nextDiag) return;
            _nextDiag = now + 15f;
            string skips = "无";
            if (SkipStats.Count > 0)
            {
                var text = new System.Text.StringBuilder();
                foreach (var kv in SkipStats)
                {
                    if (text.Length > 0) text.Append('，');
                    text.Append(kv.Key).Append('=').Append(kv.Value);
                }
                skips = text.ToString();
            }
            Debug.Log("[HardBan] 移速低频诊断：1秒有效样本=" + _validSpeedSamples
                + "，窗口最高=" + _diagMaxSpeed.ToString("F2") + "米/秒"
                + "（UID=" + _diagMaxUid + "），房规未就绪样本=" + _ruleMissingSamples
                + "，加速药水豁免=" + _boostedSamples + "，教师冲刺参数=" + _teacherSprintSource
                + "，跳过计数=" + skips);
            SkipStats.Clear();
            _validSpeedSamples = 0;
            _ruleMissingSamples = 0;
            _boostedSamples = 0;
            _diagMaxSpeed = 0f;
            _diagMaxUid = 0;
        }

        /// <summary>
        /// 只在房主点击确认、步进、重置或首次打开输入框时调用，不在 OnGUI 每帧查房规。
        /// 房间下限取当前已就绪真人合法下限的最大值；读不到时保留填写值，不拿猜测值封人。
        /// 下限向上进到 0.1，避免 UI 四舍五入后反而低于合法速度。
        /// </summary>
        internal static float NormalizeSpeedLimitInput(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) value = Sw.SpeedLimit;
            float roomFloor = 0f;
            bool ready = false;
            try
            {
                var pl = Core.PlayerList();
                if (pl != null)
                {
                    foreach (var u in pl)
                    {
                        if (u == null || !u.isPlayer || !u.isActived || AiDecoy.IsDecoy(u.UID)) continue;
                        bool oneReady;
                        float one = LegalSpeedFloor(u, out oneReady);
                        if (!oneReady) continue;
                        ready = true;
                        roomFloor = Mathf.Max(roomFloor, one);
                    }
                }
            }
            catch { }
            float rounded = (float)Math.Round(value, 1, MidpointRounding.AwayFromZero);
            // 必须检查舍入后的结果：例如合法下限 4.04，原始值相等但 UI 舍入会错误得到 4.0。
            if (ready && rounded < roomFloor)
            {
                // 4.3f 转为 double 后略大于 4.3，直接向上取整会无故变成 4.4。
                double tenth = Math.Round((double)roomFloor * 10d, MidpointRounding.AwayFromZero);
                float shown = (float)(tenth / 10d);
                return shown >= roomFloor ? shown : (float)((tenth + 1d) / 10d);
            }
            return rounded;
        }

        /// <summary>1.1.51：场景重载 / 换局时把所有测速锚点作废，避免拿上一局的坐标算速度或拉回。</summary>
        internal static void ClearAll()
        {
            Map.Clear();
            Tracked = 0;
            _next = 0f;
            ThresholdSummary = "等待移速采样";
        }

        /// <summary>固定值调整后只清移速历史和连击，绝不清空飞行/地面状态。</summary>
        internal static void ResetSpeedHistories()
        {
            foreach (var kv in Map) ResetSpeedFor(kv.Key);
            ThresholdSummary = "固定移速已调整，重新计时 1 秒";
        }

        static void ResetSpeedFor(ulong uid)
        {
            Anchor a;
            if (!Map.TryGetValue(uid, out a)) return;
            a.SpeedHist.Clear();
            a.SpeedTicks = 0;
        }

        internal static void Tick()
        {
            if (Core.InRoundGrace()) return;   // 1.0.2：局开始/结束 5 秒内不跑位移复核
            if (!Sw.SpeedBan) return;
            float now = Time.unscaledTime;
            if (now < _next) return;
            _next = now + Interval;
            Sample(now);
        }

        sealed class Entry
        {
            internal Unit Unit;
            internal Anchor Anchor;
            internal float Dist;
            internal float Dt;
            internal float Speed;
            internal bool SpeedReady;
            internal float Threshold;
            internal float Bonus;
            internal bool RuleReady;
            internal bool SpeedBad;
            internal bool FlyBad;
            internal string FlyRule;
            internal float Height;
        }

        static void Sample(float now)
        {
            var pl = Core.PlayerList();
            if (pl == null) return;

            var live = new HashSet<ulong>();
            var entries = new List<Entry>(pl.Count);
            ulong self = Core.SelfUid();

            foreach (var u in pl)
            {
                if (u == null || !u.isPlayer || !u.isActived) continue;
                ulong uid = u.UID;

                // 房主自己、关押中、豁免期、白名单、攻击受害者、眩晕、被抓、坐下、死亡、在床上、爬行：不判
                if (uid == self) { Skip("房主"); continue; }
                if (Core.IsLocked(uid)) { Skip("关押"); continue; }
                if (Core.InGrace(uid)) { Skip("个人豁免"); continue; }
                if (Whitelist.Is(u)) { Skip("白名单"); continue; }
                if (VictimGuard.IsProtected(uid)) { Skip("受害者保护"); continue; }
                if (IsStunned(u)) { Skip("眩晕"); continue; }
                if (IsHeld(u)) { Skip("被抓"); continue; }
                if (IsSitting(u)) { Skip("坐下"); continue; }
                if (IsDead(u)) { Skip("死亡"); continue; }
                // 宿舍上下铺。躺着/半躺/上下床过渡时坐标由床驱动，不参与移速与飞行判定。
                // 同时只清移速历史，保证下床后不会把床交互前的坐标带进新的 1 秒窗口。
                if (IsOnBed(u)) { ResetSpeedFor(uid); Skip("床交互"); continue; }
                if (IsCrawling(u)) { Skip("爬行"); continue; }

                // 只有参与本轮采样的角色才保留基准，坐下、死亡、眩晕等状态的位移不能混入下一次测速。
                live.Add(uid);
                Anchor a;
                if (!Map.TryGetValue(uid, out a) || !ReferenceEquals(a.Actor, u))
                { a = new Anchor { Actor = u }; Map[uid] = a; }

                int fl = FloorOf(u);
                Vector3 cur = u.Position;

                // 1.1.67：脱离卡死（走廊归位）只豁免移速 2 秒。
                // 这里只把「速度锚点」就地重置，不调用 Seed，不清飞行计数——
                // 也就是说归位后这 2 秒内不判超速，但飞行/悬停/垂直起飞仍然照常判。
                if (Core.CorridorReturnSpeedGrace(uid))
                {
                    a.Prev = cur;
                    a.HasPrev = true;
                    a.Floor = fl;
                    a.LastAt = now;
                    a.SpeedTicks = 0;
                    ResetSpeedHistory(a, cur, fl, now);
                }

                // 服务端刚把这个单位传送过（校车 boarding、上课/结算传送、电梯、我们自己的拉回）：
                // 这一步位移不是玩家走出来的，直接重新起锚，不参与移速与飞行判定。
                // 1.0.11：客户端自己发的传送包不算——否则外挂每 2 秒自报一次传送就永久免疫测速。
                if (Core.ServerTpRecent(uid, ServerTpGuard) && !Core.SelfTpRecent(uid, 0.4f))
                {
                    Seed(a, cur, fl);
                    Skip("服务端传送");
                    continue;
                }

                // 只排除原生挂载/载具状态；普通玩家仅有 transform 组织父节点时不能永久跳过测速。
                if (RidingMoving(u))
                {
                    Seed(a, cur, fl);
                    Skip("真实挂载/载具");
                    continue;
                }

                if (!a.HasPrev)
                {
                    Seed(a, cur, fl);
                    continue;
                }

                // 1.0.8：向上大位移不再重置（原来外挂一秒升 3 米就把锚点清空，飞行判定永远追不上），只留换层与向下坠落
                if (a.Floor != fl || cur.y - a.Prev.y < -BigY)
                {
                    Seed(a, cur, fl);
                    continue;
                }

                // 采样间隔过长（服务端卡顿、主线程掉帧、房主切窗口）：这段时间的位移不能当 1 秒算，
                // 否则一卡顿就是十几二十米，直接被判「移速拉黑」。
                if (a.LastAt > 0f && now - a.LastAt > GapReset)
                {
                    Seed(a, cur, fl);
                    continue;
                }

                float dist = Horizontal(a.Prev, cur);
                float dt = a.LastAt > 0f ? Mathf.Max(0.2f, now - a.LastAt) : Interval;
                a.LastAt = now;

                // 把当前点记进 1 秒历史，用「约 1 秒前的位置 → 当前位置」的
                // 水平位移除以实际时间，得到平均移速；单个 0.5 秒的瞬时尖峰不直接判。
                a.SpeedHist.Add(new SpeedPoint { T = now, P = cur, Floor = fl });
                while (a.SpeedHist.Count > 1 && now - a.SpeedHist[0].T > SpeedKeep)
                    a.SpeedHist.RemoveAt(0);

                float speedDist = dist;
                float speedDt = dt;
                bool speedReady = false;
                if (a.SpeedHist.Count >= 2)
                {
                    SpeedPoint oldest = a.SpeedHist[0];
                    float span = now - oldest.T;
                    if (span >= SpeedMinSpan)
                    {
                        speedDist = Horizontal(oldest.P, cur);
                        speedDt = Mathf.Max(0.2f, span);
                        speedReady = true;
                    }
                }

                // 先换算成米/秒再判，采样间隔为 0.5 秒也不会把阈值算错。
                entries.Add(new Entry { Unit = u, Anchor = a, Dist = dist, Dt = dt,
                    Speed = speedReady ? speedDist / speedDt : 0f, SpeedReady = speedReady });
            }

            float thresholdMin = float.MaxValue, thresholdMax = float.MinValue;
            float recentMaxSpeed = 0f;
            int recentSpeedSamples = 0;
            int thresholdCount = 0, ruleMissing = 0;
            foreach (var e in entries)
            {
                var a = e.Anchor;
                Vector3 cur = e.Unit.Position;

                // 房间基础速度分别乘普通/角色奔跑、教师冲刺、跑道奔跑候选倍率，取最大值而非全部连乘。
                // 远端跑跳状态不作收紧依据，因此正常起步、停步、跑跳和上下跑道都使用这个宽容下限。
                bool ruleReady;
                float legalFloor = LegalSpeedFloor(e.Unit, out ruleReady);
                e.RuleReady = ruleReady;
                if (ruleReady)
                {
                    // 房规或教师个人冲刺参数发生变化时，旧规则窗口不参与本次判定。
                    if (a.HasLegalFloor && Mathf.Abs(a.LegalFloor - legalFloor) > 0.01f)
                    {
                        ResetSpeedHistory(a, cur, FloorOf(e.Unit), now);
                        a.SpeedTicks = 0;
                        e.SpeedReady = false;
                        e.Speed = 0f;
                    }
                    a.HasLegalFloor = true;
                    a.LegalFloor = legalFloor;
                    e.Threshold = Mathf.Max(Sw.SpeedLimit, legalFloor);
                    thresholdMin = Mathf.Min(thresholdMin, e.Threshold);
                    thresholdMax = Mathf.Max(thresholdMax, e.Threshold);
                    thresholdCount++;
                }
                else
                {
                    // 无法读取房规就不知道正常玩家能跑多快：只暂停该玩家移速判罚，飞行检测照常。
                    e.Threshold = Sw.SpeedLimit;
                    ruleMissing++;
                    _ruleMissingSamples++;
                }
                LastThreshold = e.Threshold;

                if (e.SpeedReady)
                {
                    recentSpeedSamples++;
                    _validSpeedSamples++;
                    recentMaxSpeed = Mathf.Max(recentMaxSpeed, e.Speed);
                    if (e.Speed >= _diagMaxSpeed)
                    {
                        _diagMaxSpeed = e.Speed;
                        _diagMaxUid = e.Unit.UID;
                    }
                }

                // 可乐/加速药水生效期间整人豁免移速（飞行照判），保持原有宽容策略。
                float bonus = SpeedBuffGuard.Bonus(e.Unit);
                e.Bonus = bonus;
                bool boosted = bonus > 0.1f;
                if (boosted && e.SpeedReady) _boostedSamples++;
                if ((a.WasBoosted && !boosted) || !ruleReady)
                {
                    // 药效刚结束、或者缺少房规时，旧的合法位移不参加之后的普通测速。
                    ResetSpeedHistory(a, cur, FloorOf(e.Unit), now);
                    e.SpeedReady = false;
                    a.SpeedTicks = 0;
                }
                a.WasBoosted = boosted;
                // 两段不同的有效位移都超限才确认。同一段补发不能作为第二份证据。
                bool overSpeed = ruleReady && !boosted && e.SpeedReady && a.Samples >= Warmup && e.Speed > e.Threshold;
                if (!ruleReady || boosted || (e.SpeedReady && !overSpeed))
                    a.SpeedTicks = 0;
                if (overSpeed)
                {
                    if (a.SpeedTicks == 0) a.FirstSpeed = e.Speed;
                    a.SpeedTicks++;
                    e.SpeedBad = a.SpeedTicks >= SpeedNeed;
                    ResetSpeedHistory(a, cur, FloorOf(e.Unit), now);
                    if (e.SpeedBad) a.SpeedTicks = 0;
                }

                // ---------- 飞行判定 ----------
                // 1.3.03：地面参考改成「脚下真实地面」。之前只要离地小于 0.5 米就把
                // GroundY 跟到玩家脚下，慢速爬升（每 0.5 秒升不到 0.5 米）会被地面
                // 一直追着走，计算高度永远接近 0，三条悬停/高飞规则全部失效，
                // 表现为「上下动得很少、一直平移、人已经浮在天上却抓不到」。
                float floorY;
                bool hasFloor = TryWorldFloor(cur, out floorY);
                if (hasFloor && floorY <= cur.y + 0.6f)
                {
                    a.GroundY = floorY;
                    a.HasGround = true;
                }
                else if (!a.HasGround) { a.GroundY = cur.y; a.HasGround = true; }

                e.Height = cur.y - a.GroundY;
                // 高度判定之外，再用向下射线确认是否有实体支撑：
                // 站在浮空模型/被外力顶到近地面时，射线命中即按落地处理，避免误判飞行
                // 1.1.62：宿舍上铺、桌子、床架都算支撑
                bool support = HasGroundSupport(e.Unit) || StandingOn(e.Unit, cur) || OnBedSurface(e.Unit, cur);
                // 地面射线打不到、但脚底确实踩在家具（忽略射线层的物件）上时，用当下高度兜底
                if (!hasFloor && support) a.GroundY = cur.y;
                bool grounded = support || e.Height < GroundedH;

                if (grounded)
                {
                    a.HighTicks = 0;
                    a.HoverTicks = 0;
                    a.LowHoverTicks = 0;
                    a.AirTicks = 0;
                    // 地面参考由真实地面射线 / 脚底支撑维护，不再无条件跟着玩家高度走，
                    // 否则慢速上升会被「地面」一路追着，永远判不出离地。
                }
                else
                {
                    a.AirTicks++;
                    // 规则①：连续高飞
                    a.HighTicks = e.Height >= FlyHeight ? a.HighTicks + 1 : 0;

                    // 规则②：空中悬停（每秒垂直位移近零）
                    float dy = a.HasLast ? cur.y - a.LastY : 0f;
                    a.HoverTicks = Mathf.Abs(dy) < HoverDy ? a.HoverTicks + 1 : 0;
                    // 1.1.16：低空悬浮——离地不到 2.2 米、垂直位移近零，原来被「0.9 米射线算支撑」吃掉
                    a.LowHoverTicks = Mathf.Abs(dy) < LowHoverDy ? a.LowHoverTicks + 1 : 0;

                    // 规则④：一秒内向上窜 2.2 米以上且脚下没有实体 —— 跳跃、楼梯、被推都到不了这个高度，
                    // 只有垂直起飞。系统传送 / 校车 boarding 已在上面的 ServerTpRecent 提前 return。
                    if (dy > ClimbOnce)
                    {
                        e.FlyBad = true;
                        e.FlyRule = "一秒上升 " + dy.ToString("F1") + " 米（无支撑垂直起飞）";
                    }
                }

                // 规则③：滑动窗口，记录「离地且明显离地」的采样点。
                // 1.0.2：原来只要 grounded=false 就计入，玩家连续跳跃（每次采样都刚好在空中）会被判成规避式飞行；
                // 现在要求离地高度也过 RingMinH，并放宽到 10 点里 8 点。
                bool airSample = !grounded && e.Height >= RingMinH;
                if (a.Ring[a.RingIdx]) a.RingAir--;
                a.Ring[a.RingIdx] = airSample;
                if (airSample) a.RingAir++;
                a.RingIdx++;
                if (a.RingIdx >= RingSize) { a.RingIdx = 0; a.RingFilled = true; }

                a.LastY = cur.y;
                a.HasLast = true;

                // 1.0.2：刚进场/刚换层的前几个采样点只建基准，不判飞行
                if (a.Samples < FlightWarmup) { e.FlyBad = false; continue; }

                if (e.FlyBad && e.FlyRule != null && e.FlyRule.StartsWith("一秒上升"))
                {
                    // 垂直起飞，已经写好理由
                }
                else if (a.HighTicks >= FlyNeed)
                {
                    e.FlyBad = true;
                    e.FlyRule = "离地 " + e.Height.ToString("F1") + " 米持续 " + (a.HighTicks * Interval).ToString("F1") + " 秒";
                }
                else if (a.HoverTicks >= HoverNeed && e.Height >= HoverMinH)
                {
                    e.FlyBad = true;
                    e.FlyRule = "空中悬停（垂直位移近零）持续 " + (a.HoverTicks * Interval).ToString("F1") + " 秒，离地 "
                        + e.Height.ToString("F1") + " 米";
                }
                else if (a.LowHoverTicks >= LowHoverNeed && e.Height >= LowHoverMinH && e.Height < FlyHeight)
                {
                    e.FlyBad = true;
                    e.FlyRule = "低空悬浮（离地 " + e.Height.ToString("F1") + " 米、垂直位移近零，持续 "
                        + (a.LowHoverTicks * Interval).ToString("F1") + " 秒）";
                }
                else if (a.AirTicks >= AirNeed && e.Height >= AirMinH)
                {
                    // 1.3.03：不管上下晃多少，只要连续 4 秒脚下没有支撑、离地超过 0.65 米，
                    // 就是浮空。跳跃、坠落、被推都撑不了这么久，专门抓「小幅升降 + 大幅平移」。
                    e.FlyBad = true;
                    e.FlyRule = "持续悬空（离地 " + e.Height.ToString("F1") + " 米、无支撑，持续 "
                        + (a.AirTicks * Interval).ToString("F1") + " 秒）";
                }
                else if (a.RingFilled && a.RingAir >= RingNeed)
                {
                    e.FlyBad = true;
                    e.FlyRule = "最近 " + RingSize + " 个采样点中有 " + a.RingAir + " 个离地";
                }
            }
            // 只在 0.5 秒采样时生成 UI 摘要；OnGUI 不查询房规、不遍历玩家。
            if (thresholdCount > 0)
            {
                string range = Mathf.Abs(thresholdMax - thresholdMin) < 0.05f
                    ? thresholdMin.ToString("F1")
                    : thresholdMin.ToString("F1") + "～" + thresholdMax.ToString("F1");
                ThresholdSummary = "最近实际阈值：" + range + " 米/秒 · 连续两个 1 秒窗口"
                    + (recentSpeedSamples > 0 ? " · 最近窗口最高 " + recentMaxSpeed.ToString("F2") + " 米/秒" : " · 正在建立 1 秒样本")
                    + (ruleMissing > 0 ? " · " + ruleMissing + " 人房规未就绪，仅暂停其移速判定" : "");
            }
            else ThresholdSummary = entries.Count > 0
                ? "房规未就绪：暂停对应玩家移速判定（飞行仍检测）"
                    + (recentSpeedSamples > 0 ? " · 最近窗口最高 " + recentMaxSpeed.ToString("F2") + " 米/秒" : "")
                : "等待有效玩家采样";
            Tracked = entries.Count;

            foreach (var e in entries)
            {
                var a = e.Anchor;
                bool speedBad = e.SpeedBad && Sw.SpeedBan;   // 飞行始终判，移速才看开关

                // 1.4.51：入房 20 秒内仅前两次真正要处罚的超速可豁免；灰度/SpeedBan 关闭不消耗次数。
                // 每次豁免重新建立 1 秒窗口，第三次由下方既有 Handle 直接拉黑；FlyBad 完全不受影响。
                if (speedBad && !Sw.Gray)
                {
                    int joinUsed;
                    if (JoinSpeedGuard.TryForgive(e.Unit, now, out joinUsed))
                    {
                        speedBad = false;
                        e.SpeedBad = false;
                        a.SpeedTicks = 0;
                        ResetSpeedHistory(a, e.Unit.Position, FloorOf(e.Unit), now);
                        Debug.LogWarning("[HardBan] 入房移速豁免：" + Core.NameOf(e.Unit) + "（UID=" + e.Unit.UID
                            + "）第 " + joinUsed + "/2 次，1 秒平均 " + e.Speed.ToString("F2")
                            + " 米/秒；已重新取样，本次不拉黑");
                    }
                }

                if (!speedBad && !e.FlyBad)
                {
                    // 正常样本：锚点向前滚动
                    a.Prev = e.Unit.Position;
                    a.Floor = FloorOf(e.Unit);
                    a.Samples++;
                    continue;
                }

                if (speedBad && e.FlyBad)
                {
                    Handle(e, "超速+飞行：连续两段均速 " + a.FirstSpeed.ToString("F2") + "、" + e.Speed.ToString("F2") + " 米/秒（阈值 "
                        + e.Threshold.ToString("F1") + "）、" + e.FlyRule);
                }
                else if (speedBad)
                {
                    Handle(e, "移速拉黑：连续两段均速 " + a.FirstSpeed.ToString("F2") + "、" + e.Speed.ToString("F2") + " 米/秒（阈值 "
                        + e.Threshold.ToString("F1") + "）");
                }
                else
                {
                    Handle(e, "飞行：" + e.FlyRule);
                }
            }

            // 清理已不在场玩家的锚点
            if (Map.Count > 0)
            {
                var dead = new List<ulong>();
                foreach (var kv in Map) if (!live.Contains(kv.Key)) dead.Add(kv.Key);
                foreach (var id in dead) Map.Remove(id);
            }
            FlushDiagnostics(now);
        }

        static void Handle(Entry e, string reason)
        {
            if (Sw.Gray)
            {
                e.Anchor.Prev = e.Unit.Position;
                e.Anchor.Samples++;
                Debug.Log("[HardBan] 灰度命中（不处罚）：" + reason);
                return;
            }

            // 飞行命中不受 speedban 开关影响，必须真处罚；
            // 只有纯移速命中才看 speedban。
            if (e.FlyBad)
            {
                Core.BanUid(e.Unit.UID, reason);
                FlyHits++;
                Debug.Log("[HardBan] " + reason + "（飞行拉黑累计 " + FlyHits + " 次）");
                return;
            }

            Core.BanUid(e.Unit.UID, reason);
            SpeedHits++;
            Debug.Log("[HardBan] " + reason + "（移速拉黑累计 " + SpeedHits + " 次）");
        }

        static void Seed(Anchor a, Vector3 pos, int floor)
        {
            a.HasPrev = true;
            a.Prev = pos;
            a.Floor = floor;
            a.Samples = 0;
            a.LastAt = Time.unscaledTime;

            a.GroundY = pos.y;
            a.HasGround = true;
            a.LastY = pos.y;
            a.HasLast = true;
            a.SpeedTicks = 0;
            a.HighTicks = 0;
            a.HoverTicks = 0;
            a.LowHoverTicks = 0;
            a.AirTicks = 0;
            a.ClimbTicks = 0;
            a.HasLegalFloor = false;
            a.WasBoosted = false;
            a.LegalFloor = 0f;
            ResetSpeedHistory(a, pos, floor, Time.unscaledTime);

            for (int i = 0; i < RingSize; i++) a.Ring[i] = false;
            a.RingIdx = 0;
            a.RingAir = 0;
            a.RingFilled = false;
        }

        static void ResetSpeedHistory(Anchor a, Vector3 pos, int floor, float now)
        {
            a.SpeedHist.Clear();
            a.SpeedHist.Add(new SpeedPoint { T = now, P = pos, Floor = floor });
        }

        static float Horizontal(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>
        /// 房间基础速度 × 最大合法候选倍率 + 1 米/秒。
        /// 教师奔跑、跑道奔跑、普通/角色奔跑分别计算后取最大值，绝不把三者全部连乘。
        /// 跳跃不另造倍率：跑跳沿用同一组合法候选，并用固定 1 米/秒吸收采样和交互误差。
        /// 房规读取失败返回 false，调用方只暂停移速判罚，不用不可靠的猜测值封人。
        /// </summary>
        static float LegalSpeedFloor(Unit u, out bool ruleReady)
        {
            ruleReady = false;
            try
            {
                var m = SingletonT<RoomRuleDataManager>.Instance;
                if (m == null || u == null) return 0f;
                float baseSpeed = m.GetCurrentFloatValue(u.IsTeacher ? ERoomRuleId.TeacherSpeed : ERoomRuleId.StudentSpeed);
                if (float.IsNaN(baseSpeed) || float.IsInfinity(baseSpeed) || baseSpeed <= 0.1f) return 0f;

                float run = 1f, runway = 1f;
                try
                {
                    run = ConfigManager.MovementSetting.runningFactor;
                    runway = u.IsTeacher
                        ? ConfigManager.MovementSetting.teacherRunwayFactor
                        : ConfigManager.MovementSetting.studentRunwayFactor;
                }
                catch { return 0f; }
                // 任一全局倍率缺失或不是有效有限数，都不能按 1 倍猜测后继续封人。
                if (float.IsNaN(run) || float.IsInfinity(run) || run <= 0.1f) return 0f;
                if (float.IsNaN(runway) || float.IsInfinity(runway) || runway <= 0.1f) return 0f;
                run = Mathf.Max(1f, run);

                // 与原生 GetCurrentMoveSpeed 一致：角色 1001/1002 的跑步加成不同。
                if (u.ID == 1001) run = 1f + (run - 1f) * 0.85f;
                else if (u.ID == 1002) run = 1f + (run - 1f) * 1.1f;

                float normalRun = run;
                float teacherRun = 1f;
                if (u.IsTeacher)
                {
                    bool sprintReady;
                    float sprint = TeacherSprint(u, out sprintReady);
                    if (!sprintReady) return 0f;
                    teacherRun = run * Mathf.Max(1f, sprint) * TeacherMargin;
                }
                float runwayRun = run * Mathf.Max(1f, runway) * RunwayMargin;

                // 关键：三个合法候选取最大值，而不是 run × teacherSprint × runway 全部相乘。
                float maxLegalMultiplier = Mathf.Max(1f, Mathf.Max(normalRun, Mathf.Max(teacherRun, runwayRun)));
                ruleReady = true;
                return baseSpeed * maxLegalMultiplier + SpeedAllowance;
            }
            catch { return 0f; }
        }

        /// <summary>
        /// 教师个人冲刺倍率。优先调用游戏原生方法；反射挂载或调用失败时，直接读取同一原生
        /// TbLevelBalance 配置表，而不是把倍率猜成 1。两条路都失败才暂停该教师的移速判罚。
        /// </summary>
        static float TeacherSprint(Unit u, out bool ready)
        {
            ready = false;
            if (u == null) return 1f;
            if (SprintMi != null)
            {
                try
                {
                    object v = SprintMi.Invoke(null, new object[] { u });
                    if (v is float)
                    {
                        float sprint = (float)v;
                        if (!float.IsNaN(sprint) && !float.IsInfinity(sprint) && sprint > 0.1f)
                        {
                            ready = true;
                            _teacherSprintSource = "原生方法";
                            return sprint;
                        }
                    }
                }
                catch (Exception e) { _teacherSprintSource = "原生方法异常：" + e.GetType().Name; }
            }

            try
            {
                var table = cfg.Tables.TbLevelBalance;
                if (table == null) return 1f;
                int floor = MonoSingletonT<ClassroomManager>.IsSingletonActive()
                    ? MonoSingletonT<ClassroomManager>.Instance.currentFloor : 2;
                var row = table.GetOrDefault(floor) ?? table.GetOrDefault(2);
                if (row == null) return 1f;
                float sprint = u.ID == 1002
                    ? row.TeacherSprintSpeedMultiplierFemale
                    : row.TeacherSprintSpeedMultiplierMale;
                if (float.IsNaN(sprint) || float.IsInfinity(sprint) || sprint <= 0.1f) return 1f;
                ready = true;
                _teacherSprintSource = SprintMi == null ? "原生配置表（方法未找到）" : "原生配置表回退";
                return sprint;
            }
            catch (Exception e)
            {
                _teacherSprintSource = "读取失败：" + e.GetType().Name;
                return 1f;
            }
        }

        /// <summary>解除拉黑时清掉该玩家的测速锚点，避免带着关押期的旧坐标继续算速度。</summary>
        internal static void Forget(ulong uid)
        {
            if (uid != 0) Map.Remove(uid);
        }

        static readonly RaycastHit[] FloorHits = new RaycastHit[16];

        /// <summary>
        /// 1.3.03：向下打一条长射线，取脚下最近的真实地面高度（跳过自己、其他玩家和触发器）。
        /// 用它来做绝对地面参考，慢速爬升/贴地平移时高度才会正确增长，不会被玩家高度拖着走。
        /// </summary>
        static bool TryWorldFloor(Vector3 pos, out float floorY)
        {
            floorY = 0f;
            try
            {
                Vector3 origin = pos + Vector3.up * 0.10f;
                int n = Physics.RaycastNonAlloc(origin, Vector3.down, FloorHits, FloorRayDist,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                if (n <= 0) return false;
                bool found = false;
                float best = float.MinValue;
                for (int i = 0; i < n; i++)
                {
                    RaycastHit hit = FloorHits[i];
                    if (hit.collider == null) continue;
                    if (hit.normal.y <= RayNormalY) continue;   // 只认朝上的表面（地板/桌面/床面）
                    if (hit.distance < 0.01f) continue;
                    var pu = hit.collider.GetComponentInParent<Unit>();
                    if (pu != null && pu.isPlayer) continue;    // 不拿别的玩家头顶当地面
                    if (hit.point.y <= best) continue;           // 取最近（最高）的那一层
                    best = hit.point.y;
                    found = true;
                }
                if (found) { floorY = best; return true; }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 从单位位置略向上处向下打射线，命中法线朝上的实体即视为有地面支撑。
        /// 忽略触发器，使用默认射线层（Physics.DefaultRaycastLayers）。
        /// </summary>
        static bool HasGroundSupport(Unit u)
        {
            if (u == null) return false;
            try
            {
                Vector3 origin = u.Position + Vector3.up * RayUp;
                RaycastHit hit;
                if (Physics.Raycast(origin, Vector3.down, out hit, RayUp + RayDist,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                {
                    return hit.normal.y > RayNormalY;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 脚下 0.3 米范围内是否有任何「非自己、非玩家单位」的碰撞体（含触发器、含忽略射线层）。
        /// 站桌子 / 货架 / 校车顶这类射线打不到其实踩得住的情况靠它兜底，避免算成悬停；
        /// 真正飘在空中的外挂脚下什么都没有。
        /// 1.1.16：原来半径 0.5 且不看法线，贴着墙悬停也会被当成「站着」，现在只认顶面在脚下附近的碰撞体。
        /// </summary>
        /// <summary>玩家或学生 NPC 本体，不能当作脚下支撑；椅子/桌子等家具 Unit 可以。</summary>
        static bool IsCharacterUnit(Unit pu)
        {
            if (pu == null) return false;
            try { if (pu.isPlayer) return true; } catch { }
            try { if (pu.GetComponent<StudentNPCComponent>() != null) return true; } catch { }
            return false;
        }
        static bool StandingOn(Unit u, Vector3 pos)
        {
            try
            {
                var cols = Physics.OverlapSphere(pos + Vector3.up * 0.05f, 0.30f, ~0, QueryTriggerInteraction.Collide);
                if (cols == null || cols.Length == 0) return false;
                Transform self = u.transform;
                for (int k = 0; k < cols.Length; k++)
                {
                    var c = cols[k];
                    if (c == null) continue;
                    var tr = c.transform;
                    if (tr == self) continue;
                    if (self != null && tr.IsChildOf(self)) continue;
                    // 1.1.62：只排除「真人玩家」，不能再把家具单位一起排掉。
                    // 椅子/桌子/床/柜子本身都是 Unit，旧写法 GetComponentInParent<Unit>() != null
                    // 会把宿舍上铺、课桌、床架全部跳过，站在上面就成了「无支撑悬停」。
                    var pu = c.GetComponentInParent<Unit>();
                    if (pu != null && pu.isPlayer) continue;
                    // 只认「顶面在脚底附近、并且不是竖着的墙」的碰撞体
                    Bounds b = c.bounds;
                    if (b.max.y > pos.y + 0.12f) continue;   // 顶面高过脚 → 是墙/桌沿，不是托着
                    if (b.max.y < pos.y - 0.55f) continue;   // 太深，不是脚踩的那一层
                    if (b.size.y > 4.5f) continue;           // 1.1.62：2.5 → 4.5，上下铺整体模型不再被跳过
                    return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 1.1.62：床铺/上下铺专用支撑判定。
        /// 宿舍床是一整组大模型，碰撞体高度经常超过 StandingOn 的尺寸上限，
        /// 这里只要脚底 0.45 米内命中带 BedComponent / BedConfig 的碰撞体就按踩实处理。
        /// 只覆盖脚底附近，真飘在床铺上方两米的外挂依然会按高飞规则抓。
        /// </summary>
        static bool OnBedSurface(Unit u, Vector3 pos)
        {
            try
            {
                var cols = Physics.OverlapSphere(pos + Vector3.up * 0.10f, 0.45f, ~0, QueryTriggerInteraction.Collide);
                if (cols == null || cols.Length == 0) return false;
                Transform self = u.transform;
                for (int k = 0; k < cols.Length; k++)
                {
                    var c = cols[k];
                    if (c == null) continue;
                    var tr = c.transform;
                    if (tr == self) continue;
                    if (self != null && tr.IsChildOf(self)) continue;
                    var pu = c.GetComponentInParent<Unit>();
                    if (pu != null && pu.isPlayer) continue;

                    Bounds b = c.bounds;
                    if (b.max.y > pos.y + 0.35f) continue;
                    if (b.max.y < pos.y - 1.0f) continue;

                    if (c.GetComponentInParent<BedComponent>() != null) return true;
                    if (c.GetComponentInParent<BedConfig>() != null) return true;
                }
            }
            catch { }
            return false;
        }

        static float Remaining(object c)
        {
            if (c == null) return 0f;
            try
            {
                var p = c.GetType().GetProperty("RemainingStunTime");
                if (p == null) return 0f;
                var v = p.GetValue(c, null);
                if (v is float) return (float)v;
            }
            catch { }
            return 0f;
        }

        static bool IsStunned(Unit u)
        {
            try
            {
                return Remaining(u.GetComponent<StudentStunComponent>()) > 0.05f
                    || Remaining(u.GetComponent<TeacherStunComponent>()) > 0.05f;
            }
            catch { return false; }
        }

        static bool IsHeld(Unit u)
        {
            try { return u.GetComponent<BeCatchedComponent>()?.catcher != null; } catch { return false; }
        }

        static bool IsSitting(Unit u)
        {
            try { return u.IsSitting; } catch { return false; }
        }

        /// <summary>
        /// 1.1.62：在床上。游戏里 IsOnBed 就是 CurState()==107，
        /// 再补一层 StudentBedComponent.Phase，覆盖上床/半躺/躺下/下床的过渡。
        /// 床上的坐标由床的站位点驱动，不参与移速和飞行判定。
        /// </summary>
        static bool IsOnBed(Unit u)
        {
            try
            {
                if (u.IsOnBed) return true;
                var bed = u.GetComponent<StudentBedComponent>();
                if (bed != null && bed.Phase != BedPhase.None) return true;
            }
            catch { }
            return false;
        }

        /// <summary>1.1.62：趴下爬行（钻床底/爬管道）时贴地，不判飞行。</summary>
        static bool IsCrawling(Unit u)
        {
            try
            {
                var crawl = u.GetComponent<StudentCrawlComponent>();
                return crawl != null && crawl.IsCrawling;
            }
            catch { return false; }
        }

        static bool IsDead(Unit u)
        {
            try { return u.IsDead; } catch { return false; }
        }

        /// <summary>
        /// 真实挂载/载具才跳过：Unit.Parent 由游戏 SetParent 与挂载数据同步维护。
        /// 不再仅凭 transform.parent 跳过，否则普通单位被场景节点编组时会永久免疫测速。
        /// </summary>
        static bool RidingMoving(Unit u)
        {
            try
            {
                if (u == null) return false;
                if (u.Parent != null) return true;
                var data = u.GetData<RoleData>();
                if (data == null) return false;
                var mount = data.NetData.MountingPointNet;
                return mount.HaveValue && mount.MountingUID != 0UL
                    && u.transform != null && u.transform.parent != null
                    && Core.UnitOf(mount.MountingUID) != null;
            }
            catch { return false; }
        }

        static int FloorOf(Unit u)
        {
            try
            {
                var p = u.GetType().GetProperty("LastArrivedFloor");
                if (p != null)
                {
                    var v = p.GetValue(u, null);
                    if (v is int && (int)v > 0) return (int)v;
                }
            }
            catch { }
            return 1;
        }
    }
}















