using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Networking;

namespace WceHardBan
{
    /// <summary>
    /// 工坊热更新：开局 3 秒后先查一次，之后每 5 分钟查一次；进房、退房还会立刻补查。
    /// 发现新版直接自动下载并覆盖，然后弹一条提示。
    ///
    ///  - 普通版本：提示面板点一次「知道了」就关掉，本局不再出现。
    ///  - 强制版本：工坊描述或 force-update.txt 由发布者标记，自动下载后弹红框；
    ///    点掉只弹一次，不再按 30 秒重弹。
    ///
    /// 下载源是本机创意工坊缓存对应的游戏和条目目录。仅在维护者完成配置后检查。
    /// 由 Steam 客户端负责真正拉取；模组只把它拷进 Mods\WCE.HardBan 并提示重启。
    /// </summary>
    internal static class UpdateCheck
    {
        internal static readonly ulong WorkshopId = CommunityServices.WorkshopId;
        static string ApiUrl => CommunityServices.WorkshopApi;
        const string SeverityMark = "强制更新";
        const string ForceFile = "force-update.txt";   // 1.1.63：发布者主动放入内容目录的强制更新标记
        const float AutoInterval = 300f;  // 1.1.63：游戏内每 5 分钟检查一次（启动时另有一次强制检查）

        internal enum Stage
        {
            Idle,
            Checking,
            Downloaded,
            Forced,
            Failed
        }

        internal static Stage State = Stage.Idle;
        internal static string RemoteVersion = "";
        // 只在此次 Steam 条目响应通过应用、作者和条目核对后赋值。和本地缓存版本分离。
        internal static string PublishedVersion = "";
        internal static string LocalVersion = Entry.Version;
        internal static string Note = "";
        internal static float NextAuto;
        internal static int Checks;
        internal static bool Severe;
        internal static int Applied;
        internal static bool ManualCheck;

        internal static string LoadedDirectory;
        static int _queryId;
        static bool _checkedThisSession;
        static bool _hiddenForever;
        static float _resumeAt;
        static float _lastNudge = -999f;
        static string _failRemote = "";
        static int _failCount;

        // 1.1.45：更新提示去重 + Steam 断线静默
        static string _promptPath;
        static bool _promptLoaded;
        static readonly HashSet<string> _prompted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal static bool Visible
        {
            get
            {
                if (_hiddenForever || (State != Stage.Downloaded && State != Stage.Forced && State != Stage.Failed)) return false;
                return SteamOnline();
            }
        }

        /// <summary>1.1.45：Steam 是否在线（掉线时更新检查与提示全部静默）。</summary>
        internal static bool SteamOnline()
        {
            try { return Steamworks.SteamUser.BLoggedOn(); } catch { return false; }
        }

        static void LoadPrompted()
        {
            if (_promptLoaded) return;
            _promptLoaded = true;
            try
            {
                string dir = Shared.Dir;
                if (string.IsNullOrEmpty(dir)) return;
                _promptPath = Path.Combine(dir, "update-prompted.txt");
                if (File.Exists(_promptPath))
                    foreach (string l in File.ReadAllLines(_promptPath))
                        if (!string.IsNullOrWhiteSpace(l)) _prompted.Add(l.Trim());
            }
            catch { }
        }

        /// <summary>1.1.45：这一版是不是已经提示过一次了（同版本不再重复弹）。</summary>
        static bool Prompted(string ver)
        {
            LoadPrompted();
            return !string.IsNullOrEmpty(ver) && _prompted.Contains(ver);
        }

        static void MarkPrompted(string ver)
        {
            LoadPrompted();
            if (string.IsNullOrEmpty(ver) || _prompted.Contains(ver)) return;
            _prompted.Add(ver);
            try { if (_promptPath != null) File.AppendAllText(_promptPath, ver + Environment.NewLine); } catch { }
        }

        /// <summary>1.1.45：磁盘上真正装着哪一版（运行目录 mod.json，取不到再看本地 Mods）。</summary>
        static string DiskVersion() { return ReleaseFiles.Ready(ModDir()); }

