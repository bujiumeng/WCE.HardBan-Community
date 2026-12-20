using System;
namespace WceHardBan
{
    static class CommunityCases
    {
        static int n;
        static void Check(bool ok, string what) { if(!ok) throw new Exception(what); ++n; }
        static void Main()
        {
#if CONFIGURED
            Check(CommunityServices.CanRead && CommunityServices.CanReport, "independent board and submission");
            Check(CommunityServices.CanUpdate && CommunityServices.CanNotify, "full configuration");
            Check(CommunityServices.CanProbe, "configured health check");
            Check(CommunityServices.BoardDirectory == "https://board.example.invalid/reports/", "directory slash");
            Check(CommunityServices.NoticeTopic == "https://notice.example.invalid/updates", "notice path");
            string board = CommunityServices.BoardDirectory;
            Check(CommunityServices.AllowShared("GET", board + "20240229.txt"), "leap day");
            Check(!CommunityServices.AllowShared("GET", board + "20260229.txt"), "invalid date");
            Check(!CommunityServices.AllowShared("GET", board + "../20260101.txt"), "unexpected directory");
            Check(!CommunityServices.AllowShared("GET", board + "20260101.txt?other=1"), "unexpected query");
            Check(CommunityServices.AllowShared("POST", CommunityServices.ReportTopic), "exact report path");
            Check(!CommunityServices.AllowShared("POST", CommunityServices.ReportTopic + "/next"), "different path");
            Check(!CommunityServices.AllowShared("POST", CommunityServices.NoticeTopic), "no cross posting");
            Check(!CommunityServices.AllowShared("POST", board + "20260101.txt"), "no posting to daily mirror");
            Check(!CommunityServices.AllowShared("GET", CommunityServices.ReportTopic), "GET targets only the board");
            Check(!CommunityServices.AllowShared("DELETE", CommunityServices.ReportTopic), "unexpected method");
#else
            Check(!CommunityServices.CanRead, "no board");
            Check(!CommunityServices.CanReport, "no reporting");
            Check(!CommunityServices.CanUpdate, "no automatic update");
            Check(!CommunityServices.CanNotify, "no version notification");
            Check(!CommunityServices.CanProbe, "no proxy probe");
            Check(!CommunityServices.AllowShared("GET", "20261220.txt"), "no download");
            Check(!CommunityServices.AllowShared("POST", ""), "no upload");
#if INCOMPLETE
            Check(CommunityServices.NoticeTopic.Length > 0 && CommunityServices.WorkshopId == 0, "partial setup");
#else
            Check(CommunityServices.AuthorSteamId == "" && CommunityServices.WorkshopId == 0, "no identifiers");
            Check(CommunityServices.WorkshopApi == "" && CommunityServices.NoticeTopic == "" &&
                  CommunityServices.ReportTopic == "" && CommunityServices.BoardDirectory == "" &&
                  CommunityServices.ProxyProbe == "", "no endpoints");
#endif
#endif
            foreach (string url in new [] { null, "", "  ", "relative", "http://example.invalid/",
                "file:///config", "https://example.invalid/?token=1", "https://example.invalid/#token",
                "https://example.invalid/\\path", "https://example.invalid/\r\nheader", "https://name@example.invalid/" })
                Check(CommunityServices.Https(url) == "", "reject unsafe or incomplete URL");
            Check(CommunityServices.Https("https://example.invalid/day/") == "https://example.invalid/day/", "ordinary HTTPS");
            foreach (string id in new [] { null, "", "00000000000000000", "1000", "1000000000000000x" })
                Check(CommunityServices.ValidateAuthor(id) == "", "invalid author");
            Console.WriteLine("community configuration PASS " + n + " assertions");
        }
    }
}
