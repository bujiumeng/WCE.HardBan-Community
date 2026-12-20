from pathlib import Path
import json
import math
import os
import re
import sys

ROOT = Path(__file__).resolve().parents[1]
SRC = ROOT / "src"
GAME = Path(os.environ.get("HARDBAN_GAME_SOURCE", ROOT.parent.parent / "reference-game"))

checks = []

def check(name, condition):
    if not condition:
        raise AssertionError(name)
    checks.append(name)


def method(text, signature):
    start = text.index(signature)
    brace = text.index("{", start)
    depth = 0
    for i in range(brace, len(text)):
        if text[i] == "{":
            depth += 1
        elif text[i] == "}":
            depth -= 1
            if depth == 0:
                return text[start:i + 1]
    raise AssertionError("方法括号不完整：" + signature)


detect = (SRC / "Detect.cs").read_text(encoding="utf-8")
flow = (SRC / "FlowGuard.cs").read_text(encoding="utf-8")
core = (SRC / "Core.cs").read_text(encoding="utf-8")
host = (SRC / "HostIntegrity.cs").read_text(encoding="utf-8")
stuck = (SRC / "StuckGuard.cs").read_text(encoding="utf-8")
entry = (SRC / "Entry.cs").read_text(encoding="utf-8")
sound_policy = (SRC / "SoundPolicy.cs").read_text(encoding="utf-8")

born = method(detect, "static bool BeforeBorn(")
check("未知 UID 首次即拦截且已知 UID 重建放行", "if (!knownUnit && !teacherFlashlight)" in born)
unknown = born[born.index("if (!knownUnit && !teacherFlashlight)"):]
unknown = unknown[:unknown.index("\n                    }") + 24]
check("未知普通物品首次只丢不封", "return false;" in unknown and "Hit(" not in unknown and "HitHard(" not in unknown)
check("同款第三次仍明确封禁", "if (sameN >= 3)" in born and "return HitHard(__0, uid, \"刷物：反复凭空生成同一个物品" in born)
check("生成洪泛仍明确封禁", "if (bornN > 8)" in born and "刷物洪泛" in born)
check("NPC 或玩家生成仍明确封禁", "if (IsNpcUnit(bornId))" in born and "客户端生成 NPC/玩家" in born)
check("挂到他人手上仍明确封禁", "mp.MountingUID != uid" in born and "物品直接挂到他人手上" in born)
check("老师手电筒不进入未知同款计数", "else if (!teacherFlashlight)" in born)
check("合法容器下料分支保留", "bool fromContainer = IsAllowedBirthContainer(mountUnit, bornId);" in born and "if (!fromContainer)" in born)
check("学生刷粉笔专用检测保留", "return StudentChalk(__0, uid, heldBySelf);" in born)
check("老师粉笔攻速检测保留", "return ChalkThrow(__0, uid);" in born)

release = method(flow, "static bool BeforeRelease(")
guard_pos = release.index("if (guarded)")
manual_pos = release.index("IsManualRescueClose(uid, target, __1.pillarUID)")
pliers_pos = release.index("if (__1.pliersUID != 0UL && !guarded)")
teacher_pos = release.index("if (teacherRelease && !guarded)")
check("关押目标先于近身救援被拦截", guard_pos < manual_pos)
check("关押目标先于钳子和老师救援被拦截", guard_pos < pliers_pos < teacher_pos)
check("普通玩家近身救援继续放行", "return true;" in release[manual_pos:manual_pos + 100])
check("近身救援保留 2.5 米网络容差", "return best <= 2.5f;" in flow)

ring = method(detect, "static bool IsNormalClassRingReturn(")
check("上课铃必须同时匹配 ID 类型组件", all(x in ring for x in ["t.ID != 4007", "EUnitSubType.StartClassRing", "GetComponent<StartClassRingComponent>()"]))
check("上课铃只允许回到创建坐标", "return AtCreatePos(t, dest);" in ring)
teleport = method(detect, "static bool BeforeTeleport(")
check("非原生楼层传送仍先封禁", teleport.index("if (__1.floor > 0)") < teleport.index("IsNormalClassRingReturn(t, p)"))
check("其他场景模型搬动仍封禁", "传送包：搬动非道具模型" in teleport)
check("普通道具创建点归位保留", "if (AtCreatePos(t, p))" in teleport)

scene = method(core, "internal static bool IsPlayerSpawnedProp(")
check("清理只含学习或捣蛋道具", "EUnitType.StudentStudyItem" in scene and "EUnitType.StudentTrickItem" in scene)
check("场景抽屉双重排除", "GetComponent<DrawerComponent>()" in scene and "GetComponent<DoodleDrawerConfig>()" in scene)
check("周期全场景清理已移除", "l.NextPurge" not in core and "now + 2f; PurgeItems" not in core)
check("拉黑与重连仍补清物品", "if (Sw.Purge) PurgeItems(uid);" in core and "if (Sw.Purge) PurgeItems(l.Uid);" in core)

scan = method(host, "static void Scan(")
ensure = method(host, "static void Ensure(")
check("进程模块扫描只在后台扫描函数", "Process.GetCurrentProcess().Modules" in scan and "Process.GetCurrentProcess().Modules" not in ensure)
check("后台扫描不调用 Unity 或日志 API", "Application." not in scan and "Debug.Log" not in scan)
check("Unity 路径只在主线程获取", "GameRoot()" in ensure and "Application.dataPath" in host)
check("后续完整性重检使用线程池", "ThreadPool.QueueUserWorkItem" in ensure)
check("首次完整性检查仍同步执行", "Scan(root, out bad, out why);" in ensure)
check("大型日志只读末尾", "LogTailBytes" in host and "stream.Seek(offset, SeekOrigin.Begin)" in host and "File.ReadAllText" not in host)

check("高频自我脱离卡死只丢不封", "Core.Kill" not in stuck and "高频只丢不封" in stuck)
check("替别人脱离卡死仍拦截", "sender != 0 && sender != target" in stuck and "return false;" in stuck)

