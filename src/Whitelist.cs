using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 白名单：持久化在 Mods\Config\wce.hardban\whitelist.txt。
    /// 新条目写服务端 PlayerID（GUID），改名/身份切换都不丢豁免；旧版名字条目继续兼容。
    /// 命中白名单的玩家豁免一切自动检测与拉回，手动拉黑、踢出同样被拦截，
    /// 只有先取消白名单才能执行处罚类操作。
    /// </summary>
    internal static class Whitelist
    {
        internal static readonly HashSet<string> Ids =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal static readonly HashSet<string> Names =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static string _file;

        internal static void Boot(string dir)
        {
            try
            {
                if (string.IsNullOrEmpty(dir)) return;
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                _file = Path.Combine(dir, "whitelist.txt");
                Load();
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 白名单初始化失败：" + e.Message); }
        }

        static void Load()
        {
            Ids.Clear();
            Names.Clear();
            if (!File.Exists(_file)) return;
            foreach (var raw in File.ReadAllLines(_file))
            {
                var n = (raw ?? "").Trim();
                if (n.Length == 0 || n.StartsWith("#")) continue;
                Guid g;
                if (Guid.TryParse(n, out g)) Ids.Add(n);
                else Names.Add(n);
            }
        }

        static void Save()
        {
            try
            {
                if (string.IsNullOrEmpty(_file)) return;
                var all = new List<string>();
                foreach (var pid in Ids) all.Add(LocalFile.OneLine(pid));
                foreach (var n in Names) all.Add(LocalFile.OneLine(n));
                LocalFile.WriteAllLines(_file, all);
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 白名单保存失败：" + e.Message); }
        }

        internal static bool ContainsName(string name)
        {
            return !string.IsNullOrEmpty(name) && Names.Contains(name.Trim());
        }

        internal static bool ContainsPid(string pid)
        {
            return !string.IsNullOrEmpty(pid) && Ids.Contains(pid.Trim());
        }

        internal static int Count { get { return Ids.Count + Names.Count; } }

        internal static bool Is(Unit u)
        {
            if (u == null) return false;
            string pid = Core.PlayerIdOf(u);
            if (pid.Length > 0 && Ids.Contains(pid)) return true;
            return ContainsName(Core.NameOf(u));
        }

        internal static void Add(Unit u)
        {
            if (u == null) return;
            string pid = Core.PlayerIdOf(u);
            string n = Core.NameOf(u);
            bool changed = false;
            if (pid.Length > 0)
            {
                if (Ids.Add(pid)) changed = true;
                if (n.Length > 0 && Names.Remove(n)) changed = true;
            }
            else if (n.Length > 0 && Names.Add(n.Trim())) changed = true;
            if (!changed) return;
            Save();
            Debug.Log("[HardBan] 已更新白名单，现有 " + Count + " 条");
        }

        internal static void Remove(Unit u)
        {
            if (u == null) return;
            string pid = Core.PlayerIdOf(u);
            string n = Core.NameOf(u);
            bool changed = false;
            if (pid.Length > 0 && Ids.Remove(pid)) changed = true;
            if (n.Length > 0 && Names.Remove(n.Trim())) changed = true;
            if (!changed) return;
            Save();
            Debug.Log("[HardBan] 已更新白名单，现有 " + Count + " 条");
        }

        internal static void RemoveName(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            string n = name.Trim();
            Guid g;
            bool ok = Guid.TryParse(n, out g) ? Ids.Remove(n) : Names.Remove(n);
            if (!ok) return;
            Save();
            Debug.Log("[HardBan] 已更新白名单，现有 " + Count + " 条");
        }

        internal static string[] Snapshot()
        {
            var set = new HashSet<string>(Ids, StringComparer.OrdinalIgnoreCase);
            foreach (var n in Names) set.Add(n);
            var arr = new string[set.Count];
            set.CopyTo(arr);
            Array.Sort(arr, StringComparer.OrdinalIgnoreCase);
            return arr;
        }
    }
}
