using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using Volatile = System.Threading.Volatile;

namespace WceHardBan
{
    /// <summary>
    /// 共享黑名单。按北京时间读取 reports/YYYYMMDD.txt，当天和之前两天分别缓存。
    /// 新自报采用 WCEHB|v3|sidHash|hostHash|unixTime|名字|原因，保留对 v1/v2 的兼容。
    /// 玩家和房主摘要是公开规则生成的标识，不能当作身份凭证。上传前由房主确认内容。
    /// 除本机已发布的记录外，普通记录需要三份时间有效、房主标识不同的确认。
    /// 本地忽略与存疑原因优先。旧自报和待上传记录按相同规则复核。
    /// </summary>
    internal static class Shared
    {
        // 1.1.51：这不是密钥，只是把 SteamID 别名化的公开盐（值保持不变，老条目的哈希才对得上）
        internal const string Key = "WCE.HARDBAN.SHARED.2026";
        // 仅接入维护者自己的公开举报通道。
        internal static string NtfyUrl => CommunityServices.ReportTopic;
        // 1.1.51：三个不同房主同时上报才算数（有人有两个号，2 家太容易凑）
        internal const int MinHosts = 3;
        // 作者标识只用于本机作者入口和工坊归属核验，不能作为网络身份凭据。
        internal static string OwnerSteamId => CommunityServices.AuthorSteamId;

        static bool _readEnabled = true;
        internal static bool ReadOn
        {
            get => CommunityServices.CanRead && _readEnabled;
            set => _readEnabled = value;
        }
        internal static bool ReportOn => CommunityServices.CanReport;

        internal static string Status = "未启动";

        // 1.1.48：上传进度（按钮置灰 + 「上传 N 条」逐条递减）
        internal static int BatchTotal, BatchDone;
        internal static bool Flushing { get { return _flushing; } }
        // 1.1.40：上一次上传结果（面板高亮显示）
        internal static string LastReport = "";
        internal static float LastReportAt;
        internal static int LastReportOk, LastReportFail, LastReportCount;
        internal static float LastPull;
        internal static int Pulls;
        internal static int NoSid;              // 拿不到 SteamID 而跳过的上报次数
        internal static int NoSteam;            // Steam 未登录/身份不可用而跳过的上报次数
        static bool _steamWarned;

        static bool SteamLoggedOn()
        {
            try { return Steamworks.SteamUser.BLoggedOn(); } catch { return false; }
        }

        // 本机已识别作者时，即使 Steam 暂时掉线也可显示入口。真正发送前还须在线复核。
        internal static bool OwnerLoggedIn()
        {
            try
            {
                ulong id = Steamworks.SteamUser.GetSteamID().m_SteamID;
                return id != 0UL && string.Equals(id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    OwnerSteamId, StringComparison.Ordinal);
            }
            catch { return false; }
        }

        static string OwnSteamId()
        {
            try
            {
                if (!SteamLoggedOn()) return "";
                return SteamId.FromKick(Steamworks.SteamUser.GetSteamID().m_SteamID.ToString());
            }
            catch { return ""; }
        }

        sealed class Ent
        {
            internal string Key;
            internal string Name = "";
            internal string Reason = "";
            internal long Last;
            internal bool Self;        // 1.1.12：这条是本房主自己报的，直接生效，不再等第二家确认
            internal readonly Dictionary<string, long> Hosts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        }

        static readonly Dictionary<string, Ent> _map = new Dictionary<string, Ent>(StringComparer.OrdinalIgnoreCase);

        // 1.1.62：本机忽略的共享条目。公开板不能删别人的数据，解除/豁免只在本机落盘。
        static readonly HashSet<string> _ignore = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal static int IgnoreCount { get { return _ignore.Count; } }

        static readonly Dictionary<string, string> _sidKeys = new Dictionary<string, string>();
        internal static void ClearSessionKeys() { _sidKeys.Clear(); }

        static int _pullGeneration;
        static bool _manualPull;
        static float _briefUntil;
        static int _ready, _held;
        internal static int HeldCount { get { RefreshBrief(); return _held; } }
        static float _nextPull;
        static float _forceAt = -60f;
        static bool _busy;

        internal static int Count { get { return _map.Count; } }

        internal static bool NeedsRoute { get { return ReadOn || _manualPull || _busy || _flushing; } }
        internal static string Interval { get { return "完整同步后 30 分钟，失败后 5 分钟"; } }

        /// <summary>界面上的「立即刷新」。</summary>
        internal static void ForcePull()
        {
            if (!CommunityServices.CanRead) { Status = "社区版尚未配置共享名单下载服务。"; return; }
            // 1.1.29：手动刷新加 60 秒冷却，避免连点把通道/仓库打到 403、429
            if (_busy) { Status = "正在下载共享名单，请稍候"; return; }
            float wait = 60f - (Time.unscaledTime - _forceAt);
            if (wait > 0f)
            {
                Status = "请在 " + Mathf.CeilToInt(wait) + " 秒后重试。每分钟可手动下载一次。";
                return;
            }
            _forceAt = Time.unscaledTime;
            _manualPull = true;
            _nextPull = 0f;
            Status = "正在下载共享名单…";
        }

        /// <summary>界面上的「清除已载入」：只清本机内存里已拉到的条目，不动本地名单，也不动公开板。</summary>
        internal static void Clear()
        {
            int n = BoardCount;
            _map.Clear();
            _pullGeneration++;
            _days.Clear();
            _manualPull = false;
            _forceAt = -60f;
            BoardCount = 0;
            // 1.1.51：本机发布过的条目不算「别人的」，清完立刻补回去
            ReapplyOwn(_map);
            _nextPull = Time.unscaledTime + 3600f;   // 一小时内不再自动拉，避免刚清完又被灌回来
            Status = "已清除 " + n + " 条公开板缓存。本机记录和公开板内容保持不变。自动下载暂停 1 小时，期间仍可点「立即下载」。";
            if (_ignore.Count > 0) Status += "本机忽略的 " + _ignore.Count + " 条记录不受影响。";
            LastPull = Time.unscaledTime;
            Debug.Log("[HardBan] 共享名单：" + Status);
        }

