using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using System.Threading;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 只有本机识别到的作者可手动上报版本。通知服务只用于触发工坊检查。
    /// 发送成功以服务返回为准。收件端不展示网络消息原文，也不凭它执行更新。
    /// </summary>
    internal static class UpdateNotice
    {
        internal static string NtfyUrl => CommunityServices.NoticeTopic;
        const string Prefix = "WCETIP|v1|";
        const float PullEvery = 600f;    // 10 分钟最多拉一次，够用且不碰限流

        static string _statePath;
        static readonly HashSet<string> Shown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static float _nextPull;
        static int _busy;
        static HashSet<string> _pulled;
        static HashSet<string> _awaiting;
        static int _publishing;
        static string _sendingVersion;
        internal static string LastStatus = "";
        internal static bool OwnerKnown => CommunityServices.CanNotify && Shared.OwnerLoggedIn();
        internal static bool Publishing => Volatile.Read(ref _publishing) != 0;
        internal static string TargetVersion
        {
            get
            {
                string published = UpdateCheck.PublishedVersion;
                return ReleaseFiles.VersionOk(published) && UpdateCheck.Compare(published, Entry.Version) > 0
                    ? published : Entry.Version;
            }
        }
        static int _result;

        internal static int Sent;
        internal static int Received;

        /// <summary>1.1.53：只有本机 Steam 登录的是仓库所有者账号，才显示/允许公共发布。</summary>
        internal static bool CanPublish
        {
            get { return OwnerKnown && UpdateCheck.SteamOnline() && !Publishing; }
        }

        internal static void Boot(string dir)
        {
            if (!CommunityServices.CanNotify) return;
            try
            {
                _statePath = string.IsNullOrEmpty(dir) ? null : System.IO.Path.Combine(dir, "update-notice.txt");
                if (_statePath != null && System.IO.File.Exists(_statePath))
                {
                    foreach (string l in System.IO.File.ReadAllLines(_statePath))
                        if (!string.IsNullOrWhiteSpace(l)) Shown.Add(l.Trim());
                }
                _nextPull = Time.unscaledTime + 20f;
                Debug.Log("[HardBan] 更新提醒：已就绪（提示过的版本 " + Shown.Count + " 个）");
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 更新提醒初始化失败：" + e.Message); }
        }

        /// <summary>作者二次确认后调用，发出的提醒不包含作者的 Steam 账号。</summary>
        internal static void Confirm(string version)
        {
            if (!CanPublish || !ReleaseFiles.VersionOk(version) || version != TargetVersion)
            {
                if (!Publishing) Toasts.Notice("版本提醒未发送", "作者登录状态或待上报版本发生变化，请重新确认。");
                return;
            }
            if (Interlocked.CompareExchange(ref _publishing, 1, 0) != 0) return;
            _sendingVersion = version;
            LastStatus = "正在提交 v" + version;
            string text = "请在 Steam 创意工坊核对云端黑名单 v" + version + "，完成更新后重启游戏。";
            try { Push(Prefix + version + "|" + Now() + "|" + text); }
            catch { Interlocked.Exchange(ref _result, -1); }
        }

        internal static void Tick()
        {
            if (!CommunityServices.CanNotify) return;
            int result = Interlocked.Exchange(ref _result, 0);
            if (result != 0)
            {
                var sent = _sendingVersion;
                _sendingVersion = "";
                Interlocked.Exchange(ref _publishing, 0);
                if (result == 1)
                {
                    Remember(sent);
                    Sent++;
                    LastStatus = "提醒通道已接收 v" + sent;
                    Toasts.Notice(LastStatus, "开启检查的用户将核对工坊版本，通道接收不代表所有用户已读。");
                }
                else
                {
                    LastStatus = "提醒通道未确认接收，请稍后重试。";
                    Toasts.Notice("更新提醒发送失败", LastStatus);
                }
            }
            if (!Sw.UpdateCheck || !UpdateCheck.SteamOnline()) return;
            var updates = Interlocked.Exchange(ref _pulled, null);
            if (updates != null)
            {
                updates.ExceptWith(Shown);
                if (updates.Count > 0)
                {
                    // 不让公共通道里随意填写的大版本号覆盖真实版本。
                    _awaiting = updates;
                    UpdateCheck.Nudge("收到公共更新提醒");
                }
            }
            string verified = UpdateCheck.PublishedVersion;
            if (_awaiting != null && UpdateCheck.State != UpdateCheck.Stage.Checking
                && ReleaseFiles.VersionOk(verified) && _awaiting.Contains(verified)
                && UpdateCheck.Compare(verified, Entry.Version) > 0)
            {
                if (!Shown.Contains(verified))
                {
                    Remember(verified);
                    Received++;
                    if (!UpdateCheck.Visible) Toasts.Notice("模组有新版 v" + verified, "请在创意工坊查看更新详情。");
                }
                _awaiting = null;
            }
            if (Time.unscaledTime < _nextPull || Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;
            _nextPull = Time.unscaledTime + PullEvery;
            if (!ThreadPool.QueueUserWorkItem(delegate
            {
                try { Pull(); }
                catch (Exception e) { Debug.LogWarning("[HardBan] 更新提醒拉取异常：" + e.Message); }
                finally { Interlocked.Exchange(ref _busy, 0); }
            })) Interlocked.Exchange(ref _busy, 0);
        }

        static void Remember(string ver)
        {
            try
            {
                if (string.IsNullOrEmpty(ver) || Shown.Contains(ver)) return;
                Shown.Add(ver);
                if (_statePath != null) System.IO.File.AppendAllText(_statePath, ver + Environment.NewLine);
            }
            catch { }
        }

        static void Push(string line)
        {
            if (!CommunityServices.CanNotify) { Interlocked.Exchange(ref _result, -1); return; }
            if (!ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok = false;
                try
                {
                    HttpResult r = Http.Send("POST", NtfyUrl, null, "text/plain", line, 15);
                    ok = r != null && r.Code >= 200 && r.Code < 300;
                }
                catch { ok = false; }
                finally { Interlocked.Exchange(ref _result, ok ? 1 : -1); }
            })) Interlocked.Exchange(ref _result, -1);
        }

        static void Pull()
        {
            if (!CommunityServices.CanNotify) return;
            HttpResult r = Http.Send("GET", NtfyUrl + "/json?poll=1&since=24h", null, "application/json", null, 15);
            if (r == null || r.Code != 200 || string.IsNullOrEmpty(r.Text)) return;
            var candidates = new HashSet<string>(StringComparer.Ordinal);
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (string raw in r.Text.Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(raw) || raw.Length > 8192 || !raw.Contains("WCETIP")) continue;
                string message;
                try { message = (string)JObject.Parse(raw)["message"]; }
                catch { continue; }
                if (message == null || !message.StartsWith(Prefix, StringComparison.Ordinal)) continue;
                string[] p = message.Split('|');
                if (p.Length < 5 || !ReleaseFiles.VersionOk(p[2]) || !long.TryParse(p[3], out long at)
                    || at < now - 86400 || at > now + 3600 || UpdateCheck.Compare(p[2], Entry.Version) <= 0) continue;
                if (candidates.Count < 256) candidates.Add(p[2]);
            }
            if (candidates.Count > 0) Interlocked.Exchange(ref _pulled, candidates);
        }

        static string Now()
        {
            return ((long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds).ToString();
        }
    }
}
