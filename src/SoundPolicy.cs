using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.4.53：分开处理正常声音、同步未决、明确拦截、确定违规。
    /// 只有能从服务端状态明确证伪的包才直接封；读取失败、消耗后补音等情况只丢包。
    /// 身份归属始终由 Detect 按发送连接确定，UserUID 在这里只用于核对玩法对象。
    /// </summary>
    internal static class SoundPolicy
    {
        internal struct Decision
        {
            internal bool Block;
            internal bool Ban;
            internal bool Unconfirmed;
            internal string Reason;

            internal static Decision Allow()
            {
                return default(Decision);
            }

            // 没有充分状态证明该声音合法时不转发。也不当成违规、弹窗或共享证据。
            internal static Decision Quiet()
            {
                return new Decision { Block = true, Unconfirmed = true };
            }

            internal static Decision Drop(string reason)
            {
                return new Decision { Block = true, Ban = false, Reason = reason };
            }

            internal static Decision BanNow(string reason)
            {
                return new Decision { Block = true, Ban = true, Reason = reason };
            }
        }

        // 只在服务端已经看到的物品即将回收/解除挂载时，保存一次性收尾凭据。
        // 按玩家与声音分开。物品 UID 来自服务端实体，不从声音请求补写或延期。
        const float FinishSeconds = 1.5f;
        struct Finish
        {
            internal Unit Actor;
            internal string PlayerId;
            internal ulong Owner;
            internal float At;
        }
        static readonly Dictionary<(ulong, AudioEvents), Finish> Recent =
            new Dictionary<(ulong, AudioEvents), Finish>();
        static float _warnAt;

        internal static void Reset()
        {
            Recent.Clear();
            _warnAt = 0;
        }

        internal static void Forget(ulong uid)
        {
            Recent.Remove((uid, AudioEvents.sfx_PhoneBell_sfx));
            Recent.Remove((uid, AudioEvents.sfx_bubbleExplode_sfx));
            Recent.Remove((uid, AudioEvents.sfx_StudentEat_sfx));
        }

        static bool Matches(Unit actor, Unit item, Unit current, EUnitPartType slot)
        {
            if (actor == null || item == null || item.UID == 0) return false;
            var role = item.GetData<RoleData>();
            if (role != null)
            {
                var mount = role.NetData.MountingPointNet;
                if (mount.HaveValue && mount.MountingUID != 0)
                    return mount.MountingUID == actor.UID && mount.MountingPoint == slot;
            }
            return ReferenceEquals(current, item);
        }

        static void Remember(Unit actor, AudioEvents audio, ulong owner)
        {
            if (actor == null || owner == 0 || !actor.isPlayer || !actor.isActived) return;
            if (Recent.Count >= 256) Recent.Clear();
            Recent[(actor.UID, audio)] = new Finish {
                Actor = actor, PlayerId = Core.PlayerIdOf(actor), Owner = owner, At = Time.unscaledTime
            };
        }

        static bool Take(Unit actor, AudioEvents audio, ulong owner)
        {
            var key = (actor.UID, audio);
            if (!Recent.TryGetValue(key, out var proof)) return false;
            float age = Time.unscaledTime - proof.At;
            if (age < 0f || age > FinishSeconds || !ReferenceEquals(actor, proof.Actor)
                || !string.Equals(proof.PlayerId, Core.PlayerIdOf(actor), StringComparison.OrdinalIgnoreCase))
            {
                Recent.Remove(key);
                return false;
            }
            if (owner != proof.Owner) return false;
            Recent.Remove(key);
            return true;
        }

        // 只读原生处理前的旧状态。失败不能打断原来的换手或回收操作。
        internal static void BeforeRelease(ulong uid, Unit item)
        {
            if (uid == 0 || item == null || item.UID == 0) return;
            try
            {
                var actor = Core.UnitOf(uid);
                if (actor == null) return;
                if (item.GetComponent<BubbleGumComponent>() != null)
                {
                    if (Matches(actor, item, Mouth(actor), EUnitPartType.Mouth))
                        Remember(actor, AudioEvents.sfx_bubbleExplode_sfx, item.UID);
                    return;
                }
                if (!Matches(actor, item, Held(actor), EUnitPartType.HandPosition)) return;
                if (item.GetComponent<PhoneComponent>() != null)
                    Remember(actor, AudioEvents.sfx_PhoneBell_sfx, item.UID);
                else if (item.GetComponent<FoodComponent>() != null
                    || item.GetComponent<HotPotIngredientComponent>() != null)
                    Remember(actor, AudioEvents.sfx_StudentEat_sfx, uid);
            }
            catch (Exception e) { Warn(e); }
        }

        internal static void BeforeHotPotEat(ulong uid, HotPotRequest_C2S request)
        {
            if (uid == 0 || request.UserUID != uid || request.Operation != HotPotOperation.Eat) return;
            try
            {
                var ingredient = Core.UnitOf(request.ItemUID)?.GetComponent<HotPotIngredientComponent>();
                if (ingredient == null) return;
                var state = ingredient.State;
                var actor = Core.UnitOf(uid);
                if (actor == null || !actor.IsStudent || actor.IsDead || state.HolderUID != uid
                    || state.Version != request.Version || !state.Cooked || state.Consumed
                    || !(state.RemainingDurability > 0f && state.RemainingDurability <= 1f)) return;
                Remember(actor, AudioEvents.sfx_StudentEat_sfx, uid);
            }
            catch (Exception e) { Warn(e); }
        }

        static void Warn(Exception e)
        {
            if (Time.unscaledTime < _warnAt) return;
            _warnAt = Time.unscaledTime + 10f;
            Debug.LogWarning("[HardBan] 音效状态读取失败，暂不判责：" + e.Message);
        }

        static Decision OtherPlayer(ulong owner, string reason)
        {
            if (owner == 0 || Core.InIdentityGrace() || IdentityRefresh.Busy) return Decision.Quiet();
            Unit other = Core.UnitOf(owner);
            return other != null && other.isPlayer && other.isActived
                ? Decision.BanNow(reason) : Decision.Quiet();
        }

        internal static Decision Check(ulong uid, PlaySoundRequest request)
        {
            Unit sender = Core.UnitOf(uid);
            if (sender == null || !sender.isActived || !sender.isPlayer || sender.UID != uid) return Decision.Quiet();

            try
            {
                AudioEvents audio = request.AudioName;

                // Stop 也只放行已经确认存在客户端同步路径的后门解锁和皮搋子。
                // 监控摄像头 Stop 属于权威端；其他伪造 Stop 只丢，不让它掐掉全房警报或循环音。
                if (request.PlaySoundType == EPlaySoundType.Stop)
                {
                    if (audio == AudioEvents.sfx_keyUnlockDoor_sfx)
                    {
                        if (request.UserUID == uid || DroneDoorContext(sender, request.UserUID))
                            return Decision.Allow();
                        return Decision.Quiet();
                    }
                    if (audio == AudioEvents.sfx_toiletUnClogging_sfx)
                    {
                        // OnPassive/OnRecycle 也会 Stop，此时手上可能已经清空；Stop 不制造新声音。
                        // 只允许停止本人 UID 的那一条，不能拿别人的 UID 掐声音。
                        if (request.UserUID == uid) return Decision.Allow();
                        return Decision.Drop("皮搋子停止音归属不是发送玩家");
                    }
                    return Decision.Drop("该音效没有普通客户端停止同步路径");
                }

                // 原生 DroneComponent 三种音效均为本地播放，正常客户端不会上行。
                // 用户指定：长循环音且没有手持/正在操控无人机时直接封；有道具也只丢这条伪包。
                if (audio == AudioEvents.sfx_DroneStart_sfx
                    || audio == AudioEvents.sfx_DroneFlyLoop_sfx
                    || audio == AudioEvents.sfx_DroneDestroy_sfx)
                {
                    bool hasDrone = HasDroneContext(sender);
                    if (audio == AudioEvents.sfx_DroneFlyLoop_sfx && !hasDrone)
                        return Decision.BanNow("伪造无人机长音效：未手持无人机且未在操控无人机");
                    return Decision.Drop("伪造无人机音效（原生不会由玩家声音包发送）");
                }

                // 以下原生路径只在服务端/权威端执行，普通远端客户端没有合法上行路径。
                // 包含设施、场景与投掷结果音，不能用“手里拿着道具”要求正常玩家。
                if (audio == AudioEvents.sfx_BananaSlipp_sfx
                    || audio == AudioEvents.sfx_MechanismActive_sfx
                    || audio == AudioEvents.sfx_elevatorArrive_sfx
                    || audio == AudioEvents.sfx_foodIntoHotpot_sfx
                    || audio == AudioEvents.sfx_lightSwitch_sfx
                    || audio == AudioEvents.sfx_SmokeGrenade_sfx
                    || audio == AudioEvents.sfx_SecurityCameraAlart_sfx
                    || audio == AudioEvents.sfx_DoorOpen_sfx
                    || audio == AudioEvents.sfx_DoorClose_sfx)
                    return Decision.BanNow("伪造服务端设施/场景音效（原生远端客户端不会上行）");

                // 手机先扣耐久再响铃。最后一次使用时 ClearHandItem / SyncBack 可能先于响铃。
                // 手机和泡泡糖的声音属于物品。归属不明的声音不播放，绝不凭一次快照封玩家。
                if (audio == AudioEvents.sfx_PhoneBell_sfx || audio == AudioEvents.sfx_bubbleExplode_sfx)
                {
                    if (request.PlaySoundType != EPlaySoundType.OneShoot)
                        return Decision.Drop("道具声音的播放类型不符");
                    if (request.UserUID == 0) return Decision.Quiet();
                    bool phone = audio == AudioEvents.sfx_PhoneBell_sfx;
                    Unit held = phone ? Held(sender) : Mouth(sender);
                    Unit item = Core.UnitOf(request.UserUID);
                    if (item == null && held != null && held.UID == request.UserUID) item = held;
                    if (item != null && item.isActived)
                    {
                        if (item.UID != request.UserUID || (phone
                            ? item.GetComponent<PhoneComponent>() == null
                            : item.GetComponent<BubbleGumComponent>() == null)) return Decision.Quiet();
                        var role = item.GetData<RoleData>();
                        // 物品已经换手时，不允许凭之前的记录替新持有者发声。
                        if (role != null && role.NetData.MountingPointNet.HaveValue
                            && role.NetData.MountingPointNet.MountingUID != 0
                            && role.NetData.MountingPointNet.MountingUID != uid) return Decision.Quiet();
                        if (Matches(sender, item, held, phone ? EUnitPartType.HandPosition : EUnitPartType.Mouth))
                        {
                            Take(sender, audio, request.UserUID);
                            return Decision.Allow();
                        }
                    }
                    return Take(sender, audio, request.UserUID) ? Decision.Allow() : Decision.Quiet();
                }

                if (audio == AudioEvents.sfx_toiletUnClogging_sfx)
                {
                    if (request.UserUID != uid) return OtherPlayer(request.UserUID, "疏通音效归属为其他玩家");
                    if (request.PlaySoundType != EPlaySoundType.Position)
                        return Decision.Drop("疏通音效的播放类型不符");
                    Unit held = Held(sender, EUnitPartType.StudentSnake);
                    if (held != null && held.GetComponent<PlungerComponent>() != null)
                        return Decision.Allow();
                    return Decision.Quiet();
                }

                // 笔、试卷、答题 UI 的收起顺序相互独立。写字声也可能在 Viewing 阶段就到达。
                if (audio == AudioEvents.sfx_WriteTest_sfx)
                {
                    if (request.UserUID != uid) return OtherPlayer(request.UserUID, "考试书写音效归属为其他玩家");
                    if (request.PlaySoundType != EPlaySoundType.OneShoot)
                        return Decision.Drop("书写音效的播放类型不符");
                    Unit held = Held(sender, EUnitPartType.PlayerAnim_Pen);
                    if (held == null || held.GetComponent<PenComponent>() == null) return Decision.Quiet();
                    var exam = sender.GetComponent<StudentExamComponent>();
                    if (exam != null)
                        return exam.State != StudentExamState.None && exam.Paper != null
                            ? Decision.Allow() : Decision.Quiet();

                    // 房主没有远端的本地答题组件。使用同一张考桌上的座位、笔和试卷归属。
                    if (!sender.IsStudent || !sender.IsSitting) return Decision.Quiet();
                    var chair = sender.currentSitUnit?.GetComponent<ChairComponent>();
                    if (chair == null || !ReferenceEquals(chair.sitter, sender)
                        || chair.config == null || !chair.config.IsExamDesk) return Decision.Quiet();
                    var sheet = chair.config.GetExamPaperUnit();
                    if (sheet == null || !sheet.isActived
                        || sheet.GetComponent<ExamPaperComponent>()?.PaperStudentUID != uid) return Decision.Quiet();
                    return Decision.Allow();
                }

                // 电脑小游戏：不要求手持道具；必须实际坐在已登记自己的电脑前。
                // UserUID 可能是座位玩家，也可能是电脑单位，两种原生形式都兼容。
                if (audio == AudioEvents.sfx_GameAddItem_sfx
                    || audio == AudioEvents.sfx_GameAddScore_sfx
                    || audio == AudioEvents.sfx_GamOver_sfx)
                {
                    if (request.PlaySoundType != EPlaySoundType.OneShoot)
                        return Decision.Drop("电脑游戏音效的播放类型不符");
                    if (ComputerContext(sender, request.UserUID)) return Decision.Allow();
                    // 坐姿、座位和 AppID 都由不同网络包同步，暂时不一致只丢，不封。
                    return Decision.Quiet();
                }

                // 教师投掷物可能在切换身份之后命中。播放、拦截和处罚分别判断。
                if (audio == AudioEvents.sfx_ChalkThrow_sfx || audio == AudioEvents.sfx_DoubaoSwordSwing_sfx
                    || audio == AudioEvents.sfx_DoubaoSwordHit_sfx || audio == AudioEvents.sfx_EraserHitWall_sfx
                    || audio == AudioEvents.sfx_EraserHit_sfx)
                {
                    if (request.UserUID != uid) return OtherPlayer(request.UserUID, "教师音效归属为其他玩家");
                    if (request.PlaySoundType != EPlaySoundType.OneShoot)
                        return Decision.Drop("教师音效的播放类型不符");
                    if (sender.IsTeacher) return Decision.Allow();
                    if (Core.InIdentityGrace() || IdentityRefresh.Busy || !sender.IsStudent)
                        return Decision.Quiet();
                    if (audio == AudioEvents.sfx_ChalkThrow_sfx || audio == AudioEvents.sfx_DoubaoSwordSwing_sfx)
                        return Decision.BanNow("伪造教师攻击音效：发送者不是对应教师");
                    return Decision.Quiet();
                }

                // 食物结尾音属于玩家。火锅在收到已消耗状态后才播收尾音，手上这时通常已经空了。
                if (audio == AudioEvents.sfx_StudentEat_sfx)
                {
                    if (request.UserUID != uid) return OtherPlayer(request.UserUID, "伪造进食音效：声音归属不是发送玩家");
                    if (request.PlaySoundType != EPlaySoundType.OneShoot)
                        return Decision.Drop("进食音效的播放类型不符");
                    Unit held = Held(sender);
                    bool finished = Take(sender, audio, uid);
                    if (finished || (held != null && held.isActived
                        && Matches(sender, held, held, EUnitPartType.HandPosition)
                        && (held.GetComponent<FoodComponent>() != null
                        || held.GetComponent<HotPotIngredientComponent>() != null))) return Decision.Allow();
                    return Decision.Quiet();
                }

                // 宿舍门解锁支持普通玩家长按和无人机交互。普通玩家 UserUID=本人；
                // 无人机路径 UserUID=airframeUID，不是驾驶员或手持道具 token。
                // RepeatPosition 对这一条是原生合法组合；其他 RepeatPosition 仍由 Detect 拦截。
                if (audio == AudioEvents.sfx_keyUnlockDoor_sfx)
                {
                    if (request.UserUID == uid || DroneDoorContext(sender, request.UserUID))
                        return Decision.Allow();
                    return Decision.Quiet();
                }
            }
            catch (Exception e)
            {
                // 状态组件/房态尚未同步或游戏字段变化时，只丢包，绝不因读取异常封正常玩家。
                Warn(e);
                return Decision.Quiet();
            }

            // 原生脚步、跳跃、拾取和多数场景音没有 PlaySoundRequest 上行路径。
            // 名单外或纯本地音的包只丢并记证据，不按“没拿对应道具”直接封正常玩家。
            return Decision.Drop("音效没有已确认的普通客户端联网播放路径");
        }

        // 原版只在本地角色上创建部分道具组件。房主用原版维护的挂载索引，
        // 每次只核对该玩家身上的道具。仅在类型初始化时解析一次内部方法。
        static readonly Func<UnitManager, ulong, IReadOnlyList<Unit>> GetMounted = BindMounted();

        static Func<UnitManager, ulong, IReadOnlyList<Unit>> BindMounted()
        {
            try
            {
                var method = typeof(UnitManager).GetMethod("GetMountedUnits",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                    null, new[] { typeof(ulong) }, null);
                if (method != null)
                    return (Func<UnitManager, ulong, IReadOnlyList<Unit>>)Delegate.CreateDelegate(
                        typeof(Func<UnitManager, ulong, IReadOnlyList<Unit>>), method);
            }
            catch (Exception e) { Warn(e); return null; }
            Debug.LogWarning("[HardBan] 挂载索引不可用，缺少持有状态的声音将静默处理");
            return null;
        }

        static Unit ResolveSlot(Unit actor, Unit current, EUnitPartType slot, EUnitPartType alternate)
        {
            if (current != null && current.isActived && !current.isPlayer
                && (Matches(actor, current, current, slot)
                    || (alternate != slot && Matches(actor, current, current, alternate)))) return current;
            if (GetMounted == null || actor == null || actor.UID == 0) return null;
            var manager = MonoSingletonT<UnitManager>.Instance;
            if (manager == null) return null;
            var items = GetMounted(manager, actor.UID);
            if (items == null) return null;
            Unit found = null;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item == null || !item.isActived || item.isPlayer || item.UID == 0) continue;
                var role = item.GetData<RoleData>();
                if (role == null) continue;
                var mount = role.NetData.MountingPointNet;
                if (!mount.HaveValue || mount.MountingUID != actor.UID
                    || (mount.MountingPoint != slot && mount.MountingPoint != alternate)
                    || !ReferenceEquals(Core.UnitOf(item.UID), item)) continue;
                if (found != null && !ReferenceEquals(found, item)) return null;
                found = item;
            }
            return found;
        }

        static Unit Held(Unit sender, EUnitPartType alternate = EUnitPartType.HandPosition)
        {
            return ResolveSlot(sender, sender.GetComponent<StudentItemUseComponent>()?.currentHoldUnit,
                EUnitPartType.HandPosition, alternate);
        }

        static Unit Mouth(Unit sender)
        {
            return ResolveSlot(sender, sender.GetComponent<MouthItemUseComponent>()?.currentMouthItem,
                EUnitPartType.Mouth, EUnitPartType.Mouth);
        }

        static bool HasDroneContext(Unit sender)
        {
            Unit held = Held(sender);
            if (held != null && held.GetComponent<DroneItemComponent>() != null) return true;
            var pilot = sender.GetComponent<PlayerDroneComponent>();
            return pilot != null && pilot.State.token != 0UL;
        }

        static bool DroneDoorContext(Unit sender, ulong audioOwner)
        {
            var pilot = sender.GetComponent<PlayerDroneComponent>();
            return pilot != null && pilot.State.token != 0UL
                && pilot.State.airframeUID != 0UL && pilot.State.airframeUID == audioOwner;
        }

        static bool ComputerContext(Unit sender, ulong audioOwner)
        {
            if (!sender.IsStudent || !sender.IsSitting) return false;
            var manager = MonoSingletonT<ClassroomComputerManager>.Instance;
            var stations = manager?.computers;
            if (stations == null || stations.Count == 0) return false;
            foreach (var pair in stations)
            {
                if (audioOwner != sender.UID && audioOwner != pair.Key) continue;
                var computer = pair.Value;
                if (computer?.data == null || computer.data.SeatedPlayerUID != sender.UID) continue;
                int app = computer.data.ForegroundAppID;
                return app == ComputerStationComponent.SnakeGameAppID
                    || app == ComputerStationComponent.TetrisGameAppID
                    || app == ComputerStationComponent.BreakoutGameAppID
                    || app == ComputerStationComponent.GoldMinerGameAppID;
            }
            return false;
        }
    }
}