ai = (SRC / "AiDecoy.cs").read_text(encoding="utf-8")
release_broadcast = (SRC / "SyncReleasePatch.cs").read_text(encoding="utf-8")
sync_anchor = (SRC / "SyncAnchorRepair.cs").read_text(encoding="utf-8")
book = (SRC / "ViolationBook.cs").read_text(encoding="utf-8")
steam_id = (SRC / "SteamId.cs").read_text(encoding="utf-8")
ui = (SRC / "Ui.cs").read_text(encoding="utf-8")

projection = method(ai, "static UnitDataNet MakeProjection(")
check("假玩家投影从原生走廊出生点创建", "Vector3 pos = spawnPos;" in projection and "SeatPosition(" not in projection)
seat_target = method(ai, "static void Postfix(StudentNPCComponent")
check("设置目标座位不再传送 NPC", "ApplyTransformImmediately" not in seat_target and "owner.transform.position = seatPos" not in seat_target)
check("设置目标座位不再把投影改到椅子", "data.Position = seatPos" not in seat_target and "ProjectionData[owner.UID] = data" not in seat_target)
check("假玩家姿态继续跟随服务端真实位置", "SendDirectPose(owner, true, null);" in seat_target)
check("不额外生成双倍 NPC 或假玩家实体", "return Math.Max(0, Math.Min(nativeCount, MaxSeats));" in ai)

release_install = method(release_broadcast, "internal static void Install()")
release_success = method(release_broadcast, "static void Postfix(bool __result")
check("成功木桩释放补丁已真正安装", "CreateClassProcessor(typeof(SuccessfulPillarReleasePatch)).Patch()" in release_install)
check("只有成功的木桩释放才修同步", "if (!__result || request.pillarUID == 0UL" in release_success)
check("被关押目标和假玩家不进入救援修复", "Core.IsLocked(u.UID)" in release_success and "AiDecoy.IsDecoy(u.UID)" in release_success)
check("释放沿用原生权威位置，重置过期测速", "Core.PushTeleport(" not in release_success and "AnchorGuard.Forget(u.UID)" in release_success)
check("释放只让本机角色补姿态", 'SyncAnchorRepair.SendFor(u, "木桩释放成功后的权威位置", true);' in release_success and "!force && _lastAt.TryGetValue" in sync_anchor and "!u.isLocal" in sync_anchor and ".SetValue(" not in sync_anchor)

kill = method(core, "internal static void Kill(")
check("只有确认 Kill 才记录本机判定次数", core.count("ViolationBook.Record(") == 1 and kill.index("ViolationBook.Record(") > kill.index("Whitelist.Is"))
check("违规台账启动加载并合并延迟写盘", "ViolationBook.Boot(" in entry and "ViolationBook.Tick();" in entry and "_saveAt = Time.unscaledTime + 2f;" in book)
check("违规台账保存 SteamID 原因与次数", all(x in book for x in ["internal string SteamId", "internal string Reason", "internal int Count", "violations.txt"]))
check("严重性分组后按次数降序", "b.Severity.CompareTo(a.Severity)" in book and "b.Count.CompareTo(a.Count)" in book)
check("同名不同身份不会合并次数", "if (!Same(e.Pid, pid)) continue;" in book and "if (!string.IsNullOrEmpty(sid) && !string.IsNullOrEmpty(e.SteamId)) continue;" in book and "string.IsNullOrEmpty(e.Pid) && string.IsNullOrEmpty(e.SteamId) && Same(e.Name, name)" in book)
check("房间管理保留正常玩家小地图排序", "正常及其他（按小地图编号）" in ui and "return byNumber != 0 ? byNumber : a.UID.CompareTo(b.UID);" in ui)
check("两个名单界面显示 SteamID 原因和次数", ui.count("Steam ID：") >= 2 and ui.count("violation.CountText") >= 2 and ui.count("原因：") >= 2)
check("确认封禁时立即补取可离线显示的 SteamID", "SteamId.ForRecord(u)" in kill and "internal static string ForRecord(Unit u)" in steam_id and "Refresh();" in method(steam_id, "internal static string ForRecord(Unit u)"))
check("共享黑名单离线在 SteamID 右侧同排显示原因和次数", '"原因：" + reason + " · " + violation.CountText' in ui)
check("共享黑名单使用两秒低频快照", "EnsureOfflineCache();" in ui and "_offlineNextAt = now + 2f;" in ui and "_offlineNextAt = 0f;" in method(ui, "internal static void OpenPanel()"))
offline_draw = method(ui, "static void DrawAntiCheatRight()")
offline_row = method(ui, "static void DrawOfflineRow(OfflineListRow row)")
check("每次重绘不再查询排序离线名单", "ForKey(" not in offline_draw and "NamesSnapshot(" not in offline_draw and ".Sort(" not in offline_draw)
check("离线绘制行直接读取缓存", "row.Violation" in offline_row and "ForKey(" not in offline_row)
check("正常玩家不查询违规台账", "banState[u.UID] ? ViolationBook.ForUnit(u) : null" in ui and "if (banned && violation == null)" in ui)
check("历史条目不伪造判定次数", "本机判定次数未记录" in book)

