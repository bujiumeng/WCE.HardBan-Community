// 只供隔离测试使用。工程不编译 tests，测试的 HTTP、Steam 和房间调用由替身处理。
namespace WceHardBan
{
    internal static partial class CommunityServices
    {
        static partial void Configure(Settings settings)
        {
            settings.BoardDirectory = "https://board.example.invalid/reports";
            settings.ReportTopic = "https://report.example.invalid/submit";
            settings.NoticeTopic = "https://notice.example.invalid/updates/";
            settings.WorkshopApi = "https://workshop.example.invalid/api";
            settings.AuthorSteamId = "9" + "0000000000000001";
            settings.WorkshopId = 1234567UL;
            settings.ProxyProbe = "https://probe.example.invalid/check";
        }
    }
}
