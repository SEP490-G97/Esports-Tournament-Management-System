using System.Text.Encodings.Web;
using ETOMS_API.Services.Interface;
using Microsoft.AspNetCore.Mvc;

namespace ETOMS_API.Controllers;

[Route("share/tournaments")]
[ApiExplorerSettings(IgnoreApi = true)]
public sealed class TournamentShareController : ControllerBase
{
    private readonly ITournamentMarketingService _marketingService;

    public TournamentShareController(ITournamentMarketingService marketingService)
    {
        _marketingService = marketingService;
    }

    [HttpGet("{tournamentId:int}")]
    public async Task<IActionResult> GetSharePage(
        int tournamentId,
        [FromQuery(Name = "ref")] string? refCode,
        CancellationToken cancellationToken)
    {
        var landingResult = await _marketingService.GetLandingAsync(tournamentId, cancellationToken);
        if (!landingResult.IsSuccess)
        {
            return ErrorPage("Không tìm thấy giải đấu", "Giải có thể chưa được công bố, đã bị hủy hoặc liên kết bị gõ sai.");
        }

        var urlResult = await _marketingService.GetRegistrationUrlAsync(
            tournamentId,
            refCode,
            new Uri($"{Request.Scheme}://{Request.Host}{Request.PathBase}/"),
            cancellationToken);
        if (!urlResult.IsSuccess)
        {
            return ErrorPage("Liên kết giới thiệu không hợp lệ", "Mã cộng tác viên trong liên kết không đúng hoặc đã bị gỡ. Bạn vẫn có thể xem giải trong danh sách giải.");
        }

        if (!string.IsNullOrWhiteSpace(refCode))
        {
            var normalizedCode = refCode.Trim().ToUpperInvariant();
            var sessionKey = $"affiliate-visit:{normalizedCode}";
            if (HttpContext.Session.GetString(sessionKey) is null)
            {
                var visitResult = await _marketingService.TrackVisitAsync(normalizedCode, cancellationToken);
                if (!visitResult.IsSuccess)
                    return ErrorPage("Liên kết cộng tác viên không hợp lệ", "Mã cộng tác viên trong liên kết không đúng hoặc đã bị gỡ. Bạn vẫn có thể xem giải trong danh sách giải.");
                HttpContext.Session.SetString(sessionKey, "1");
            }
        }

        var landing = landingResult.Data!;
        var encoder = HtmlEncoder.Default;
        var title = encoder.Encode($"{landing.Name} · ETOMS");          // tiêu đề tab + thẻ og
        var heading = encoder.Encode(landing.Name);                      // tiêu đề lớn trên trang (không kèm "· ETOMS")
        var description = encoder.Encode(landing.Description ?? $"Xem thông tin và đăng ký giải {landing.Name} trên ETOMS.");
        var shareUrl = encoder.Encode(new Uri(
            $"{Request.Scheme}://{Request.Host}{Request.PathBase}/share/tournaments/{tournamentId}" +
            (string.IsNullOrWhiteSpace(refCode) ? string.Empty : $"?ref={Uri.EscapeDataString(refCode.Trim().ToUpperInvariant())}")).ToString());
        var landingPath = $"marketing/tournament.html?tournamentId={tournamentId}";
        if (!string.IsNullOrWhiteSpace(refCode))
        {
            landingPath += $"&ref={Uri.EscapeDataString(refCode.Trim().ToUpperInvariant())}";
        }
        var landingUrl = encoder.Encode(new Uri(
            new Uri($"{Request.Scheme}://{Request.Host}{Request.PathBase}/"),
            landingPath).ToString());
        var imageUrl = ResolveImageUrl(landing.BannerUrl);
        var imageMeta = imageUrl.Length == 0 ? string.Empty : $"<meta property=\"og:image\" content=\"{imageUrl}\">";

        var head = $$"""
              <meta name="description" content="{{description}}">
              <meta property="og:type" content="website">
              <meta property="og:title" content="{{title}}">
              <meta property="og:description" content="{{description}}">
              <meta property="og:url" content="{{shareUrl}}">
              {{imageMeta}}
              <meta name="twitter:card" content="{{(imageUrl.Length == 0 ? "summary" : "summary_large_image")}}">
            """;
        // Giờ lưu UTC (không có Z) — người xem ở Việt Nam nên đổi sang UTC+7 trước khi lấy ngày.
        var body = $$"""
                <p class="muted">{{encoder.Encode(landing.GameName)}} · {{encoder.Encode(landing.GameShortCode)}}</p>
                <h1>{{heading}}</h1>
                <p>{{description}}</p>
                {{(imageUrl.Length == 0 ? string.Empty : $"<img src=\"{imageUrl}\" alt=\"Ảnh giới thiệu giải\">")}}
                <p class="muted">Bắt đầu {{landing.StartAt.AddHours(7):HH:mm dd/MM/yyyy}} · Đã đăng ký {{landing.RegisteredTeams}}/{{landing.MaxTeams}} đội</p>
                <a class="btn" href="{{landingUrl}}">Xem thông tin và đăng ký</a>
            """;
        return Page(title, head, body, StatusCodes.Status200OK);
    }

