using System.Collections.Generic;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 受害者保护：攻击包命中时给受害玩家一个短保护窗口，
    /// 窗口内 AnchorGuard 跳过该玩家，Core 位置守卫只跟随不拉回，
    /// 防止被外挂搬运/定身的正常玩家因异常坐标被二次误判。
    /// </summary>
    internal static class VictimGuard
    {
        const float Window = 5f;

        static float _nextSweep;
        static readonly List<ulong> Expired = new List<ulong>();
        static readonly Dictionary<ulong, float> Until = new Dictionary<ulong, float>();

        internal static void Mark(ulong uid, float sec = Window)
        {
            if (uid != 0) Until[uid] = Time.unscaledTime + sec;
        }

        internal static bool IsProtected(ulong uid)
        {
            float t;
            return uid != 0 && Until.TryGetValue(uid, out t) && Time.unscaledTime < t;
        }

        /// <summary>清理过期条目，返回当前受保护人数。</summary>
        internal static int Sweep()
        {
            if (Until.Count == 0) return 0;
            float now = Time.unscaledTime;
            if (now < _nextSweep) return Until.Count;
            _nextSweep = now + 0.25f;
            var dead = Expired;
            dead.Clear();
            foreach (var kv in Until) if (now >= kv.Value) dead.Add(kv.Key);
            foreach (var id in dead) Until.Remove(id);
            return Until.Count;
        }

        internal static void Forget(ulong uid) { Until.Remove(uid); }

        internal static void ResetSession()
        {
            Until.Clear(); Expired.Clear(); _nextSweep = 0f;
        }
    }
}
