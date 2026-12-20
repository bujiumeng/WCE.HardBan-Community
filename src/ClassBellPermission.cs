using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.2.05：上课铃权限持久化。
    /// 每次新开房只套用一次保存值；进入准备阶段后，房主在普通设置里改动的最终值会写回保存，
    /// 下一局开房再用新值覆盖一次。
    /// </summary>
    internal static class ClassBellPermission
    {
        static Room _room;
        static bool _appliedThisRoom;
        static bool _hasObserved;
        static bool _lastObserved;
        static float _nextWarnAt;

        internal static void Tick()
        {
            try
            {
                if (!MonoSingletonT<NetManager>.Instance.IsHost()) { Reset(); return; }

                var rm = MonoSingletonT<RoomManager>.Instance;
                if (rm == null || rm.CurrentRoom == null) { Reset(); return; }

                var cm = MonoSingletonT<ClassroomManager>.Instance;
                if (cm == null) return;

                if (_room != rm.CurrentRoom)
                {
                    _room = rm.CurrentRoom;
                    _appliedThisRoom = false;
                    _hasObserved = false;
                    _lastObserved = rm.ClassBellHostOnly;
                    _nextWarnAt = 0f;
                }

                if (cm.curState != EClassroomState.BeforeClass) return;

                if (_appliedThisRoom)
                {
                    RememberHostChoice(rm.ClassBellHostOnly);
                    return;
                }

                // 只在这个房间第一次进入准备阶段时写一次。写完后房主在普通房间设置里
                // 改成“所有人/仅房主”都即时生效，本房间内不再被模组改回去；
                // 最终值会由 RememberHostChoice 写回保存，下一局开房再套用。
                if (rm.ClassBellHostOnly == Sw.ClassBellHostOnly)
                {
                    _appliedThisRoom = true;
                    _hasObserved = true;
                    _lastObserved = rm.ClassBellHostOnly;
                }
                else if (rm.TrySetClassBellHostOnly(Sw.ClassBellHostOnly))
                {
                    _appliedThisRoom = true;
                    _hasObserved = true;
                    _lastObserved = rm.ClassBellHostOnly;
                    Debug.Log("[HardBan] 上课铃权限已套用：" + (Sw.ClassBellHostOnly ? "仅房主" : "所有人"));
                }
                else if (Time.unscaledTime >= _nextWarnAt)
                {
                    _nextWarnAt = Time.unscaledTime + 3f;
                    Debug.LogWarning("[HardBan] 上课铃权限套用失败，准备阶段继续重试");
                }
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[HardBan] 上课铃权限 Tick 异常：" + e.Message);
            }
        }

        static void Reset()
        {
            _room = null;
            _appliedThisRoom = false;
            _hasObserved = false;
            _lastObserved = false;
        }

        static void RememberHostChoice(bool current)
        {
            if (!_hasObserved)
            {
                _hasObserved = true;
                _lastObserved = current;
                return;
            }
            if (current == _lastObserved) return;
            _lastObserved = current;

            if (Sw.ClassBellHostOnly == current) return;
            Sw.ClassBellHostOnly = current;
            Sw.Save();
            Debug.Log("[HardBan] 已记录房主本局上课铃权限：" + (current ? "仅房主" : "所有人"));
        }

        internal static bool Current
        {
            get
            {
                try
                {
                    var rm = MonoSingletonT<RoomManager>.Instance;
                    if (rm != null && rm.CurrentRoom != null) return rm.ClassBellHostOnly;
                }
                catch { }
                return Sw.ClassBellHostOnly;
            }
        }

        internal static bool Set(bool hostOnly, out string message)
        {
            Sw.ClassBellHostOnly = hostOnly;
            Sw.Save();

            string label = hostOnly ? "仅房主" : "所有人";
            try
            {
                var rm = MonoSingletonT<RoomManager>.Instance;
                if (rm == null || rm.CurrentRoom == null)
                {
                    message = "已保存：上课铃权限 = " + label + "；下次开房自动生效";
                    return false;
                }

                bool ok = rm.TrySetClassBellHostOnly(hostOnly);
                if (ok)
                {
                    _room = rm.CurrentRoom;
                    _appliedThisRoom = true;
                    _hasObserved = true;
                    _lastObserved = hostOnly;
                    message = "上课铃权限 = " + label;
                    Debug.Log("[HardBan] 上课铃权限已设置：" + label);
                    return true;
                }
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[HardBan] 上课铃权限设置异常：" + e.Message);
            }

            message = "已保存：上课铃权限 = " + label + "；下次开房自动生效";
            return false;
        }
    }
}