        internal static void Tick()
        {
            if (!CommunityServices.CanUpdate) return;
            if (!Sw.UpdateCheck && State != Stage.Checking) return;

            if (!SteamOnline())
            {
                if (State != Stage.Idle)
                {
                    _queryId++;
                    State = Stage.Idle;
                    Note = "Steam 未连接，跳过更新检查（断线时不弹任何更新提示）";
                    LogDiag("Steam 未连接：跳过更新检查并关闭提示");
                }
                _hiddenForever = true;
                _checkedThisSession = false;
                NextAuto = Time.unscaledTime + 30f;
                Ui.ReleaseCursorIfIdle();
                return;
            }

            // 开局先查一次：不用等进房，加载完 8 秒就查，查到立刻下载
            if (!_checkedThisSession && Time.unscaledTime > 3f && Time.unscaledTime >= NextAuto)   // 1.1.63：启动后 3 秒必定先查一次
            {
                _checkedThisSession = true;
                Begin();
                return;
            }


            if (_checkedThisSession && (State == Stage.Idle || State == Stage.Failed) && Time.unscaledTime >= NextAuto)
            {
                if (State == Stage.Failed) State = Stage.Idle;   // 1.1.27：失败后按时重试，以前会卡在失败态不动
                Begin();
            }
        }

        internal static void Begin()
        {
            if (!CommunityServices.CanUpdate) { ManualCheck = false; Note = "社区版尚未配置工坊更新。"; return; }
            if (State == Stage.Checking)
            {
                ManualCheck = false;
                return;
            }
            bool manual = ManualCheck;
            ManualCheck = false;
            if (!SteamOnline()) { Note = "Steam 未连接，无法检查工坊版本"; return; }
            _checkedThisSession = true;
            NextAuto = Time.unscaledTime + AutoInterval;
            State = Stage.Checking;
            PublishedVersion = "";
            Note = "正在查询创意工坊版本…";
            Checks++;
            if (manual) Toasts.Notice("创意工坊更新", "正在检查工坊版本…本地 v" + Entry.Version);
            LogDiag("开始检查：运行目录=" + (ModDir() ?? "?") + "（" + RunningFrom + "），本地 v" + Entry.Version
                + (manual ? "（手动）" : ""));
            try
            {
                if (Driver.Instance != null) Driver.Instance.StartCoroutine(QueryChecked(manual, ++_queryId));
                else { State = Stage.Idle; Note = "无法发起查询（驱动未就绪）"; }
            }
            catch (Exception e)
            {
                State = Stage.Idle;
                Note = "查询发起失败：" + e.Message;
            }
        }

        /// <summary>1.1.61：进房、退房、开局时立刻补查一次；15 秒内只触发一次，避免刷接口。</summary>
        internal static void Nudge(string why)
        {
            if (!CommunityServices.CanUpdate) return;
            if (!Sw.UpdateCheck) return;
            if (!SteamOnline()) return;
            if (State == Stage.Checking || State == Stage.Downloaded || State == Stage.Forced) return;
            float now = Time.unscaledTime;
            if (now - _lastNudge < 15f) return;
            _lastNudge = now;
            _checkedThisSession = true;
            LogDiag("触发检查：" + why);
            ManualCheck = false;
            Begin();
        }

        internal static void HidePrompt()
        {
            _hiddenForever = true;
            _resumeAt = 0f;   // 1.1.64：强制更新也只弹一次，关掉后不再按 30 秒重弹
            Ui.ReleaseCursorIfIdle();
        }

        internal static void ShowPrompt()
        {
            _hiddenForever = false;
            _resumeAt = 0f;
        }

        internal static void Retry()
        {
            if (!CommunityServices.CanUpdate) return;
            if (State == Stage.Checking) { Note = "正在检查工坊版本，请稍候"; return; }
            _failCount = 0;
            _failRemote = "";
            State = Stage.Idle;
            NextAuto = 0f;
            _hiddenForever = false;
            ManualCheck = true;
            Begin();
        }

        // ---------------- 网络查询 ----------------

        static IEnumerator QueryChecked(bool manual, int id)
        {
            var request = Query(manual);
            try
            {
                while (id == _queryId)
                {
                    if ((!manual && !Sw.UpdateCheck) || !SteamOnline())
                    {
                        State = Stage.Idle;
                        Note = "更新检查已停止";
                        yield break;
                    }
                    try { if (!request.MoveNext()) yield break; }
                    catch (Exception e)
                    {
                        Note = "检查失败：" + e.Message;
                        LogDiag(Note);
                        yield break;
                    }
                    yield return request.Current;
                }
            }
            finally
            {
                (request as IDisposable)?.Dispose();
                if (id == _queryId && State == Stage.Checking) State = Stage.Idle;
            }
        }

