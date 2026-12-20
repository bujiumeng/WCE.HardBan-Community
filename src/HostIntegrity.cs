using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 房主端完整性检查。
    ///
    /// 只认 WCE 专属特征，不把普通 BepInEx / 其它 Mod 当成外挂。
    /// 首次检查在主线程同步完成，后续每 5 秒的进程模块和文件扫描放到线程池；
    /// Unity API、结果发布和日志始终留在主线程，避免周期性长帧。
    /// 命中后只锁 HardBan 自身，不主动结束游戏或踢人。
    /// </summary>
    internal static class HostIntegrity
    {
        const float RecheckSeconds = 5f;
        const int LogTailBytes = 256 * 1024;

        static readonly object ResultSync = new object();
        static float _nextCheck;
        static volatile bool _bad;
        static string _why = "";
        static bool _initialized;
        static int _scanRunning;
        static bool _hasResult;
        static bool _resultBad;
        static string _resultWhy = "";

        internal static bool Compromised
        {
            get { Ensure(); return _bad; }
        }

        internal static string Reason
        {
            get { Ensure(); return _why; }
        }

        static void Ensure()
        {
            // 工作线程只写待发布结果；这里由 Unity 主线程读取并记日志。
            ApplyResult();

            float now = Time.unscaledTime;
            if (now < _nextCheck) return;
            _nextCheck = now + RecheckSeconds;

            // Application.dataPath 是 Unity API，不能在线程池读取。
            string root = GameRoot();
            if (!_initialized)
            {
                // 第一次必须马上得到结果，不能在扫描完成前把房主权限放开。
                _initialized = true;
                bool bad;
                string why;
                Scan(root, out bad, out why);
                SetResult(bad, why);
                ApplyResult();
                return;
            }

            if (Interlocked.CompareExchange(ref _scanRunning, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    bool bad;
                    string why;
                    Scan(root, out bad, out why);
                    SetResult(bad, why);
                }
                catch (Exception e)
                {
                    // 检查失败保持旧版的 fail-open 行为，不能因此误锁正常房主。
                    SetResult(false, "完整性检查异常：" + e.GetType().Name);
                }
                finally
                {
                    Interlocked.Exchange(ref _scanRunning, 0);
                }
            });
        }

        static void SetResult(bool bad, string why)
        {
            lock (ResultSync)
            {
                _resultBad = bad;
                _resultWhy = why ?? "";
                _hasResult = true;
            }
        }

        static void ApplyResult()
        {
            bool bad;
            string why;
            lock (ResultSync)
            {
                if (!_hasResult) return;
                _hasResult = false;
                bad = _resultBad;
                why = _resultWhy;
            }

            bool wasBad = _bad;
            string wasWhy = _why;
            _bad = bad;
            _why = why;

            if (wasBad == bad && (!wasBad || string.Equals(wasWhy, why, StringComparison.Ordinal))) return;
            if (bad)
                UnityEngine.Debug.LogWarning("[HardBan] 房主端完整性锁定：" + why);
            else if (wasBad)
                UnityEngine.Debug.Log("[HardBan] 房主端完整性恢复：未再检测到 WCE");
        }

        // 不在此函数调用 Unity API 或 Debug.Log；它会在线程池执行。
        static void Scan(string root, out bool bad, out string why)
        {
            bad = false;
            why = "";
            try
            {
                if (string.IsNullOrEmpty(root))
                {
                    why = "无法定位游戏根目录";
                    return;
                }

                bool wceModule = false;
                bool rootWinhttp = FileExists(root, "WINHTTP.dll");

                try
                {
                    ProcessModuleCollection modules = Process.GetCurrentProcess().Modules;
                    for (int i = 0; i < modules.Count; i++)
                    {
                        ProcessModule m = modules[i];
                        string name = SafeName(m);
                        string path = SafePath(m);

                        if (string.Equals(name, "WorstClassEver.dll", StringComparison.OrdinalIgnoreCase))
                            wceModule = true;

                        if (string.Equals(name, "WINHTTP.dll", StringComparison.OrdinalIgnoreCase)
                            && IsUnderRoot(path, root))
                            rootWinhttp = true;
                    }
                }
                catch { }

                bool pluginFile = FileExists(root, "BepInEx\\plugins\\WorstClassEverModLoader\\WorstClassEver.dll");
                bool packageFile = FileExists(root, "WCE_PACKAGE.txt");

                if (wceModule)
                {
                    bad = true;
                    why = "当前游戏进程已加载 WorstClassEver.dll";
                }
                else if (pluginFile && rootWinhttp)
                {
                    bad = true;
                    why = "BepInEx 已加载 WCE 插件 WorstClassEver.dll";
                }
                else if (packageFile && rootWinhttp && LogHasWceCore(root))
                {
                    bad = true;
                    why = "BepInEx 日志显示 WCE 核心已加载";
                }
                else if (packageFile && rootWinhttp)
                {
                    bad = true;
                    why = "检测到 WCE 安装包 + BepInEx 代理";
                }
            }
            catch (Exception e)
            {
                bad = false;
                why = "完整性检查异常：" + e.GetType().Name;
            }
        }

        static string GameRoot()
        {
            try
            {
                string data = Application.dataPath;
                if (string.IsNullOrEmpty(data)) return "";
                string root = Path.GetDirectoryName(data);
                if (string.IsNullOrEmpty(root)) return "";
                return root;
            }
            catch { return ""; }
        }

        static string SafeName(ProcessModule m)
        {
            try { return m.ModuleName ?? ""; } catch { return ""; }
        }

        static string SafePath(ProcessModule m)
        {
            try { return m.FileName ?? ""; } catch { return ""; }
        }

        static bool FileExists(string root, string rel)
        {
            try { return File.Exists(Path.Combine(root, rel)); } catch { return false; }
        }

        static bool IsUnderRoot(string path, string root)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return false;
                string fullPath = Path.GetFullPath(path);
                string fullRoot = Path.GetFullPath(root).TrimEnd('\\', '/');
                if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) return false;
                return fullPath.Length > fullRoot.Length
                    && (fullPath[fullRoot.Length] == '\\' || fullPath[fullRoot.Length] == '/');
            }
            catch { return false; }
        }

        static bool LogHasWceCore(string root)
        {
            try
            {
                string log = Path.Combine(root, "BepInEx\\LogOutput.log");
                if (!File.Exists(log)) return false;

                // 只读文件末尾；启动加载日志即使滚动了很大，也不应整份读进主线程/内存。
                using (var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long offset = Math.Max(0L, stream.Length - LogTailBytes);
                    stream.Seek(offset, SeekOrigin.Begin);
                    using (var reader = new StreamReader(stream))
                    {
                        string text = reader.ReadToEnd();
                        return text.IndexOf("Worst Class Ever core loader", StringComparison.OrdinalIgnoreCase) >= 0
                            || text.IndexOf("Core loaded; game-thread bootstrap", StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                }
            }
            catch { return false; }
        }
    }
}