anchor = (SRC / "AnchorGuard.cs").read_text(encoding="utf-8")
sw = (SRC / "Sw.cs").read_text(encoding="utf-8")
legal_floor = method(anchor, "static float LegalSpeedFloor(")
set_speed_limit = method(sw, "internal static void SetSpeedLimit(")
reset_speeds = method(anchor, "internal static void ResetSpeedHistories()")
reset_speed_for = method(anchor, "static void ResetSpeedFor(ulong uid)")
check("固定移速输入没有最低值或最高值", "Mathf.Clamp" not in set_speed_limit and "float.IsNaN(v)" in set_speed_limit and "float.IsInfinity(v)" in set_speed_limit)
check("固定移速保存原始米每秒数值", "internal static float SpeedLimit" in sw and '"speedlimit=" + SpeedLimit' in sw and '"speedmult=" + SpeedLimit' not in sw)
check("旧倍率配置只迁移数值且新键优先", 'key.Equals("speedmult"' in sw and "speedLimitSeen" in sw and "SetSpeedLimit(f, false)" in sw)
check("移速改为最近一秒窗口", "const float SpeedWindow = 1.0f" in anchor and "const float SpeedMinSpan = 0.8f" in anchor and "SpeedWindow = 3.0f" not in anchor)
check("阈值取固定值和房间合法下限的较大者", "Mathf.Max(Sw.SpeedLimit, legalFloor)" in anchor and "baseSpeed * maxLegalMultiplier + SpeedAllowance" in legal_floor and "const float SpeedAllowance = 1.0f" in anchor)
check("教师跑道与学生候选取最大值而非全部连乘", "Mathf.Max(normalRun, Mathf.Max(teacherRun, runwayRun))" in legal_floor and "teacherRun * runwayRun" not in legal_floor)
check("角色1001和1002跑步修正已适配", 'u.ID == 1001' in legal_floor and 'u.ID == 1002' in legal_floor and "1f + (run - 1f) * 0.85f" in legal_floor and "1f + (run - 1f) * 1.1f" in legal_floor)
check("房规变化只重置对应玩家移速窗口", "Mathf.Abs(a.LegalFloor - legalFloor)" in anchor and "ResetSpeedHistory(a, cur, FloorOf(e.Unit), now)" in anchor)
check("设置变化只清移速状态且保留飞行状态", "ResetSpeedFor(kv.Key)" in reset_speeds and "SpeedHist.Clear()" in reset_speed_for and "SpeedTicks = 0" in reset_speed_for and all(x not in reset_speeds + reset_speed_for for x in ["HighTicks = 0", "AirTicks = 0", "RingAir = 0", "GroundY ="]))
check("上下床过渡不会把旧坐标带入新窗口", "if (IsOnBed(u)) { ResetSpeedFor(uid); Skip(\"床交互\"); continue; }" in anchor)
check("房规或教师倍率读取失败不封移速", "ruleReady && !boosted && e.SpeedReady" in anchor and "if (!sprintReady) return 0f;" in legal_floor and "catch { return 0f; }" in legal_floor)
check("连续两个独立窗口判定且飞行逻辑保留", "const int SpeedNeed = 2" in anchor and "if (e.FlyBad)" in anchor and "Core.BanUid(e.Unit.UID, reason)" in anchor)
check("移速封禁理由记录两个独立样本", '移速拉黑：连续两段均速' in anchor and '3 秒平均' not in anchor)
check("移速UI完整适配固定米每秒", all(x in ui for x in ["固定移速（米/秒）", "StepSpeedLimit", "ApplySpeedLimitText", "Sw.DefaultSpeedLimit", "AnchorGuard.ThresholdSummary", "固定值无上限"]))
check("UI不高频查询移速房规", "LegalSpeedFloor" not in ui and "GUILayout.Label(AnchorGuard.ThresholdSummary" in ui)
normalize_speed = method(anchor, "internal static float NormalizeSpeedLimitInput(")
find_sprint = method(anchor, "static MethodInfo FindSprintMethod()")
teacher_sprint = method(anchor, "static float TeacherSprint(")
riding = method(anchor, "static bool RidingMoving(")
diagnostics = method(anchor, "static void FlushDiagnostics(")
apply_speed = method(ui, "static void ApplySpeedLimitText()")
step_speed = method(ui, "static void StepSpeedLimit(")
check("UI确认步进重置和首次打开都回填房间合法下限",
      "AnchorGuard.NormalizeSpeedLimitInput(v)" in apply_speed
      and "AnchorGuard.NormalizeSpeedLimitInput(cur + delta)" in step_speed
      and "AnchorGuard.NormalizeSpeedLimitInput(Sw.DefaultSpeedLimit)" in ui
      and "AnchorGuard.NormalizeSpeedLimitInput(Sw.SpeedLimit)" in ui
      and ui.count("AnchorGuard.NormalizeSpeedLimitInput(") >= 4)
check("移速输入先舍入再比较下限", "float rounded =" in normalize_speed
      and normalize_speed.index("float rounded =") < normalize_speed.index("rounded < roomFloor")
      and "shown >= roomFloor ? shown : (float)((tenth + 1d) / 10d)" in normalize_speed)
check("移速输入高值不截断", all(x not in normalize_speed for x in ["Mathf.Clamp", "Mathf.Min", "Math.Min"]))
check("教师冲刺方法查找包含非公共静态方法并核对签名",
      "BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static" in find_sprint
      and "GetSprintSpeedMultiplier" in find_sprint and "method.ReturnType != typeof(float)" in find_sprint)
check("教师反射失败回退原生TbLevelBalance而非直接关闭检测",
      "cfg.Tables.TbLevelBalance" in teacher_sprint
      and "TeacherSprintSpeedMultiplierFemale" in teacher_sprint
      and "TeacherSprintSpeedMultiplierMale" in teacher_sprint
      and "原生配置表回退" in teacher_sprint)
check("普通transform编组不再造成永久测速豁免",
      "if (u.Parent != null) return true;" in riding
      and "mount.HaveValue && mount.MountingUID != 0UL" in riding
      and "Core.UnitOf(mount.MountingUID) != null" in riding
      and "if (u.transform.parent != null) return true" not in riding)
check("有效一秒样本和最高速度进入十五秒低频诊断",
      "now + 15f" in diagnostics and "_validSpeedSamples" in diagnostics
      and "_diagMaxSpeed" in diagnostics and "跳过计数=" in diagnostics
      and "FlushDiagnostics(now);" in anchor)
