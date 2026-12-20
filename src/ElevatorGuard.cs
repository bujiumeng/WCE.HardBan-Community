using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.1.11：电梯「本层玩家是否都在轿厢里」的判定，不把关押在走廊的人算进去。
    ///
    /// 原生 AreCurrentFloorPlayersInside()：遍历 playerList，凡是 LastArrivedFloor 等于本层、
    /// 并且人不在 cabinArea 里，就直接 return false —— 按关门键会一直提示「人员未到齐」。
    /// 我们的关押点是走廊，被关的人永远不可能进轿厢，于是整栋楼的电梯都动不了。
    ///
    /// 处理：只有当「把被关押的人剔除之后，其余本层玩家全部在轿厢内」时才接管返回值，
    /// 其余情况一律交回原生，行为不变。
    /// </summary>
    internal static class ElevatorGuard
    {
        static Harmony _h;
        internal static int Overrides;
        static float _logAt;
        static int _logFloor = -1;

        internal static void Install()
        {
            if (_h != null) return;
            try
            {
                var m = typeof(ElevatorComponent).GetMethod("AreCurrentFloorPlayersInside",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (m == null)
                {
                    Debug.LogWarning("[HardBan] 找不到 ElevatorComponent.AreCurrentFloorPlayersInside，电梯判定未挂");
                    return;
                }
                _h = new Harmony("wce.hardban.elevator");
                _h.Patch(m, prefix: new HarmonyMethod(typeof(ElevatorGuard).GetMethod(
                    "PrefixPlayersInside", BindingFlags.Static | BindingFlags.NonPublic)));
                Debug.Log("[HardBan] 电梯判定：已排除关押者");
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 电梯判定挂载失败：" + e.Message); }
        }

        /// <summary>只有「剔除关押者后全员在轿厢内」成立时才改判 true，其余交回原生。</summary>
        static bool PrefixPlayersInside(ElevatorComponent __instance, ref bool __result)
        {
            try
            {
                if (!Sw.Master || (Core.LockCount == 0 && AiDecoy.Count == 0)) return true;

                var cfg = __instance != null ? __instance.Config : null;
                var um = MonoSingletonT<UnitManager>.Instance;
                if (cfg == null || cfg.cabinArea == null || um == null || um.playerList == null) return true;

                int floor = cfg.floorNumber;
                bool any = false;
                foreach (var p in um.playerList)
                {
                    if (p == null || !p.isPlayer || !p.isActived || p.IsDead || AiDecoy.IsDecoy(p.UID)) continue;
                    if (Core.FloorOf(p) != floor) continue;
                    if (Core.IsLockedUid(p.UID)) continue;
                    any = true;
                    if (p.transform == null || !cfg.ContainsPlayer(p.Position)) return true;
                }
                if (!any) return true;

                __result = true;

                // 1.1.72：原生在按住关门键时会每帧调用，不能每帧写一条日志。
                // 同一楼层 5 秒内只记录一次；换层立即记录，保留排障价值。
                float now = Time.unscaledTime;
                if (floor != _logFloor || now - _logAt >= 5f)
                {
                    _logFloor = floor;
                    _logAt = now;
                    Overrides++;
                    Debug.Log("[HardBan] 电梯判定：第 " + floor + " 层关押者不计入，允许关门（第 " + Overrides + " 次记录）");
                }
                return false;
            }
            catch { return true; }
        }
    }
}
