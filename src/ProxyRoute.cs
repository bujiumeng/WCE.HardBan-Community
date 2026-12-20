using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.1.12：共享名单的出口线路。
    ///
    /// 房主多半开着加速器，GitHub 直连常常被重置。这里按「能拿到就自动用、拿不到就直连」的思路
    /// 自动挑一条可用的本地代理，读和写都走同一条：
    ///   1) Config\wce.hardban\proxy.txt（手填 host:port 或 http://host:port，优先级最高）
    ///   2) 环境变量 HTTPS_PROXY / ALL_PROXY / HTTP_PROXY
    ///   3) 系统代理（WebRequest.GetSystemWebProxy，Windows 上就是 WinINET 那套）
    ///   4) 常见本地代理端口：Steam++/Watt Toolkit 26561、Clash 7890/7897、v2rayN 10809/10808，
    ///      以及 8889/8080/2080/12334/1087
    /// 仅配置维护者指定的探测地址后启用。该地址应响应 HTTP 200 和 GitHub 兼容请求头。
    /// 探测在后台线程做，主线程只收结果，不会卡帧。
    /// 只支持 HTTP 代理（.NET Standard 2.1 的 WebProxy 不支持 SOCKS）；纯 SOCKS 客户端请填它的 HTTP 端口。
    /// </summary>
    internal static class ProxyRoute
    {
        internal static volatile string Current = "";
        internal static string Note = "未探测";
        internal static int Probed;

        static float _next;
        static float _started;
        // 下载可以在主菜单触发。给已配置的线路短暂的启动时间，不能阻塞游戏线程。
        internal static bool Starting { get { return _running && Probed == 0 && Time.unscaledTime - _started < 2f; } }
        static string _cfgDir;
        static bool _running;
        static volatile bool _done;
        static string _pending;
        static readonly int[] Ports = { 26561, 7890, 7897, 10809, 10808, 8889, 8080, 2080, 12334, 1087 };

        internal static void Boot(string configDir)
        {
            _cfgDir = configDir;
            _next = 0f;
        }

        internal static void Tick()
        {
            if (!CommunityServices.CanProbe) return;
            if (_running)
            {
                if (!_done) return;
                _running = false;
                _done = false;
                Apply(_pending);
                return;
            }

            if (Time.unscaledTime < _next || !Shared.NeedsRoute) return;

            _running = true;
            _done = false;
            _started = Time.unscaledTime;
            _next = _started + 300f;
            if (!System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try { _pending = Probe(); }
                catch { _pending = ""; }
                finally { _done = true; }
            })) _running = false;
        }

        internal static IWebProxy Proxy()
        {
            string route = Current;
            return string.IsNullOrEmpty(route) ? null : new WebProxy("http://" + route);
        }

        internal static string Label
        {
            get { return string.IsNullOrEmpty(Current) ? "直连" : ("代理 " + Current); }
        }

        static void Apply(string cand)
        {
            Probed++;
            if (cand == null) cand = "";
            if (cand == Current)
            {
                Note = string.IsNullOrEmpty(cand) ? "直连（未探测到可用代理）" : ("代理 " + cand);
                return;
            }

            if (cand.Length == 0)
            {
                if (Current.Length > 0) Debug.Log("[HardBan] 共享名单出口：原代理 " + Current + " 已失效，改走直连");
                else Debug.Log("[HardBan] 共享名单出口：直连（未探测到可用代理）");
                Note = "直连（未探测到可用代理）";
            }
            else
            {
                Debug.Log("[HardBan] 共享名单出口：改用本地代理 " + cand);
                Note = "代理 " + cand;
            }
            Current = cand;
        }

        static string Probe()
        {
            if (!CommunityServices.CanProbe) return "";
            foreach (var cand in Candidates())
            {
                if (string.IsNullOrEmpty(cand)) continue;
                if (Alive(cand)) return cand;
            }
            return "";
        }

        static List<string> Candidates()
        {
            var list = new List<string>();

            try
            {
                if (!string.IsNullOrEmpty(_cfgDir))
                {
                    string f = Path.Combine(_cfgDir, "proxy.txt");
                    if (File.Exists(f))
                    {
                        foreach (var ln in File.ReadAllLines(f))
                        {
                            string t = Normalize(ln);
                            if (t.Length > 0 && !t.StartsWith("#")) list.Add(t);
                        }
                    }
                }
            }
            catch { }

            foreach (var k in new[] { "HTTPS_PROXY", "https_proxy", "ALL_PROXY", "all_proxy", "HTTP_PROXY", "http_proxy" })
            {
                string v = null;
                try { v = Environment.GetEnvironmentVariable(k); } catch { }
                string t = Normalize(v);
                if (t.Length > 0) list.Add(t);
            }

            try
            {
                var target = new Uri(CommunityServices.ProxyProbe);
                var sys = WebRequest.GetSystemWebProxy();
                if (sys != null && !sys.IsBypassed(target))
                {
                    var uri = sys.GetProxy(target);
                    if (uri != null && uri.Host.Length > 0 &&
                        !string.Equals(uri.Host, target.Host, StringComparison.OrdinalIgnoreCase))
                    {
                        string t = Normalize(uri.Host + ":" + uri.Port);
                        if (t.Length > 0) list.Add(t);
                    }
                }
            }
            catch { }

            foreach (var port in Ports) list.Add("127.0.0.1:" + port);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var outp = new List<string>();
            foreach (var c in list) if (seen.Add(c)) outp.Add(c);
            return outp;
        }

        static string Normalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Trim();
            if (s.Length == 0 || s[0] == '#') return "";
            int eq = s.IndexOf('=');
            if (eq > 0)
            {
                var key = s.Substring(0, eq).Trim().ToLowerInvariant();
                if (key != "http" && key != "https" && key != "proxy" && key != "http_proxy" && key != "https_proxy" && key != "all_proxy") return "";
                s = s.Substring(eq + 1).Trim();
            }
            if (s.IndexOf('@') >= 0) return "";
            if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) s = s.Substring(7);
            if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return "";
            if (s.StartsWith("socks5://", StringComparison.OrdinalIgnoreCase) ||
                s.StartsWith("socks://", StringComparison.OrdinalIgnoreCase)) return "";
            int slash = s.IndexOf('/');
            if (slash > 0) s = s.Substring(0, slash);
            int colon = s.IndexOf(':');
            if (colon <= 0) return "";
            int port;
            string host = s.Substring(0, colon);
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown) return "";
            if (!int.TryParse(s.Substring(colon + 1), out port) || port <= 0 || port > 65535) return "";
            return host + ":" + port;
        }

        static bool Alive(string hostPort)
        {
            if (!CommunityServices.CanProbe) return false;
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(CommunityServices.ProxyProbe);
                req.Method = "GET";
                req.Proxy = new WebProxy("http://" + hostPort);
                req.Timeout = 5000;
                req.ReadWriteTimeout = 5000;
                req.UserAgent = "wce-hardban/" + Entry.Version;
                req.KeepAlive = false;
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    if ((int)resp.StatusCode != 200) return false;
                    string srv = resp.Headers["Server"] ?? "";
                    string rid = resp.Headers["X-GitHub-Request-Id"] ?? "";
                    return srv.IndexOf("GitHub", StringComparison.OrdinalIgnoreCase) >= 0 || rid.Length > 0;
                }
            }
            catch { return false; }
        }
    }

    internal sealed class HttpResult
    {
        internal int Code;
        internal string Text;
        internal string Error;
    }

    internal static class Http
    {
        static string ReadBody(HttpWebResponse response)
        {
            const int MaxChars = 4 * 1024 * 1024;
            using (var sr = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
            {
                var sb = new StringBuilder();
                var buf = new char[8192];
                int n;
                while ((n = sr.Read(buf, 0, buf.Length)) > 0)
                {
                    if (sb.Length + n > MaxChars) throw new InvalidDataException("响应过大");
                    sb.Append(buf, 0, n);
                }
                return sb.ToString();
            }
        }

        internal static HttpResult Send(string method, string url, string auth, string accept, string body, int timeoutSec)
        {
            var r = new HttpResult();
            try
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var dest) || dest.Scheme != Uri.UriSchemeHttps)
                    throw new InvalidOperationException("仅允许 HTTPS 地址");
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = method;
                req.AllowAutoRedirect = string.Equals(method, "GET", StringComparison.Ordinal);
                req.Proxy = ProxyRoute.Proxy();
                req.Timeout = timeoutSec * 1000;
                req.ReadWriteTimeout = timeoutSec * 1000;
                req.KeepAlive = false;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                req.UserAgent = "wce-hardban/" + Entry.Version;
                if (!string.IsNullOrEmpty(accept)) req.Accept = accept;
                if (!string.IsNullOrEmpty(auth)) req.Headers["Authorization"] = auth;

                if (!string.IsNullOrEmpty(body))
                {
                    byte[] buf = Encoding.UTF8.GetBytes(body);
                    req.ContentType = "text/plain; charset=utf-8";
                    req.ContentLength = buf.Length;
                    using (var st = req.GetRequestStream()) st.Write(buf, 0, buf.Length);
                }

                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    r.Text = ReadBody(resp);
                    r.Code = (int)resp.StatusCode;
                }
            }
            catch (WebException we)
            {
                using (var hr = we.Response as HttpWebResponse)
                {
                    if (hr != null) r.Code = (int)hr.StatusCode;
                }
                r.Error = we.Status.ToString();
            }
            catch (Exception e) { r.Error = e.Message; }
            return r;
        }
    }
}