check("有效一秒样本才允许超速判罚且保护仍保留",
      "ruleReady && !boosted && e.SpeedReady && a.Samples >= Warmup && e.Speed > e.Threshold" in anchor
      and "if (Core.ServerTpRecent(uid, ServerTpGuard)" in anchor
      and "if (IsOnBed(u)) { ResetSpeedFor(uid); Skip(\"床交互\"); continue; }" in anchor)

# 与 C# 公式一致的数值边界样例：固定值无界，但房规合法下限始终有效。
def expected_threshold(ui_raw, base_speed, multiplier):
    return max(ui_raw, base_speed * multiplier + 1.0)

check("数值例：0.4固定值被合法下限抬升", abs(expected_threshold(0.4, 1.5, 2.0) - 4.0) < 1e-6)
check("数值例：5固定值高于合法下限", expected_threshold(5.0, 1.5, 2.0) == 5.0)
check("数值例：100固定值不被截断", expected_threshold(100.0, 1.5, 2.0) == 100.0)
check("数值例：负固定值仍由合法下限保护", expected_threshold(-2.0, 1.5, 2.0) == 4.0)
check("数值例：高速房不受5米上限影响", abs(expected_threshold(5.0, 6.0, 3.0) - 19.0) < 1e-6)

def expected_normalized_input(value, room_floor):
    # C# MidpointRounding.AwayFromZero；这里覆盖正数输入及低于下限的负数。
    scaled = value * 10.0
    rounded = (math.floor(scaled + 0.5) if scaled >= 0 else math.ceil(scaled - 0.5)) / 10.0
    if rounded < room_floor:
        return math.ceil(room_floor * 10.0 - 1e-7) / 10.0
    return rounded

check("数值例：4.04下限舍入后仍向上回填4.1", abs(expected_normalized_input(4.04, 4.04) - 4.1) < 1e-6)
check("数值例：4.05输入不会被回填成低于下限", abs(expected_normalized_input(4.05, 4.04) - 4.1) < 1e-6)
check("数值例：高固定值保持100不被房规截断", expected_normalized_input(100.0, 4.04) == 100.0)
check("数值例：负输入回填到房间合法下限", abs(expected_normalized_input(-2.0, 4.04) - 4.1) < 1e-6)

skill_game = (GAME / "SkillMessageHandler.cs").read_text(encoding="utf-8")
native_release = method(skill_game, "internal bool ReleaseStudentOnServer(")
check("原生木桩释放先广播再返回成功", native_release.index("BroadcastToAllExceptHost") < native_release.index("return flag2;"))

recovery = (SRC / "SyncRecovery.cs").read_text(encoding="utf-8")
host_repair = (SRC / "HostSyncRepair.cs").read_text(encoding="utf-8")
check("等待 anchor 字段名与当前游戏一致且保留旧版回退", 'GetField("mAwaitingAnchor"' in recovery and 'GetField("mAweringAnchor"' in recovery and 'GetField("mAwaitingAnchor"' in host_repair)
check("波动恢复使用游戏原生姿态补包", 'GetMethod("SendCatchupPose"' in recovery and "SendCatchupPose" in (GAME / "SyncTransformComponet.cs").read_text(encoding="utf-8"))
check("原生补包只重播服务端最后接受位置并提升为可靠包", "valueOrDefault.IsCritical = true;" in method((GAME / "SyncTransformComponet.cs").read_text(encoding="utf-8"), "internal void SendCatchupPose("))
check("原生释放与房主补发都登记短时恢复", 'SyncRecovery.NoteReleased(u, "原生释放广播")' in release_broadcast and 'SyncRecovery.NoteReleased(u, "房主补发释放")' in core)
check("恢复模块已安装并进入低频巡检", "SyncRecovery.Install();" in entry and "SyncRecovery.Tick();" in entry and "_nextAwaitScan = now + 0.5f;" in recovery)
check("观察端重播明确排除目标本人和房主连接", "if (viewerUid == u.UID) continue;" in recovery and "conn == NetworkServer.localConnection" in recovery)
check("重播不推进姿态代数也不直接改写位置", all(x not in recovery for x in ["SendPoseAnchor(", "PushTeleport(", "ApplyTransformImmediately(", "SetPosition("]))
check("只让本地角色补发自身姿态，不用松绑包修复移动", "if (u.isLocal && IsServerAwaiting(sync) && w.AwaitRepairs < 2" in recovery and "Core.ForceClientRelease(u);" not in recovery)
check("重播和目标重建都有有限次数", "w.ReplayCount < 3" in recovery and "w.AwaitRepairs < 2" in recovery)
can_recover = method(recovery, "static bool CanRecover(Unit u)")
check("坐姿抓捕绑桩和床上状态不进入恢复", all(x in can_recover for x in ["state == 100", "state == 102", "state == 103", "state == 202", "u.IsSitting", "u.IsOnBed"]))
check("合法挂载与模组关押不进入恢复", "mount.MountingUID != 0UL" in can_recover and "Core.IsLocked(u.UID)" in can_recover and "bc.catcher != null" in can_recover)
check("假玩家不进入真人波动恢复", "AiDecoy.IsDecoy(u.UID)" in can_recover)

before_sound = method(detect, "static bool BeforePlaySound(")
sound_check = method(sound_policy, "internal static Decision Check(")
check("声音身份只取发送连接且排除假玩家", "ulong uid = Core.UidOf(__0);" in before_sound and "if (AiDecoy.IsDecoy(uid)) return true;" in before_sound)
check("普通声音只溯源且不会自动封禁", "SoundSeen(uid, nm, kind);" in before_sound and "if (policy.Ban) return Hit(" in before_sound and "频率/播放类型异常只丢包，不自动禁言、不自动拉黑" in before_sound)
check("只有策略明确 Ban 才进入 Hit", "if (policy.Ban) return Hit(__0, uid" in before_sound and "if (policy.Block)" in before_sound)
check("声音发送者状态未就绪和读取异常均安静丢弃", "sender.UID != uid) return Decision.Quiet();" in sound_check and "Warn(e);" in sound_check and "return Decision.Quiet();" in sound_check.split("catch (Exception e)")[-1])
check("未核验状态在违规记录之前返回", before_sound.index("if (policy.Unconfirmed) return false;") < before_sound.index("SoundViolation(uid, policy.Reason"))
check("停止音不再全部放行且仍走通用频率规则",
      "EPlaySoundType.Stop) return Decision.Allow();" not in sound_check
      and 'Decision.Drop("该音效没有普通客户端停止同步路径")' in sound_check)
