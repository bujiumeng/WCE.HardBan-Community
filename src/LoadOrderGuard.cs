using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using Newtonsoft.Json.Linq;

namespace WceHardBan
{
    /// <summary>
    /// 1.1.29：只要本模组被加载（enabled=true），就把自己在 Mods\load-order.json 的
    /// mods 数组里挪到第一位（游戏内的优先级 1）。
    ///
    /// 只动顺序：每个对象的 enabled 字段一个字符都不改，别的模组之间的相对顺序也不变。
    /// 游戏退出时会按内存里的顺序回写这个文件，所以启动时改一次、运行中每 60 秒对一次、
    /// 退出前再补写一次；写入前备份成 load-order.json.bak-loadorder。
    /// </summary>
    internal static class LoadOrderGuard
    {
        const string ModId = "wce.hardban";
        const string MainFile = "load-order.json";
        const string BakFile = "load-order.json.bak-loadorder";

        static string _dir;
        static float _next;
        static bool _bakDone;
        static bool _told;

        internal static void Boot(string configDir)
        {
            _dir = ResolveModsDir(configDir);
            try { Apply(true); }
            catch (Exception e) { Log("加载顺序读取失败，保留原文件：" + e.Message); }
            Application.quitting += delegate { try { Apply(false); } catch { } };
        }

        internal static void Tick()
        {
            if (string.IsNullOrEmpty(_dir)) return;
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 60f;
            try { Apply(false); }
            catch (Exception e) { Log("顺序检查失败：" + e.Message); }
        }

        static string ResolveModsDir(string configDir)
        {
            try
            {
                if (!string.IsNullOrEmpty(configDir))
                {
                    // ...\Mods\Config\wce.hardban → ...\Mods
                    var cfg = new DirectoryInfo(configDir);
                    if (cfg.Parent != null && cfg.Parent.Parent != null
                        && File.Exists(Path.Combine(cfg.Parent.Parent.FullName, MainFile)))
                        return cfg.Parent.Parent.FullName;
                }
            }
            catch { }

            try
            {
                var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
                for (int i = 0; i < 6 && d != null; i++, d = d.Parent)
                {
                    string p = Path.Combine(d.FullName, "Mods", MainFile);
                    if (File.Exists(p)) return Path.Combine(d.FullName, "Mods");
                }
            }
            catch { }
            return null;
        }

        static void Apply(bool forceLog)
        {
            if (string.IsNullOrEmpty(_dir)) return;
            string path = Path.Combine(_dir, MainFile);
            if (!File.Exists(path)) return;

            string text = File.ReadAllText(path, Encoding.UTF8);
            int arrOpen, arrClose;
            if (!FindModsArray(text, out arrOpen, out arrClose)) return;

            var objs = SplitObjects(text, arrOpen, arrClose);
            if (objs.Count < 2) return;
            // 旧解析器只负责保留原始对象文本。结构或数量不确定时不改用户文件。
            var json = JObject.Parse(text);
            var mods = json["mods"] as JArray;
            if (mods == null || mods.Count != objs.Count) return;
            for (int i = 0; i < mods.Count; i++)
                if (!(mods[i] is JObject) || !JToken.DeepEquals(mods[i], JObject.Parse(objs[i]))) return;

            int me = -1;
            for (int i = 0; i < objs.Count; i++)
            {
                if (mods[i]["enabled"]?.Type != JTokenType.Boolean || !(bool)mods[i]["enabled"]) continue;
                if (!string.Equals((string)mods[i]["id"], ModId, StringComparison.OrdinalIgnoreCase)) continue;
                if (me >= 0) return; // 两份同时启用时不能猜实际加载的是哪一份。
                me = i;
            }
            if (me < 0) return;                         // 本模组没启用，不碰顺序

            // 只挪动自己，保留所有其他条目的相对顺序（包括已关闭的来源）。
            int target = 0;
            var order = new List<string>(objs);
            order.RemoveAt(me);
            for (int i = 0; i < order.Count; i++)
            {
                var obj = JObject.Parse(order[i]);
                if (obj["enabled"]?.Type != JTokenType.Boolean || !(bool)obj["enabled"]) continue;
                if (SelfTop(order[i])) target = i + 1;
            }
            if (me == target) return;
            order.Insert(target, objs[me]);
            var self = mods[me];
            mods.RemoveAt(me);
            mods.Insert(target, self);

            var sb = new StringBuilder();
            sb.Append("[\n");
            for (int i = 0; i < order.Count; i++)
            {
                if (i > 0) sb.Append(",\n");
                sb.Append(Indent(order[i]));
            }
            sb.Append("\n    ]");

            string rebuilt = text.Substring(0, arrOpen) + sb.ToString() + text.Substring(arrClose + 1);

            // 校验：对象数量必须一致，目标位置必须是本模组，否则宁可不写
            if (!JToken.DeepEquals(json, JObject.Parse(rebuilt)))
            { Log("顺序：原有字段不一致，取消写入"); return; }

            if (!_bakDone && !File.Exists(Path.Combine(_dir, BakFile)))
            {
                File.Copy(path, Path.Combine(_dir, BakFile), false);
            }
            _bakDone = true;

            // 玩家可能恰好在保存加载顺序，留到下一轮重新读取。
            if (!string.Equals(File.ReadAllText(path), text, StringComparison.Ordinal)) return;
            LocalFile.WriteAllText(path, rebuilt);

            if (!_told || forceLog)
            {
                _told = true;
                Log(target == 0
                    ? "顺序：已置顶（原第 " + (me + 1) + " 位，共 " + objs.Count + " 个模组，enabled 未改动）"
                    : "顺序：已放到声明优先加载的模组之后，占第 " + (target + 1) + " 位，其他条目不变");
            }
        }

