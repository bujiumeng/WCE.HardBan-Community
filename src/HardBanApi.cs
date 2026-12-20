using System;
using System.Collections.Generic;

namespace WceHardBan
{
    /// <summary>
    /// 扩展检测命中结果：Hit=true 时按 PlayerUid 走与内置检测完全相同的拉黑处罚链路，
    /// Reason 会写进处罚原因与右上角弹窗。
    /// </summary>
    public struct HardBanHit
    {
        public bool Hit;
        public ulong PlayerUid;
        public string Reason;
    }

    /// <summary>
    /// 强制黑名单公开扩展接口。类型与方法全部 public，名称固定不参与混淆，
    /// 外部模组（含混淆后的程序集）可直接引用本类型注册自定义检测类别，
    /// 注册的回调在房主端每帧由主循环调用一次。
    /// </summary>
    public sealed class HardBanApi
    {
        public static HardBanApi Instance { get; } = new HardBanApi();

        readonly Dictionary<string, Func<HardBanHit>> _detectors =
            new Dictionary<string, Func<HardBanHit>>(StringComparer.OrdinalIgnoreCase);

        KeyValuePair<string, Func<HardBanHit>>[] _snapshot;
        HardBanApi() { }

        /// <summary>注册一个检测类别，同名重复注册会覆盖旧回调。</summary>
        public void Register(string category, Func<HardBanHit> evaluator)
        {
            if (string.IsNullOrWhiteSpace(category) || evaluator == null) return;
            lock (_detectors) { _detectors[category.Trim()] = evaluator; _snapshot = null; }
        }

        /// <summary>移除指定检测类别。</summary>
        public void Unregister(string category)
        {
            if (string.IsNullOrEmpty(category)) return;
            lock (_detectors) { if (_detectors.Remove(category.Trim())) _snapshot = null; }
        }

        /// <summary>不经过回调，直接上报一次命中并立即拉黑。</summary>
        public void Report(ulong playerUid, string reason)
        {
            ApplyHit("外部上报", playerUid, reason);
        }

        internal string[] Categories()
        {
            lock (_detectors)
            {
                var arr = new string[_detectors.Count];
                _detectors.Keys.CopyTo(arr, 0);
                Array.Sort(arr, StringComparer.OrdinalIgnoreCase);
                return arr;
            }
        }

        internal void Pump()
        {
            if (!Sw.Master) return;
            KeyValuePair<string, Func<HardBanHit>>[] snapshot;
            lock (_detectors)
            {
                if (_detectors.Count == 0) return;
                if (_snapshot == null)
                {
                    _snapshot = new KeyValuePair<string, Func<HardBanHit>>[_detectors.Count];
                    ((ICollection<KeyValuePair<string, Func<HardBanHit>>>)_detectors).CopyTo(_snapshot, 0);
                }
                snapshot = _snapshot;
            }

            foreach (var kv in snapshot)
            {
                HardBanHit r;
                try { r = kv.Value(); }
                catch (Exception e)
                {
                    UnityEngine.Debug.LogWarning("[HardBan] 扩展检测 " + kv.Key + " 回调异常：" + e.Message);
                    continue;
                }
                if (r.Hit) ApplyHit(kv.Key, r.PlayerUid, r.Reason);
            }
        }

        static void ApplyHit(string category, ulong uid, string reason)
        {
            if (uid == 0 || !Sw.Master) return;
            string why = "扩展检测·" + category;
            if (!string.IsNullOrEmpty(reason)) why += "：" + reason;
            if (Sw.Gray) { UnityEngine.Debug.Log("[HardBan] 灰度命中（不处罚）：" + why); return; }
            try { Core.Kill(null, uid, why); }
            catch (Exception e) { UnityEngine.Debug.LogWarning("[HardBan] 扩展命中处理失败：" + e.Message); }
        }
    }
}
