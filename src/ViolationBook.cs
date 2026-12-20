using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 本机确认封禁的违规台账。只由 Core.Kill 在通过白名单检查后写入，
    /// 首次只丢不封、灰度观察和共享名单的确认数都不会被算作作弊尝试次数。
    /// SteamID 仅保存在本机配置中，用于房间管理和离线黑名单展示。
    /// </summary>
    internal static class ViolationBook
    {
        internal sealed class Entry
        {
            internal string Pid = "";
            internal string SteamId = "";
            internal string Name = "";
            internal string Reason = "";
            internal int Count;
            internal long LastUnix;

            internal int Severity { get { return SeverityOf(Reason); } }
            internal string SeverityName { get { return SeverityNameOf(Severity); } }
            internal string SteamText
            {
                get { return string.IsNullOrEmpty(SteamId) ? "未记录" : SteamId; }
            }
            internal string CountText
            {
                get { return Count > 0 ? ("本机判定 " + Count + " 次") : "本机判定次数未记录"; }
            }
        }

        const int MaxEntries = 512;
        static readonly List<Entry> Items = new List<Entry>();
        static string _file = "";
        static bool _dirty;
        static float _saveAt;

        internal static void Boot(string configDir)
        {
            Items.Clear();
            _dirty = false;
            try
            {
                string dir = !string.IsNullOrEmpty(configDir)
                    ? configDir : Path.Combine(Application.persistentDataPath, "wce.hardban");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                _file = Path.Combine(dir, "violations.txt");
                Load();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 违规台账初始化失败：" + e.Message);
            }
        }

        static string Clean(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            return value.Trim().Replace('|', ' ').Replace('\t', ' ')
                .Replace('\r', ' ').Replace('\n', ' ');
        }

        static bool Same(string a, string b)
        {
            return !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b)
                && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        static Entry Find(string pid, string sid, string name)
        {
            // Steam 身份明确时排除其他账号。名字仅检索完全没有身份的旧条目。
            if (!string.IsNullOrEmpty(sid))
                foreach (var e in Items) if (Same(e.SteamId, sid)) return e;
            if (!string.IsNullOrEmpty(pid))
            {
                Entry candidate = null;
                foreach (var e in Items)
                {
                    if (!Same(e.Pid, pid)) continue;
                    if (!string.IsNullOrEmpty(sid) && !string.IsNullOrEmpty(e.SteamId)) continue;
                    if (candidate != null) return null;
                    candidate = e;
                }
                return candidate;
            }
            if (!string.IsNullOrEmpty(sid) || string.IsNullOrEmpty(name)) return null;
            foreach (var e in Items)
                if (string.IsNullOrEmpty(e.Pid) && string.IsNullOrEmpty(e.SteamId) && Same(e.Name, name))
                    return e;
            return null;
        }

        static void FillIdentity(Entry e, string pid, string sid, string name)
        {
            bool changed = false;
            if (string.IsNullOrEmpty(e.Pid) && !string.IsNullOrEmpty(pid)) { e.Pid = pid; changed = true; }
            if (string.IsNullOrEmpty(e.SteamId) && !string.IsNullOrEmpty(sid)) { e.SteamId = sid; changed = true; }
            if (!string.IsNullOrEmpty(name) && !Same(e.Name, name)) { e.Name = name; changed = true; }
            if (changed) MarkDirty();
        }

        static void MarkDirty()
        {
            if (!_dirty) _saveAt = Time.unscaledTime + 2f;
            _dirty = true;
        }

        /// <summary>确认封禁一次才计数。重复命中会增加次数，但只在两秒后合并写盘。</summary>
        internal static void Record(Unit unit, string pid, string sid, string name, string reason)
        {
            try
            {
                pid = Clean(pid);
                sid = Clean(sid);
                name = Clean(name);
                reason = Clean(reason);
                if (pid.Length == 0 && sid.Length == 0 && name.Length == 0) return;

                var e = Find(pid, sid, name);
                if (e == null)
                {
                    if (Items.Count >= MaxEntries) return;
                    e = new Entry();
                    Items.Add(e);
                }
                FillIdentity(e, pid, sid, name);
                if (reason.Length > 0) e.Reason = reason;
                if (e.Count < int.MaxValue) e.Count++;
                e.LastUnix = DateTimeOffset.Now.ToUnixTimeSeconds();
                MarkDirty();
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[HardBan] 记录违规次数失败：" + ex.Message);
            }
        }

        static bool LooksLikeId(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            Guid guid;
            if (Guid.TryParse(value, out guid)) return true;
            value = value.Trim();
            if (value.Length != 32) return false;
            foreach (char c in value)
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                    return false;
            return true;
        }

        internal static Entry ForUnit(Unit unit)
        {
            if (unit == null) return new Entry();
            string pid = Core.PlayerIdOf(unit);
            string sid = SteamId.Of(unit);
            string name = Core.NameOf(unit);
            var e = Find(pid, sid, name);
            if (e != null) return e;
            string reason = Core.NoteOf(pid);
            if (pid.Length == 0 && string.IsNullOrEmpty(reason)) reason = Core.NoteOf(name);
            if (string.IsNullOrEmpty(reason)) reason = Core.ReasonOf(unit.UID);
            return new Entry { Pid = pid, SteamId = sid, Name = name, Reason = Clean(reason) };
        }

        internal static Entry ForKey(string key)
        {
            key = Clean(key);
            string pid = LooksLikeId(key) ? key : "";
            string name = pid.Length == 0 ? key : "";
            var e = Find(pid, "", name);
            if (e != null) return e;
            return new Entry
            {
                Pid = pid,
                Name = name,
                Reason = Core.NoteOf(key)
            };
        }

        internal static int Compare(Entry a, Entry b)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (a == null) return 1;
            if (b == null) return -1;
            int c = b.Severity.CompareTo(a.Severity);
            if (c != 0) return c;
            c = b.Count.CompareTo(a.Count);
            if (c != 0) return c;
            c = b.LastUnix.CompareTo(a.LastUnix);
            if (c != 0) return c;
            c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;
            return string.Compare(a.Pid, b.Pid, StringComparison.OrdinalIgnoreCase);
        }

        static readonly string[] Level4 = { "炸房", "销毁", "破损包", "未知消息", "刷包", "伪造课堂", "状态冒用", "生成 NPC", "生成NPC", "生成玩家" };
        static readonly string[] Level3 = { "刷物", "凭空生成", "冒用", "替别人", "远程松绑", "传送包", "挂载点", "强制上跳", "定身", "压扁", "黑板", "粉笔", "动画", "全局" };
        static readonly string[] Level2 = { "超频", "超攻速", "移速", "飞行", "模型", "缩放", "声音", "泡泡", "眩晕", "电击", "脱离卡死", "位置跳变", "特效" };

        internal static int SeverityOf(string reason)
        {
            string s = reason ?? "";
            if (ContainsAny(s, Level4))
                return 4;
            if (ContainsAny(s, Level3))
                return 3;
            if (ContainsAny(s, Level2))
                return 2;
            return 1;
        }

        static bool ContainsAny(string text, params string[] words)
        {
            foreach (string word in words)
                if (text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        internal static string SeverityNameOf(int severity)
        {
            switch (severity)
            {
                case 4: return "严重";
                case 3: return "高";
                case 2: return "中";
                default: return "低";
            }
        }

        internal static void Tick()
        {
            if (!_dirty || Time.unscaledTime < _saveAt) return;
            Save();
        }

        static void Load()
        {
            if (string.IsNullOrEmpty(_file) || !File.Exists(_file)) return;
            foreach (string raw in File.ReadAllLines(_file))
            {
                var p = (raw ?? "").Split('|');
                if (p.Length < 5) continue;
                int count;
                long at;
                if (!int.TryParse(p[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out count)) count = 0;
                if (p.Length < 6 || !long.TryParse(p[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out at)) at = 0;
                var e = new Entry
                {
                    Pid = Clean(p[0]),
                    SteamId = Clean(p[1]),
                    Name = Clean(p[2]),
                    Reason = Clean(p[3]),
                    Count = Math.Max(0, count),
                    LastUnix = Math.Max(0L, at)
                };
                if (e.Pid.Length == 0 && e.SteamId.Length == 0 && e.Name.Length == 0) continue;
                if (Find(e.Pid, e.SteamId, e.Name) == null) Items.Add(e);
                if (Items.Count >= MaxEntries) break;
            }
        }

        internal static void Flush()
        {
            if (_dirty) Save();
        }

        static void Save()
        {
            try
            {
                if (string.IsNullOrEmpty(_file)) { _dirty = false; return; }
                var lines = new List<string>(Items.Count);
                foreach (var e in Items)
                    lines.Add(Clean(e.Pid) + "|" + Clean(e.SteamId) + "|" + Clean(e.Name) + "|"
                        + Clean(e.Reason) + "|" + e.Count.ToString(CultureInfo.InvariantCulture)
                        + "|" + e.LastUnix.ToString(CultureInfo.InvariantCulture));
                LocalFile.WriteAllLines(_file, lines);
                _dirty = false;
            }
            catch (Exception e)
            {
                _saveAt = Time.unscaledTime + 5f;
                Debug.LogWarning("[HardBan] 保存违规台账失败：" + e.Message);
            }
        }
    }
}