check("Stop仅兼容本人或本人无人机门锁及本人皮搋子",
      "request.UserUID == uid || DroneDoorContext(sender, request.UserUID)" in sound_check
      and 'Decision.Drop("皮搋子停止音归属不是发送玩家")' in sound_check
      and "pilot.State.airframeUID == audioOwner" in sound_policy)
check("无人机手持和操控状态均可豁免直接封禁", "HasDroneContext(sender)" in sound_check and "GetComponent<DroneItemComponent>()" in sound_policy and "pilot.State.token != 0UL" in sound_policy)
check("仅无无人机长循环明确直接封禁", 'audio == AudioEvents.sfx_DroneFlyLoop_sfx && !hasDrone' in sound_check and 'Decision.BanNow("伪造无人机长音效' in sound_check)
check("无人机开始和销毁伪包只丢不封", 'Decision.Drop("伪造无人机音效（原生不会由玩家声音包发送）")' in sound_check)
check("手机核对当前道具 UID、类型及手部挂点", all(v in sound_check for v in ("held.UID == request.UserUID","item.GetComponent<PhoneComponent>()","EUnitPartType.HandPosition","Matches(sender, item","Take(sender, audio, request.UserUID)")))
check("泡泡糖核对口中道具而非手持", "Mouth(sender)" in sound_check and "item.GetComponent<BubbleGumComponent>()" in sound_check and "currentMouthItem" in sound_policy)
check("收尾必须同一对象同一身份同一道具且只放行一次", all(v in method(sound_policy,"static bool Take(") for v in ["age > FinishSeconds","ReferenceEquals(actor, proof.Actor)","proof.PlayerId","owner != proof.Owner","Recent.Remove(key)"]))
check("皮搋子核对操作者和手持道具", 'AudioEvents.sfx_toiletUnClogging_sfx' in sound_check and "held.GetComponent<PlungerComponent>()" in sound_check)
check("考试兼容播音时尚未切换Writing", "exam.State != StudentExamState.None" in sound_check and "exam.State == StudentExamState.Writing" not in sound_check and "held.GetComponent<PenComponent>()" in sound_check)
check("考试收卷竞态只丢不封", re.search(r"exam.Paper != null\s+\? Decision.Allow\(\) : Decision.Quiet\(\);",sound_check) and "PaperStudentUID != uid" in sound_check)
check("电脑音效核对坐姿电脑归属及前台游戏", "ComputerContext(sender, request.UserUID)" in sound_check and "computer.data.SeatedPlayerUID != sender.UID" in sound_policy and all(x in sound_policy for x in ["SnakeGameAppID", "TetrisGameAppID", "BreakoutGameAppID", "GoldMinerGameAppID"]))
check("电脑状态网络竞态只丢不封", "return Decision.Quiet();" in sound_check.split("if (ComputerContext")[1].split("if (audio ==")[0])
check("教师音效限教师本人，明确其他在线玩家身份时才追责", "if (sender.IsTeacher) return Decision.Allow();" in sound_check and "if (request.UserUID != uid) return OtherPlayer" in sound_check and "other.isPlayer && other.isActived" in sound_policy)
check("教师命中只允许教师本人发送，换身份的尾音静默拦截", "教师音效归属为其他玩家" in sound_check and "Unit teacher = Core.UnitOf(request.UserUID);" not in sound_check and "Core.InIdentityGrace() || IdentityRefresh.Busy" in sound_check)
check("进食兼容原生先消耗清手再播音", "request.UserUID != uid" in sound_check and "bool finished = Take(sender, audio, uid)" in sound_check and "if (finished ||" in sound_check)
check("火锅最后一口按食材持有者及版本核验", '"OnHotPotRequest", "BeforeHotPot"' in detect and all(v in sound_policy for v in ['state.HolderUID != uid','state.Version != request.Version','state.RemainingDurability <= 1f']))
check("正常门锁RepeatPosition保留", 'AudioEvents.sfx_keyUnlockDoor_sfx' in sound_check and "__1.AudioName != AudioEvents.sfx_keyUnlockDoor_sfx" in before_sound)
check("未知或纯本地音只丢不封且不套手持规则",
      "原生脚步、跳跃、拾取和多数场景音没有 PlaySoundRequest 上行路径" in sound_check
      and 'return Decision.Drop("音效没有已确认的普通客户端联网播放路径");' in sound_check)

