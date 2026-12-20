using System;
using System.Globalization;

namespace WceHardBan
{
    /// <summary>
    /// 社区版的部署参数。公开工程没有服务地址。若要接入自己的服务，
    /// 在 deployment/Services.local.cs 实现 Configure，重新编译。
    /// 这些设置会进入 DLL，请勿放入密钥或登录凭据。
    /// </summary>
    internal static partial class CommunityServices
    {
        internal sealed class Settings
        {
            internal string BoardDirectory = "";
            internal string ReportTopic = "";
            internal string NoticeTopic = "";
            internal string WorkshopApi = "";
            internal string AuthorSteamId = "";
            internal ulong WorkshopId = 0;
            internal string ProxyProbe = "";
        }

        static partial void Configure(Settings settings);

        internal static readonly string BoardDirectory, ReportTopic, NoticeTopic;
        internal static readonly string WorkshopApi, AuthorSteamId, ProxyProbe;
        internal static readonly ulong WorkshopId;
        internal static bool CanRead => BoardDirectory.Length != 0;
        internal static bool CanReport => ReportTopic.Length != 0;
        internal static bool CanUpdate => WorkshopId != 0 && AuthorSteamId.Length != 0 && WorkshopApi.Length != 0;
        internal static bool CanNotify => CanUpdate && NoticeTopic.Length != 0;
        internal static bool CanProbe => (CanRead || CanReport) && ProxyProbe.Length != 0;

        static CommunityServices()
        {
            var settings = new Settings();
            Configure(settings);
            string board = Https(settings.BoardDirectory);
            BoardDirectory = board.Length == 0 ? "" : board.TrimEnd('/') + "/";
            ReportTopic = Https(settings.ReportTopic).TrimEnd('/');
            NoticeTopic = Https(settings.NoticeTopic).TrimEnd('/');
            WorkshopApi = Https(settings.WorkshopApi);
            AuthorSteamId = ValidateAuthor(settings.AuthorSteamId);
            WorkshopId = settings.WorkshopId;
            ProxyProbe = Https(settings.ProxyProbe);
        }

        internal static bool AllowShared(string method, string url)
        {
            if (method == "POST")
                return CanReport && string.Equals(url, ReportTopic, StringComparison.Ordinal);
            if (method != "GET" || !CanRead || string.IsNullOrEmpty(url) ||
                !url.StartsWith(BoardDirectory, StringComparison.Ordinal)) return false;
            string day = url.Substring(BoardDirectory.Length);
            return day.Length == 12 && day.EndsWith(".txt", StringComparison.Ordinal) &&
                DateTime.TryParseExact(day.Substring(0, 8), "yyyyMMdd", CultureInfo.InvariantCulture,
                                       DateTimeStyles.None, out _);
        }

        // 拒绝 URL 中的用户信息、参数和片段。配置会编入 DLL，只能填写公开值。
        internal static string Https(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.Length > 2048 || raw.Trim() != raw ||
                raw.IndexOfAny(new[] {'\r','\n','\t','\\','?','#'}) >= 0 ||
                !Uri.TryCreate(raw, UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps || uri.Host.Length == 0 ||
                !string.IsNullOrEmpty(uri.UserInfo)) return "";
            return uri.AbsoluteUri;
        }

        internal static string ValidateAuthor(string raw)
        {
            if (raw == null || raw.Length != 17 || !ulong.TryParse(raw, NumberStyles.None,
                CultureInfo.InvariantCulture, out var id) || id == 0 ||
                id.ToString(CultureInfo.InvariantCulture) != raw) return "";
            return raw;
        }
    }
}
