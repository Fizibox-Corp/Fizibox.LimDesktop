using System.Net;
using System.Net.Http;
using System.Text;
using Lim.Desktop.Core.Notices;
using Xunit;

namespace Lim.Desktop.Core.Tests;

public sealed class HouseAdsTests
{
    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<Uri> RequestedUris { get; } = [];
        public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"rotate_s":20,"lang":"vi","ads":[]}""", Encoding.UTF8, "application/json") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is not null)
            {
                RequestedUris.Add(request.RequestUri);
            }
            return Task.FromResult(Responder(request));
        }
    }

    [Fact]
    public void ParsePayload_HandlesMissingAndUnknownFieldsAndBlocksNonHttpsLinks()
    {
        string json = """
            {
              "rotate_s": 25,
              "lang": "vi",
              "unknown_root_field": 123,
              "ads": [
                {
                  "id": "vh-qc",
                  "title": "Fizibox Luna",
                  "text": "Quản trị doanh nghiệp bằng AI",
                  "link": "https://fizibox.com",
                  "image_url": "http://insecure.example/img.png",
                  "kind": "ad",
                  "extra_future_field": true
                },
                {
                  "id": "bad-link-ad",
                  "title": "Bad link",
                  "text": "Test",
                  "link": "javascript:alert(1)",
                  "kind": "ad"
                },
                {
                  "id": "maint-1",
                  "title": "Bảo trì định kỳ",
                  "text": "Hệ thống nâng cấp lúc 23:00",
                  "kind": "notice",
                  "severity": "warning",
                  "dismissible": true,
                  "actions": [
                    { "label": "Chi tiết", "kind": "link", "url": "https://status.fizibox.com" },
                    { "label": "Xấu", "kind": "link", "url": "file:///C:/Windows/win.ini" },
                    { "label": "Đã hiểu", "kind": "ack" }
                  ]
                }
              ]
            }
            """;

        HouseAdsFetchResult res = HouseAdsService.ParseAndFilterPayload(json, showFiziboxNews: true, showServiceNotices: true, lang: "vi");
        Assert.Equal(25, res.RotateSeconds);
        Assert.Equal(2, res.Ads.Count);
        Assert.Equal("https://fizibox.com", res.Ads[0].Link);
        Assert.Null(res.Ads[0].ImageUrl); // http:// image rejected
        Assert.Null(res.Ads[1].Link);     // javascript: link rejected

        Assert.Single(res.Notices);
        Assert.Equal("warning", res.Notices[0].Severity);
        Assert.Equal(2, res.Notices[0].Actions!.Count); // file:// action stripped, https + ack kept
    }

    [Fact]
    public async Task FetchAsync_ReturnsEmptySilentlyOnEmptyOrErrorAndMakesZeroCallsWhenDisabled()
    {
        RecordingHandler handler = new();
        using HouseAdsService svc = new(handler);

        // Both settings off → 0 HTTP calls
        HouseAdsFetchResult offRes = await svc.FetchAsync("https://luna.fizibox.com", showFiziboxNews: false, showServiceNotices: false, isProTier: false, lang: "vi", tenantSlugIfSignedIn: null);
        Assert.Empty(offRes.Ads);
        Assert.Empty(offRes.Notices);
        Assert.Empty(handler.RequestedUris);

        // Only Service Notices on → requests kind=notice only, never kind=ad
        handler.Responder = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        HouseAdsFetchResult errRes = await svc.FetchAsync("https://luna.fizibox.com", showFiziboxNews: false, showServiceNotices: true, isProTier: false, lang: "vi", tenantSlugIfSignedIn: null);
        Assert.Empty(errRes.Ads);
        Assert.Empty(errRes.Notices);
        Assert.Single(handler.RequestedUris);
        Assert.Contains("kind=notice", handler.RequestedUris[0].Query);
    }

    [Fact]
    public async Task TrackImpressionOnceAsync_FiresExactlyOncePerItemPerSession()
    {
        RecordingHandler handler = new();
        using HouseAdsService svc = new(handler);

        await svc.TrackImpressionOnceAsync("https://luna.fizibox.com", "vh-qc");
        await svc.TrackImpressionOnceAsync("https://luna.fizibox.com", "vh-qc");
        await svc.TrackImpressionOnceAsync("https://luna.fizibox.com", "vh-qc");

        Assert.Single(handler.RequestedUris);
        Assert.Contains("id=vh-qc", handler.RequestedUris[0].Query);
        Assert.Contains("ev=imp", handler.RequestedUris[0].Query);
    }
}
