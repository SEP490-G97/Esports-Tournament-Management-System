using ETOMS_API.DTOs.Tournament;
using ETOMS_API.Services.Interface;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using ETOMS_API.Repositories;
using ETOMS_API.Utils;

namespace ETOMS_API.Controllers;

// POR-02 / UC-36: danh sách & tìm kiếm giải — công khai, khách không cần tài khoản.
[Route("api/tournaments")]
public sealed class TournamentDirectoryController : ApiControllerBase
{
    private readonly ITournamentDirectoryService _directory;
    private readonly ICurrentUser _currentUser;
    private readonly IMemoryCache _cache;

    public TournamentDirectoryController(ITournamentDirectoryService directory, ICurrentUser currentUser, IMemoryCache cache)
    {
        _directory = directory;
        _currentUser = currentUser;
        _cache = cache;
    }

    // GET /api/tournaments/{id}/overview — POR-03, công khai (giải Nháp chỉ BTC của giải xem được).
    [HttpGet("{tournamentId:int}/overview")]
    public async Task<IActionResult> Overview(int tournamentId, CancellationToken ct)
        => FromResult(await _directory.GetOverviewAsync(tournamentId, _currentUser.UserId, ct));

    // GET /api/tournaments/{id}/participants — POR-04, công khai.
    [HttpGet("{tournamentId:int}/participants")]
    public async Task<IActionResult> Participants(int tournamentId, CancellationToken ct)
        => FromResult(await _directory.GetParticipantsAsync(tournamentId, _currentUser.UserId, ct));

    // GET /api/tournaments?q=&gameId=&state=&from=&to=&region=&fee=&sort=&page=&pageSize=
    [HttpGet]
    // 12/12: danh sách công khai (không phụ thuộc người xem) → giữ 30 giây theo đúng bộ lọc. Khóa gắn DataStamp nên máy chủ
    // này vừa ghi DB thì lần đọc sau lấy bản mới; thay đổi từ máy khác trên DB chung trễ tối đa 30 giây.
    // Trang chủ gọi danh sách giải 3 lần mỗi lượt mở — DB chung ở xa (~200 ms/truy vấn) nên đây là phần chậm nhất.
    public async Task<IActionResult> Search([FromQuery] TournamentDirectoryQuery query, CancellationToken ct)
    {
        var key = DataStamp.Key("dir:" + (Request.QueryString.Value ?? string.Empty).ToLowerInvariant());
        if (_cache.TryGetValue(key, out Result<TournamentDirectoryPage>? hit) && hit is not null) return FromResult(hit);
        var result = await _directory.SearchAsync(query, ct);
        if (result.IsSuccess) _cache.Set(key, result, TimeSpan.FromSeconds(30));
        return FromResult(result);
    }

    // GET /api/tournaments/filters — tựa game, khu vực để đổ vào ô lọc.
    [HttpGet("filters")]
    public async Task<IActionResult> Filters(CancellationToken ct)
        => Ok(new { message = string.Empty, data = await _directory.GetFiltersAsync(ct) });
}
