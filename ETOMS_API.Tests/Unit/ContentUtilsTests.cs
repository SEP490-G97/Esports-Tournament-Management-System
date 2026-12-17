using System.Text;
using ETOMS_API.Models;
using ETOMS_API.Utils;
using Microsoft.EntityFrameworkCore;

namespace ETOMS_API.Tests.Unit;

public class StreamEmbedTests
{
    [Theory]
    [InlineData(null, "Vui lòng nhập link livestream.")]
    [InlineData("   ", "Vui lòng nhập link livestream.")]
    [InlineData("not a url", "Link livestream không hợp lệ.")]
    [InlineData("http://youtube.com/watch?v=abcdefghijk", "Link livestream phải bắt đầu bằng https://")]
    [InlineData("https://user:pass@youtube.com/live/abcdefghijk", "Link livestream không hợp lệ.")]
    public void Validate_RejectsBadLinks(string? raw, string message)
        => Assert.Equal(message, StreamEmbed.Validate(raw, out _));

    [Fact]
    public void Validate_RejectsOverlongLink()
        => Assert.Equal("Link livestream tối đa 500 ký tự.", StreamEmbed.Validate("https://a.com/" + new string('x', 500), out _));

    [Fact]
    public void Validate_AcceptsHttpsLink()
    {
        Assert.Null(StreamEmbed.Validate(" https://www.youtube.com/watch?v=abcdefghijk ", out var uri));
        Assert.Equal("www.youtube.com", uri!.Host);
    }

    [Theory]
    [InlineData("https://youtu.be/abcdefghijk", "YOUTUBE")]
    [InlineData("https://m.youtube.com/watch?v=abcdefghijk", "YOUTUBE")]
    [InlineData("https://fb.watch/xyz", "FACEBOOK")]
    [InlineData("https://www.facebook.com/page/videos/123", "FACEBOOK")]
    [InlineData("https://www.twitch.tv/somechannel", "TWITCH")]
    [InlineData("https://notyoutube.com/watch?v=abcdefghijk", "OTHER")]
    [InlineData("https://kick.com/abc", "OTHER")]
    public void DetectPlatform_MatchesHostAndSubdomains(string url, string expected)
        => Assert.Equal(expected, StreamEmbed.DetectPlatform(new Uri(url)));

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=abcdefghijk", "https://www.youtube.com/embed/abcdefghijk")]
    [InlineData("https://youtu.be/abcdefghijk", "https://www.youtube.com/embed/abcdefghijk")]
    [InlineData("https://www.youtube.com/live/abcdefghijk", "https://www.youtube.com/embed/abcdefghijk")]
    [InlineData("https://www.youtube.com/@channel/live", null)]
    [InlineData("https://www.youtube.com/watch?v=short", null)]
    public void EmbedUrl_Youtube(string url, string? expected)
        => Assert.Equal(expected, StreamEmbed.EmbedUrl("YOUTUBE", url));

    [Theory]
    [InlineData("https://www.twitch.tv/SomeChannel", "https://player.twitch.tv/?channel=somechannel")]
    [InlineData("https://www.twitch.tv/videos/123456", "https://player.twitch.tv/?video=123456")]
    [InlineData("https://www.twitch.tv/directory", null)]
    public void EmbedUrl_Twitch(string url, string? expected)
        => Assert.Equal(expected, StreamEmbed.EmbedUrl("TWITCH", url));

    [Fact]
    public void EmbedUrl_FacebookVideoIsEscaped()
    {
        var url = "https://www.facebook.com/page/videos/123";
        Assert.Equal("https://www.facebook.com/plugins/video.php?show_text=false&href=" + Uri.EscapeDataString(url),
            StreamEmbed.EmbedUrl("FACEBOOK", url));
    }

    [Fact]
    public void EmbedUrl_FacebookPageIsNotEmbedded()
        => Assert.Null(StreamEmbed.EmbedUrl("FACEBOOK", "https://www.facebook.com/somepage"));

