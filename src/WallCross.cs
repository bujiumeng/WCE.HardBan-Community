using System.Collections.Generic;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.1.50 穿墙探针（本版只记录，不处罚）。
    ///
    /// 1.1.70：Need 从 2 改成 1，探针首次命中就判定；测试开关只控制全房广播，
    /// 任何情况下都不调用拉黑/关押，保持测试功能。
    ///
    /// 1.4.14：恢复“反穿墙（测试）”开关（Sw.AntiWall），默认关闭；开关只控制
    /// 是否采样，仍然只记录、不拉黑、不处罚。
    ///
    /// 不判路径、不判模型穿插，只判一件事：脚底点相对「同一个碰撞体」翻到墙的另一侧。
    /// 贴墙转圈、原地转身不会改脚底点，所以不会误判；走门走窗因为层掩码不含 Door 也命中不到；
    /// 绕墙角要么换了碰撞体、要么位移超上限，同样不成立。
    /// </summary>
    internal static class WallCross
    {
        internal static int Strikes;       // 累计翻面次数
        internal static int Suspects;      // 达到判定线的次数
        internal static int Scans;         // 1.1.54：实际采样过的玩家次数，用来区分「没人穿墙」和「探针没跑」

        const float Step = 0.1f;           // 采样间隔
        const float Reach = 0.6f;          // 水平探针长度
        const float Gap = 0.08f;           // 翻面瞬间到墙面的垂直距离上限
        const float Window = 0.5f;         // 同一个碰撞体的记忆窗口
        const float MaxMove = 1.8f;        // 翻面前后位移上限（挡绕墙跑）
        const int Need = 1;                // 1.1.70：探针首次命中即判定

        sealed class Side
        {
            internal int Id;               // 碰撞体实例 ID
            internal float Dist;           // 到墙面的垂直距离
            internal float At;
            internal Vector3 Pos;
            internal Vector3 PlaneNormal;  // 第一次采样时这面墙的朝向，之后一直用它判左右
            internal Vector3 Center;       // 碰撞体中心，配合固定朝向算「在墙哪一侧」
        }

        static readonly Dictionary<ulong, Side> _last = new Dictionary<ulong, Side>();
        static readonly Dictionary<ulong, int> _hits = new Dictionary<ulong, int>();

        static int _mask;
        static bool _maskReady;
        static float _next;

        internal static void Reset()
        {
            _last.Clear();
            _hits.Clear();
            Strikes = 0;
            Suspects = 0;
            Scans = 0;
            _next = 0f;
        }

        internal static void Tick()
        {
            if (!NetworkServer.active || !Sw.Master || !Sw.AntiWall || Sw.LowPerf) return;
            float now = Time.unscaledTime;
            if (now < _next) return;
            _next = now + Step;

            if (!_maskReady)
            {
                _mask = LayerMask.GetMask("Ground", "Obstacle", "Wall");
                _maskReady = true;
            }
            if (_mask == 0) return;

            var list = MonoSingletonT<UnitManager>.Instance != null
                ? MonoSingletonT<UnitManager>.Instance.playerList : null;
            if (list == null) return;

            foreach (var u in list)
            {
                if (u == null || !u.isPlayer || !u.isActived || AiDecoy.IsDecoy(u.UID)) continue;
                ulong id = u.UID;

                // 被锁、被保护、白名单、换局传送窗口、挂在别人身上：一律不计
                if (Core.IsLocked(id) || VictimGuard.IsProtected(id) || Whitelist.Is(u)
                    || Core.InTeleportGrace() || Core.InRoundGrace() || IsHeld(u))
                {
                    _last.Remove(id);
                    continue;
                }

                Scans++;
                Vector3 o = u.Position + Vector3.up * 0.9f;
                Side best = null;
                for (int i = 0; i < 4; i++)
                {
                    Vector3 dir = i == 0 ? Vector3.forward
                        : i == 1 ? Vector3.right
                        : i == 2 ? Vector3.back : Vector3.left;
                    RaycastHit h;
                    if (!Physics.Raycast(o, dir, out h, Reach, _mask, QueryTriggerInteraction.Ignore)) continue;
                    float d = Vector3.Dot(h.normal, o - h.point);
                    if (best == null || Mathf.Abs(d) < best.Dist)
                    {
                        best = new Side
                        {
                            Id = h.collider.GetInstanceID(),
                            Dist = Mathf.Abs(d),
                            At = now,
                            Pos = u.Position,
                            // 1.1.54：以前拿每次命中的法线当场判左右，但两面墙的外法线都朝外，
                            // 符号永远相同，穿墙永远判不出来。现在固定第一次的法线/中心当基准面。
                            PlaneNormal = h.normal,
                            Center = h.collider.bounds.center
                        };
                    }
                }

                if (best == null)
                {
                    _last.Remove(id);
                    continue;
                }

                Side prev;
                if (!_last.TryGetValue(id, out prev))
                {
                    _last[id] = best;
                    continue;
                }
                _last[id] = best;

                if (prev.Id != best.Id) continue;                 // 不是同一面墙
                if (now - prev.At > Window) continue;             // 太久，重新起算
                float prevSide = Vector3.Dot(prev.Pos - prev.Center, prev.PlaneNormal);
                float nowSide = Vector3.Dot(o - prev.Center, prev.PlaneNormal);
                if (!(prevSide * nowSide < 0f)) continue;          // 没翻到墙的另一侧
                if (best.Dist > Gap) continue;                    // 没贴到墙上

                float moved = Vector3.Distance(prev.Pos, best.Pos);
                if (moved < 0.15f || moved > MaxMove) continue;   // 没动 / 绕墙跑

                int n;
                _hits.TryGetValue(id, out n);
                n++;
                _hits[id] = n;
                Strikes++;
                Debug.Log("[HardBan] 穿墙探针：同一面墙翻面（" + Core.NameOf(u)
                    + "，位移 " + moved.ToString("F1") + " 米，间隙 " + best.Dist.ToString("F2")
                    + " 米，间隔 " + (now - prev.At).ToString("F2") + " 秒），第 " + n + " 次");

                // 探针命中只记录、不拉黑、不广播。
                if (n >= Need)
                {
                    Suspects++;
                    string why = "穿墙：同一面墙翻面（位移 " + moved.ToString("F1")
                        + " 米，间隙 " + best.Dist.ToString("F2")
                        + " 米，间隔 " + (now - prev.At).ToString("F2") + " 秒）";
                    Debug.Log("[HardBan] 穿墙探针：判定命中（只记录不处罚）——" + Core.NameOf(u) + "，" + why);
                }
            }
        }

        static bool IsHeld(Unit u)
        {
            try
            {
                var rd = u.GetData<RoleData>();
                if (rd == null) return false;
                MountingPointDataNet mp = rd.NetData.MountingPointNet;
                return mp.HaveValue && mp.MountingUID != 0L;
            }
            catch { return false; }
        }
    }
}