# 原生源码中所有带非 None 播放类型的请求都必须进入精确规则；None 的本地设施音不联网。
network_audio = [
    "sfx_BananaSlipp_sfx", "sfx_bubbleExplode_sfx", "sfx_keyUnlockDoor_sfx",
    "sfx_DoorOpen_sfx", "sfx_DoorClose_sfx", "sfx_MechanismActive_sfx",
    "sfx_GameAddItem_sfx", "sfx_GameAddScore_sfx", "sfx_GamOver_sfx",
    "sfx_DroneStart_sfx", "sfx_DroneFlyLoop_sfx", "sfx_DroneDestroy_sfx",
    "sfx_elevatorArrive_sfx", "sfx_StudentEat_sfx", "sfx_foodIntoHotpot_sfx",
    "sfx_lightSwitch_sfx", "sfx_PhoneBell_sfx", "sfx_toiletUnClogging_sfx",
    "sfx_ChalkThrow_sfx", "sfx_SmokeGrenade_sfx", "sfx_WriteTest_sfx",
    "sfx_SecurityCameraAlart_sfx", "sfx_DoubaoSwordHit_sfx",
    "sfx_DoubaoSwordSwing_sfx", "sfx_EraserHitWall_sfx", "sfx_EraserHit_sfx",
]
check("全部原生联网音效均有对应规则", all("AudioEvents." + audio in sound_policy for audio in network_audio))
check("原生同步只限非None且客户端才上行", "request.PlaySoundType == EPlaySoundType.None" in (GAME / "AudioManager.cs").read_text(encoding="utf-8") and "Instance.SendToServer(request)" in (GAME / "AudioManager.cs").read_text(encoding="utf-8"))
for native_file, local_audio in [
    ("HotPotComponent.cs", "sfx_hotPot_sfx"),
    ("ToiletComponent.cs", "sfx_toiletFlushing_sfx"),
    ("PlaygroundBroadcastComponent.cs", "UserUID = base.owner.UID"),
    ("BlackBoardComponent.cs", "PlaySoundType = EPlaySoundType.None"),
]:
    check("本地设施音不误套联网道具规则：" + native_file, local_audio in (GAME / native_file).read_text(encoding="utf-8"))

network_sound = (SRC / "NetworkSoundGuard.cs").read_text(encoding="utf-8")
scene_guard = (SRC / "SceneGuard.cs").read_text(encoding="utf-8")
received_sound = method(network_sound, "static bool BeforeReceived(")
network_tick = method(network_sound, "internal static void Tick()")
stop_all_sound = method(network_sound, "static void StopAll(")
drone_duration = method(network_sound, "static bool TryDroneDuration(")
check("联网声音守卫挂在原生接收入口且保留资源校验",
      'typeof(AudioMessageHandler).GetMethod("PlayReceivedSound"' in network_sound
      and "AudioEventsMap.TryGetResource" in received_sound
      and received_sound.index("AudioEventsMap.TryGetResource") < received_sound.index("Active[Key"))
check("联网声音以音效和UID跟踪且Stop删除记录",
      "Dictionary<ValueTuple<AudioEvents, ulong>, Tracked>" in network_sound
      and "StartedAt = Time.unscaledTime" in received_sound
      and "Active.Remove(Key(response.AudioName, response.UserUID));" in received_sound)
check("联网OneShot改为可缓存停止且不自动重播",
      "PlayPositionMethod.Invoke" in received_sound
      and "PlaySoundType = EPlaySoundType.None" in received_sound
      and "response.AudioName, response.Position, request, true, null, true" in received_sound
      and "PlayOneShot" not in received_sound and "PlayRepeatingAtPosition" not in received_sound
      and "return false;" in received_sound)
check("联网OneShot本地替换仍只补一次声音感知",
      received_sound.count("TrickVoiceSenseComponent.NotifySound(response)") == 1 and received_sound.index("PlayPositionMethod.Invoke") < received_sound.index("TrickVoiceSenseComponent.NotifySound(response)"))
check("自然结束联网音先在所有端剔除避免记录无限增长",
      "if (cache.Contains(kv.Key)) continue;" in network_tick
      and "if (stale != null) foreach (var key in stale) Active.Remove(key);" in network_tick)
check("只有房主按本地或官方无人机时长判超时",
      "if (!NetworkServer.active) return;" in network_tick
      and network_tick.index("if (stale != null)") < network_tick.index("if (!NetworkServer.active) return;")
      < network_tick.index("TryDroneDuration(out limit, out source)"))
check("任一活跃联网音超时立即清理全部跟踪声音",
      "const float TickInterval = 0.25f" in network_sound
      and "if (age <= limit) continue;" in network_tick
      and 'StopAll(true, "联网音 "' in network_tick)
check("超时清理只停音绝不因此封人",
      "超时不封人" in network_sound and "只停止声音，不因此封禁" in network_tick
      and all(x not in network_sound for x in ["Core.BanUid", "Core.Kill", "ViolationBook.Record", "SoundPolicy.Check"]))
check("全清只向其他客户端广播权威Stop",
      "BroadcastToAllExceptHost" in stop_all_sound
      and re.findall(r"PlaySoundType\s*=\s*EPlaySoundType\.(\w+)", stop_all_sound) == ["Stop"])
check("立即停音异常不会阻断普通StopAudio和广播Stop",
      "立即停音失败，继续普通停止" in stop_all_sound
      and "am.StopAudio(key.Item1, key.Item2);" in stop_all_sound
      and "普通停止联网音失败" in stop_all_sound
      and "广播联网音 Stop 失败" in stop_all_sound)
check("断线及换场只清联网音不影响本地背景乐",
      'StopAll(false, "断线/离开房间")' in network_tick
      and "NetworkSoundGuard.ResetForScene();" in scene_guard
      and "只清联网音" in network_sound)
check("无人机时长优先房主本地TbItem再读官方基础JSON",
      "const int DroneItemId = 6105;" in network_sound
      and "cfg.Tables.TbItem" in drone_duration and "item.DroneDuration" in drone_duration
      and 'Assets/Pack/Data/Config/tbitem.json' in drone_duration
      and 'obj["Id"].Value<int>() != DroneItemId' in drone_duration
      and 'obj["Effect"] as JArray' in drone_duration)
check("官方无人机时长读取失败保持暂停且不硬编码秒数",
      "_officialDuration = value;" in drone_duration
      and "超时清理保持暂停" in drone_duration
      and re.search(r"_officialDuration\s*=\s*\d", network_sound) is None)
check("联网音Tick位于总开关返回之前且启动已安装",
      "Detect.Install();" in entry and "NetworkSoundGuard.Install();" in entry
      and entry.index("Detect.Install();") < entry.index("NetworkSoundGuard.Install();")
      and entry.index("NetworkSoundGuard.Tick();") < entry.index("if (!Sw.Master) return;"))

