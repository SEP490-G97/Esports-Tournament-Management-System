using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using ETOMS_API.Exceptions;
using ETOMS_API.Services.Interface;
using ETOMS_API.Tests.Integration.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;

namespace ETOMS_API.Tests.Integration;

public class GlobalExceptionHandlerMapTests
{
    private static MySqlException Sql(int number) => (MySqlException)Activator.CreateInstance(typeof(MySqlException),
        BindingFlags.Instance | BindingFlags.NonPublic, null, ["Duplicate entry 'x' for key 'UX_Team_Name'", number], null)!;

    public static TheoryData<Exception, int> Cases => new()
    {
        { new BadRequestException("Sai"), 400 }, { new ForbiddenException("Cấm"), 403 },
        { new NotFoundException("Không có"), 404 }, { new ConflictException("Trùng"), 409 },
        { new DbUpdateConcurrencyException("x"), 409 },
        { new DbUpdateException("x", Sql(1452)), 409 }, { new DbUpdateException("x", Sql(1062)), 409 },
        { new DbUpdateException("x", Sql(3819)), 400 }, { new DbUpdateException("x", Sql(9999)), 500 },
        { new BadHttpRequestException("too large", 413), 413 }, { new BadHttpRequestException("bad"), 400 },
        { new IOException("connection reset"), 503 }, { new NullReferenceException("Object reference"), 500 },
    };

    [Theory, MemberData(nameof(Cases))]
    public void Map_ReturnsStatus_AndNeverLeaksSystemMessage(Exception ex, int status)
    {
        var (code, message) = GlobalExceptionHandler.Map(ex);
        Assert.Equal(status, code);
        if (ex is AppException) Assert.Equal(ex.Message, message);
        else Assert.DoesNotContain(ex.GetBaseException().Message, message);
    }
}

[Collection(ApiCollection.Name)]
public class GlobalExceptionHandlerPipelineTests(ApiFixture api)
{
    public class Throwing : DispatchProxy
    {
        public Exception Error = null!;
        protected override object? Invoke(MethodInfo? m, object?[]? a) => throw Error;
    }

    private static T Fake<T>(Exception ex) where T : class
    {
        var p = DispatchProxy.Create<T, Throwing>();
        ((Throwing)(object)p).Error = ex;
        return p;
    }

    private HttpClient ClientWith<T>(Exception ex) where T : class => api.Factory!
        .WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddScoped(_ => Fake<T>(ex)))).CreateClient();

    [LocalDbFact]
    public async Task UnexpectedError_Returns500Json_WithoutInternalMessage()
    {
        var res = await ClientWith<IRecruitmentService>(new InvalidOperationException("Sequence contains no elements")).GetAsync("/api/Recruitment/board");
        Assert.Equal(HttpStatusCode.InternalServerError, res.StatusCode);
        var json = await res.ReadJsonAsync();
        Assert.StartsWith("Hệ thống gặp lỗi", json.Str("message"));
        Assert.NotNull(json.Str("traceId"));
        Assert.DoesNotContain("Sequence", json.GetRawText());
    }

    [LocalDbFact]
    public async Task DeadConnection_ReadRetriedThen503()
    {
        var res = await ClientWith<IRecruitmentService>(new IOException("reset")).GetAsync("/api/Recruitment/board");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        Assert.Contains("cơ sở dữ liệu", (await res.ReadJsonAsync()).Str("message"));
    }

    [LocalDbFact]
    public async Task AuthPost_ReturnsJson_NotHtmlPage()
    {
        var res = await ClientWith<IAuthService>(new NullReferenceException("boom"))
            .PostAsJsonAsync("/auth/login", new { email = "a@b.vn", password = "Matkhau@123", remember = false });
        Assert.Equal(HttpStatusCode.InternalServerError, res.StatusCode);
        Assert.StartsWith("Hệ thống gặp lỗi", (await res.ReadJsonAsync()).Str("message"));
    }

    [LocalDbFact]
    public async Task BusinessErrors_KeepVietnameseMessage_AndStatus()
    {
        var (player, _, _) = await TeamApiTests.NewPlayerAsync(api, "geh");
        var res = await player.PostAsJsonAsync("/api/Recruitment/apply", new { postId = 99999999, message = "Xin vào đội" });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal("Bài đăng tuyển không tồn tại hoặc đã đóng.", (await res.ReadJsonAsync()).Str("message"));
    }
}