        internal static string Dir = "";

        internal static void Boot(string configDir)
        {
            try
            {
                if (!string.IsNullOrEmpty(configDir)) Dir = configDir;
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 共享名单读配置目录失败：" + e.Message); }

            if (!CommunityServices.CanRead && !ReportOn)
            {
                Status = "社区版仅使用本地名单。未配置共享服务，停用下载和上报。";
                return;
            }
            Status = ReportOn ? "点击「预览本批」核对内容，再点「确认上传」。" : "只读取共享名单，未配置上报通道。";
            Debug.Log("[HardBan] 共享名单：" + Status + "；身份键=SteamID64 哈希");
            _nextPull = 0f;
            // 1.1.73：先读忽略表，再读待上传队列，最后清掉「已解除但还排在队列里」的旧行。
            // 1.1.72 及以前只在解除时写 share-ignore，没有删 share-queue，导致解除后仍会补传。
            LoadIgnore();
            LoadQueue();
            LoadIds();
            LoadSent();
            LoadOwn();
            ReapplyOwn(_map);
            _briefUntil = 0f;
            DropIgnoredPending();
        }

        // ---------- 手动上传（1.1.23） ----------

        static readonly List<string> _pending = new List<string>();

        internal static int PendingCount { get { return _pending.Count; } }

        internal static int QueuedCount { get { return _pending.Count; } }

        internal static int LocalCount
        {
            get
            {
                int n = 0;
                try
                {
                    foreach (var raw in Core.LocalBanKeys())
                    {
                        string k = (raw ?? "").Trim();
                        if (IdLike(k)) n++;
                    }
                }
                catch { }
                return n;
            }
        }

        /// <summary>1.1.65：当前共享板解析到的不同玩家数（不含本机额外补回的 own）。</summary>
        internal static int BoardCount;

        /// <summary>1.1.65：当前内存里真正生效的条数（本机发布过的 + 3 个不同房主确认的）。</summary>
        internal static int EffectiveCount
        {
            get
            {
                int n = 0;
                foreach (var kv in _map) if (Effective(kv.Value)) n++;
                return n;
            }
        }

        // 1.1.26：本地名单里的人（可能早就不在房间里）也要能一起传上去。
        // _sidOf / _nameOf 是 pid → SteamID 哈希 / 名字 的落盘缓存，_sent 记录已经传过的键。
        static readonly Dictionary<string, string> _sidOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, string> _nameOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> _sent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // 已上传只按“本地日期”去重。云端 reports 每日换新，旧版永久 _sent 会把第二天的重传跳过。
        static readonly Dictionary<string, string> _sentDay = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // 1.1.51：本机亲自上传过的条目（键 → 名字/原因/时间）。只有这里面的条目可以「上传即生效」，
        // 因为这是本机文件，别人改不到；旧写法靠行里的 host 字段判断「是我传的」，那一行随时能伪造。
        sealed class OwnRec
        {
            internal string Name = "";
            internal string Reason = "";
            internal long Last;
        }

        static readonly Dictionary<string, OwnRec> _own = new Dictionary<string, OwnRec>(StringComparer.OrdinalIgnoreCase);

        /// <summary>1.1.26：把 pid → SteamID 哈希 / 名字记下来，以后这个人不在房间里也能按 v2 传。</summary>
        static void Remember(string pid, string sid, string name)
        {
            if (!ReportOn) return;
            try
            {
                pid = (pid ?? "").Trim();
                if (pid.Length == 0) return;
                string h = HashSid(sid);
                bool changed = false;
                if (h.Length > 0 && (!_sidOf.ContainsKey(pid) || _sidOf[pid] != h)) { _sidOf[pid] = h; changed = true; }
                string n = San(name, 24);
                if (n.Length > 0 && (!_nameOf.ContainsKey(pid) || _nameOf[pid] != n)) { _nameOf[pid] = n; changed = true; }
                if (changed) { _briefUntil = 0f; SaveIds(); }
            }
            catch { }
        }

        static string CfgFile(string name)
        {
            try
            {
                if (string.IsNullOrEmpty(Dir) || !Directory.Exists(Dir)) return "";
                return Path.Combine(Dir, name);
            }
            catch { return ""; }
        }

        static void LoadIds()
        {
            try
            {
                string f = CfgFile("share-ids.txt");
                if (string.IsNullOrEmpty(f) || !File.Exists(f)) return;
                foreach (var ln in File.ReadAllLines(f))
                {
                    var p = (ln ?? "").Split('|');
                    if (p.Length < 2) continue;
                    string pid = p[0].Trim();
                    if (pid.Length == 0) continue;
                    if (ValidHash(p[1].Trim())) _sidOf[pid] = p[1].Trim();
                    if (p.Length > 2 && p[2].Trim().Length > 0) _nameOf[pid] = p[2].Trim();
                }
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 读取身份缓存失败：" + e.Message); }
        }

        static void SaveIds()
        {
            try
            {
                string f = CfgFile("share-ids.txt");
                if (string.IsNullOrEmpty(f)) return;
                var all = new List<string>();
                foreach (var kv in _sidOf)
                {
                    string n; _nameOf.TryGetValue(kv.Key, out n);
                    all.Add(San(kv.Key, 128) + "|" + kv.Value + "|" + San(n, 24));
                }
                LocalFile.WriteAllLines(f, all.ToArray());
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 写身份缓存失败：" + e.Message); }
        }

        static void LoadSent()
        {
            try
            {
                string f = CfgFile("share-sent.txt");
                if (string.IsNullOrEmpty(f) || !File.Exists(f)) return;
                foreach (var ln in File.ReadAllLines(f))
                {
                    var p = (ln ?? "").Split('|');
                    string key = p.Length > 0 ? p[0].Trim() : "";
                    if (key.Length == 0) continue;
                    _sent.Add(key);
                    // 旧格式没有日期，不能每次启动都补成“今天”，否则跨天后仍会被跳过。
                    // 首次升级视为昨天，让仍有效的本地黑名单可以重传；成功后保存为新格式。
                    string day = p.Length > 1 ? p[1].Trim() : BoardDay(-1);
                    _sentDay[key] = day.Length == 8 ? day : BoardDay(-1);
                }
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 读取已传记录失败：" + e.Message); }
        }

        static void SaveSent()
        {
            try
            {
                string f = CfgFile("share-sent.txt");
                if (string.IsNullOrEmpty(f)) return;
                var lines = new List<string>();
                foreach (var key in _sent)
                {
                    string day;
                    if (!_sentDay.TryGetValue(key, out day)) day = BoardDay();
                    lines.Add(key + "|" + day);
                }
                LocalFile.WriteAllLines(f, lines.ToArray());
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 写已传记录失败：" + e.Message); }
        }

        static void LoadOwn()
        {
            try
            {
                string f = CfgFile("share-own.txt");
                if (string.IsNullOrEmpty(f) || !File.Exists(f)) return;
                foreach (var ln in File.ReadAllLines(f))
                {
                    var p = (ln ?? "").Split('|');
                    if (p.Length < 2) continue;
                    string k = p[0].Trim();
                    if (k.Length < 3) continue;
                    var r = new OwnRec();
                    if (p.Length > 1) r.Name = San(p[1], 24);
                    if (p.Length > 2) r.Reason = San(p[2], 80);
                    if (p.Length > 3) long.TryParse(p[3], out r.Last);
                    _own[k] = r;
                }
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 读取本机已发布记录失败：" + e.Message); }
        }

        static void SaveOwn()
        {
            try
            {
                string f = CfgFile("share-own.txt");
                if (string.IsNullOrEmpty(f)) return;
                var all = new List<string>();
                foreach (var kv in _own)
                {
                    all.Add(kv.Key + "|" + (kv.Value.Name ?? "") + "|" + (kv.Value.Reason ?? "") + "|" + kv.Value.Last);
                }
                LocalFile.WriteAllLines(f, all.ToArray());
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 写本机已发布记录失败：" + e.Message); }
        }

        static bool IdLike(string k)
        {
            if (string.IsNullOrEmpty(k)) return false;
            Guid g;
            if (Guid.TryParse(k, out g)) return true;
            if (k.Length != 32) return false;
            foreach (char c in k)
            {
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        static bool ValidHash(string h)
        {
            return h != null && h.Length == 16 && IsHex(h);
        }

        // 保留历史行以便本地撤回，所有新发出的记录统一用 v3。没有对应 Steam 身份时留在本机。
        internal static bool NeedsReview(string reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) return false;
            return reason.Contains("远距离/非老师替别人松绑")
                || reason.Contains("进食结束音缺少手持状态")
                || reason.Contains("伪造手机音效") && reason.Contains("未使用对应手机");
        }

        static bool ResolvePending(string line, string host, string self, string today, out string hash)
        {
            hash = "";
            var p = (line ?? "").Split('|');
            if (p.Length < 7 || p[0] != "WCEHB" || string.IsNullOrWhiteSpace(p[6]) || NeedsReview(p[6])) return false;
            if (!string.Equals(p[3], host, StringComparison.OrdinalIgnoreCase)) return false;
            if (p[1] == "v1" && p.Length == 8)
            {
                if (!_sidOf.TryGetValue(p[2], out hash) || _ignore.Contains(PidKey(p[2])) || SentToday(p[2], today)) return false;
            }
            else if ((p[1] == "v3" && p.Length == 7) || (p[1] == "v2" && p.Length == 8)) hash = p[2];
            else return false;
            return Eligible(hash, self, today);
        }

        static bool Eligible(string hash, string self, string today)
        {
            return ValidHash(hash) && ValidHash(self) && !string.Equals(hash, self, StringComparison.OrdinalIgnoreCase)
                && !_ignore.Contains("s:" + hash) && !SentToday(hash, today);
        }

        static bool SentToday(string key, string today)
        {
            return _sent.Contains(key) && _sentDay.TryGetValue(key, out string day) && day == today;
        }

        static string LineFor(string hash, string host, string name, string reason)
        {
            string why = San(reason, 80);
            if (why.Length == 0) why = "本机历史黑名单";
            return "WCEHB|v3|" + hash + "|" + host + "|" + DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                + "|" + San(name, 24) + "|" + why;
        }

        static bool Account(out string host, out string self)
        {
            string own = OwnSteamId();
            host = HostHash(own);
            self = HashSid(own);
            return host.Length == 24 && ValidHash(self);
        }

        // 计数、手动补传、实际发送共用筛选规则。一次扫描，用最终发送的键去重。
        static int Collect(string host, string self, bool append, List<string> batch, out int held)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string today = BoardDay();
            held = 0;
            foreach (string line in _pending)
            {
                if (!ResolvePending(line, host, self, today, out string key)) { held++; continue; }
                if (seen.Add(key)) batch?.Add(line);
            }
            int added = 0;
            foreach (string raw in Core.LocalBanKeys())
            {
                string pid = (raw ?? "").Trim();
                if (!IdLike(pid) || _ignore.Contains(PidKey(pid)) || SentToday(pid, today)) continue;
                if (!_sidOf.TryGetValue(pid, out string hash)) continue;
                if (NeedsReview(Core.NoteOf(pid))) continue;
                if (!Eligible(hash, self, today) || !seen.Add(hash)) continue;
                if (batch == null || batch.Count >= 300 || _pending.Count + (append ? 0 : added) >= 600) continue;
                _nameOf.TryGetValue(pid, out string name);
                string line = LineFor(hash, host, name, Core.NoteOf(pid));
                if (append) _pending.Add(line);
                batch.Add(line);
                added++;
            }
            if (append && added > 0) SaveQueue();
            return seen.Count;
        }

        static void RefreshBrief()
        {
            if (!ReportOn) { _ready = _held = 0; return; }
            if (Time.unscaledTime < _briefUntil) return;
            _briefUntil = Time.unscaledTime + 0.5f;
            _ready = 0;
            _held = _pending.Count;
            if (Account(out string host, out string self))
                _ready = Collect(host, self, false, null, out _held);
        }

        internal static int PendingTotal { get { RefreshBrief(); return _ready; } }

        // 1.1.25：待上传队列写盘，重启游戏不丢（之前只在内存里，一重启就清空）
        static string QueueFile()
        {
            try
            {
                if (string.IsNullOrEmpty(Dir)) return "";
                if (!Directory.Exists(Dir)) return "";
                return Path.Combine(Dir, "share-queue.txt");
            }
            catch { return ""; }
        }

        static void LoadQueue()
        {
            try
            {
                string f = QueueFile();
                if (string.IsNullOrEmpty(f) || !File.Exists(f)) return;
                _pending.Clear();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var ln in File.ReadAllLines(f))
                {
                    string t = (ln ?? "").Trim();
                    if (!t.StartsWith("WCEHB|", StringComparison.Ordinal) || _pending.Count >= 600) continue;
                    // 1.1.37：读盘时按同一人去重，历史重复行只保留一条（否则一次点击会把同一批人重传一遍）
                    var parts = t.Split('|');
                    if (parts.Length < 7 || !seen.Add(parts[3] + "|" + parts[1] + "|" + parts[2])) continue;
                    _pending.Add(t);
                }
                if (_pending.Count > 0) Debug.Log("[HardBan] 共享名单：恢复待上传队列 " + _pending.Count + " 条");
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 读取待上传队列失败：" + e.Message); }
        }

        static void SaveQueue()
        {
            _briefUntil = 0f;
            try
            {
                string f = QueueFile();
                if (string.IsNullOrEmpty(f)) return;
                LocalFile.WriteAllLines(f, _pending.ToArray());
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 写待上传队列失败：" + e.Message); }
        }

        static bool _flushing;   // 1.1.37：上传串行化，避免连点叠加多条协程把同一批人重复发一遍

        internal static bool Pulling => _busy || _manualPull;

        // 预览不写入待传队列。确认时复核账号、目标、昵称、原因和次序，忽略生成预览的时间戳。
        internal sealed class UploadPreview
        {
            internal string Host, Self;
            internal readonly List<string> Keys = new List<string>();
            internal readonly List<string> Labels = new List<string>();

            internal bool Valid()
            {
                if (_flushing || !ReportOn || Keys.Count == 0) return false;
                var other = Preview();
                if (other.Host != Host || other.Self != Self || other.Keys.Count != Keys.Count) return false;
                for (int i = 0; i < Keys.Count; ++i) if (Keys[i] != other.Keys[i]) return false;
                return true;
            }
        }

        internal static UploadPreview Preview()
        {
            var view = new UploadPreview();
            if (_flushing || !ReportOn || !Account(out view.Host, out view.Self)) return view;
            var batch = new List<string>();
            Collect(view.Host, view.Self, false, batch, out int ignored);
            string today = BoardDay();
            for (int i = 0; i < batch.Count && i < 300; ++i)
            {
                var line = batch[i];
                if (!ResolvePending(line, view.Host, view.Self, today, out var hash)) continue;
                var p = line.Split('|');
                string who = San(p[5], 24), reason = San(p[6], 80);
                view.Keys.Add(hash + "|" + who + "|" + reason);
                view.Labels.Add((who.Length == 0 ? "未命名" : who) + "   ·   " + reason);
            }
            return view;
        }

        internal static void FlushPending(UploadPreview approved = null)
        {
            if (!ReportOn) { Status = "社区版尚未配置上报服务。"; return; }
            if (!Driver.Instance) return;
            if (approved != null && !approved.Valid()) { Status = "本批内容已变化，请重新预览"; return; }
            if (_flushing) { Status = "上一批还在上传，等它传完再点"; return; }
            if (!ReportOn || !Account(out string host, out string self))
            {
                Status = "上传暂停，请确认 Steam 已登录并允许共享";
                return;
            }
            var batch = new List<string>();
            Collect(host, self, true, batch, out int held);
            if (batch.Count > 300) batch.RemoveRange(300, batch.Count - 300);
            if (batch.Count == 0)
            {
                Status = "暂无可上传的记录" + (held == 0 ? "" : "，本机暂存 " + held + " 条待核验或今日已传的记录");
                try { Toasts.Notice("手动推送", Status); } catch { }
                return;
            }
            BatchTotal = batch.Count;
            BatchDone = 0;
            Status = "正在上传 " + BatchTotal + " 条";
            _flushing = true;
            try { Driver.Instance.StartCoroutine(FlushRoutine(batch, host, self)); }
            catch (Exception e) { _flushing = false; Status = "启动上传失败：" + e.Message; }
        }

        static bool StillAllowed(string line, string host, string self, out string hash)
        {
            hash = "";
            return _pending.Contains(line) && ResolvePending(line, host, self, BoardDay(), out hash);
        }

        static IEnumerator FlushRoutine(List<string> batch, string host, string self)
        {
            int ok = 0, fail = 0, skipped = 0;
            bool limited = false, changed = false;
            try
            {
                foreach (string line in batch)
                {
                    HttpResult result = null;
                    string hash = "";
                    string wire = "";
                    bool cancelled = false;
                    for (int attempt = 0; attempt < 2; attempt++)
                    {
                        if (attempt == 1) yield return new WaitForSecondsRealtime(20f);
                        if (!ReportOn || !Account(out string account, out string current) || account != host || current != self)
                        { changed = true; break; }
                        if (!StillAllowed(line, host, self, out string target) || (attempt != 0 && hash != target))
                        { cancelled = true; break; }
                        hash = target;
                        var parts = line.Split('|');
                        wire = LineFor(hash, host, parts[5], parts[6]);
                        result = null;
                        yield return Call("POST", NtfyUrl, "text/plain", wire, 15, x => result = x);
                        if (result == null || (result.Code != 429 && result.Code != 503)) break;
                        if (attempt == 1) limited = true;
                    }
                    if (changed || limited) break;
                    // 请求期间可能已撤销。不得恢复已撤销的本机生效标记，也不能替换新入队的记录。
                    if (cancelled || !StillAllowed(line, host, self, out string after) || after != hash)
                        skipped++;
                    else if (result != null && result.Code >= 200 && result.Code < 300)
                    {
                        ok++;
                        string today = BoardDay();
                        _pending.RemoveAll(other => ResolvePending(other, host, self, today, out var k)
                            && string.Equals(k, hash, StringComparison.OrdinalIgnoreCase));
                        _sent.Add(hash);
                        _sentDay[hash] = today;
                        MarkOwn(wire);
                        SaveSent();
                        SaveQueue();
                    }
                    else fail++;
                    BatchDone++;
                    Status = "本批已处理 " + BatchDone + " / " + BatchTotal;
                    if (BatchDone < BatchTotal) yield return new WaitForSecondsRealtime(0.7f);
                }
                Status = (changed ? "账号或设置变更，已停止上传" : limited ? "上传限流，剩余记录待重试" : "手动上传完成")
                    + "，成功 " + ok + " 条，失败 " + fail + " 条，跳过 " + skipped + " 条，队列剩 " + _pending.Count + " 条";
                LastReport = Status;
                LastReportAt = Time.unscaledTime;
                LastReportOk = ok;
                LastReportFail = fail;
                LastReportCount = batch.Count;
                try { Toasts.Notice("共享上传", Status); } catch { }
            }
            finally { _flushing = false; _briefUntil = 0f; }
        }

        internal static void Tick()
        {
            if (!CommunityServices.CanRead) return;
            if ((!ReadOn && !_manualPull) || _busy || ProxyRoute.Starting || Driver.Instance == null || Time.unscaledTime < _nextPull) return;
            bool manual = _manualPull;
            _manualPull = false;
            _nextPull = Time.unscaledTime + 300f;
            if (!manual && _ghAt >= 0f && Time.unscaledTime - _ghAt < 1800f) return;
            _busy = true;
            try { Driver.Instance.StartCoroutine(PullRoutine(_pullGeneration)); }
            catch (Exception e) { _busy = false; Status = "启动下载失败：" + e.Message; }
        }

        static string SidKey(string sid)
        {
            if (string.IsNullOrEmpty(sid)) return "";
            if (_sidKeys.TryGetValue(sid, out var key)) return key;
            string hash = HashSid(sid);
            if (hash.Length == 0) return "";
            if (_sidKeys.Count >= 256) _sidKeys.Clear();
            return _sidKeys[sid] = "s:" + hash;
        }

        static string PidKey(string pid)
        {
            return string.IsNullOrEmpty(pid) ? "" : "p:" + pid.Trim();
        }

        // ---------- 1.1.62 本机忽略（解除云端共享黑名单） ----------
        // 公开板只能读，不能删别人的行；解除时把 p:<PlayerID> / s:<SteamID哈希> 写进
        // share-ignore.txt，本机后续 Hit / JoinBlock / 检测入口都先看这张表。
        static string IgnoreFile()
        {
            return string.IsNullOrEmpty(Dir) ? "" : Path.Combine(Dir, "share-ignore.txt");
        }

        static void LoadIgnore()
        {
            try
            {
                string f = IgnoreFile();
                if (string.IsNullOrEmpty(f) || !File.Exists(f)) return;
                foreach (string raw in File.ReadAllLines(f))
                {
                    string line = (raw ?? "").Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    int tab = line.IndexOf('\t');
                    if (tab > 0) line = line.Substring(0, tab).Trim();
                    if (line.Length > 0) _ignore.Add(line);
                }
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 读取共享忽略表失败：" + e.Message); }
        }

        static void SaveIgnore()
        {
            try
            {
                string f = IgnoreFile();
                if (string.IsNullOrEmpty(f)) return;
                var lines = new List<string> { "# 本机忽略的云端共享条目，一行一个 p:<PlayerID> 或 s:<SteamID哈希>" };
                lines.AddRange(_ignore);
                LocalFile.WriteAllLines(f, lines);
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 保存共享忽略表失败：" + e.Message); }
        }

        internal static bool Ignored(string pid, string sid)
        {
            string p = PidKey(pid);
            if (p.Length > 0 && _ignore.Contains(p)) return true;
            string s = SidKey(sid);
            return s.Length > 0 && _ignore.Contains(s);
        }

        internal static void Suppress(string pid, string sid, string name)
        {
            pid = (pid ?? "").Trim();
            sid = (sid ?? "").Trim();

            bool changed = false;
            string p = PidKey(pid);
            if (p.Length > 0 && _ignore.Add(p)) changed = true;

            // 1.1.73：离线解除时可能拿不到 SteamID，但 share-ids.txt 里已有 pid→哈希缓存；
            // 用缓存哈希写 s: 忽略，才能同时压住 v3 共享条目和待上传队列。
            string h = HashSid(sid);
            if (h.Length == 0 && p.Length > 0)
            {
                string cached;
                if (_sidOf.TryGetValue(pid, out cached)) h = cached ?? "";
            }
            string sk = h.Length > 0 ? ("s:" + h) : "";
            if (sk.Length > 0 && _ignore.Add(sk)) changed = true;

            // 1.1.73：解除拉黑必须把这个人还在「待上传」里的旧拉黑行一起撤销，
            // 否则房主解除后点上传，仍会把解除前的拉黑记录补发到公开板。
            int dropped = DropPending(pid, h);
            _briefUntil = 0f;
            // 1.1.80：解除后也要清掉「已推送」去重，否则同一人重新被拉黑时
            // QueueLocalBans 会认为已经推过，手动推送永远 0 条。
            ForgetSent(pid, h);

            if (changed) SaveIgnore();
            if (!changed && dropped == 0) return;

            Status = "已在本机忽略 " + (string.IsNullOrEmpty(name) ? (string.IsNullOrEmpty(pid) ? "该玩家" : pid) : name)
                + " 的云端共享条目（公开板未改动，共 " + _ignore.Count + " 条忽略"
                + (dropped > 0 ? "；已从待上传队列撤销 " + dropped + " 条旧拉黑" : "") + "）";
            Debug.Log("[HardBan] 共享名单：" + Status);
        }

        /// <summary>1.1.73：启动时清掉历史遗留的「已解除但还在待上传队列」的记录。</summary>
        static void DropIgnoredPending()
        {
            int removed = 0;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                if (!PendingLineIgnored(_pending[i])) continue;
                _pending.RemoveAt(i);
                removed++;
            }
            if (removed <= 0) return;
            // 只过滤内存副本。首次打开不重写旧版队列文件，下一次主动更改时再落盘。
            Debug.Log("[HardBan] 共享名单：启动时在内存排除已解除的待上传记录 " + removed + " 条，队列剩 " + _pending.Count);
        }

        /// <summary>1.1.73：某条待上传记录是否已被本机解除/忽略。</summary>
        static bool PendingLineIgnored(string line)
        {
            try
            {
                string[] q = (line ?? "").Split('|');
                if (q.Length < 7) return false;
                if (q[1] == "v1") return _ignore.Contains(PidKey(q[2]));
                return _ignore.Contains("s:" + q[2]);
            }
            catch { return false; }
        }

        /// <summary>1.1.73：从待上传队列删除某个玩家（按 PlayerID 的 v1 行，或按 SteamID 哈希的 v2/v3 行）。</summary>
        // 人工处理旧误报时仅移除相应的存疑项，保留同一身份的其他记录。
        internal static void DropReviewed(string pid)
        {
            if (string.IsNullOrEmpty(pid)) return;
            _sidOf.TryGetValue(pid, out string hash);
            DropPending(pid, hash, true);
            _briefUntil = 0f;
        }

        static int DropPending(string pid, string sidHash, bool reviewOnly = false)
        {
            int removed = 0;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                string[] q = (_pending[i] ?? "").Split('|');
                if (q.Length < 7) continue;
                bool match;
                if (q[1] == "v1") match = !string.IsNullOrEmpty(pid) && string.Equals(q[2], pid, StringComparison.OrdinalIgnoreCase);
                else match = !string.IsNullOrEmpty(sidHash) && string.Equals(q[2], sidHash, StringComparison.OrdinalIgnoreCase);
                if (!match || (reviewOnly && !NeedsReview(q[6]))) continue;
                _pending.RemoveAt(i);
                removed++;
            }
            if (removed > 0) SaveQueue();
            return removed;
        }

        /// <summary>1.1.80：解除拉黑时清掉该玩家的「已推送」去重键。
        /// 只清旧状态，不删公开板记录；重新拉黑后可以再次手动推送。</summary>
        static void ForgetSent(string pid, string sidHash)
        {
            bool changed = false;
            pid = (pid ?? "").Trim();
            sidHash = (sidHash ?? "").Trim();
            if (pid.Length > 0 && _sent.Remove(pid)) changed = true;
            if (sidHash.Length > 0 && _sent.Remove(sidHash)) changed = true;
            if (pid.Length > 0 && _sentDay.Remove(pid)) changed = true;
            if (sidHash.Length > 0 && _sentDay.Remove(sidHash)) changed = true;
            if (changed) SaveSent();
        }

        /// <summary>1.1.73：解除后清掉该玩家的上报节流/去重状态，之后再被拉黑仍能正常重新上报。</summary>
        static Ent Match(string pid, string sid)
        {
            if (_map.Count == 0) return null;
            string p = PidKey(pid);
            if (p.Length != 0 && _ignore.Contains(p)) return null;
            string s = SidKey(sid);
            if (s.Length != 0)
            {
                if (_ignore.Contains(s)) return null;
                if (_map.TryGetValue(s, out var current) && Effective(current)) return current;
            }
            return p.Length != 0 && _map.TryGetValue(p, out var older) && Effective(older) ? older : null;
        }

        internal static bool Hit(string pid, string sid) { return Match(pid, sid) != null; }

        static bool Effective(Ent e)
        {
            if (e == null || _ignore.Contains(e.Key) || NeedsReview(e.Reason)) return false;
            if (e.Self) return true;
            if (e.Hosts.Count < MinHosts) return false;
            long cutoff = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 3 * 86400;
            int active = 0;
            foreach (var at in e.Hosts.Values)
                if (at >= cutoff && ++active >= MinHosts) return true;
            return false;
        }

        internal static string ReasonOf(string pid, string sid) { return Match(pid, sid)?.Reason ?? ""; }
        internal static string NameOf(string pid, string sid) { return Match(pid, sid)?.Name ?? ""; }

        internal static string HashSid(string sid)
        {
            if (string.IsNullOrEmpty(sid)) return "";
            try
            {
                using (var h = new System.Security.Cryptography.HMACSHA256(Encoding.UTF8.GetBytes(Key)))
                {
                    byte[] b = h.ComputeHash(Encoding.UTF8.GetBytes("sid|" + sid));
                    var sb = new StringBuilder(16);
                    for (int i = 0; i < 8; i++) sb.Append(b[i].ToString("x2"));
                    return sb.ToString();
                }
            }
            catch { return ""; }
        }

        // ---------- 拉取 ----------

        // 公开板按北京时间分日。其他时区的房主也应下载相同的三个日文件。
        static string BoardDay(int offset = 0)
        {
            return BoardDate(DateTimeOffset.UtcNow).AddDays(offset).ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        }

        static DateTime BoardDate(DateTimeOffset now) { return now.ToOffset(TimeSpan.FromHours(8)).Date; }

        static string Url(string day)
        {
            return CommunityServices.BoardDirectory + day + ".txt";
        }

        static float _ghAt = -1f;
        static readonly Dictionary<string, string> _days = new Dictionary<string, string>();

        static IEnumerator PullRoutine(int generation)
        {
            if (!CommunityServices.CanRead) { _busy = false; yield break; }
            try
            {
                var next = new Dictionary<string, string>();
                var map = new Dictionary<string, Ent>(StringComparer.OrdinalIgnoreCase);
                int fresh = 0, missing = 0;
                var today = BoardDate(DateTimeOffset.UtcNow);
                for (int i = 2; i >= 0; i--)
                {
                    string day = today.AddDays(-i).ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
                    string text = null;
                    yield return Fetch(day, t => text = t, () => missing++);
                    // 用户在下载中清空名单，不让迟到的响应重新填回去。
                    if (generation != _pullGeneration) yield break;
                    if (text != null) fresh++;
                    else if (!_days.TryGetValue(day, out text)) continue;
                    next[day] = text;
                    foreach (var raw in text.Split('\n'))
                        if (raw.Length <= 1024) Apply(map, raw.Trim());
                }
                if (fresh != 3) _ghAt = -1f;
                if (fresh == 0)
                {
                    Status = "下载失败，保留上次缓存，过期确认自动失效";
                    Debug.LogWarning("[HardBan] 共享名单下载：0/3 天，保留上次缓存");
                    yield break;
                }
                _days.Clear();
                foreach (var pair in next) _days[pair.Key] = pair.Value;
                BoardCount = map.Count;
                ReapplyOwn(map);
                _map.Clear();
                foreach (var pair in map) _map[pair.Key] = pair.Value;
                LastPull = Time.unscaledTime;
                _ghAt = fresh == 3 && missing == 0 ? LastPull : -1f;
                Pulls++;
                Debug.Log("[HardBan] 共享名单获取：收到 " + fresh + "/3 天响应，其中缺少日文件 " + missing
                    + " 天，公开板记录 " + BoardCount + " 条");
                Status = "共享板 " + BoardCount + " 条，已载入 " + _map.Count + " 条，生效 " + EffectiveCount
                    + " 条 · " + DateTime.Now.ToString("HH:mm:ss")
                    + (missing == 3 ? " 近三天未找到日文件，本机记录保留"
                        : (missing > 0 ? " 未找到 " + missing + " 天的日文件" : "")
                        + (fresh == 3 ? " 同步完成" : " 部分下载失败，保留对应日期缓存"));
            }
            finally { _busy = false; }
        }

        static IEnumerator Call(string method, string url, string accept, string body, int timeout, Action<HttpResult> done)
        {
            if (!CommunityServices.AllowShared(method, url))
            {
                done(new HttpResult { Error = "未配置对应的共享服务" });
                yield break;
            }
            HttpResult res = null;
            int finished = 0;
            if (!System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try { res = Http.Send(method, url, null, accept, body, timeout); }
                catch (Exception e) { res = new HttpResult { Error = e.Message }; }
                Volatile.Write(ref finished, 1);
            }))
            {
                done(new HttpResult { Error = "无法启动共享请求" });
                yield break;
            }

            float t0 = Time.unscaledTime;
            while (Volatile.Read(ref finished) == 0 && Time.unscaledTime - t0 < timeout + 4f) yield return null;
            if (Volatile.Read(ref finished) == 0 || res == null)
            {
                Debug.LogWarning("[HardBan] 共享名单请求超时（" + ProxyRoute.Label + "）");
                done(new HttpResult());
                yield break;
            }
            done(res);
        }

        static IEnumerator Fetch(string day, Action<string> done, Action noFile)
        {
            HttpResult r = null;
            int generation = _pullGeneration;
            yield return Call("GET", Url(day), "application/vnd.github.raw", null, 15, x => r = x);
            // 只重试无响应的只读请求。明确响应（包括限流）及手动上传由各自的流程处理。
            if (generation == _pullGeneration && r != null && r.Code == 0)
            {
                yield return new WaitForSecondsRealtime(1f);
                if (generation != _pullGeneration) yield break;
                yield return Call("GET", Url(day), "application/vnd.github.raw", null, 15, x => r = x);
            }

            if (r == null) { done(null); yield break; }
            if (r.Code == 404) { noFile(); done(""); yield break; }
            if (r.Code != 200)
            {
                Debug.LogWarning("[HardBan] 共享名单 " + day + " 拉取失败：" + r.Code + " " + r.Error
                    + "（" + ProxyRoute.Label + "）");
                done(null);
                yield break;
            }
            done(r.Text);
        }

        static void Apply(Dictionary<string, Ent> map, string line)
        {
            if (string.IsNullOrEmpty(line) || !line.StartsWith("WCEHB|v", StringComparison.Ordinal)) return;
            string[] p = line.Split('|');

            string ver = p[1];
            if (ver == "v3")
            {
                // 1.1.51：v3 只有 7 段，没有签名段——不再存在「拿到密钥就能签一行」的路径
                if (p.Length != 7) return;
            }
            else if (ver == "v1" || ver == "v2")
            {
                // 旧行仍按旧规则验签，只为兼容历史条目，新上报不会再产生
                if (p.Length != 8) return;
                string old = p[1] + "|" + p[2] + "|" + p[3] + "|" + p[4] + "|" + p[5] + "|" + p[6];
                if (Sig(old) != p[7]) return;
            }
            else return;

            long ts;
            if (!long.TryParse(p[4], out ts)) return;
            if (ts <= 0) return;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (ts > now + 3600) return;
            if (now - ts > 3 * 86400) return;      // 只认 3 天内的行（读端也正好读 3 天）

            string key, host = p[3], name = San(p[5], 24), reason = San(p[6], 80);
            if (host.Length < 8 || host.Length > 32 || !IsHex(host)) return;
            if (reason.Length == 0 || NeedsReview(reason)) return;        // 没写原因的行一律不收
            if (ver == "v2" || ver == "v3")
            {
                string h = p[2];
                if (h.Length != 16 || !IsHex(h)) return;
                key = "s:" + h;
            }
            else
            {
                string pid = p[2];
                if (pid.Length < 8) return;
                key = "p:" + pid;
            }

            Ent e;
            bool fresh = !map.ContainsKey(key);
            if (fresh) { e = new Ent { Key = key }; map[key] = e; }
            else map.TryGetValue(key, out e);
            if (!e.Hosts.TryGetValue(host, out long previous) || ts > previous) e.Hosts[host] = ts;
            // 1.1.51：只有本机 share-own.txt 里记过的键才算「我发布的」，
            // 不再拿行里的 host 字段和自己的哈希比对——那个字段可以照抄。
            if (_own.TryGetValue(key, out var own) && !NeedsReview(own.Reason)) e.Self = true;
            if (ts >= e.Last)
            {
                if (name.Length > 0) e.Name = name;
                e.Reason = reason;
                e.Last = ts;
            }
        }

        /// <summary>1.1.51：清洗板子上的文本字段——去竖线、去控制字符、截断，防止塞换行或超长内容。</summary>
        static string San(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(Math.Min(s.Length, max));
            for (int i = 0; i < s.Length && sb.Length < max; i++)
            {
                char c = s[i];
                if (c == '|' || c == '\r' || c == '\n' || c == '\t') { sb.Append(' '); continue; }
                if (char.IsControl(c)) continue;
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) && sb.Length + 2 <= max)
                        sb.Append(c).Append(s[++i]);
                    continue;
                }
                if (!char.IsLowSurrogate(c)) sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        static bool IsHex(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!ok) return false;
            }
            return true;
        }

        internal static string Sig(string payload)
        {
            try
            {
                using (var h = new System.Security.Cryptography.HMACSHA256(Encoding.UTF8.GetBytes(Key)))
                {
                    byte[] b = h.ComputeHash(Encoding.UTF8.GetBytes(payload));
                    var sb = new StringBuilder(32);
                    for (int i = 0; i < 16; i++) sb.Append(b[i].ToString("x2"));
                    return sb.ToString();
                }
            }
            catch { return ""; }
        }

        // ---------- 上报 ----------

        // 只写本地队列，点击上传后才发送。当天已成功或仍在队列的同一身份不重复写入。
        internal static void Report(string pid, string sid, string name, string reason)
        {
            if (!ReportOn || !Driver.Instance || NeedsReview(reason)) return;
            if (!Account(out string host, out string self))
            {
                NoSteam++;
                if (!_steamWarned) Debug.LogWarning("[HardBan] Steam 未登录，判定只写本地");
                _steamWarned = true;
                return;
            }
            sid = SteamId.FromKick(sid);
            if (sid.Length == 0) { NoSid++; return; }
            string hash = HashSid(sid);
            if (!ValidHash(hash) || hash == self || Ignored(pid, sid)) return;
            Remember(pid, sid, name);
            string today = BoardDay();
            if (SentToday(hash, today) || (!string.IsNullOrEmpty(pid) && SentToday(pid, today))) return;
            int ready = 0;
            foreach (var line in _pending)
            {
                if (!ResolvePending(line, host, self, today, out var target)) continue;
                if (string.Equals(target, hash, StringComparison.OrdinalIgnoreCase)) return;
                ready++;
            }
            if (ready >= 300 || _pending.Count >= 600)
            {
                Status = "上传队列已满，判定保留在本地黑名单";
                return;
            }
            _pending.Add(LineFor(hash, host, name, reason));
            SaveQueue();
        }

        static string HostHash(string sid)
        {
            if (string.IsNullOrEmpty(sid)) return "";
            try
            {
                string seed = "host|" + sid;
                using (var h = new System.Security.Cryptography.HMACSHA256(Encoding.UTF8.GetBytes(Key)))
                {
                    byte[] d = h.ComputeHash(Encoding.UTF8.GetBytes(seed));
                    var sb = new StringBuilder(24);
                    for (int i = 0; i < 12; i++) sb.Append(d[i].ToString("x2"));
                    return sb.ToString();
                }
            }
            catch { return ""; }
        }

        // 已收到通道成功响应后才登记本机确认。
        static void MarkOwn(string line)
        {
            try
            {
                string[] p = (line ?? "").Split('|');
                if (p.Length < 7) return;
                string key = (p[1] == "v1") ? ("p:" + p[2]) : ("s:" + p[2]);

                var rec = new OwnRec();
                rec.Name = San(p[5], 24);
                rec.Reason = San(p[6], 80);
                rec.Last = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                _own[key] = rec;
                SaveOwn();

                Ent e;
                if (!_map.TryGetValue(key, out e)) { e = new Ent { Key = key }; _map[key] = e; }
                e.Self = true;
                if (rec.Name.Length > 0) e.Name = rec.Name;
                if (rec.Reason.Length > 0) e.Reason = rec.Reason;
                e.Last = rec.Last;
            }
            catch { }
        }

        /// <summary>1.1.51：拉取会整体重建 _map，本机发布过的条目即使还没进 reports 也必须补回去，
        /// 否则「我上传的直接生效」会在下一轮同步时丢掉。</summary>
        static void ReapplyOwn(Dictionary<string, Ent> map)
        {
            foreach (var kv in _own)
            {
                if (NeedsReview(kv.Value.Reason)) continue;
                Ent e;
                if (!map.TryGetValue(kv.Key, out e)) { e = new Ent { Key = kv.Key }; map[kv.Key] = e; }
                e.Self = true;
                if (kv.Value.Name.Length > 0) e.Name = kv.Value.Name;
                if (kv.Value.Reason.Length > 0) e.Reason = kv.Value.Reason;
                if (kv.Value.Last > e.Last) e.Last = kv.Value.Last;
            }
        }
    }
}
