using System;
using System.Collections.Generic;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.0.11：刷物识别。
    /// 夹子（Pliers）、吹箭筒（Taser）这类装备，对局里只能靠分发器/固定刷新点拿到，
    /// 客户端自己发「出生包」造一个出来就是刷物。原来只记样本不处罚，所以电脑房刷夹子、
    /// 一直刷吹箭筒都拦不住。现在按物品配置的模型路径/名字识别，出现一次即判刷物。
    /// </summary>
    internal static class SpawnGuard
    {
        internal static int Bans;

        // 只放足够特异的词，避免误伤普通道具（例如 Dartboard 飞镖盘不在此列）
        static readonly string[] Keys =
        {
            "pliers", "plier", "clamp",
            "beartrap", "mousetrap",
            "taser", "blowgun", "blowpipe", "dartgun", "tranq", "syringe"
        };

        /// <summary>该物品是否属于「客户端不可能合法生成」的装备类。</summary>
        internal static bool IsForgeOnly(int id, out string label)
        {
            label = null;
            try
            {
                var table = cfg.Tables.TbUnit;
                if (table == null) return false;
                var unit = table.GetOrDefault(id);
                if (unit == null) return false;
                string s = ((unit.ModelPath ?? "") + "|" + (unit.Name ?? "")).ToLowerInvariant();
                for (int i = 0; i < Keys.Length; i++)
                {
                    if (s.IndexOf(Keys[i], StringComparison.Ordinal) < 0) continue;
                    label = string.IsNullOrEmpty(unit.Name) ? ("ID " + id) : (unit.Name + "（ID " + id + "）");
                    return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>烟雾弹（正常获取只能由分发器/地图给，客户端凭空生成就是伪造）。</summary>
        internal static bool IsSmokeItem(int id, out string label)
        {
            label = null;
            try
            {
                var table = cfg.Tables.TbUnit;
                if (table == null) return false;
                var unit = table.GetOrDefault(id);
                if (unit == null) return false;
                string s = ((unit.ModelPath ?? "") + "|" + (unit.Name ?? "")).ToLowerInvariant();
                if (s.IndexOf("smoke", StringComparison.Ordinal) < 0) return false;
                label = string.IsNullOrEmpty(unit.Name) ? ("ID " + id) : (unit.Name + "（ID " + id + "）");
                return true;
            }
            catch { }
            return false;
        }

        /// <summary>闪光弹（SubType 606，单位表里 6018）：正常只能从分发器/地图拿到，客户端凭空生成就是伪造。</summary>
        internal static bool IsFlashbangItem(int id, out string label)
        {
            label = null;
            try
            {
                var table = cfg.Tables.TbUnit;
                if (table == null) return false;
                var unit = table.GetOrDefault(id);
                if (unit == null || unit.SubType != 606) return false;
                label = string.IsNullOrEmpty(unit.Name) ? ("ID " + id) : (unit.Name + "（ID " + id + "）");
                return true;
            }
            catch { }
            return false;
        }
        // ---- 伪造烟雾弹记账：被拒的烟雾弹 UID，用于拦掉它后续抛出的烟 ----

        static readonly Dictionary<ulong, float> Forged = new Dictionary<ulong, float>();
        static readonly Dictionary<ulong, float> _smokeWinAt = new Dictionary<ulong, float>();
        static readonly Dictionary<ulong, int> _smokeWinN = new Dictionary<ulong, int>();

        internal static void Forget(ulong uid)
        {
            _smokeWinAt.Remove(uid); _smokeWinN.Remove(uid);
            _flashWinAt.Remove(uid); _flashWinN.Remove(uid);
        }

        internal static void ResetScene() { Forged.Clear(); }

        internal static void ResetSession()
        {
            ResetScene();
            _smokeWinAt.Clear(); _smokeWinN.Clear();
            _flashWinAt.Clear(); _flashWinN.Clear();
        }

        internal static void MarkForged(ulong unitUid)
        {
            if (unitUid == 0) return;
            float now = Time.unscaledTime;
            if (Forged.Count >= 256)
            {
                foreach (var k in new List<ulong>(Forged.Keys))
                    if (Forged[k] <= now) Forged.Remove(k);
                if (Forged.Count >= 2048 && !Forged.ContainsKey(unitUid))
                {
                    ulong oldest = 0;
                    float expiry = float.MaxValue;
                    foreach (var kv in Forged)
                        if (kv.Value < expiry) { oldest = kv.Key; expiry = kv.Value; }
                    Forged.Remove(oldest);
                }
            }
            Forged[unitUid] = now + 300f;
        }

        internal static bool IsForged(ulong unitUid)
        {
            if (unitUid == 0 || !Forged.TryGetValue(unitUid, out float until)) return false;
            if (Time.unscaledTime < until) return true;
            Forged.Remove(unitUid);
            return false;
        }

        /// <summary>同一发送者 30 秒内第 3 次凭空造烟雾弹，返回 true（该拉黑了）。</summary>
        internal static bool NoteSmokeForged(ulong sender)
        {
            float now = Time.unscaledTime;
            float at;
            int n = 0;
            if (!_smokeWinAt.TryGetValue(sender, out at)) at = now;
            _smokeWinN.TryGetValue(sender, out n);
            if (now - at > 30f) { at = now; n = 0; }
            n++;
            _smokeWinAt[sender] = at;
            _smokeWinN[sender] = n;
            return n >= 3;
        }

        /// <summary>同一发送者 30 秒内第 3 次凭空造闪光弹，返回 true（该拉黑了）。</summary>
        static readonly Dictionary<ulong, float> _flashWinAt = new Dictionary<ulong, float>();
        static readonly Dictionary<ulong, int> _flashWinN = new Dictionary<ulong, int>();
        internal static int FlashForged;

        internal static bool NoteFlashForged(ulong sender)
        {
            FlashForged++;
            float now = Time.unscaledTime;
            float at;
            int n = 0;
            if (!_flashWinAt.TryGetValue(sender, out at)) at = now;
            _flashWinN.TryGetValue(sender, out n);
            if (now - at > 30f) { at = now; n = 0; }
            n++;
            _flashWinAt[sender] = at;
            _flashWinN[sender] = n;
            return n >= 3;
        }
    }
}