    // Góp ý 25/11: link của nền tảng nào cũng gắn được; nhúng bằng trình phát chính thức nếu nền tảng có.
    [Theory]
    [InlineData("https://kick.com/abc", "https://player.kick.com/abc")]
    [InlineData("https://www.tiktok.com/@kenh/video/7300000000000000000", "https://www.tiktok.com/embed/v2/7300000000000000000")]
    [InlineData("https://vimeo.com/123456", "https://player.vimeo.com/video/123456")]
    [InlineData("https://vimeo.com/event/987", "https://vimeo.com/event/987/embed")]
    [InlineData("https://www.dailymotion.com/video/x8abc12", "https://www.dailymotion.com/embed/video/x8abc12")]
    [InlineData("https://dai.ly/x8abc12", "https://www.dailymotion.com/embed/video/x8abc12")]
    public void EmbedUrl_OtherKnownPlatformsUseTheirPlayer(string url, string expected)
    {
        Assert.Equal(expected, StreamEmbed.EmbedUrl("OTHER", url));
        Assert.Equal(StreamEmbed.KindPlayer, StreamEmbed.EmbedKind("OTHER", url));
    }

    // TikTok live và các mạng xã hội chặn nhúng → chỉ mở link; trang lạ → nhúng thẳng trang đó.
    [Fact]
    public void EmbedUrl_OtherPlatformsBlockingFramesAreOpenOnly_UnknownSitesAreEmbeddedAsPage()
    {
        Assert.Null(StreamEmbed.EmbedUrl("OTHER", "https://www.tiktok.com/@huanh050o/live"));
        Assert.Null(StreamEmbed.EmbedKind("OTHER", "https://www.instagram.com/someone/live/"));
        var site = "https://stream.clb-esports.vn/live/ban-ket-1";
        Assert.Equal(site, StreamEmbed.EmbedUrl("OTHER", site));
        Assert.Equal(StreamEmbed.KindPage, StreamEmbed.EmbedKind("OTHER", site));
    }

    [Theory]
    [InlineData("OTHER", "https://www.tiktok.com/@kenh/live", "TikTok")]
    [InlineData("OTHER", "https://kick.com/abc", "Kick")]
    [InlineData("OTHER", "https://www.stream.clb-esports.vn/live", "stream.clb-esports.vn")]
    [InlineData("YOUTUBE", "https://youtu.be/abcdefghijk", "YouTube")]
    public void PlatformLabel_FromLinkForOtherPlatforms(string code, string url, string label)
        => Assert.Equal(label, StreamEmbed.PlatformLabel(code, url));

    [Theory]
    [InlineData("YOUTUBE", "YouTube")]
    [InlineData("TWITCH", "Twitch")]
    [InlineData("OTHER", "Nền tảng khác")]
    public void PlatformLabel_IsVietnamese(string code, string label)
        => Assert.Equal(label, StreamEmbed.PlatformLabel(code));

    [Theory]
    [InlineData("LIVE", "Đang phát")]
    [InlineData("ENDED", "Đã kết thúc")]
    [InlineData("SCHEDULED", "Sắp phát")]
    public void StatusLabel_IsVietnamese(string code, string label)
        => Assert.Equal(label, StreamEmbed.StatusLabel(code));
}

public class ImageHeaderTests
{
    private static byte[] Png(int w, int h)
    {
        var b = new byte[32];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(b, 0);
        b[16] = (byte)(w >> 24); b[17] = (byte)(w >> 16); b[18] = (byte)(w >> 8); b[19] = (byte)w;
        b[20] = (byte)(h >> 24); b[21] = (byte)(h >> 16); b[22] = (byte)(h >> 8); b[23] = (byte)h;
        return b;
    }

    private static byte[] Jpeg(int w, int h) => new byte[]
    {
        0xFF, 0xD8,
        0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00,
        0xFF, 0xC0, 0x00, 0x11, 0x08, (byte)(h >> 8), (byte)h, (byte)(w >> 8), (byte)w, 0x03, 0, 0, 0, 0
    };

    [Fact]
    public void Read_DetectsPngDimensions()
        => Assert.Equal(new ImageHeader.Info(".png", 640, 480), ImageHeader.Read(new MemoryStream(Png(640, 480))));