        static IEnumerator Query(bool manual)
        {
            if (!CommunityServices.CanUpdate) yield break;
            string body = "itemcount=1&publishedfileids%5B0%5D=" + WorkshopId;
            string text = null;
            for (int attempt = 1; attempt <= 3 && string.IsNullOrEmpty(text); attempt++)
            {
                using (var req = new UnityWebRequest(ApiUrl, "POST"))
                {
                    req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                    req.downloadHandler = new DownloadHandlerBuffer();
                    req.SetRequestHeader("Content-Type", "application/x-www-form-urlencoded");
                    req.timeout = 12;
                    yield return req.SendWebRequest();
                    if (req.result == UnityWebRequest.Result.Success && req.downloadHandler != null)
                        text = req.downloadHandler.text;
                    else Note = "查询失败：" + req.error;
                }

                if (string.IsNullOrEmpty(text) && attempt < 3)
                {
                    Note = "查询失败（第 " + attempt + " 次），正在重试…";
                    yield return new WaitForSecondsRealtime(4f);
                }
            }

            string remote = null;
            string desc = null;
            if (!string.IsNullOrEmpty(text))
            {
                desc = ParseDescription(text);
                remote = ParseVersion(desc);
                if (!ReleaseFiles.VersionOk(remote)) remote = null;
                PublishedVersion = remote ?? "";
            }

            // 1.1.53：工坊描述有版本时以描述为准，描述没写才用本机缓存兜底。
            // 旧缓存只在本机比工坊还新时覆盖描述；缓存比工坊旧时绝不能拿缓存去压描述，
            // 否则新版本刚上传、Steam 还没下到缓存时会被误判成「已是最新」，自动弹窗和手动检查都不触发。
            string cacheVer = NewestCacheVersion();
            if (!string.IsNullOrEmpty(cacheVer))
            {
                if (string.IsNullOrEmpty(remote))
                {
                    remote = cacheVer;
                    Note = "工坊描述没有版本号，按本机缓存 mod.json v" + cacheVer + " 判断更新";
                    LogDiag("工坊描述没解析到版本号，改用缓存 mod.json v" + cacheVer + "；" + CacheSummary());
                }
                else if (Compare(cacheVer, remote) > 0)
                {
                    LogDiag("工坊描述 v" + remote + " 低于缓存 v" + cacheVer + "，按缓存版本判断");
                    remote = cacheVer;
                }
                else if (Compare(cacheVer, remote) < 0)
                {
                    LogDiag("工坊描述 v" + remote + " 高于缓存 v" + cacheVer + "，按工坊版本判断并等待 Steam 下载");
                }
            }

            if (string.IsNullOrEmpty(remote))
            {
                State = Stage.Idle;
                RemoteVersion = "";
                Note = string.IsNullOrEmpty(text)
                    ? "未收到工坊版本信息，且没有通过校验的缓存，稍后重试"
                    : "工坊说明中没有有效版本号，且没有通过校验的缓存，稍后重试";
                LogDiag(Note + "。缓存：" + CacheSummary());
                if (manual) Toasts.Notice("创意工坊更新", Note);
                yield break;
            }

            RemoteVersion = remote;
            LocalVersion = Entry.Version;
            bool severe = IsSevere(desc, remote) || ForceFileMatches(remote);   // 1.1.63：描述标记或发布者放的 force-update.txt
            Severe = severe;
            UnityEngine.Debug.Log("[HardBan] 热更新检查：本地 v" + LocalVersion + " / 工坊 v" + remote
                + (severe ? "（强制更新）" : ""));

            // 1.1.45：磁盘上装着的版本已经追平/超过工坊，就别再弹「有新版本」——重启前运行的还是旧 DLL
            // 1.1.65：但如果 Steam 已经把缓存覆盖成新版、当前进程还加载着旧版，必须仍然弹窗。
            // 之前只看磁盘版本，缓存被 Steam 先更新后就会误判「已是最新」，热更新弹窗直接消失。
            string disk = DiskVersion();
            if (!string.IsNullOrEmpty(disk) && Compare(disk, remote) >= 0)
            {
                if (Compare(remote, LocalVersion) <= 0)
                {
                    State = Stage.Idle;
                    Note = "已是最新（运行 v" + LocalVersion + "，磁盘 v" + disk + "）";
                    MarkPrompted(remote);
                    LogDiag("磁盘已是 v" + disk + " ≥ 工坊 v" + remote + "，且当前已在运行新版，不弹更新提示");
                    if (manual) Toasts.Notice("创意工坊更新", "已是最新：磁盘 v" + disk + "，工坊 v" + remote);
                }
                else
                {
                    RemoteVersion = remote = disk;
                    Applied++;
                    State = severe ? Stage.Forced : Stage.Downloaded;
                    ShowPrompt();
                    MarkPrompted(remote);
                    Note = "磁盘已更新到 v" + remote + "，当前运行 v" + LocalVersion + "，重启后生效";
                    LogDiag("磁盘已是 v" + disk + "，但当前运行 v" + LocalVersion
                        + "；仍弹更新提示，等待重启换 DLL");
                    if (IsHost())
                        Announce.Tip((severe ? "【强制更新】" : "") + "云端黑名单已更新至 v" + remote + "，房主重启后生效");
                }
                yield break;
            }

            if (Compare(remote, LocalVersion) <= 0)
            {
                State = Stage.Idle;
                Note = "已是最新（v" + LocalVersion + "）";
                MarkPrompted(remote);
                if (manual) Toasts.Notice("创意工坊更新", "已是最新 v" + LocalVersion);
                yield break;
            }

            // 发现新版：先让 Steam 真把这版拉下来（不等它自己排队），再覆盖本机文件
            if (!CacheReady())
            {
                Note = "正在让 Steam 下载新版 v" + remote + "…";
                if (manual) Toasts.Notice("创意工坊更新", "发现新版 v" + remote + "，正在让 Steam 下载…");
                LogDiag("发现新版 v" + remote + "（本地 v" + LocalVersion + "），当前缓存：" + CacheSummary());
                bool requested = SteamKick();

                float deadline = Time.unscaledTime + 600f;   // 1.1.31：最多等 10 分钟，中途每 45 秒再催一次
                float nextKick = Time.unscaledTime + 45f;
                float nextLog = Time.unscaledTime + 60f;
                while (requested && Time.unscaledTime < deadline && !CacheReady())
                {
                    if (Time.unscaledTime >= nextKick)
                    {
                        nextKick = Time.unscaledTime + 45f;
                        SteamKick();
                    }
                    if (Time.unscaledTime >= nextLog)
                    {
                        nextLog = Time.unscaledTime + 60f;
                        LogDiag("仍在等 Steam 下载，缓存：" + CacheSummary());
                    }
                    yield return new WaitForSecondsRealtime(3f);
                }
                LogDiag("等待结束：缓存就绪=" + CacheReady() + "，缓存：" + CacheSummary());
            }

            // 1.1.63：内容刚被 Steam 下载到缓存后，再认一次发布者放的强制更新标记。
            severe = severe || ForceFileMatches(remote);
            Severe = severe;

            if (!TryApply())
            {
                State = Stage.Failed;
                // 1.1.45：同版本只弹一次；Steam 掉线或已经提示过就保持静默
                bool popup = severe || (!Prompted(remote) && SteamOnline());
                if (popup) ShowPrompt();
                else _hiddenForever = true;
                MarkPrompted(remote);
                if (_failRemote != remote) { _failRemote = remote; _failCount = 0; }
                _failCount++;
                // 同一版连续失败 3 次就停手，别每 60 秒弹一次；手动点「立即重试」后会重新计数
                if (_failCount >= 3)
                {
                    NextAuto = Time.unscaledTime + 3600f;
                    Note += "（同一版已连续失败 " + _failCount + " 次，本局改为 1 小时后再试）";
                    LogDiag("连续失败 " + _failCount + " 次，降频到 1 小时；" + Note);
                }
                else NextAuto = Time.unscaledTime + AutoInterval;
                if (string.IsNullOrEmpty(Note)) Note = "替换文件失败，稍后自动重试";
                Note += "（诊断日志：Mods\\Config\\wce.hardban\\update-log.txt）";
                if (IsHost() && popup) Announce.Tip("云端黑名单有新版 v" + remote + "，自动下载失败，稍后重试");
                yield break;
            }

            remote = RemoteVersion;
            Applied++;
            State = severe ? Stage.Forced : Stage.Downloaded;
            ShowPrompt();
            MarkPrompted(remote);
            Note = "已自动下载 v" + remote + "，重启游戏后生效";
            LogDiag("已覆盖到 v" + remote + "（来源 " + CacheSummary() + "），等待重启生效");
            if (IsHost())
                Announce.Tip((severe ? "【强制更新】" : "") + "云端黑名单已自动更新至 v" + remote + "，房主重启后生效");
        }

