using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;

namespace WceHardBan
{
    // 工坊提供文件来源。这里只核对清单、程序集元数据与目标版本，不在游戏进程加载候选代码。
    internal static class ReleaseFiles
    {
        const string Dll = "WCE.HardBan.dll";
        const string Manifest = "mod.json";

        internal static bool VersionOk(string v)
        {
            return v != null && v.Length <= 17 && Version.TryParse(v, out var parsed)
                && parsed.Build >= 0 && parsed.Revision == -1 && parsed.ToString(3) == v
                && parsed.Major < 65535 && parsed.Minor < 65535 && parsed.Build < 65535;
        }

        internal static string ManifestVersion(string file)
        {
            try
            {
                var info = new FileInfo(file);
                if (!info.Exists || info.Length < 2 || info.Length > 1024 * 1024) return null;
                var j = JObject.Parse(File.ReadAllText(file));
                if ((string)j["id"] != "wce.hardban" || (string)j["assembly"] != Dll ||
                    (string)j["entryType"] != "WceHardBan.Entry" || (string)j["author"] != "久" ||
                    (int?)j["apiVersion"] != 1) return null;
                string version = (string)j["version"];
                return VersionOk(version) ? version : null;
            }
            catch { return null; }
        }

        internal static string Ready(string directory)
        {
            if (string.IsNullOrEmpty(directory)) return null;
            try
            {
                string version = ManifestVersion(Path.Combine(directory, Manifest));
                if (version == null) return null;
                string path = Path.Combine(directory, Dll);
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length < 1024 || fi.Length > 32 * 1024 * 1024) return null;
                var meta = AssemblyName.GetAssemblyName(path);
                return meta.Name == "WCE.HardBan" && meta.Version != null
                    && meta.Version.ToString(3) == version && meta.Version.Revision == 0 ? version : null;
            }
            catch { return null; }
        }

        sealed class Change
        {
            internal string Path, Previous;
        }

        internal static void Install(string source, string expected, IEnumerable<string> targets)
        {
            if (Ready(source) != expected || !VersionOk(expected)) throw new IOException("工坊文件不完整或版本不匹配");
            var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var changed = new List<Change>();
            var staging = new List<string>();
            bool keep = false;
            try
            {
                foreach (string raw in targets)
                {
                    if (string.IsNullOrEmpty(raw)) continue;
                    string target = Path.GetFullPath(raw).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (!dirs.Add(target)) continue;
                    if (Ready(target) == expected) continue;
                    if (string.Equals(Path.GetFullPath(source).TrimEnd('\\','/'), target, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("工坊文件正在变化");
                    string current = ManifestVersion(Path.Combine(target, Manifest));
                    if (current == null || new Version(current) > new Version(expected))
                        throw new IOException("目标不是本模组或目标版本更新");
                    string tmp = Path.Combine(target, ".hb-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(tmp);
                    staging.Add(tmp);
                    File.Copy(Path.Combine(source, Dll), Path.Combine(tmp, Dll));
                    File.Copy(Path.Combine(source, Manifest), Path.Combine(tmp, Manifest));
                    if (Ready(tmp) != expected) throw new IOException("工坊下载过程中版本已变化");
                    foreach (string file in new[] { Dll, Manifest })
                    {
                        string dest = Path.Combine(target, file);
                        string backup = Path.Combine(tmp, file + ".bak");
                        if (!File.Exists(dest)) throw new IOException("原安装文件缺失");
                        File.Replace(Path.Combine(tmp, file), dest, backup);
                        changed.Add(new Change { Path = dest, Previous = backup });
                    }
                    if (Ready(target) != expected) throw new IOException("安装后版本校验失败");
                }
                if (dirs.Count == 0) throw new IOException("未找到本地安装目录");
            }
            catch (Exception failure)
            {
                for (int i = changed.Count - 1; i >= 0; i--)
                {
                    var file = changed[i];
                    try { File.Replace(file.Previous, file.Path, null); }
                    catch { keep = true; }
                }
                if (keep) throw new IOException("自动回滚未完成，请保留安装目录中的 .hb- 备份", failure);
                throw;
            }
            finally
            {
                if (!keep)
                {
                    foreach (var dir in staging)
                    {
                        foreach (string file in new[] { Dll, Manifest, Dll + ".bak", Manifest + ".bak" })
                            try { File.Delete(Path.Combine(dir, file)); } catch { }
                        try { Directory.Delete(dir, false); } catch { }
                    }
                }
            }
        }
    }
}