    [Fact]
    public void Read_DetectsJpegDimensions()
        => Assert.Equal(new ImageHeader.Info(".jpg", 300, 200), ImageHeader.Read(new MemoryStream(Jpeg(300, 200))));

    [Fact]
    public void Read_RejectsNonImageEvenWithImageName()
        => Assert.Null(ImageHeader.Read(new MemoryStream(Encoding.UTF8.GetBytes("<script>alert(1)</script>"))));

    [Fact]
    public void Read_RejectsEmptyStream()
        => Assert.Null(ImageHeader.Read(new MemoryStream()));
}

public class OrganizationDocumentNameTests
{
    [Fact]
    public void PrefixAndParse_RoundTripVietnameseName()
    {
        var stored = OrganizationDocumentName.Prefix(2, "Giấy phép kinh doanh.pdf") + new string('a', 32) + ".pdf";
        var (type, name) = OrganizationDocumentName.Parse("/private/" + stored);
        Assert.Equal(2, type);
        Assert.Equal("Giấy phép kinh doanh.pdf", name);
    }

    [Fact]
    public void Prefix_TruncatesLongNamesTo60Bytes()
    {
        var stored = OrganizationDocumentName.Prefix(0, new string('đ', 100)) + new string('b', 32) + ".png";
        var (_, name) = OrganizationDocumentName.Parse(stored);
        Assert.True(Encoding.UTF8.GetByteCount(name!) <= 60);
    }

    [Fact]
    public void Prefix_StripsDirectoryFromOriginalName()
    {
        var stored = OrganizationDocumentName.Prefix(1, @"C:\Users\x\scan.jpg") + new string('c', 32) + ".jpg";
        Assert.Equal("scan.jpg", OrganizationDocumentName.Parse(stored).OriginalName);
    }

    [Fact]
    public void Prefix_NegativeTypeThrows()
        => Assert.Throws<ArgumentOutOfRangeException>(() => OrganizationDocumentName.Prefix(-1, "a.pdf"));

    [Theory]
    [InlineData(null)]
    [InlineData("random-file.pdf")]
    [InlineData("d1-abc-notaguid.pdf")]
    public void Parse_UnrecognisedNamesReturnNulls(string? url)
        => Assert.Equal((null, null), OrganizationDocumentName.Parse(url));
}

public class StatusTextTests
{
    [Theory]
    [InlineData("DRAFT", "Nháp")]
    [InlineData("PUBLISHED", "Đã xuất bản")]
    [InlineData("ONGOING", "Đang diễn ra")]
    [InlineData("COMPLETED", "Đã kết thúc")]
    [InlineData("CANCELLED", "Đã hủy")]
    [InlineData("UNKNOWN", "UNKNOWN")]
    public void Tournament_MapsToVietnamese(string code, string label)
        => Assert.Equal(label, StatusText.Tournament(code));

    [Theory]
    [InlineData("PENDING", "Chờ duyệt")]
    [InlineData("APPROVED", "Đã duyệt")]
    [InlineData("WAITLISTED", "Hàng đợi")]
    [InlineData("REJECTED", "Từ chối")]
    [InlineData("WITHDRAWN", "Đã rút")]
    [InlineData("DISQUALIFIED", "Bị tước quyền")]
    public void Registration_MapsToVietnamese(string code, string label)
        => Assert.Equal(label, StatusText.Registration(code));

    [Theory]
    [InlineData("READY", "Sẵn sàng")]
    [InlineData("LIVE", "Đang đấu")]
    [InlineData("WAITING_REPORT", "Chờ báo cáo")]
    [InlineData("DISPUTED", "Tranh chấp")]
    [InlineData("VERIFIED", "Đã xác nhận")]
    [InlineData("WALKOVER", "Thắng trắng")]
    public void Match_MapsToVietnamese(string code, string label)
        => Assert.Equal(label, StatusText.Match(code));

