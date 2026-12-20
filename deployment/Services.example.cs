// 可选。将本文件复制成同目录下的 Services.local.cs，再按需填写。
// 未填写的功能保持关闭。请勿将账号密码、密钥或访问令牌写入这些字段。
// 编译时会将这些值写进 DLL，任何收到 DLL 的人都可能看到它们。
namespace WceHardBan
{
    internal static partial class CommunityServices
    {
        static partial void Configure(Settings settings)
        {
            settings.BoardDirectory = ""; // 提供 YYYYMMDD.txt 日文件的 HTTPS 目录
            settings.ReportTopic = "";    // 自建的举报通道，支持以纯文本 POST
            settings.NoticeTopic = "";    // 与举报分离的通知主题，使用 ntfy 兼容协议
            settings.AuthorSteamId = "";  // 自己的工坊条目作者 SteamID64
            settings.WorkshopId = 0;      // 自己发布的本游戏 Workshop 文件编号
            settings.WorkshopApi = "";    // Steam 官方 GetPublishedFileDetails v1 HTTPS 接口
            settings.ProxyProbe = "";     // 可选。允许用 GET 检测连通性的 HTTPS 地址
        }
    }
}
