using System.Net;
using System.Net.Http.Json;
using ETOMS_API.Tests.Integration.Infrastructure;

namespace ETOMS_API.Tests.Integration;

// Góp ý 25/11: tạo giải xong phải ở trạng thái Bản nháp (còn sửa được), chỉ công bố khi người tạo xác nhận.
[Collection(ApiCollection.Name)]
public class TournamentDraftPublishTests(ApiFixture api)
{
    private static Task<string?> Status(int tid) => TestDb.ScalarAsync<string>("SELECT Status FROM Tournament WHERE TournamentID=@t", ("@t", tid));

    [LocalDbFact]
    public async Task WizardLastStep_KeepsDraft_PublishNeedsTheCreatorsConfirmation()
    {
        var org = await api.As(Scenario.Organizer);
        var tid = await Scenario.CreatePublishedAsync(org, $"Giải Kiểm Thử Bản nháp {DateTime.UtcNow:HHmmssfff}", publish: false);

        // Bước 6: lưu yêu cầu hồ sơ — giải vẫn là Bản nháp, chưa hiện trên cổng công khai.
        await (await org.PutAsJsonAsync($"/api/TournamentSetup/{tid}/step6-requirements",
            new { requireStudentCard = false, requirePaymentBill = false, requireIgnVerify = true })).OkJsonAsync();
        Assert.Equal("DRAFT", await Status(tid));
        Assert.True(await TestDb.ScalarAsync<bool>("SELECT RequireInGameName FROM Tournament WHERE TournamentID=@t", ("@t", tid)));
        Assert.Equal(HttpStatusCode.NotFound, (await api.Anonymous().GetAsync($"/api/tournaments/{tid}/overview")).StatusCode);

        // Bản nháp còn sửa được, và chưa đủ điều kiện (chưa có thể lệ) thì không xuất bản được.
        await (await org.PutAsJsonAsync($"/api/TournamentSetup/{tid}/step6-requirements",
            new { requireStudentCard = true, requirePaymentBill = false, requireIgnVerify = true })).OkJsonAsync();
        var status = await (await org.GetAsync($"/api/tournaments/{tid}/publish-status")).OkJsonAsync();
        Assert.False(status.GetProperty("canPublish").GetBoolean());
        Assert.False((await org.PostAsync($"/api/tournaments/{tid}/publish", null)).IsSuccessStatusCode);
        Assert.Equal("DRAFT", await Status(tid));

        // Người tạo soạn thể lệ rồi xác nhận xuất bản → PUBLISHED.
        await (await org.PutAsJsonAsync($"/api/tournaments/{tid}/rulebook", new { content = "<p>Thể lệ giải kiểm thử: thi đấu theo luật của tựa game.</p>", baseVersion = 1 })).OkJsonAsync();
        await (await org.PostAsync($"/api/tournaments/{tid}/publish", null)).OkJsonAsync();
        Assert.Equal("PUBLISHED", await Status(tid));

        // Đã công bố thì bước 6 không còn sửa được (trả lỗi, không đổi trạng thái).
        Assert.False((await org.PutAsJsonAsync($"/api/TournamentSetup/{tid}/step6-requirements",
            new { requireStudentCard = false, requirePaymentBill = false, requireIgnVerify = false })).IsSuccessStatusCode);
    }
}