        static string ParseDescription(string json)
        {
            if (!CommunityServices.CanUpdate) return null;
            try
            {
                var detail = JObject.Parse(json)["response"]?["publishedfiledetails"]?[0];
                if ((string)detail?["publishedfileid"] != WorkshopId.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    || (int?)detail?["result"] != 1 || (int?)detail?["consumer_app_id"] != 5175310
                    || !string.Equals((string)detail?["creator"], Shared.OwnerSteamId, StringComparison.Ordinal)
                    || (int?)detail?["banned"] == 1)
                    return null;
                return (string)detail["description"];
            }
            catch { return null; }
        }

        static string ParseVersion(string desc)
        {
            if (string.IsNullOrEmpty(desc)) return null;
            // 1.1.62：VDF 里的换行有时会被当成字面量 "\\n" 返回，先还原再解析，
            // 否则工坊描述明明有「版本：x.y.z」也会被判定成没版本号，只能退回缓存。
            desc = desc.Replace("\\r\\n", "\n").Replace("\\n", "\n").Replace("\\r", "\n");
            var m = Regex.Match(desc, "(?:版本|version)\\s*[:：]?\\s*v?(\\d+\\.\\d+\\.\\d+)", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value;
            var v = Regex.Match(desc, "\\b(\\d+)\\.(\\d+)\\.(\\d+)\\b");
            return v.Success ? v.Value : null;
        }

        /// <summary>
        /// 1.1.32：强制更新必须由发布者明确写「【强制更新 vX.Y.Z】」且版本号与本版一致，
        /// 描述里只是解释这四个字不算，避免每次更新都被当成强制。
        /// </summary>
        static bool IsSevere(string desc, string remote)
        {
            if (string.IsNullOrEmpty(desc) || string.IsNullOrEmpty(remote)) return false;
            var m = Regex.Match(desc, "【强制更新[^0-9]{0,8}(\\d+\\.\\d+\\.\\d+)】");
            return m.Success && string.Equals(m.Groups[1].Value, remote, StringComparison.Ordinal);
        }

        /// <summary>1.1.63：发布者主动发布强制更新时，把 force-update.txt 放进工坊内容目录；
        /// 内容里写目标版本（例如 1.1.63）即可，不需要在代码里硬编码。旧客户端仍靠描述首行的
        /// 【强制更新 vX.Y.Z】识别，所以发布时描述标记和这个文件建议同时保留。</summary>
        static bool ForceFileMatches(string remote)
        {
            if (string.IsNullOrEmpty(remote)) return false;
            try
            {
                string d = ModDir();
                if (d != null && MatchesForceFile(Path.Combine(d, ForceFile), remote)) return true;
                string l = LocalModDir();
                if (l != null && MatchesForceFile(Path.Combine(l, ForceFile), remote)) return true;
                foreach (string cache in CacheDirs())
                    if (MatchesForceFile(Path.Combine(cache, ForceFile), remote)) return true;
            }
            catch { }
            return false;
        }

        static bool MatchesForceFile(string file, string remote)
        {
            try
            {
                if (string.IsNullOrEmpty(file) || !File.Exists(file)) return false;
                foreach (string raw in File.ReadAllLines(file))
                {
                    string line = (raw ?? "").Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    if (string.Equals(line, remote, StringComparison.OrdinalIgnoreCase)) return true;
                    if (string.Equals(line.TrimStart('v', 'V'), remote, StringComparison.OrdinalIgnoreCase)) return true;
                    if (line.StartsWith("force", StringComparison.OrdinalIgnoreCase)
                        && Regex.IsMatch(line, "\\b" + Regex.Escape(remote) + "\\b"))
                        return true;
                }
            }
            catch { }
            return false;
        }
        internal static int Compare(string a, string b)
        {
            var pa = Split(a);
            var pb = Split(b);
            for (int i = 0; i < 3; i++)
            {
                int x = i < pa.Length ? pa[i] : 0;
                int y = i < pb.Length ? pb[i] : 0;
                if (x != y) return x > y ? 1 : -1;
            }
            return 0;
        }

        static int[] Split(string s)
        {
            var r = new int[3];
            if (string.IsNullOrEmpty(s)) return r;
            var parts = s.Split('.');
            for (int i = 0; i < 3 && i < parts.Length; i++)
            {
                int v;
                int.TryParse(parts[i], out v);
                r[i] = v;
            }
            return r;
        }

        // ---------------- 落盘 ----------------

        /// <summary>1.1.31：任意一份创意工坊缓存里已经拿到目标版本。</summary>
        static bool CacheReady()
        {
            return ReadyCache() != null;
        }

        /// <summary>1.1.31：不等 Steam 自己排队，直接用 SteamUGC 请求下载这一版，并记下状态。</summary>
        static bool SteamKick()
        {
            if (!CommunityServices.CanUpdate) return false;
            try
            {
                var id = new Steamworks.PublishedFileId_t(WorkshopId);
                uint st = Steamworks.SteamUGC.GetItemState(id);
                bool subscribed = (st & 1u) != 0;
                if (!subscribed) { LogDiag("未订阅，保留 Steam 的现有订阅设置"); return false; }
                bool ok = Steamworks.SteamUGC.DownloadItem(id, true);
                ulong got = 0, total = 0;
                try { Steamworks.SteamUGC.GetItemDownloadInfo(id, out got, out total); } catch { }
                LogDiag("请求 Steam 下载 " + WorkshopId + "：订阅=" + subscribed + " 状态=" + st
                    + " DownloadItem=" + ok + " 进度=" + got + "/" + total + "；缓存：" + CacheSummary());
                return ok;
            }
            catch (Exception e)
            {
                LogDiag("请求 Steam 下载失败：" + e.Message);
                return false;
            }
        }

        static bool TryApply()
        {
            if (!CommunityServices.CanUpdate) return false;
            try
            {
                string modDir = ModDir();
                string cache = ReadyCache();
                string version = ReleaseFiles.Ready(cache);
                if (string.IsNullOrEmpty(modDir)) { Note = "取不到模组目录"; return false; }
                if (version == null || Compare(version, RemoteVersion) < 0 || Compare(version, Entry.Version) <= 0)
                {
                    Note = "尚未找到 v" + RemoteVersion + " 的完整工坊文件，请在 Steam 确认订阅及下载状态";
                    LogDiag(Note + "；" + CacheSummary());
                    return false;
                }
                if (RunningFrom == "创意工坊缓存" && ReleaseFiles.Ready(modDir) != version)
                {
                    Note = "请等待 Steam 在当前库完成更新";
                    return false;
                }
                var targets = new List<string> { modDir };
                string local = LocalModDir();
                if (!string.IsNullOrEmpty(local) && File.Exists(Path.Combine(local, "WCE.HardBan.dll"))
                    && ReadJsonVersion(Path.Combine(local, "mod.json")) != null) targets.Add(local);
                ReleaseFiles.Install(cache, version, targets);
                RemoteVersion = version;
                return true;
            }
            catch (Exception e)
            {
                Note = "更新未完成：" + e.Message;
                LogDiag(Note);
                return false;
            }
        }

        static bool IsHost()
        {
            try { return Mirror.NetworkServer.active; } catch { return false; }
        }

        static string ModDir()
        {
            try
            {
                if (!string.IsNullOrEmpty(LoadedDirectory)) return LoadedDirectory;
                string loc = typeof(UpdateCheck).Assembly.Location;
                if (!string.IsNullOrEmpty(loc)) return Path.GetDirectoryName(loc);
            }
            catch { }
            return null;
        }

        /// <summary>1.1.33：本地 Mods\WCE.HardBan 副本（配置目录往上两级再拼模组名）。</summary>
        static string LocalModDir()
        {
            try
            {
                string cfg = Shared.Dir;
                if (string.IsNullOrEmpty(cfg)) return null;
                var cfgDir = new DirectoryInfo(cfg);
                var mods = cfgDir.Parent != null ? cfgDir.Parent.Parent : null;
                if (mods == null) return null;
                return Path.Combine(mods.FullName, "WCE.HardBan");
            }
            catch { return null; }
        }

        /// <summary>1.1.33：当前这局是从哪个目录加载的，界面上直接标出来。</summary>
        internal static string RunningFrom
        {
            get
            {
                try
                {
                    string d = ModDir();
                    if (string.IsNullOrEmpty(d)) return "未知目录";
                    return d.IndexOf("workshop", StringComparison.OrdinalIgnoreCase) >= 0
                        ? "创意工坊缓存"
                        : "本地 Mods";
                }
                catch { return "未知目录"; }
            }
        }

        /// <summary>1.1.31：创意工坊缓存在本机可能有多个库（C 盘、D 盘各一个 steamapps），全部列出来。</summary>
        static List<string> _cacheDirs;

        static List<string> CacheDirs()
        {
            if (_cacheDirs != null) return _cacheDirs;
            var list = new List<string>();
            try
            {
                var roots = new List<string>();

                string steamapps = null;
                var d = new DirectoryInfo(Application.dataPath);
                while (d != null && !string.Equals(d.Name, "steamapps", StringComparison.OrdinalIgnoreCase)) d = d.Parent;
                if (d != null) steamapps = d.FullName;
                if (steamapps != null) roots.Add(steamapps);

                // libraryfolders.vdf 里登记的其他 Steam 库：主 Steam 目录和游戏所在 steamapps 都看一遍
                var vdfs = new List<string>();
                if (steamapps != null) vdfs.Add(Path.Combine(steamapps, "libraryfolders.vdf"));
                try
                {
                    foreach (var drive in new[] { "C", "D", "E", "F", "G" })
                    {
                        vdfs.Add(drive + ":\\Program Files (x86)\\Steam\\steamapps\\libraryfolders.vdf");
                        vdfs.Add(drive + ":\\Steam\\steamapps\\libraryfolders.vdf");
                    }
                }
                catch { }

                foreach (var vdf in vdfs)
                {
                    try
                    {
                        if (!File.Exists(vdf)) continue;
                        string txt = File.ReadAllText(vdf);
                        foreach (Match m in Regex.Matches(txt, "\"path\"\\s*\"([^\"]+)\""))
                        {
                            string p = m.Groups[1].Value.Replace("\\\\", "\\");
                            string sa = Path.Combine(p, "steamapps");
                            if (Directory.Exists(sa) && !roots.Contains(sa)) roots.Add(sa);
                        }
                    }
                    catch { }
                }

                foreach (var sa in roots)
                {
                    string w = Path.Combine(sa, "workshop", "content", "5175310", WorkshopId.ToString());
                    if (!list.Contains(w)) list.Add(w);
                }
            }
            catch { }
            _cacheDirs = list;
            return list;
        }

        /// <summary>哪份缓存里的 mod.json 版本 >= 目标版本；没有就返回 null。</summary>
        static string ReadyCache()
        {
            string best = null, version = null;
            foreach (var cache in CacheDirs())
            {
                string v = ReleaseFiles.Ready(cache);
                if (v == null || Compare(v, RemoteVersion) < 0 || (version != null && Compare(v, version) <= 0)) continue;
                best = cache;
                version = v;
            }
            return best;
        }

        static string NewestCacheVersion()
        {
            string best = null;
            foreach (var cache in CacheDirs())
            {
                string version = ReleaseFiles.Ready(cache);
                if (version != null && (best == null || Compare(version, best) > 0)) best = version;
            }
            return best;
        }

        static string CacheSummary()
        {
            try
            {
                var sb = new StringBuilder();
                foreach (var cache in CacheDirs())
                {
                    string v = ReadJsonVersion(Path.Combine(cache, "mod.json"));
                    bool dll = File.Exists(Path.Combine(cache, "WCE.HardBan.dll"));
                    bool ready = dll && ReleaseFiles.Ready(cache) != null;
                    if (sb.Length > 0) sb.Append("；");
                    sb.Append(cache).Append(" → v").Append(string.IsNullOrEmpty(v) ? "?" : v).Append(ready ? "（已校验）" : dll ? "（旧版或版本不符，不自动安装）" : "（无 DLL）");
                }
                return sb.Length == 0 ? "没有找到任何创意工坊缓存目录" : sb.ToString();
            }
            catch (Exception e) { return "读缓存失败：" + e.Message; }
        }

        /// <summary>1.1.31：热更新诊断日志，写到配置目录 update-log.txt，超过 64KB 自动重来。</summary>
        static void LogDiag(string msg)
        {
            UnityEngine.Debug.Log("[HardBan] 热更新：" + msg);
            try
            {
                string dir = Shared.Dir;
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                string f = Path.Combine(dir, "update-log.txt");
                var fi = new FileInfo(f);
                if (fi.Exists && fi.Length > 64 * 1024) fi.Delete();
                File.AppendAllText(f, DateTime.Now.ToString("MM-dd HH:mm:ss") + "  " + msg + "\r\n", Encoding.UTF8);
            }
            catch { }
        }


        static string ReadJsonVersion(string path) { return ReleaseFiles.ManifestVersion(path); }

        internal static void Draw()
        {
            if (!Visible) { Ui.ReleaseCursorIfIdle(); return; }
            PaperTheme.Ensure();
            Ui.HoldCursor();

            var oldMatrix = GUI.matrix;
            var oldColor = GUI.color;
            float scale = Mathf.Clamp(Mathf.Min(Screen.width / 1920f, Screen.height / 1080f), 0.5f, 1.5f);
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));