sound_mute = (SRC / "SoundMuteGuard.cs").read_text(encoding="utf-8")
join_speed = (SRC / "JoinSpeedGuard.cs").read_text(encoding="utf-8")
toasts = (SRC / "Toasts.cs").read_text(encoding="utf-8")
map_refresh = (SRC / "MapRefresh.cs").read_text(encoding="utf-8")
mute_install = method(sound_mute, "internal static void Install()")
mute_toggle = method(sound_mute, "internal static bool Toggle(")
mute_broadcast = method(sound_mute, "static bool BeforeBroadcast(")
mute_tick = method(sound_mute, "internal static void Tick()")
draw_mute = method(ui, "static void DrawSoundMute()")
join_tick = method(join_speed, "internal static void Tick()")
join_track = method(join_speed, "internal static void Track(")
join_forgive = method(join_speed, "internal static bool TryForgive(")
join_prune = method(join_speed, "internal static void Prune()")
clear_anchors = method(anchor, "internal static void ClearAll()")
check("一键静音UI紧接一键刷新下方且可再次点击恢复",
      ui.index("DrawMapRefresh();") < ui.index("DrawSoundMute();")
      and "一键静音" in draw_mute
      and "恢复联网音效" in draw_mute
      and 'Toasts.Notice("一键静音", msg);' in draw_mute)
check("一键静音显示上行和下发计数且使用25秒长提示",
      "SoundMuteGuard.DroppedIncoming" in draw_mute and "SoundMuteGuard.DroppedOutgoing" in draw_mute
      and toasts.count("now + 25f") >= 2 and "此提示会保留 25 秒" in mute_toggle)
check("一键静音只允许已确认房主且接口不全时拒绝假静音",
      "NetworkServer.active" in mute_toggle and "HostGate.IsHost" in mute_toggle and "HostGate.Locked" in mute_toggle
      and "next && PatchedPaths != 2" in mute_toggle)
check("全部声音上行在身份道具频率与封禁判断前直接抛弃",
      "if (SoundMuteGuard.DropRequest()) return false;" in before_sound
      and before_sound.index("SoundMuteGuard.DropRequest()") < before_sound.index("IsHostConn(__0)")
      and before_sound.index("SoundMuteGuard.DropRequest()") < before_sound.index("SoundPolicy.Check"))
check("一键静音同时封闭房主直接广播和排除发送者转发两条路径",
      mute_install.count("MakeGenericMethod(typeof(PlaySoundResponse))") == 1
      and 'method.Name == "BroadcastToAllExceptHost"' in mute_install
      and 'method.Name == "BroadcastToAllExcept"' in mute_install
      and "ps.Length == 2" in mute_install and "ps.Length == 4" in mute_install)
check("静音开启后所有发声响应类型均不下发",
      "if (!Enabled) return true;" in mute_broadcast and "return false;" in mute_broadcast
      and "PlaySoundType ==" not in mute_broadcast)
check("开启静音先清场再启用拦截避免Stop被自身挡住",
      "NetworkSoundGuard.PurgeForMute();" in mute_toggle
      and mute_toggle.index("NetworkSoundGuard.PurgeForMute();") < mute_toggle.index("Enabled = true;")
      and 'StopAll(true, "一键静音开启前清场")' in network_sound)
check("静音期间已排队联网发声响应也在接收端丢弃",
      "SoundMuteGuard.Enabled && response.PlaySoundType != EPlaySoundType.Stop" in received_sound
      and "Active.Remove(Key(response.AudioName, response.UserUID));" in received_sound)
check("人工静音绝不记录违规或封禁正常玩家",
      all(x not in sound_mute for x in ["Core.BanUid", "Core.Kill", "ViolationBook.Record", "SoundPolicy.Check", "Hit("]))
check("离开房间才自动关闭静音且地图刷新不复位",
      "if (!Enabled || NetworkServer.active) return;" in mute_tick and "Enabled = false;" in mute_tick
      and "SoundMuteGuard" not in scene_guard and "SoundMuteGuard" not in map_refresh)
check("一键静音安装和Tick均在总开关返回前生效",
      "SoundMuteGuard.Install();" in entry
      and entry.index("SoundMuteGuard.Tick();") < entry.index("if (!Sw.Master) return;"))

check("入房窗口固定20秒且总共最多两次",
      "internal const float WindowSeconds = 20f;" in join_speed
      and "internal const int MaxForgives = 2;" in join_speed)
check("入房登记独立低频执行且不受开局与移速开关影响",
      "now + 0.25f" in join_tick and "Core.PlayerList()" in join_tick
      and "Sw.SpeedBan" not in join_tick and "Core.InRoundGrace" not in join_tick
      and entry.index("JoinSpeedGuard.Tick();") < entry.index("if (!Sw.Master) return;"))
check("入房登记排除房主假玩家与非活动单位",
      "u.UID != self" in join_tick and "AiDecoy.IsDecoy(u.UID)" in join_track
      and "!u.isPlayer || !u.isActived" in join_track)
check("已在房或地图刷新不会重新赠送入房次数",
      "Map.TryGetValue(u.UID, out var existing)" in join_track and "string.Equals(existing.Pid, pid," in join_track and join_track.index("return;",join_track.index("existing.MissingAt = -1f;")) < join_track.index("new Window")
      and "JoinSpeedGuard.ResetSession" not in clear_anchors
      and "JoinSpeedGuard.ResetSession" not in scene_guard
      and "JoinSpeedGuard.ResetSession" not in map_refresh
      and core.count("JoinSpeedGuard.ResetSession();") == 2)
check("入房窗口按房间名册清理而非瞬时单位列表",
      "Core.RoomPlayerList()" in join_prune and "Core.PlayerList()" not in join_prune
      and "Map.Remove(uid)" in join_prune)
check("前两次入房超速才豁免且窗口外不豁免",
      "now >= w.Until" in join_forgive and "w.Used >= MaxForgives" in join_forgive
      and join_forgive.index("w.Used >= MaxForgives") < join_forgive.index("w.Used++;")
      and "return false;" in join_forgive)
