using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 木桩补位：本局自带的处罚木桩（403 / 实际物品 4003）被外挂删掉或搬走后，原位补回。
    /// 做法只有两件事：
    /// 1) 单位生成时（UnitManager.CreateCommonUnit 后置）把场景木桩的落点登记下来；
    /// 2) 上课中每 1.5 秒巡检一次，某个落点连续两次看不到木桩，就用原 ID / 原位置 / 原朝向直调建回来。
    /// 不碰模组自己围的牢笼（名字带 WCE_ 前缀的一律不登记），课间与结算阶段不往场景里塞东西。
    /// </summary>
    internal static class PillarFieldGuard
    {
        const float ScanInterval = 1.5f;   // 巡检间隔
        const float MatchDist = 1.2f;      // 落点归并半径（米）：同一根桩位置有物理抖动时不重复记账
        const float KeepAlive = 2.0f;      // 超过这个时间没再看到，才算缺位
        const int MissingLimit = 2;        // 连续两轮缺位才补，避免场景切换瞬间乱补
        const int PerSweepCap = 3;         // 单轮最多补 3 根，别一次发几十个出生包
        const int PerSceneCap = 40;        // 一张图最多补 40 根，防死循环

        struct Slot
        {
            public int Id;
            public Vector3 Pos;
            public Vector3 Rot;
            public int Floor;
            public int Missing;
            public float LastSeen;
        }

        internal static int Tracked;    // 当前登记的落点数
        internal static int Restored;   // 本局已补回根数

        static readonly Dictionary<string, Slot> _slots = new Dictionary<string, Slot>(64);
        static float _next;
        static string _scene = "";
        static int _floor = int.MinValue;

        internal static void ResetScene()
        {
            _slots.Clear();
            _scene = "";
            _floor = int.MinValue;
            Tracked = _sceneSpawned = 0;
            _next = 0f;
        }

        static void CheckScene()
        {
            string scene = CurrentScene();
            int floor = FloorNow();
            if (scene == _scene && floor == _floor) return;
            _slots.Clear();
            if (scene != _scene) _sceneSpawned = 0;
            _scene = scene;
            _floor = floor;
            Tracked = 0;
        }
        static int _sceneSpawned;
        static Harmony _h;

        internal static void Install()
        {
            if (_h != null) return;
            _h = new Harmony("wce.hardban.pillarfield");

            MethodInfo m = null;
            try
            {
                foreach (var cand in typeof(UnitManager).GetMethods(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (cand.Name != "CreateCommonUnit") continue;
                    if (cand.GetParameters().Length == 3) { m = cand; break; }
                }
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 木桩补位取方法失败：" + e.Message); }

            if (m == null)
            {
                Debug.LogWarning("[HardBan] 木桩补位找不到 UnitManager.CreateCommonUnit(UnitDataNet,bool,bool)，未挂载");
                return;
            }

            try
            {
                _h.Patch(m, postfix: new HarmonyMethod(typeof(PillarFieldGuard).GetMethod(
                    "AfterCreate", BindingFlags.Static | BindingFlags.NonPublic)));
                Debug.Log("[HardBan] 木桩补位：已挂载（场景木桩被删即原位补回）");
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 木桩补位挂载失败：" + e.Message); }
        }

        static void AfterCreate(Unit __result)
        {
            try
            {
                if (!NetworkServer.active || !UnitKind.IsPillar(__result)) return;
                CheckScene();
                Touch(__result);
            }
            catch { }
        }

        internal static void Tick()
        {
            try { if (!NetworkServer.active) return; }
            catch { return; }
            float now = Time.unscaledTime;
            if (now < _next) return;
            _next = now + ScanInterval;
            try { Sweep(now); }
            catch (Exception e) { Debug.LogWarning("[HardBan] 木桩巡检异常：" + e.Message); }
        }

        static void Sweep(float now)
        {
            var um = MonoSingletonT<UnitManager>.Instance;
            if (um == null || um.unitsDict == null) return;

            CheckScene();
            if (!Classing()) return;          // 只有上课中才补；课间 / 结算不往场景塞东西
            if (Core.InRoundGrace() || MapRefresh.IsRefreshing) return;  // 局前后 5 秒豁免期同样不补

            // 1) 扫活着的木桩，刷新落点（新生成的桩在这里被登记）
            foreach (var u in um.unitsDict.Values)
            {
                if (u == null) continue;
                if (!UnitKind.IsPillar(u)) continue;
                if (!u.isActived || u.IsDead) continue;
                Touch(u);
            }
            Tracked = _slots.Count;

            // 2) 缺位累加，够两轮就补
            float keep = Mathf.Max(KeepAlive, ScanInterval * 1.2f);
            var keys = new List<string>(_slots.Keys);
            int spawned = 0;
            foreach (var k in keys)
            {
                Slot s;
                if (!_slots.TryGetValue(k, out s)) continue;
                if (now - s.LastSeen <= keep) continue;

                s.Missing++;
                if (s.Missing >= MissingLimit && spawned < PerSweepCap && _sceneSpawned < PerSceneCap)
                {
                    if (Respawn(s))
                    {
                        s.Missing = 0;
                        s.LastSeen = now;
                        spawned++;
                        Restored++;
                        _sceneSpawned++;
                        Tracked = _slots.Count;
                    }
                }
                _slots[k] = s;
            }
        }

        /// <summary>登记 / 刷新一根木桩的落点。模组自己造的牢笼木桩（WCE_ 前缀）不登记。</summary>
        static void Touch(Unit u)
        {
            if (!UnitKind.IsPillar(u)) return;
            string nm = NetName(u);
            if (!string.IsNullOrEmpty(nm) && nm.StartsWith("WCE_", StringComparison.Ordinal)) return;

            int floor = _floor;
            string key = null;
            float best = MatchDist * MatchDist;
            foreach (var kv in _slots)
            {
                if (kv.Value.Floor != floor) continue;
                float d = (kv.Value.Pos - u.Position).sqrMagnitude;
                if (d <= best) { best = d; key = kv.Key; }
            }
            if (key == null) key = Key(floor, u.Position);

            Slot s;
            _slots.TryGetValue(key, out s);
            s.Id = u.ID;
            s.Pos = u.Position;
            try { if (u.transform != null) s.Rot = u.transform.eulerAngles; } catch { }
            s.Floor = floor;
            s.Missing = 0;
            s.LastSeen = Time.unscaledTime;
            _slots[key] = s;
        }

        static bool Respawn(Slot s)
        {
            var um = MonoSingletonT<UnitManager>.Instance;
            if (um == null) return false;
            int id = s.Id != 0 ? s.Id : 4003;   // 4003 = 柱子（绑学生用）
            try
            {
                Unit u = um.CreateCommonUnitDirectly(id, s.Pos, s.Rot, PillarNet);
                if (u == null) return false;
                if (Restored < 8)
                    Debug.Log("[HardBan] 木桩被删，已原位补回：ID " + id + "（第 " + (Restored + 1) + " 根，位置 " + s.Pos.ToString("F2") + "）");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 补木桩失败（ID " + id + "）：" + e.Message);
                return false;
            }
        }

        /// <summary>出生数据：和原生木桩一样是「Interaction」层、可交互、可绑定。</summary>
        static void PillarNet(ref UnitDataNet d)
        {
            d.IsInteraction = true;
            d.IgnoreSync = false;
            d.MountingPointNet = new MountingPointDataNet
            {
                HaveValue = true,
                MountingUID = 0UL,
                MountingPoint = EUnitPartType.None,
                IsKinematic = false,
                IsTrigger = false,
                IsInteraction = true,
                LayerName = "Interaction",
                isSync = true
            };
        }

        static string NetName(Unit u)
        {
            try
            {
                var rd = u.GetData<RoleData>();
                if (rd != null) return rd.NetData.Name ?? "";
            }
            catch { }
            return "";
        }

        static string Key(int floor, Vector3 p)
        {
            return floor + "|" + Mathf.RoundToInt(p.x * 10f) + "|"
                 + Mathf.RoundToInt(p.y * 10f) + "|" + Mathf.RoundToInt(p.z * 10f);
        }

        static bool Classing()
        {
            try { return MonoSingletonT<ClassroomManager>.Instance.curState == EClassroomState.Classing; }
            catch { return false; }
        }

        static int FloorNow()
        {
            try { return MonoSingletonT<ClassroomManager>.Instance.currentFloor; } catch { return 0; }
        }

        static string CurrentScene()
        {
            // 游戏自己有个全局 SceneManager 类，会遮蔽 UnityEngine 的同名类型，这里写全名
            try { return UnityEngine.SceneManagement.SceneManager.GetActiveScene().name ?? ""; } catch { return ""; }
        }
    }
}
