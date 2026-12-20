using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 服务端物品尺寸巡检（0.25 秒一轮，覆盖全部非玩家单位）。
    ///
    /// 判定只用世界尺寸，不看 localScale：手持笔的合法 LocalScale 是
    /// heldWorldScale / 手骨 lossyScale（实测约 0.01），局部值大小没有意义，
    /// 只有世界尺寸才是玩家实际看到的体积。
    ///
    /// 首次超限：按比例压回基准，不拉黑（吸收瞬时误差）；
    /// 连续超限且达到阈值：定位责任玩家（优先当前持有者）并拉黑。
    /// </summary>
    internal static class ItemScaleGuard
    {
        internal static int Hits;
        internal static int Resets;

        const float Interval = 0.25f;
        const float RepairRatio = 1.8f;
        const float BanRatio = 2.5f;
        const int BanTicks = 2;

        sealed class Track
        {
            internal Vector3 RootBase;
            internal Vector3 ModelBase;
            internal bool HasRoot;
            internal bool HasModel;
            internal Unit Item;
            internal Unit Holder;
            internal int BadTicks;
        }

        static readonly Dictionary<ulong, Track> Map = new Dictionary<ulong, Track>();
        static readonly List<Unit> Snapshot = new List<Unit>();
        static readonly HashSet<ulong> Live = new HashSet<ulong>();
        static float _next;

        internal static void Tick()
        {
            if (Core.InRoundGrace()) return;   // 1.0.2：局开始/结束 5 秒内不跑模型尺寸复核
            if (!NetworkServer.active) return;
            float now = Time.unscaledTime;
            if (now < _next) return;
            _next = now + Interval;
            try { Sweep(); }
            finally { Snapshot.Clear(); Live.Clear(); }
        }

        static void Sweep()
        {
            var um = MonoSingletonT<UnitManager>.Instance;
            if (um == null || um.unitsDict == null) return;

            Snapshot.AddRange(um.unitsDict.Values);
            foreach (var u in Snapshot)
            {
                if (u == null || u.isPlayer || !u.isActived) continue;

                // 1.4.38：尺寸守卫只查玩家生成的道具。画室抽屉/课桌/画板等场景单位
                // 的根节点本身就是 100 倍缩放，旧逻辑会把 100 记成基准 1，下一轮直接压成 1/100，
                // 表现就是抽屉模型“消失”。场景单位一律不在这里动缩放。
                if (!Core.IsPlayerSpawnedProp(u)) continue;

                ulong uid = u.UID;
                Live.Add(uid);

                // 1.0.16：缩小药水期间手持物跟着角色缩到 0.38，这时候记下的「基准世界尺寸」
                // 是缩小后的值；药效一过物品回到原尺寸，就会算成放大（2.6 倍，够到拉黑线）。
                // 直接跳过并丢弃基准，等恢复后再重新学习。
                if (HeldBySmall(u)) { Map.Remove(uid); continue; }

                Track t;
                if (!Map.TryGetValue(uid, out t) || !ReferenceEquals(t.Item, u)) { t = new Track { Item = u }; Map[uid] = t; }

                Transform model = null;
                try { model = u.GetPartRoot(EUnitPartType.RenderRoot); } catch { }

                float rootRatio = Ratio(u.transform, t, false);
                float modelRatio = (model != null && model != u.transform) ? Ratio(model, t, true) : 1f;
                float ratio = Mathf.Max(rootRatio, modelRatio);
                if (ratio < RepairRatio) { t.BadTicks = 0; t.Holder = null; continue; }

                string detail = "根 " + rootRatio.ToString("F2") + " / 模型 " + modelRatio.ToString("F2");
                Unit holder = LocateHolder(u);
                bool ban = Repeated(t, holder, ratio);
                Repair(u, model, t);
                Resets++;
                Debug.Log("[HardBan] 物品尺寸异常：" + uid + " 世界尺寸达基准 " + detail + " 倍，已压回");

                if (ban && !Sw.Gray && ReferenceEquals(Core.UnitOf(holder.UID), holder)
                    && !Whitelist.Is(holder) && !Core.InGrace(holder.UID) && !Core.IsLocked(holder.UID))
                {
                    Hits++;
                    t.BadTicks = 0;
                    Core.BanUid(holder.UID, "手持物品模型放大（物品 " + uid + "，"
                        + ratio.ToString("F2") + " 倍）");
                }
            }

            List<ulong> dead = null;
            foreach (var kv in Map)
            {
                if (Live.Contains(kv.Key)) continue;
                if (dead == null) dead = new List<ulong>();
                dead.Add(kv.Key);
            }
            if (dead != null) foreach (var id in dead) Map.Remove(id);
        }

        static bool Repeated(Track t, Unit holder, float ratio)
        {
            if (!ReferenceEquals(t.Holder, holder)) t.BadTicks = 0;
            t.Holder = holder;
            if (holder == null || !holder.isActived || !holder.isPlayer || holder.UID == Core.SelfUid()
                || Sw.Gray || ratio < BanRatio || float.IsNaN(ratio) || float.IsInfinity(ratio))
            {
                t.BadTicks = 0;
                return false;
            }
            return ++t.BadTicks >= BanTicks;
        }

        /// <summary>世界尺寸相对基准的最大倍数；首次见到合理尺寸时顺手记基准。</summary>
        static float Ratio(Transform tr, Track t, bool isModel)
        {
            if (tr == null) return 1f;
            Vector3 w = tr.lossyScale;
            if (!Finite(w)) return 99f;

            float mx = Mathf.Max(Mathf.Abs(w.x), Mathf.Max(Mathf.Abs(w.y), Mathf.Abs(w.z)));
            bool has = isModel ? t.HasModel : t.HasRoot;
            if (!has)
            {
                Vector3 b = (mx >= 0.2f && mx <= 2f) ? w : Vector3.one;
                if (isModel) { t.ModelBase = b; t.HasModel = true; }
                else { t.RootBase = b; t.HasRoot = true; }
                return 1f;
            }

            Vector3 baseline = isModel ? t.ModelBase : t.RootBase;
            float bm = Mathf.Max(Mathf.Abs(baseline.x), Mathf.Max(Mathf.Abs(baseline.y), Mathf.Abs(baseline.z)));
            if (bm < 1e-6f) return 1f;
            return mx / bm;
        }

        static void Repair(Unit u, Transform model, Track t)
        {
            Shrink(u.transform, t.RootBase);
            if (model != null && model != u.transform) Shrink(model, t.ModelBase);

            // 房主端把正确尺寸重新下发，全房一起恢复，不只修本机
            try
            {
                var rd = u.GetData<RoleData>();
                if (rd != null && rd.NetData.MountingPointNet.HaveValue && rd.NetData.MountingPointNet.UseLocalPose)
                {
                    MountingPointDataNet fix = rd.NetData.MountingPointNet;
                    Vector3 parent = u.transform.parent != null ? u.transform.parent.lossyScale : Vector3.one;
                    Vector3 target = t.HasRoot ? t.RootBase : Vector3.one;
                    fix.LocalScale = new Vector3(
                        Mathf.Abs(parent.x) > 1e-6f ? target.x / parent.x : 1f,
                        Mathf.Abs(parent.y) > 1e-6f ? target.y / parent.y : 1f,
                        Mathf.Abs(parent.z) > 1e-6f ? target.z / parent.z : 1f);
                    u.SetMountingPoint(fix, true);
                }
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 尺寸下发复位失败：" + e.Message); }
        }

        static void Shrink(Transform tr, Vector3 baseline)
        {
            if (tr == null) return;
            Vector3 w = tr.lossyScale;
            if (!Finite(w)) { tr.localScale = Vector3.one; return; }

            Vector3 local = tr.localScale;
            tr.localScale = new Vector3(
                ScaleBack(local.x, w.x, baseline.x),
                ScaleBack(local.y, w.y, baseline.y),
                ScaleBack(local.z, w.z, baseline.z));
        }

        static float ScaleBack(float local, float world, float baseline)
        {
            if (Mathf.Abs(world) < 1e-6f || Mathf.Abs(baseline) < 1e-6f) return local;
            return local * (baseline / world);
        }

        static bool Finite(Vector3 v)
        {
            return !float.IsNaN(v.x) && !float.IsInfinity(v.x)
                && !float.IsNaN(v.y) && !float.IsInfinity(v.y)
                && !float.IsNaN(v.z) && !float.IsInfinity(v.z);
        }

        /// <summary>物品当前挂在「正在变小」的玩家手上（缩小药水 30 秒，缩放 0.38）。</summary>
        static bool HeldBySmall(Unit item)
        {
            try
            {
                var rd = item.GetData<RoleData>();
                if (rd == null || !rd.NetData.MountingPointNet.HaveValue) return false;
                ulong holderUid = rd.NetData.MountingPointNet.MountingUID;
                if (holderUid == 0UL) return false;
                Unit holder = Core.UnitOf(holderUid);
                if (holder == null || !holder.isPlayer) return false;
                var hd = holder.GetData<RoleData>();
                if (hd == null) return false;
                return hd.NetData.ShrinkPotionEndsAt > NetRuntime.SessionTime;
            }
            catch { return false; }
        }

        // 物品可以多次转手。创建者不一定是本次操作者，挂载数据和当前层级必须一致。
        static Unit LocateHolder(Unit item)
        {
            try
            {
                var data = item.GetData<RoleData>();
                if (data == null || !data.NetData.MountingPointNet.HaveValue) return null;
                ulong id = data.NetData.MountingPointNet.MountingUID;
                if (id == 0) return null;
                Transform t = item.transform.parent;
                while (t != null)
                {
                    var u = t.GetComponent<Unit>();
                    if (u != null && u.isPlayer) return u.UID == id ? u : null;
                    t = t.parent;
                }
            }
            catch { }
            return null;
        }

        internal static void ResetSession()
        {
            Map.Clear(); Snapshot.Clear(); Live.Clear();
            _next = 0f;
        }
    }
}