    [Theory]
    [InlineData("LIVE", "badge-active")]
    [InlineData("DISPUTED", "badge-danger")]
    [InlineData("WAITING_REPORT", "badge-gold")]
    [InlineData("READY", "badge-soft")]
    public void MatchClass_PicksBadge(string code, string css)
        => Assert.Equal(css, StatusText.MatchClass(code));

    [Theory]
    [InlineData("CONFLICTING_REPORT", "Hai báo cáo lệch nhau")]
    [InlineData("REPORT_TIMEOUT", "Quá hạn báo cáo")]
    [InlineData("FLAGGED", "Bị cắm cờ")]
    public void DisputeReason_MapsToVietnamese(string code, string label)
        => Assert.Equal(label, StatusText.DisputeReason(code));
}

public class RichTextSanitizerTests
{
    [Fact]
    public void Sanitize_RemovesScriptAndItsCode()
    {
        var html = RichTextSanitizer.Sanitize("<p>Xin chào</p><script>alert('x')</script>");
        Assert.DoesNotContain("script", html);
        Assert.DoesNotContain("alert", html);
        Assert.Contains("Xin chào", html);
    }

    [Fact]
    public void Sanitize_RemovesEventHandlersAndImages()
    {
        var html = RichTextSanitizer.Sanitize("<p onclick=\"steal()\">a</p><img src=x onerror=alert(1)>");
        Assert.DoesNotContain("onclick", html);
        Assert.DoesNotContain("<img", html);
    }

    [Fact]
    public void Sanitize_DropsJavascriptLinksKeepsHttps()
    {
        Assert.DoesNotContain("javascript:", RichTextSanitizer.Sanitize("<a href=\"javascript:alert(1)\">x</a>"));
        Assert.Contains("href=\"https://etoms.vn\"", RichTextSanitizer.Sanitize("<a href=\"https://etoms.vn\">x</a>"));
    }

    [Fact]
    public void Sanitize_KeepsBasicFormatting()
        => Assert.Equal("<p><strong>Đậm</strong> <em>nghiêng</em></p>", RichTextSanitizer.Sanitize("<p><strong>Đậm</strong> <em>nghiêng</em></p>"));

    [Theory]
    [InlineData("<div><br></div>", false)]
    [InlineData("<p>&nbsp;</p>", false)]
    [InlineData("<p>Thể lệ</p>", true)]
    public void HasText_DetectsEmptyEditorContent(string html, bool expected)
        => Assert.Equal(expected, RichTextSanitizer.HasText(html));
}

public class DefaultRulesetTests
{
    private static GameRuleset Rs(int id, int gameId, string status, int min, int max, int subs) => new()
    {
        GameRulesetId = id, GameId = gameId, Status = status, MinStarters = min, MaxStarters = max, MaxSubstitutes = subs
    };

    [Fact]
    public void Pick_ChoosesFirstActiveRulesetMatchingRoster()
    {
        var t = new Tournament { GameId = 7, StarterCount = 5, MaxSubstitutes = 2 };
        var picked = DefaultRuleset.Pick(new[]
        {
            Rs(3, 7, "ACTIVE", 5, 5, 2),
            Rs(1, 7, "INACTIVE", 5, 5, 2),
            Rs(2, 7, "ACTIVE", 5, 5, 3),
            Rs(4, 8, "ACTIVE", 5, 5, 2)
        }, t);
        Assert.Equal(2, picked!.GameRulesetId);
    }

    [Fact]
    public void Pick_ReturnsNullWhenRosterSizeOutsideAllRulesets()
    {
        var t = new Tournament { GameId = 7, StarterCount = 1, MaxSubstitutes = 0 };
        Assert.Null(DefaultRuleset.Pick(new[] { Rs(1, 7, "ACTIVE", 3, 5, 2) }, t));
    }

    [Fact]
    public void Pick_RejectsWhenTournamentAllowsMoreSubstitutesThanRuleset()
    {
        var t = new Tournament { GameId = 7, StarterCount = 5, MaxSubstitutes = 4 };
        Assert.Null(DefaultRuleset.Pick(new[] { Rs(1, 7, "ACTIVE", 5, 5, 2) }, t));
    }
}