check("第三次超速交回现有Handle和CoreBanUid直接拉黑",
      "JoinSpeedGuard.TryForgive(e.Unit, now, out joinUsed)" in anchor
      and anchor.index("JoinSpeedGuard.TryForgive") < anchor.index('Handle(e, "移速拉黑：')
      and "Core.BanUid(e.Unit.UID, reason);" in anchor)
check("每次入房移速豁免都清一秒窗口重新计时",
      "e.SpeedBad = false;" in anchor and "a.SpeedTicks = 0;" in anchor
      and "ResetSpeedHistory(a, e.Unit.Position, FloorOf(e.Unit), now);" in anchor)
check("灰度与SpeedBan关闭不消耗入房豁免",
      "if (speedBad && !Sw.Gray)" in anchor
      and "bool speedBad = e.SpeedBad && Sw.SpeedBan;" in anchor)
check("入房豁免只影响移速且飞行仍走原处罚",
      "FlyBad" not in join_speed and "Core.BanUid" not in join_speed
      and "else if (a.HighTicks >= FlyNeed)" in anchor and "if (e.FlyBad)" in anchor
      and "入房 20 秒内前两次判定只重新采样" in ui)

def expected_join_outcomes(elapsed_samples):
    used = 0
    outcomes = []
    for elapsed in elapsed_samples:
        if elapsed < 20.0 and used < 2:
            used += 1
            outcomes.append(True)
        else:
            outcomes.append(False)
    return outcomes

check("数值例：入房20秒内前两次豁免第三次不豁免", expected_join_outcomes([1.0, 2.0, 3.0]) == [True, True, False])
check("数值例：20秒边界后不再赠送", expected_join_outcomes([19.9, 20.0]) == [True, False])
check("数值例：首次超速已超窗直接不豁免", expected_join_outcomes([25.0]) == [False])

def code_for(filename):
    return (SRC / (filename + ".cs")).read_text(encoding="utf-8-sig")

relay = code_for("SeatRelay")
replay = method(code_for("SyncRecovery"), "internal static int ReplayToObservers(")
observe = code_for("SyncObserverGuard")
panel_input = code_for("PanelInput")
sound_gate = method(detect, "static bool BeforePlaySound(")
check("全房静音优先于音效识别", sound_gate.index("SoundMuteGuard.DropRequest()") < sound_gate.index("SoundPolicy.Check("))
check("远端挂载索引剔除换人和同号复用", "GetMounted(manager, actor.UID)" in sound_policy
      and "mount.MountingUID != actor.UID" in sound_policy and "ReferenceEquals(Core.UnitOf(item.UID), item)" in sound_policy)
check("房主座位拦截限定到对应角色并在异常时归还上下文",
      'ObserveSeat("OnActive")' in observe and 'ObserveSeat("OnExit")' in observe
      and "finalizer:" in observe and "ReferenceEquals(actor, _seatActor)" in observe)
check("坐姿暂存只处理已经验收的本人关键帧",
      "BeforeTransform(__0) && SeatRelay.SendNow(" in code_for("NetCull")
      and all(x in relay for x in ("pose.IsCritical", "channel != Channels.Reliable", "Core.UidOf(sender) != id",
      "SyncRecovery.HasBody(sync, u, pose.PoseEpoch, pose.Sequence)", "u.CurState() != 100")))
check("离座补帧保持原连接、房间、对象、序号并设置时限",
      all(x in relay for x in ("now - pending.At < delay","pending.Leaving ? LeavingDelay : MaxDelay","ReferenceEquals(Core.UnitOf(id),u)",
      "ReferenceEquals(pending.Room.GetConnectByPlayerUID(id),pending.Sender)",
      "CurrentRoom,pending.Room)", "SyncRecovery.HasBody(pending.Sync, u, pending.Epoch, null)",
      "SyncRecovery.ReplayToObservers(pending.Actor, pending.Sync)")) and "SeatRelay.Tick();" in entry)
check("只给在房已认证旁观者补帧", all(x in replay for x in ("!conn.isReady","!conn.isAuthenticated",
      "viewerUid == u.UID","GetConnectByPlayerUID(viewerUid)","_sendCatchup.Invoke(")))
check("离座与释放不额外发送释放或传送",
      all(x not in code_for("SyncReleasePatch")+relay+code_for("SyncAnchorRepair")
          for x in ("ForceClientRelease","new StudentReleaseMessageResponse_S2C","SendUnitTeleportPos(")))
check("房间切换重置座位、诊断与静音状态", all(x+".ResetSession();" in core for x in ("SeatRelay","RoomDiagnostics","SoundMuteGuard")))
check("面板拦截底层点击并保留按键松开与语音", all(x in panel_input for x in
      ("image.raycastTarget = true", "eClickType.Release", "eCmdType.MicroActive")))
check("布局点击后校验并归还界面裁剪组",
      "GUIUtility.GUIToScreenPoint(Vector2.zero)-inside" in ui and "GUI.EndGroup();" in ui)
mod = json.loads((ROOT / "mod.json").read_text(encoding="utf-8"))
check("入口与清单版本一致", mod["version"] == "1.4.53" and 'Version = "1.4.53"' in entry and "<Version>1.4.53</Version>" in (ROOT/"WceHardBan.csproj").read_text(encoding="utf-8"))

ring_game = (GAME / "StartClassRingComponent.cs").read_text(encoding="utf-8")
unit_manager_game = (GAME / "UnitManager.cs").read_text(encoding="utf-8")
check("游戏原生开课交互只发送开课消息", "SendStartClassMsg(base.owner.UID)" in ring_game)
send_tp = method(unit_manager_game, "public void SendUnitTeleportPos(")
check("游戏原生客户端归位包不设置楼层", "unitTeleportPositionMessageRequest_C2S2.floor" not in send_tp)

print("静态策略与游戏原生流程回归检查：全部通过")
for name in checks:
    print("[PASS] " + name)
print("合计：%d 项" % len(checks))