            float cw = Screen.width / scale;
            float ch = Screen.height / scale;

            GUI.color = new Color(0f, 0f, 0f, 0.45f);
            GUI.DrawTexture(new Rect(0f, 0f, cw, ch), Texture2D.whiteTexture, ScaleMode.StretchToFill);
            GUI.color = Color.white;

            float w = Mathf.Min(600f, cw - 40f);
            float h = 300f;
            var box = new Rect((cw - w) / 2f, (ch - h) / 2f, w, h);
            GUI.Box(new Rect(box.x + 4f, box.y + 6f, box.width, box.height), "", PaperTheme.Shadow);
            GUI.Box(box, "", PaperTheme.Window);

            bool forced = State == Stage.Forced;
            string title;
            string modName = "云端黑名单";
            if (forced) title = modName + " 强制更新：已自动下载 v" + RemoteVersion;
            else if (State == Stage.Failed) title = modName + " 自动更新失败";
            else title = modName + " 已自动更新到 v" + RemoteVersion;

            GUI.Label(new Rect(box.x + 18f, box.y + 14f, w - 36f, 28f), title,
                forced ? PaperTheme.LockTitle : PaperTheme.Header);

            GUI.Label(new Rect(box.x + 18f, box.y + 50f, w - 36f, 22f),
                "正在运行 v" + LocalVersion + "   →   工坊 v" + (string.IsNullOrEmpty(RemoteVersion) ? "?" : RemoteVersion),
                PaperTheme.Label);