        /// <summary>对方模组是否自己声明了最高优先级。只认明确字段或描述里的明确说法。</summary>
        static bool SelfTop(string obj)
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(obj,
                "\"(?:priority|loadPriority|loadOrderPriority)\"\\s*:\\s*(?:\"?(?:highest|top|max|first)\"?|(?:[1-9][0-9]{2,}))",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return true;

            try
            {
                string manifest = ManifestPath(obj);
                if (string.IsNullOrEmpty(manifest) || !File.Exists(manifest)) return false;
                string text = File.ReadAllText(manifest, Encoding.UTF8);
                if (System.Text.RegularExpressions.Regex.IsMatch(text,
                    "\"(?:priority|loadPriority|loadOrderPriority)\"\\s*:\\s*(?:\"?(?:highest|top|max|first)\"?|(?:[1-9][0-9]{2,}))",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    return true;
                return text.IndexOf("自动置顶", StringComparison.Ordinal) >= 0
                    || text.IndexOf("最高优先级", StringComparison.Ordinal) >= 0
                    || text.IndexOf("优先加载", StringComparison.Ordinal) >= 0;
            }
            catch { return false; }
        }

        static string ManifestPath(string obj)
        {
            string gameRoot = null;
            try { gameRoot = Path.GetDirectoryName(Application.dataPath); } catch { }
            if (string.IsNullOrEmpty(gameRoot)) gameRoot = Path.GetFullPath(Path.Combine(_dir, "..", ".."));

            string key = null;
            var km = System.Text.RegularExpressions.Regex.Match(obj, "\"packageKey\"\\s*:\\s*\"([^\"]*)\"");
            if (km.Success) key = km.Groups[1].Value;

            if (!string.IsNullOrEmpty(key) && key.StartsWith("local:", StringComparison.OrdinalIgnoreCase))
            {
                int at = key.LastIndexOf(':');
                string folder = at >= 0 ? key.Substring(at + 1) : "";
                if (folder.Length > 0 && folder != "." && folder != ".."
                    && folder.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                    return Path.Combine(gameRoot, "Mods", folder, "mod.json");
                return null;
            }

            string id = null;
            if (!string.IsNullOrEmpty(key) && key.StartsWith("workshop:", StringComparison.OrdinalIgnoreCase))
                id = key.Substring("workshop:".Length);
            if (string.IsNullOrEmpty(id))
            {
                var wm = System.Text.RegularExpressions.Regex.Match(obj, "\"workshopId\"\\s*:\\s*([0-9]+)");
                if (wm.Success) id = wm.Groups[1].Value;
            }
            if (!ulong.TryParse(id, out ulong workshopId) || workshopId == 0) return null;
            id = workshopId.ToString(System.Globalization.CultureInfo.InvariantCulture);

            try
            {
                string steamapps = Path.GetFullPath(Path.Combine(gameRoot, "..", ".."));
                return Path.Combine(steamapps, "workshop", "content", "5175310", id, "mod.json");
            }
            catch { return null; }
        }

        static bool FindModsArray(string text, out int open, out int close)
        {
            open = -1; close = -1;
            int k = text.IndexOf("\"mods\"", StringComparison.Ordinal);
            if (k < 0) return false;
            open = text.IndexOf('[', k);
            if (open < 0) return false;

            int depth = 0;
            bool str = false;
            for (int i = open; i < text.Length; i++)
            {
                char c = text[i];
                if (str)
                {
                    if (c == '\\') { i++; continue; }
                    if (c == '"') str = false;
                    continue;
                }
                if (c == '"') { str = true; continue; }
                if (c == '[') depth++;
                else if (c == ']')
                {
                    depth--;
                    if (depth == 0) { close = i; return true; }
                }
            }
            return false;
        }

        /// <summary>把数组里的顶层对象按原文字切出来，一个字符都不改。</summary>
        static List<string> SplitObjects(string text, int open, int close)
        {
            var list = new List<string>();
            int depth = 0, start = -1;
            bool str = false;
            for (int i = open + 1; i < close; i++)
            {
                char c = text[i];
                if (str)
                {
                    if (c == '\\') { i++; continue; }
                    if (c == '"') str = false;
                    continue;
                }
                if (c == '"') { str = true; continue; }
                if (c == '{')
                {
                    if (depth == 0) start = i;
                    depth++;
                }
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0 && start >= 0)
                    {
                        list.Add(text.Substring(start, i - start + 1));
                        start = -1;
                    }
                }
            }
            return list;
        }

        /// <summary>统一成 8 空格基准缩进，避免原文件里的空白把新数组带歪。</summary>
        static string Indent(string obj)
        {
            string[] lines = obj.Replace("\r\n", "\n").Split('\n');
            int strip = int.MaxValue;
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].Trim().Length == 0) continue;
                int n = 0;
                while (n < lines[i].Length && lines[i][n] == ' ') n++;
                if (n < strip) strip = n;
            }
            if (strip == int.MaxValue) strip = 0;

            var sb = new StringBuilder();
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (i > 0)
                {
                    if (line.Length >= strip) line = line.Substring(strip);
                    else line = line.TrimStart();
                    if (line.Trim().Length == 0) { continue; }
                    sb.Append('\n').Append("        ").Append(line);
                }
                else sb.Append("        ").Append(line.TrimStart());
            }
            return sb.ToString();
        }

        static void Log(string msg)
        {
            Debug.Log("[HardBan] " + msg);
        }
    }
}