    // Link chia sẻ lỗi (giải không công khai, mã cộng tác viên sai): trang báo lỗi cùng kiểu, có đường quay lại —
    // trước 23/12 trả một dòng chữ đen trên nền trắng, người được gửi link không biết làm gì tiếp.
    private ContentResult ErrorPage(string heading, string detail)
    {
        var encoder = HtmlEncoder.Default;
        var body = $$"""
                <p class="muted">ETOMS · Thể thao điện tử</p>
                <h1>{{encoder.Encode(heading)}}</h1>
                <p>{{encoder.Encode(detail)}}</p>
                <a class="btn" href="{{encoder.Encode($"{Request.PathBase}/tournament/index.html")}}">Xem danh sách giải đấu</a>
            """;
        return Page(encoder.Encode(heading + " · ETOMS"), "<meta name=\"robots\" content=\"noindex\">", body, StatusCodes.Status404NotFound);
    }

    // Khung HTML chung của trang chia sẻ: nền tối cố định, chữ sáng (không phụ thuộc giao diện sáng/tối của trình duyệt).
    private static ContentResult Page(string encodedTitle, string headExtra, string body, int statusCode)
    {
        var html = $$"""
            <!doctype html>
            <html lang="vi">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <meta name="color-scheme" content="dark">
              <title>{{encodedTitle}}</title>
              {{headExtra}}
              <style>
                body{margin:0;background:#111827;color:#f5f7fc;font:16px/1.6 Inter,"Segoe UI",Arial,sans-serif}
                main{max-width:760px;margin:8vh auto;padding:32px}
                article{padding:clamp(24px,6vw,56px);border-radius:24px;background:linear-gradient(130deg,#1f2937,#312e81)}
                h1{color:#fff;line-height:1.25;margin:.4em 0}
                img{display:block;max-width:100%;max-height:360px;object-fit:cover;border-radius:16px;margin:24px 0}
                .btn{display:inline-block;padding:12px 20px;border-radius:10px;background:#f97316;color:#fff;text-decoration:none;font-weight:bold}
                .btn:hover{background:#ea580c}
                .muted{color:#cbd5e1}
              </style>
            </head>
            <body>
              <main><article>
            {{body}}
              </article></main>
            </body>
            </html>
            """;
        return new ContentResult { Content = html, ContentType = "text/html; charset=utf-8", StatusCode = statusCode };
    }

    private string ResolveImageUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var baseUri = new Uri($"{Request.Scheme}://{Request.Host}{Request.PathBase}/");
        if (!Uri.TryCreate(baseUri, value, out var image)
            || (image.Scheme != Uri.UriSchemeHttps && image.Scheme != Uri.UriSchemeHttp))
        {
            return string.Empty;
        }

        return HtmlEncoder.Default.Encode(image.ToString());
    }
}