            string body;
            if (forced)
                body = "此版本标记为强制更新：修复了可被利用的严重问题。新文件已经自动下载并替换，"
                     + "但当前进程加载的仍是旧版；请退出游戏重新打开，重启后才会生效。关闭后不会重复弹出。";
            else if (State == Stage.Failed)
                body = (string.IsNullOrEmpty(Note) ? "自动下载失败，稍后会自动重试。" : Note)
                     + "\n原因多半是 Steam 没把这版下载到缓存：可点「立即重试」再催一次，或回桌面确认 Steam 在线后再进游戏。";
            else
                body = "新文件已经自动下载并覆盖到 Mods 目录。当前这一局用的还是旧版，退出重开游戏就换上新版；"
                     + "不重启也不影响本局，但新功能要重启后才有。";

            GUI.Label(new Rect(box.x + 18f, box.y + 78f, w - 36f, 120f), body, PaperTheme.Label);

            float by = box.yMax - 46f;
            if (State == Stage.Failed)
            {
                if (GUI.Button(new Rect(box.xMax - 372f, by, 110f, 32f), "立即重试", PaperTheme.BtnOrange))
                    Retry();
                if (GUI.Button(new Rect(box.xMax - 254f, by, 110f, 32f), "强制重新下载", PaperTheme.Btn))
                {
                    _cacheDirs = null;
                    SteamKick();
                    Retry();
                }
                if (GUI.Button(new Rect(box.xMax - 136f, by, 110f, 32f), "关闭", PaperTheme.Btn))
                    HidePrompt();
            }
            else
            {
                if (GUI.Button(new Rect(box.xMax - 142f, by, 110f, 32f),
                    forced ? "我知道了" : "知道了", forced ? PaperTheme.BtnDanger : PaperTheme.BtnGreen))
                    HidePrompt();
                GUI.Label(new Rect(box.x + 18f, by + 6f, 300f, 22f),
                    forced ? "强制更新：只提示一次，重启后消失" : "重启前不影响当前对局", PaperTheme.MutedLabel);
            }

            GUI.matrix = oldMatrix;
            GUI.color = oldColor;
        }
    }
}
