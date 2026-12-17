using System.Net;
using System.Net.Http.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

// Góp ý 25/11: livestream bị gỡ trong lúc người khác đang mở trang → sửa / xóa lại phải nhận thông báo rõ (404), không lỗi máy chủ.
[Collection(ApiCollection.Name)]
public class LivestreamGoneTests(ApiFixture api)
{
    [LocalDbFact]
    public async Task EditOrDeleteAStreamThatWasJustRemoved_ReturnsNotFoundMessage()
    {
        var tid = await Scenario.CreateOngoingAsync(api, $"Giải Kiểm Thử Live gỡ {DateTime.UtcNow:HHmmssfff}", Scenario.FcCaptains[2], Scenario.FcCaptains[3]);
        var org = await api.As(Scenario.Organizer);
        var created = (await (await org.PostAsJsonAsync($"/api/tournaments/{tid}/livestreams",
            new { streamUrl = "https://www.tiktok.com/@etomsdemo/live", title = "Kênh TikTok", status = "LIVE" })).OkJsonAsync()).Data();
        var id = created.GetProperty("livestreamId").GetInt32();
        Assert.Equal("TikTok", created.GetProperty("platformLabel").GetString());

        await (await org.DeleteAsync($"/api/tournaments/{tid}/livestreams/{id}")).OkJsonAsync();

        // Tab khác vẫn đang mở form sửa / bấm xóa lần nữa.
        var put = await org.PutAsJsonAsync($"/api/tournaments/{tid}/livestreams/{id}", new { streamUrl = "https://kick.com/etomsdemo", title = "Sửa", status = "LIVE" });
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        var del = await org.DeleteAsync($"/api/tournaments/{tid}/livestreams/{id}");
        Assert.Equal(HttpStatusCode.NotFound, del.StatusCode);
        Assert.Contains("livestream", (await del.ReadJsonAsync()).Str("message"), StringComparison.OrdinalIgnoreCase);

        // Người xem tải lại trang Trực tiếp: danh sách trống, không lỗi.
        var list = await (await api.Anonymous().GetAsync($"/api/tournaments/{tid}/livestreams")).OkJsonAsync();
        Assert.Equal(0, list.Data().GetProperty("streams").GetArrayLength());
    }
}
