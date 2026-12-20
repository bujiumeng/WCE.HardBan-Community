using System;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>本模组自己的开关集合，落在 Mods\Config\wce.hardban\flags.txt。
    /// 原 9 个检测类别已全部内置锁化（常通、不可关），不再有对应字段。</summary>
    internal static class Sw
    {
        internal static bool Master
        {
            // 1.1.82：总开关的“想开/想关”状态与房主资格分开保存。
            // 非房主时 Master 永远返回 false；回到房主端后由 HostGate 连过三次验证才恢复可编辑。
            get { return _masterWanted && HostGate.IsHost; }
        }

        static bool _masterWanted = true;
        internal static bool MasterWanted { get { return _masterWanted; } }
        internal static bool Gray;

        internal static bool CaughtAnim = true;
        internal static bool Spin = true;
        internal static bool Freeze = true;
        internal static bool Purge = true;
        internal static bool DropMove = true;

        // 处罚后 30 秒自动踢出；关闭后只关押/处罚，不主动断开连接
        internal static bool Kick30 = true;

        internal static bool RuleAdapt = true;
        internal static bool UnbanGrace = true;
        internal static bool TpGuard = true;

        // 开局后追加一个由原生 NPC AI 驱动、老师端显示为正常学生的反透视假玩家。
        internal static bool AiDecoy;

        // 1.1.70：反透视网络遮挡。只对 AI 假玩家做同层/视线可见性裁剪；
        // 1.4.18 热修：真人单位不再参与裁剪，始终走原生完整同步，避免老师端只看到最后一帧。
        // 1.4.39：已关闭并从“测试选项”移除，保留字段兼容旧 flags；不再有任何入口可以打开。
        internal static bool AntiEspCull = false;

        // 1.4.14：恢复“反穿墙（测试）”开关。默认关闭，只记录、不处罚。
        internal static bool AntiWall;

        // 移速拉黑：默认开启；超速/飞行直接拉黑（拉回逻辑已弃用，仅保留回滚分支）
        internal static bool SpeedBan = true;

        // 1.4.48：房主直接填写固定移速阈值（米/秒），不设最低值或最高值。
        // 实际判定仍会取该值与“房间最大合法候选速度 + 1 米/秒”的较大者。
        internal const float DefaultSpeedLimit = 1.5f;
        internal static float SpeedLimit = DefaultSpeedLimit;

        // 跨目标眩晕：默认只丢包保护受害者，开启后同时拉黑发送者
        internal static bool StunBan;

        // 得分包全丢：开启后客户端所有捣蛋值上报一律丢弃（学生只能靠被抓前的表现，结算靠 FlowGuard 兜底）
        internal static bool ScoreDrop;

        // 反炸房：1.1.84-test 起改为内置常开。UI 不再提供按钮，旧配置中的 antibomb=0 也不会关闭它。
        internal static bool AntiBomb = true;

        // 1.1.85：只控制“更激进的反炸房”的第一波硬封顶；关闭后仍保留基础反炸房限速。
        internal static bool AggressiveAntiBomb = true;

        // 1.1.81：低性能模式。1.1.84-test 起弃用：UI 不显示、配置不恢复、始终关闭。
        // 保留字段仅为兼容旧代码；不再有任何入口可以打开它。
        internal static bool LowPerf = false;

        // 1.1.80：检测自主松绑（被抓学生自己发松绑包）。
        // 默认开启，保持旧版判定；关掉后只放行这一种，第三方批量松绑仍然照判。
        internal static bool ReleaseCheck = true;

        // 1.4.42：检测远距离手动松绑（非老师、且没有使用钳子，远距离替别人从木桩上放下来）。
        // 近身手动救援、钳子救援、老师松绑、无人机救援不受此开关影响。
        internal static bool RemoteReleaseCheck = true;

        // 版本自检：进房后查创意工坊有无新版，有就弹确认面板
        internal static bool UpdateCheck = true;

        // 1.2.00：房间预设默认项。空 = 不自动套；"default" = 全部默认；其他 = 预设 Id。
        internal static string PresetDefaultKey = "";

        // 1.2.02：上课铃权限。true = 仅房主（默认），false = 所有人。
        // 游戏每次新开房会重置为 false，这里保存后由 ClassBellPermission 在新房间准备阶段套用一次。
        internal static bool ClassBellHostOnly = true;

        // 1.4.00：房间名（内置）。默认名会写进服务端房间名；彩色开关会把 <color> 标签一起发布到公共池。
        internal static string RoomNameDefault = "";
        internal static bool RoomNameRainbow;
        internal static bool RoomNameKeySeen;

        internal static bool Open;

        static string _file;

        // Y 键强制响应：长按 0.45 秒绕过所有外部界面状态，保证其他模组吞不掉
        const float ForceHold = 0.45f;
        static bool _yHeld, _forceFired;
        static float _yDownAt;

        internal static void Boot(string dir)
        {
            try
            {
                if (string.IsNullOrEmpty(dir)) return;
                _file = Path.Combine(dir, "flags.txt");
                Load();
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 读取开关失败：" + e.Message); }
        }

        static void Load()
        {
            if (!File.Exists(_file)) return;
            bool speedLimitSeen = false;
            foreach (var raw in File.ReadAllLines(_file))
            {
                var line = (raw ?? "").Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                string key = line.Substring(0, i).Trim();
                string val = line.Substring(i + 1).Trim();
                if (key.Equals("speedlimit", StringComparison.OrdinalIgnoreCase))
                {
                    float f;
                    if (float.TryParse(val.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out f))
                    {
                        SetSpeedLimit(f, false);
                        speedLimitSeen = true;
                    }
                    continue;
                }
                // 旧键只迁移其数值为米/秒，不再把数值当倍率；若新键也存在，以新键为准。
                if (key.Equals("speedmult", StringComparison.OrdinalIgnoreCase))
                {
                    float f;
                    if (!speedLimitSeen && float.TryParse(val.Replace(',', '.'), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out f))
                        SetSpeedLimit(f, false);
                    continue;
                }
                if (key.Equals("presetdefault", StringComparison.OrdinalIgnoreCase))
                {
                    PresetDefaultKey = val ?? "";
                    continue;
                }
                if (key.Equals("bellhostonly", StringComparison.OrdinalIgnoreCase))
                {
                    ClassBellHostOnly = val == "1";
                    continue;
                }
                if (key.Equals("roomnamedefault", StringComparison.OrdinalIgnoreCase))
                {
                    RoomNameDefault = val ?? "";
                    RoomNameKeySeen = true;
                    continue;
                }
                if (key.Equals("roomnamerainbow", StringComparison.OrdinalIgnoreCase))
                {
                    RoomNameRainbow = val == "1";
                    RoomNameKeySeen = true;
                    continue;
                }
                bool v = val != "0";
                Set(key, v, false);
            }
            LowPerf = false;   // 1.1.84-test：低性能模式已弃用，旧 flags.txt 不再能打开
            AntiBomb = true;   // 1.1.84-test：反炸房内置常开，旧 flags.txt 不能关闭
        }

        internal static void Save()
        {
            try
            {
                if (string.IsNullOrEmpty(_file)) return;
                LocalFile.WriteAllLines(_file, new[]
                {
                    "master=" + B(_masterWanted),
                    "gray=" + B(Gray),
                    "caught=" + B(CaughtAnim),
                    "spin=" + B(Spin),
                    "freeze=" + B(Freeze),
                    "purge=" + B(Purge),
                    "dropmove=" + B(DropMove),
                    "kick30=" + B(Kick30),
                    "ruleadapt=" + B(RuleAdapt),
                    "unbansgrace=" + B(UnbanGrace),
                    "tpguard=" + B(TpGuard),
                    "aidecoy=" + B(AiDecoy),
                    "antiespcull=" + B(AntiEspCull),
                    "antiwall=" + B(AntiWall),
                    "speedban=" + B(SpeedBan),
                    "speedlimit=" + SpeedLimit.ToString("0.0", CultureInfo.InvariantCulture),
                    "stunban=" + B(StunBan),
                    "scoredrop=" + B(ScoreDrop),
                    "releasecheck=" + B(ReleaseCheck),
                    "remotereleasecheck=" + B(RemoteReleaseCheck),
                    "aggressive=" + B(AggressiveAntiBomb),
                    "presetdefault=" + LocalFile.OneLine(PresetDefaultKey),
                    "bellhostonly=" + B(ClassBellHostOnly),
                    "roomnamedefault=" + LocalFile.OneLine(RoomNameDefault),
                    "roomnamerainbow=" + B(RoomNameRainbow),
                    "shareread=" + B(Shared.ReadOn),
                    "updcheck=" + B(UpdateCheck)
                });
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 保存开关失败：" + e.Message); }
        }

        static string B(bool v) { return v ? "1" : "0"; }

        internal static void Set(string key, bool v, bool save)
        {
            switch ((key ?? "").ToLowerInvariant())
            {
                case "master": _masterWanted = v; break;
                case "gray": Gray = v; break;
                case "caught": CaughtAnim = v; break;
                case "spin": Spin = v; break;
                case "freeze": Freeze = v; break;
                case "purge": Purge = v; break;
                case "dropmove": DropMove = v; break;
                case "kick30": Kick30 = v; break;
                case "ruleadapt": RuleAdapt = v; break;
                case "unbansgrace": UnbanGrace = v; break;
                case "tpguard": TpGuard = v; break;
                case "aidecoy": AiDecoy = v; break;
                case "antiwall": AntiWall = v; break;
                case "speedban": SpeedBan = v; break;
                case "stunban": StunBan = v; break;
                case "scoredrop": ScoreDrop = v; break;
                case "releasecheck": ReleaseCheck = v; break;
                case "remotereleasecheck": RemoteReleaseCheck = v; break;
                case "aggressive": AggressiveAntiBomb = v; break;
                case "shareread": Shared.ReadOn = v; break;
                case "updcheck": UpdateCheck = v; break;
                default: return;   // 旧版检测类别键直接忽略
            }
            if (save) Save();
        }

        internal static void SetSpeedLimit(float v, bool save)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) v = DefaultSpeedLimit;
            float next = (float)Math.Round(v, 1);
            if (SpeedLimit != next)
            {
                SpeedLimit = next;
                // 只作废旧测速窗口；飞行计数、地面参考和滑动离地窗口全部保留。
                AnchorGuard.ResetSpeedHistories();
                if (save) Save();
            }
        }

        internal static void Flip(string key)
        {
            switch (key)
            {
                case "master":
                    if (!HostGate.CanToggleMaster) return;
                    _masterWanted = !_masterWanted;
                    break;
                case "gray": Gray = !Gray; break;
                case "caught": CaughtAnim = !CaughtAnim; break;
                case "spin": Spin = !Spin; break;
                case "freeze": Freeze = !Freeze; break;
                case "purge": Purge = !Purge; break;
                case "dropmove": DropMove = !DropMove; break;
                case "kick30": Kick30 = !Kick30; break;
                case "ruleadapt": RuleAdapt = !RuleAdapt; Tune.Recalc(); break;
                case "unbansgrace": UnbanGrace = !UnbanGrace; break;
                case "tpguard": TpGuard = !TpGuard; break;
                case "aidecoy": AiDecoy = !AiDecoy; break;
                case "antiwall":
                    if (!HostGate.IsHost || HostGate.Locked) return;
                    AntiWall = !AntiWall;
                    WallCross.Reset();
                    break;
                case "speedban": SpeedBan = !SpeedBan; break;
                case "stunban": StunBan = !StunBan; break;
                case "scoredrop": ScoreDrop = !ScoreDrop; break;
                case "releasecheck": ReleaseCheck = !ReleaseCheck; break;
                case "remotereleasecheck": RemoteReleaseCheck = !RemoteReleaseCheck; break;
                case "aggressive":
                    if (!HostGate.CanToggleMaster) return;
                    AggressiveAntiBomb = !AggressiveAntiBomb;
                    break;
                case "updcheck": UpdateCheck = !UpdateCheck; break;
                default: return;
            }
            Save();
        }

        internal static void TickHotkey()
        {
            if (Ui.Typing || Ui.Modal)
            {
                _yHeld = _forceFired = false;
                return;
            }
            if (Input.GetKeyDown(KeyCode.Y))
            {
                _yHeld = true;
                _forceFired = false;
                _yDownAt = Time.unscaledTime;
                // 按下已切换时，长按不再把刚打开的面板又关掉。
                if (Ui.CanToggle()) { _forceFired = true; Ui.Toggle(); }
            }

            if (_yHeld && Input.GetKeyUp(KeyCode.Y))
            {
                _yHeld = false;
                _forceFired = false;
            }

            // 长按强制通道：外部模组泄漏了键盘焦点/光标状态也能把面板叫出来
            if (_yHeld && !_forceFired && Time.unscaledTime - _yDownAt >= ForceHold)
            {
                _forceFired = true;
                Ui.Toggle();
            }
        }
    }
}


