using System.Data;
using ETOMS_API.Utils;
using ETOMS_API.DTOs.Bracket;
using ETOMS_API.Repositories.Interface;
using ETOMS_API.Services.Interface;
using ETOMS_API.Models;
using Microsoft.EntityFrameworkCore;

namespace ETOMS_API.Services.Impl;

// Module BRK: BRK-01 (sinh nhánh + byes), BRK-02 (xếp hạt giống), BRK-03 (khóa nhánh),
// BRK-04 (Single Elimination), BRK-06 (Round Robin).
//
// 1 BracketNode = 1 trận. Node bye (số đội lẻ) có IsBye=true + SeedTeamId, không tạo Match.
public class BracketService : IBracketService
{
    private readonly IUnitOfWork _uow;
    public const int MaxGroups = 26;   // tên bảng A–Z

    public BracketService(IUnitOfWork uow) => _uow = uow;

    public async Task<IReadOnlyList<SeedingTeamDto>> GetApprovedTeamsAsync(int tournamentId)
    {
        var teams = await _uow.Repository<Registration>().Query()
            .Where(r => r.TournamentId == tournamentId && r.Status == "APPROVED")
            .OrderBy(r => r.ReviewedAt)
            .Select(r => new { r.Team.TeamId, r.Team.Name, r.Team.Tag })
            .ToListAsync();

        var list = new List<SeedingTeamDto>();
        for (int i = 0; i < teams.Count; i++)
            list.Add(new SeedingTeamDto { TeamId = teams[i].TeamId, Name = teams[i].Name, Tag = teams[i].Tag, SeedRank = i + 1, Elo = TeamElo.Start });

        // Elo + bậc hạng (góp ý 30/11). Bậc tính theo vị trí Elo trong giải; bằng Elo thì đội duyệt trước đứng trước.
        var gameId = await _uow.Repository<Tournament>().Query().Where(t => t.TournamentId == tournamentId).Select(t => t.GameId).FirstOrDefaultAsync();
        var elo = await TeamElo.ComputeAsync(_uow, gameId);
        foreach (var t in list)
            if (elo.TryGetValue(t.TeamId, out var r)) { t.Elo = r.Elo; t.MatchesPlayed = r.Played; }
        var byElo = list.OrderByDescending(t => t.Elo).ThenBy(t => t.SeedRank).ToList();
        // 19/12: mọi đội cùng Elo (chưa ai có trận được tính) thì KHÔNG chia bậc — trước đây vẫn chia theo thứ tự duyệt đơn,
        // làm "bốc thăm ngẫu nhiên" thực chất bốc trong từng nhóm theo thứ tự duyệt và bảng Elo hiện bậc không có nghĩa.
        var sameElo = list.Select(t => t.Elo).Distinct().Count() <= 1;
        for (int i = 0; i < byElo.Count; i++)
        {
            byElo[i].Tier = sameElo ? 0 : TeamElo.TierOf(i, byElo.Count);
            byElo[i].TierLabel = sameElo ? "Chưa xếp bậc" : TeamElo.TierNames[byElo[i].Tier];
        }
        return list;
    }

    public async Task<bool> IsOrganizerAsync(int tournamentId, int accountId)
        => await _uow.Repository<Tournament>().AnyAsync(t => t.TournamentId == tournamentId && t.OrganizerAccountId == accountId);

    // ===== BRK-01 + BRK-02 + BRK-04 + BRK-06 =====
    // Sinh (hoặc sinh lại) nhánh đấu: kiểm điều kiện → chốt thứ tự hạt giống → xóa cây cũ → dựng cây mới theo thể thức.
    // Xóa + dựng chung một transaction: lỗi giữa chừng thì cây CŨ còn nguyên, không có trạng thái dở dang.
    public async Task<Result> GenerateBracketAsync(int tournamentId, GenerateBracketRequest request, int organizerAccountId)
    {
        using var opLock = TournamentOpLock.TryEnter(tournamentId); // chặn bấm nhiều lần / 2 tab chạy song song
        if (opLock is null) return Result.Failure(TournamentOpLock.BusyMessage, StatusCodes.Status409Conflict);
        var tournament = await _uow.Repository<Tournament>().GetByIdAsync(tournamentId);
        if (tournament is null) return Result.Failure("Không tìm thấy giải đấu.");
        if (CannotGenerateReason(tournament, organizerAccountId) is { } blocked) return Result.Failure(blocked);

        var approved = await GetApprovedTeamsAsync(tournamentId);
        if (NotEnoughTeamsReason(tournament, approved.Count) is { } tooFew) return Result.Failure(tooFew);

        var (seedOrder, randomSeed, seedError) = ChooseSeedOrder(request, approved);
        if (seedError is not null) return Result.Failure(seedError);

        await using var transaction = await _uow.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await DeleteOldBracketAsync(tournamentId);
        // HYBRID dùng chung bộ sinh vòng bảng với ROUND_ROBIN (đã chia theo Tournament.GroupCount) —
        // vòng knockout sau vòng bảng do StageTransitionService (BRK-08) tạo riêng khi vòng bảng xong.
        if (tournament.Format is "ROUND_ROBIN" or "HYBRID")
            await GenerateRoundRobinAsync(tournament, seedOrder!, request.SeedingMethod, randomSeed);
        else if (DoubleElimination.IsDoubleElimination(tournament.Format))
            await GenerateDoubleEliminationAsync(tournament, seedOrder!, request.SeedingMethod, randomSeed);
        else
            await GenerateSingleEliminationAsync(tournament, seedOrder!, request.SeedingMethod, randomSeed);
        await transaction.CommitAsync();
        return Result.Success("Đã sinh nhánh đấu thành công.");
    }

    // Giải không cho sinh nhánh lúc này (sai người, đã khóa, đã xong / hủy, còn nhận đăng ký) → lý do; được thì null.
    private static string? CannotGenerateReason(Tournament tournament, int organizerAccountId)
    {
        if (tournament.OrganizerAccountId != organizerAccountId) return "Chỉ ban tổ chức của giải được sinh nhánh đấu.";
        if (tournament.BracketLockedAt != null) return "Nhánh đấu đã khóa, không thể sinh lại.";
        if (tournament.Status is "COMPLETED" or "CANCELLED") return "Giải đã kết thúc hoặc đã hủy.";
        // UC-20: Ban tổ chức đóng đăng ký rồi mới sinh nhánh — còn nhận đăng ký thì danh sách đội chưa chốt.
        if (DateTime.UtcNow < tournament.RegCloseAt)
            return $"Giải còn nhận đăng ký đến {tournament.RegCloseAt.AddHours(7):HH:mm dd/MM/yyyy}. Chỉ sinh nhánh sau khi đóng đăng ký.";
        return null;
    }

    // Đủ đội và số bảng hợp lệ chưa → lý do; được thì null.
    private static string? NotEnoughTeamsReason(Tournament tournament, int approvedCount)
    {
        // Nhóm chốt 23/11: phải có NHIỀU HƠN MỘT NỬA số suất được duyệt (không dưới 2; Loại kép 3) mới sinh nhánh / khai mạc.
        var minTeams = TournamentLifecycle.MinTeams(tournament.Format, tournament.MaxTeams);
        if (approvedCount < minTeams)
            return $"Cần ít nhất {minTeams} đội đã được duyệt (hơn một nửa trong {tournament.MaxTeams} suất) để sinh nhánh đấu — hiện có {approvedCount} đội. Hãy gia hạn đăng ký hoặc hủy giải.";
        // Tên bảng là một chữ cái A–Z: quá 26 bảng thì bảng thứ 27 thành ký hiệu "[" (09/12).
        if (tournament.Format is "ROUND_ROBIN" or "HYBRID" && (tournament.GroupCount ?? 1) > MaxGroups)
            return $"Tối đa {MaxGroups} bảng (đặt tên A–Z), giải đang đặt {tournament.GroupCount} bảng. Hãy giảm số bảng ở trang Sửa thông tin giải.";
        return null;
    }

    // Thứ tự hạt giống (phần tử 0 = hạt giống 1) theo phương thức BTC chọn. Đổi request.SeedingMethod về đúng giá trị
    // được lưu ở BracketNode (CHECK chỉ có BY_RANKING / RANDOM_DRAW / MANUAL).
    private static (List<int>? Order, int? RandomSeed, string? Error) ChooseSeedOrder(GenerateBracketRequest request, IReadOnlyList<SeedingTeamDto> approved)
    {
        switch (request.SeedingMethod)
        {
            // Góp ý 30/11: theo Elo — hạt giống 1 là đội Elo cao nhất; cây chuẩn (1 gặp 8, 4 gặp 5…) nên đội mạnh gặp nhau muộn.
            case "BY_ELO":
                request.SeedingMethod = "BY_RANKING";
                return (approved.OrderByDescending(t => t.Elo).ThenBy(t => t.SeedRank).Select(t => t.TeamId).ToList(), null, null);
            // "Bốc thăm ngẫu nhiên" (góp ý 30/11, gộp 04/12 — không tách lựa chọn riêng): ngẫu nhiên TRONG từng bậc Elo
            // (Kim cương, Bạch kim, Vàng, Bạc), rồi xếp bậc cao làm hạt giống trên. Với cây chuẩn: vòng đầu Kim cương gặp Bạc,
            // Bạch kim gặp Vàng; hai đội Kim cương chỉ gặp nhau từ bán kết. Vòng bảng chia "rắn bò" nên mỗi bảng có đủ các bậc.
            // Chưa đội nào có trận đã tính Elo (mọi đội 1000) thì đúng là bốc thăm ngẫu nhiên hoàn toàn.
            case "TIER_DRAW":
            case "RANDOM_DRAW":
                var randomSeed = Environment.TickCount;
                var rng = new Random(randomSeed);
                request.SeedingMethod = "RANDOM_DRAW";
                return (approved.GroupBy(t => t.Tier).OrderBy(g => g.Key)
                    .SelectMany(g => g.OrderBy(_ => rng.Next())).Select(t => t.TeamId).ToList(), randomSeed, null);
            case "MANUAL":
                var approvedIds = approved.Select(t => t.TeamId).ToHashSet();
                // 23/12: đủ số lượng mà có đội lặp ([A, A, B, C]) cũng phải chặn — không thì một đội đá hai nhánh, một đội mất suất.
                if (request.ManualOrder is null || request.ManualOrder.Count != approved.Count || !request.ManualOrder.All(approvedIds.Contains)
                    || request.ManualOrder.Distinct().Count() != request.ManualOrder.Count)
                    return (null, null, "Thứ tự thủ công không hợp lệ — phải đủ và đúng danh sách đội đã duyệt, mỗi đội đúng một lần.");
                return (request.ManualOrder, null, null);
            case "BY_RANKING": // theo thứ tự duyệt đơn
                return (approved.Select(t => t.TeamId).ToList(), null, null);
            default:
                // 23/12: giá trị lạ trước đây đi thẳng xuống BracketNode.SeedingMethod → CHECK của DB chặn → lỗi khi lưu.
                return (null, null, "Cách xếp hạt giống không hợp lệ. Hãy chọn: theo thứ tự duyệt đơn, bốc thăm ngẫu nhiên, theo Elo hoặc tự xếp tay.");
        }
    }

    // Xóa cây cũ (sinh lại nhánh): các bảng trỏ tới Match phải xóa trước Match, Match trước BracketNode.
    private async Task DeleteOldBracketAsync(int tournamentId)
    {
        var oldMatches = await _uow.Repository<Match>().Query().Where(m => m.TournamentId == tournamentId).ToListAsync();
        var ids = oldMatches.Select(m => m.MatchId).ToList();
        if (ids.Count > 0)
        {
            await RemoveAllAsync<MatchReport>(r => ids.Contains(r.MatchId));
            await RemoveAllAsync<Dispute>(d => ids.Contains(d.MatchId));
            await RemoveAllAsync<Livestream>(l => l.MatchId.HasValue && ids.Contains(l.MatchId.Value));
            await RemoveAllAsync<MatchChatMessage>(c => ids.Contains(c.MatchId));
            await RemoveAllAsync<MatchGame>(g => ids.Contains(g.MatchId));
            await RemoveAllAsync<MatchRequest>(q => ids.Contains(q.MatchId));
            await RemoveAllAsync<Penalty>(p => p.MatchId.HasValue && ids.Contains(p.MatchId.Value));
            // 14/12: cấm/chọn bản đồ (MatchPickBan, GRL-07) cũng trỏ tới Match — thiếu bước này thì sinh lại nhánh lỗi
            // FK_MatchPickBan_Match. Bảng mới có ở một số database (tự dò, xem PendingTables): chưa có bảng thì bỏ qua.
            try { await RemoveAllAsync<MatchPickBan>(pb => ids.Contains(pb.MatchId)); }
            catch (System.Data.Common.DbException) { /* database chưa có bảng MatchPickBan */ }
            await _uow.SaveChangesAsync();
        }
        foreach (var m in oldMatches) _uow.Repository<Match>().Remove(m);
        await RemoveAllAsync<BracketNode>(n => n.TournamentId == tournamentId);
        await _uow.SaveChangesAsync();
    }

    private async Task RemoveAllAsync<T>(System.Linq.Expressions.Expression<Func<T, bool>> where) where T : class
    {
        foreach (var row in await _uow.Repository<T>().Query().Where(where).ToListAsync()) _uow.Repository<T>().Remove(row);
    }

    // ===== BRK-04: thuật toán Single Elimination (có byes) =====
    private async Task GenerateSingleEliminationAsync(Tournament tournament, List<int> seedOrder, string seedingMethod, int? randomSeed)
    {
        int n = seedOrder.Count;
        int size = NextPowerOfTwo(n);
        var positions = StandardSeedOrder(size); // positions[i] = seed-rank (1-based) đứng ở vị trí i (0-based)

        int?[] slots = new int?[size];
        for (int i = 0; i < size; i++)
        {
            int seedRank = positions[i];
            slots[i] = seedRank <= n ? seedOrder[seedRank - 1] : (int?)null;
        }

        int totalRounds = (int)Math.Log2(size);

        // Dựng cả cây trong bộ nhớ rồi lưu theo lô như loại kép (09/12: trước đây mỗi nút / trận một lượt lưu —
        // 128 đội ~320 lệnh SQL, DB chung ở xa ~170 ms/lệnh => gần 1 phút). Lượt 1 lấy ID nút, lượt 2 nối cha + tạo trận.
        BracketNode NewNode(int round, int pos) => new()
        {
            TournamentId = tournament.TournamentId,
            StageNo = 1,
            StageType = "KNOCKOUT",
            RoundNo = round,
            PositionInRound = pos,
            NodeType = "MATCH_SLOT",
            SeedingMethod = seedingMethod,
            SeedingRandomSeed = randomSeed,
            Status = "DRAFT",
            IsBye = false
        };

        var rounds = new List<List<BracketNode>>();
        var first = new List<BracketNode>();
        for (int k = 0; k < size / 2; k++)
        {
            int? teamA = slots[2 * k], teamB = slots[2 * k + 1];
            var node = NewNode(1, k + 1);
            if (teamA.HasValue != teamB.HasValue)
            {
                node.IsBye = true;
                node.SeedTeamId = teamA ?? teamB;
            }
            first.Add(node);
        }
        rounds.Add(first);
        for (int r = 2; r <= totalRounds; r++)
            rounds.Add(Enumerable.Range(1, rounds[^1].Count / 2).Select(k => NewNode(r, k)).ToList());

        foreach (var node in rounds.SelectMany(x => x)) await _uow.Repository<BracketNode>().AddAsync(node);
        await _uow.SaveChangesAsync();

        for (int k = 0; k < first.Count; k++)
            if (!first[k].IsBye)
                await _uow.Repository<Match>().AddAsync(NewMatch(tournament, first[k], slots[2 * k], slots[2 * k + 1],
                    StageTransitionService.BestOfFor(tournament.BestOfPerRound, 1, totalRounds)));
        for (int r = 2; r <= totalRounds; r++)
        {
            var prev = rounds[r - 2];
            for (int k = 0; k < rounds[r - 1].Count; k++)
            {
                var parent = rounds[r - 1][k];
                BracketNode childA = prev[2 * k], childB = prev[2 * k + 1];
                childA.ParentNodeId = parent.BracketNodeId;
                childB.ParentNodeId = parent.BracketNodeId;
                // đội được miễn đấu vòng 1 vào sẵn trận vòng 2
                await _uow.Repository<Match>().AddAsync(NewMatch(tournament, parent,
                    childA.IsBye ? childA.SeedTeamId : null, childB.IsBye ? childB.SeedTeamId : null,
                    StageTransitionService.BestOfFor(tournament.BestOfPerRound, r, totalRounds)));
            }
        }
        await _uow.SaveChangesAsync();
    }

    // ===== BRK-05: Loại kép (Double Elimination) — xem DoubleElimination.cs =====
    // Nhánh thắng xếp hạt giống như loại trực tiếp (có miễn đấu vòng 1); nhánh thua và chung kết tổng sinh sẵn,
    // trận để trống đội và được điền khi có kết quả (ResultService đẩy đội thắng + đội thua).
    private async Task GenerateDoubleEliminationAsync(Tournament tournament, List<int> seedOrder, string seedingMethod, int? randomSeed)
    {
        int n = seedOrder.Count;
        int size = NextPowerOfTwo(n);
        int k = (int)Math.Log2(size);
        var positions = StandardSeedOrder(size);
        int?[] slots = new int?[size];
        for (int i = 0; i < size; i++) slots[i] = positions[i] <= n ? seedOrder[positions[i] - 1] : null;

        BracketNode NewNode(int stage, int round, int pos) => new()
        {
            TournamentId = tournament.TournamentId,
            StageNo = stage,
            StageType = "KNOCKOUT",
            RoundNo = round,
            PositionInRound = pos,
            NodeType = "MATCH_SLOT",
            SeedingMethod = seedingMethod,
            SeedingRandomSeed = randomSeed,
            Status = "DRAFT",
            IsBye = false
        };

        var nodes = new List<BracketNode>();
        var byeR1 = new bool[size / 2];
        for (int r = 1; r <= k; r++)
            for (int p = 1; p <= size >> r; p++)
            {
                var node = NewNode(DoubleElimination.WinnersStage, r, p);
                if (r == 1)
                {
                    int? a = slots[2 * p - 2], b = slots[2 * p - 1];
                    if (a is null || b is null) { node.IsBye = true; node.SeedTeamId = a ?? b; byeR1[p - 1] = true; }
                }
                nodes.Add(node);
            }
        for (int r = 1; r <= 2 * (k - 1); r++)
            for (int p = 1; p <= DoubleElimination.LosersRoundCount(size, r); p++)
                if (DoubleElimination.LosersNodeExists(r, p, byeR1))
                    nodes.Add(NewNode(DoubleElimination.LosersStage, r, p));
        nodes.Add(NewNode(DoubleElimination.GrandFinalStage, 1, 1));

        foreach (var node in nodes) await _uow.Repository<BracketNode>().AddAsync(node);
        await _uow.SaveChangesAsync();

        // Nối đường đi của đội thắng; đội miễn vòng 1 vào sẵn ô của trận vòng 2.
        var layout = new DoubleElimination.Layout(nodes);
        var prefill = new Dictionary<int, (int? A, int? B)>();
        foreach (var node in nodes)
        {
            var to = layout.WinnerTo(node);
            node.ParentNodeId = to?.Node.BracketNodeId;
            _uow.Repository<BracketNode>().Update(node);
            if (to is not null && node.IsBye && node.SeedTeamId is int seeded)
            {
                prefill.TryGetValue(to.Node.BracketNodeId, out var cur);
                prefill[to.Node.BracketNodeId] = to.SideA ? (seeded, cur.B) : (cur.A, seeded);
            }
        }
        await _uow.SaveChangesAsync();

        foreach (var node in nodes.Where(x => !x.IsBye))
        {
            int? a = null, b = null;
            if (node.StageNo == DoubleElimination.WinnersStage && node.RoundNo == 1)
            {
                a = slots[2 * node.PositionInRound!.Value - 2];
                b = slots[2 * node.PositionInRound!.Value - 1];
            }
            else if (prefill.TryGetValue(node.BracketNodeId, out var pre)) (a, b) = pre;
            // Lưu một lần cho cả nhánh (DB chung ở xa, mỗi lần lưu là một lượt mạng).
            await _uow.Repository<Match>().AddAsync(new Match
            {
                TournamentId = tournament.TournamentId,
                BracketNodeId = node.BracketNodeId,
                TeamAid = a,
                TeamBid = b,
                BestOf = StageTransitionService.BestOfFor(tournament.BestOfPerRound, layout.BestOfRound(node), k),
                CheckInMode = "SELF",
                Status = "PENDING"
            });
        }
        await _uow.SaveChangesAsync();
    }

    // ===== BRK-06: thuật toán vòng tròn Round Robin =====
    private async Task GenerateRoundRobinAsync(Tournament tournament, List<int> seedOrder, string seedingMethod, int? randomSeed)
    {
        int groupCount = Math.Max(1, tournament.GroupCount ?? 1);
        var groups = new List<List<int>>();
        for (int g = 0; g < groupCount; g++) groups.Add(new List<int>());
        // Chia đều theo kiểu rắn bò (snake) để các bảng cân sức theo hạt giống.
        for (int i = 0; i < seedOrder.Count; i++)
        {
            int cycle = i / groupCount;
            int g = cycle % 2 == 0 ? i % groupCount : groupCount - 1 - (i % groupCount);
            groups[g].Add(seedOrder[i]);
        }

        for (int g = 0; g < groupCount; g++)
        {
            var label = ((char)('A' + g)).ToString();   // GenerateBracketAsync đã chặn quá 26 bảng (A–Z)
            await GenerateRoundRobinScheduleAsync(tournament, groups[g], label, seedingMethod, randomSeed);
        }
        // Lưu một lần cho mọi bảng (09/12: trước đây mỗi trận hai lượt lưu — 128 đội 16 bảng ~960 lệnh SQL).
        await _uow.SaveChangesAsync();
    }

    private async Task GenerateRoundRobinScheduleAsync(Tournament tournament, List<int> teamIds, string groupLabel, string seedingMethod, int? randomSeed)
    {
        var teams = teamIds.Select(t => (int?)t).ToList();
        if (teams.Count % 2 == 1) teams.Add(null); // đội lẻ -> thêm "nghỉ" ảo
        int n = teams.Count;
        if (n < 2) return;

        int rounds = n - 1;
        int posCounter = 1;
        for (int r = 0; r < rounds; r++)
        {
            for (int i = 0; i < n / 2; i++)
            {
                var a = teams[i];
                var b = teams[n - 1 - i];
                if (a.HasValue && b.HasValue)
                {
                    var node = new BracketNode
                    {
                        TournamentId = tournament.TournamentId,
                        StageNo = 1,
                        StageType = "GROUP",
                        GroupLabel = groupLabel,
                        RoundNo = r + 1,
                        PositionInRound = posCounter++,
                        NodeType = "MATCH_SLOT",
                        IsBye = false,
                        SeedingMethod = seedingMethod,
                        SeedingRandomSeed = randomSeed,
                        Status = "DRAFT"
                    };
                    await _uow.Repository<BracketNode>().AddAsync(node);
                    // Trận vòng bảng luôn BO1: BestOfPerRound chỉ cấu hình các vòng của cây knockout (Rn, F) — thể lệ ghi
                    // "vòng không ghi ở trên thi đấu một ván". Trước 09/12 hàm cũ coi vòng bảng là "chung kết" nên lấy số ván F.
                    await _uow.Repository<Match>().AddAsync(NewMatch(tournament, node, a, b, 1));
                }
            }
            // Xoay vòng: giữ phần tử đầu cố định, các phần tử còn lại xoay 1 bước.
            var fixedTeam = teams[0];
            var rest = teams.Skip(1).ToList();
            rest.Insert(0, rest[^1]);
            rest.RemoveAt(rest.Count - 1);
            teams = new List<int?> { fixedTeam };
            teams.AddRange(rest);
        }
    }

    // Nút đã có ID thì gán khóa ngoại; nút chưa lưu thì gắn điều hướng để EF tự điền khi lưu.
    private static Match NewMatch(Tournament tournament, BracketNode node, int? teamA, int? teamB, int bestOf) => new()
    {
        TournamentId = tournament.TournamentId,
        BracketNodeId = node.BracketNodeId,
        BracketNode = node,
        TeamAid = teamA,
        TeamBid = teamB,
        BestOf = bestOf,
        CheckInMode = "SELF",
        Status = "PENDING"
    };

    private static int NextPowerOfTwo(int n)
    {
        int p = 1;
        while (p < n) p *= 2;
        return p;
    }

    // Thứ tự xếp vị trí chuẩn (standard tournament seeding) — seed mạnh gặp byes/seed yếu trước.
    private static List<int> StandardSeedOrder(int size)
    {
        if (size == 1) return new List<int> { 1 };
        var prev = StandardSeedOrder(size / 2);
        var result = new List<int>();
        foreach (var p in prev)
        {
            result.Add(p);
            result.Add(size + 1 - p);
        }
        return result;
    }

    public async Task<BracketTreeDto?> GetBracketAsync(int tournamentId)
    {
        var tournament = await _uow.Repository<Tournament>().Query()
            .Where(t => t.TournamentId == tournamentId)
            .Select(t => new { t.TournamentId, t.Name, t.Format, t.Status, t.BracketLockedAt, t.RegCloseAt, t.MaxTeams })
            .FirstOrDefaultAsync();
        if (tournament is null) return null;

        var dto = new BracketTreeDto
        {
            TournamentId = tournament.TournamentId,
            TournamentName = tournament.Name,
            Format = tournament.Format,
            TournamentStatus = tournament.Status,
            IsLocked = tournament.BracketLockedAt != null,
            LockedAt = tournament.BracketLockedAt,
            ApprovedTeamCount = (await GetApprovedTeamsAsync(tournamentId)).Count,
            MaxTeams = tournament.MaxTeams,
            MinTeams = TournamentLifecycle.MinTeams(tournament.Format, tournament.MaxTeams),
            RegCloseAt = tournament.RegCloseAt,
            RegistrationStillOpen = DateTime.UtcNow < tournament.RegCloseAt
        };
        dto.CanUnlock = dto.IsLocked && await CanUnlockAsync(tournamentId, tournament.Status, _uow);

        var nodes = await _uow.Repository<BracketNode>().Query()
            .Where(n => n.TournamentId == tournamentId)
            .Select(n => new
            {
                n.BracketNodeId,
                n.StageNo,
                n.ParentNodeId,
                n.StageType,
                n.GroupLabel,
                n.RoundNo,
                n.PositionInRound,
                n.IsBye,
                n.SeedTeamId,
                SeedTeamName = n.SeedTeam != null ? n.SeedTeam.Name : null,
                Match = n.Matches.Select(m => new
                {
                    m.MatchId,
                    m.TeamAid,
                    TeamAName = m.TeamA != null ? m.TeamA.Name : null,
                    m.TeamBid,
                    TeamBName = m.TeamB != null ? m.TeamB.Name : null,
                    m.WinnerTeamId,
                    WinnerTeamName = m.WinnerTeam != null ? m.WinnerTeam.Name : null
                }).FirstOrDefault()
            })
            .ToListAsync();

        // Loại kép: nhãn theo nhánh (Nhánh thắng · Bán kết, Nhánh thua · Vòng 2, Chung kết tổng).
        var de = DoubleElimination.IsDoubleElimination(tournament.Format)
            ? new DoubleElimination.Layout(nodes.Select(n => new BracketNode
            {
                BracketNodeId = n.BracketNodeId, StageNo = n.StageNo, StageType = n.StageType, RoundNo = n.RoundNo,
                PositionInRound = n.PositionInRound, ParentNodeId = n.ParentNodeId
            }))
            : null;

        dto.Matches = nodes.Select(n => new BracketMatchDto
        {
            BracketNodeId = n.BracketNodeId,
            MatchId = n.Match?.MatchId,
            StageNo = n.StageNo,
            BracketLabel = de?.Nodes.FirstOrDefault(x => x.BracketNodeId == n.BracketNodeId) is { } dn ? de.MatchLabel(dn) : null,
            StageType = n.StageType,
            GroupLabel = n.GroupLabel,
            RoundNo = n.RoundNo ?? 0,
            PositionInRound = n.PositionInRound ?? 0,
            IsBye = n.IsBye,
            TeamAId = n.IsBye ? n.SeedTeamId : n.Match?.TeamAid,
            TeamAName = n.IsBye ? n.SeedTeamName : n.Match?.TeamAName,
            TeamBId = n.Match?.TeamBid,
            TeamBName = n.Match?.TeamBName,
            WinnerTeamId = n.IsBye ? n.SeedTeamId : n.Match?.WinnerTeamId,
            WinnerTeamName = n.IsBye ? n.SeedTeamName : n.Match?.WinnerTeamName
        }).ToList();

        return dto;
    }

    // ===== BRK-03: Khóa nhánh đấu =====
    public async Task<Result> LockBracketAsync(int tournamentId, int organizerAccountId)
    {
        using var opLock = TournamentOpLock.TryEnter(tournamentId); // chặn bấm nhiều lần / 2 tab chạy song song
        if (opLock is null) return Result.Failure(TournamentOpLock.BusyMessage, StatusCodes.Status409Conflict);
        var tournament = await _uow.Repository<Tournament>().GetByIdAsync(tournamentId);
        if (tournament is null) return Result.Failure("Không tìm thấy giải đấu.");
        if (tournament.OrganizerAccountId != organizerAccountId) return Result.Failure("Chỉ ban tổ chức của giải được khóa nhánh đấu.");
        if (tournament.BracketLockedAt != null) return Result.Failure("Nhánh đấu đã được khóa trước đó.");

        var hasBracket = await _uow.Repository<BracketNode>().AnyAsync(n => n.TournamentId == tournamentId);
        if (!hasBracket) return Result.Failure("Chưa sinh nhánh đấu, không thể khóa.");

        tournament.BracketLockedAt = DateTime.UtcNow;
        tournament.BracketLockedByAccountId = organizerAccountId;
        _uow.Repository<Tournament>().Update(tournament);

        var nodes = await _uow.Repository<BracketNode>().Query().Where(n => n.TournamentId == tournamentId).ToListAsync();
        foreach (var n in nodes) { n.Status = "LOCKED"; _uow.Repository<BracketNode>().Update(n); }

        // BR-ADM-01 / UC-43: khóa nhánh là quyết định có thẩm quyền → một dòng nhật ký LOCK_BRACKET.
        await _uow.Repository<AuditLog>().AddAsync(new AuditLog
        {
            ActorAccountId = organizerAccountId, TournamentId = tournamentId, ActionType = "LOCK_BRACKET",
            ObjectType = "TOURNAMENT", ObjectId = tournamentId, AfterValue = $"BracketLockedAt={tournament.BracketLockedAt:O}; Nodes={nodes.Count}",
            CreatedAt = DateTime.UtcNow
        });
        await _uow.SaveChangesAsync();
        return Result.Success("Đã khóa nhánh đấu. Đội hình các đội và cổng đăng ký đã đóng. Bước tiếp theo: xếp lịch thi đấu.");
    }

    // Trận "chưa đấu": chưa có người thắng, chưa có tỉ số, còn ở trạng thái chờ.
    private static bool NotPlayed(Match m) =>
        m.WinnerTeamId == null && m.ScoreA == null && m.ScoreB == null && (m.Status == "PENDING" || m.Status == "READY");

    // Điều kiện mở khóa nhánh, dùng chung cho API unlock và cờ CanUnlock của trang (DEF-01: nút chỉ hiện khi bấm được).
    internal static async Task<bool> CanUnlockAsync(int tournamentId, string status, IUnitOfWork uow)
    {
        if (status is "COMPLETED" or "CANCELLED") return false;
        return !await uow.Repository<Match>().Query().AnyAsync(m => m.TournamentId == tournamentId
            && m.Status != "CANCELLED"
            && !(m.WinnerTeamId == null && m.ScoreA == null && m.ScoreB == null && (m.Status == "PENDING" || m.Status == "READY")));
    }

    public async Task<Result> UnlockBracketAsync(int tournamentId, int organizerAccountId)
    {
        using var opLock = TournamentOpLock.TryEnter(tournamentId); // chặn bấm nhiều lần / 2 tab chạy song song
        if (opLock is null) return Result.Failure(TournamentOpLock.BusyMessage, StatusCodes.Status409Conflict);
        var tournament = await _uow.Repository<Tournament>().GetByIdAsync(tournamentId);
        if (tournament is null) return Result.Failure("Không tìm thấy giải đấu.");
        if (tournament.OrganizerAccountId != organizerAccountId) return Result.Failure("Chỉ ban tổ chức của giải được mở khóa nhánh đấu.");
        if (tournament.BracketLockedAt == null) return Result.Failure("Nhánh đấu chưa bị khóa.");
        if (tournament.Status is "COMPLETED" or "CANCELLED") return Result.Failure("Giải đã kết thúc hoặc đã hủy, không thể mở khóa nhánh.");

        var matches = await _uow.Repository<Match>().Query().Where(m => m.TournamentId == tournamentId).ToListAsync();
        if (matches.Any(m => m.Status != "CANCELLED" && !NotPlayed(m)))
            return Result.Failure("Đã có trận bắt đầu hoặc có kết quả, không thể mở khóa nhánh đấu.");

        tournament.BracketLockedAt = null;
        tournament.BracketLockedByAccountId = null;
        // Mục 28: giải "Đang diễn ra" khi nhánh khóa — mở khóa (chưa trận nào đá) thì về lại "Sắp diễn ra".
        if (tournament.Status == "ONGOING") tournament.Status = "PUBLISHED";
        _uow.Repository<Tournament>().Update(tournament);

        var nodes = await _uow.Repository<BracketNode>().Query().Where(n => n.TournamentId == tournamentId).ToListAsync();
        foreach (var n in nodes) { n.Status = "DRAFT"; _uow.Repository<BracketNode>().Update(n); }

        // Góp ý 19/12: mở khóa = nhánh trở lại bản nháp. Trước đây trọng tài đã gán, điểm danh, phòng đấu vẫn giữ nên trận
        // trong nhánh nháp vẫn nhập tỉ số được. Nay gỡ hết; khóa lại thì BTC gán trọng tài lại (lịch thi đấu giữ nguyên).
        foreach (var m in matches.Where(m => m.Status is "PENDING" or "READY"))
        {
            m.RefereeAccountId = null;
            m.TeamAcheckedInAt = null;
            m.TeamBcheckedInAt = null;
            m.CheckInMode = "SELF";
            m.OverrideReason = null;
            m.RoomCode = null;
            m.RoomPassword = null;
            m.Status = "PENDING";
            _uow.Repository<Match>().Update(m);
        }

        await _uow.SaveChangesAsync();
        return Result.Success("Đã mở khóa nhánh đấu — nhánh trở lại bản nháp: người xem chưa thấy sơ đồ, trọng tài và điểm danh đã được gỡ. "
            + "Có thể đổi chỗ đội hoặc sinh lại nhánh; khóa lại rồi gán trọng tài.");
    }

    // Đổi chỗ 2 đội ở MỌI vị trí của họ trong nhánh (ô hạt giống, trận vòng 1, trận vòng bảng, ô được
    // miễn vòng đi tiếp) — nên dùng chung cho cả cây knockout lẫn vòng bảng.
    public async Task<Result> SwapTeamsAsync(int tournamentId, int teamAId, int teamBId, int organizerAccountId)
    {
        using var opLock = TournamentOpLock.TryEnter(tournamentId); // chặn bấm nhiều lần / 2 tab chạy song song
        if (opLock is null) return Result.Failure(TournamentOpLock.BusyMessage, StatusCodes.Status409Conflict);
        var tournament = await _uow.Repository<Tournament>().GetByIdAsync(tournamentId);
        if (tournament is null) return Result.Failure("Không tìm thấy giải đấu.");
        if (tournament.OrganizerAccountId != organizerAccountId) return Result.Failure("Chỉ ban tổ chức của giải được sửa nhánh đấu.");
        if (teamAId == teamBId) return Result.Failure("Hãy kéo sang một đội khác.");
        if (tournament.Status is "COMPLETED" or "CANCELLED") return Result.Failure("Giải đã kết thúc hoặc đã hủy.");
        // Góp ý GVHD 30/11: điều chỉnh thủ công cả vòng loại trực tiếp (tứ kết, bán kết… — vd "thắng trận 1 gặp thắng trận 3"),
        // không chỉ trước khi khóa / vòng bảng. Nhánh đã khóa (hoặc đội đã đánh trận trước) thì đổi CẶP ĐẤU của hai trận sắp tới.
        if (tournament.BracketLockedAt != null)
            return await SwapUpcomingMatchSlotsAsync(tournament, teamAId, teamBId, organizerAccountId);

        var nodes = await _uow.Repository<BracketNode>().Query()
            .Where(n => n.TournamentId == tournamentId && (n.SeedTeamId == teamAId || n.SeedTeamId == teamBId)).ToListAsync();
        var matches = await _uow.Repository<Match>().Query()
            .Where(m => m.TournamentId == tournamentId
                && (m.TeamAid == teamAId || m.TeamBid == teamAId || m.TeamAid == teamBId || m.TeamBid == teamBId))
            .ToListAsync();

        bool InBracket(int id) => nodes.Any(n => n.SeedTeamId == id) || matches.Any(m => m.TeamAid == id || m.TeamBid == id);
        if (!InBracket(teamAId) || !InBracket(teamBId)) return Result.Failure("Đội không nằm trong nhánh đấu của giải này.");
        if (matches.Any(m => m.Status != "CANCELLED" && !NotPlayed(m)))
            return await SwapUpcomingMatchSlotsAsync(tournament, teamAId, teamBId, organizerAccountId);   // đã đánh vòng trước → đổi cặp trận sắp tới

        int Swap(int? id) => id == teamAId ? teamBId : teamAId;
        foreach (var n in nodes) { n.SeedTeamId = Swap(n.SeedTeamId); _uow.Repository<BracketNode>().Update(n); }
        foreach (var m in matches)
        {
            if (m.TeamAid == teamAId || m.TeamAid == teamBId) m.TeamAid = Swap(m.TeamAid);
            if (m.TeamBid == teamAId || m.TeamBid == teamBId) m.TeamBid = Swap(m.TeamBid);
            _uow.Repository<Match>().Update(m);
        }

        await _uow.SaveChangesAsync();
        return Result.Success("Đã đổi chỗ 2 đội trong nhánh đấu.");
    }

    // Góp ý GVHD 30/11: đổi cặp đấu ở vòng loại trực tiếp. Mỗi đội lấy trận SẮP TỚI của mình (chưa điểm danh, chưa báo cáo,
    // chưa có kết quả); hai trận phải cùng giai đoạn loại trực tiếp và cùng vòng. Hai đội đổi chỗ cho nhau giữa hai trận đó
    // — vd bán kết "thắng TK1 gặp thắng TK2" đổi thành "thắng TK1 gặp thắng TK3". Đội đi tiếp từ mỗi trận vẫn theo đúng sơ đồ.
    private async Task<Result> SwapUpcomingMatchSlotsAsync(Tournament tournament, int teamAId, int teamBId, int organizerAccountId)
    {
        var candidates = await _uow.Repository<Match>().Query().Include(m => m.BracketNode)
            .Where(m => m.TournamentId == tournament.TournamentId && m.Status == "PENDING" && m.WinnerTeamId == null
                && m.ScoreA == null && m.ScoreB == null && m.TeamAcheckedInAt == null && m.TeamBcheckedInAt == null
                && (m.TeamAid == teamAId || m.TeamBid == teamAId || m.TeamAid == teamBId || m.TeamBid == teamBId))
            .ToListAsync();
        var ids = candidates.Select(m => m.MatchId).ToList();
        var reported = ids.Count == 0 ? new List<int>() : await _uow.Repository<MatchReport>().Query()
            .Where(r => ids.Contains(r.MatchId)).Select(r => r.MatchId).Distinct().ToListAsync();
        candidates = candidates.Where(m => !reported.Contains(m.MatchId)).ToList();

        Match? Next(int teamId) => candidates.Where(m => m.TeamAid == teamId || m.TeamBid == teamId)
            .OrderBy(m => m.BracketNode.StageNo).ThenBy(m => m.BracketNode.RoundNo).FirstOrDefault();
        var mA = Next(teamAId);
        var mB = Next(teamBId);
        var names = await _uow.Repository<Team>().Query().Where(t => t.TeamId == teamAId || t.TeamId == teamBId)
            .ToDictionaryAsync(t => t.TeamId, t => t.Name);
        if (mA is null || mB is null)
            return Result.Failure($"Đội {names.GetValueOrDefault(mA is null ? teamAId : teamBId, "này")} không có trận sắp tới nào chưa điểm danh / chưa báo cáo để đổi cặp.");
        if (mA.MatchId == mB.MatchId) return Result.Failure("Hai đội đang gặp nhau ở cùng một trận — hãy chọn đội ở trận khác.");
        if (mA.BracketNode.StageType != "KNOCKOUT" || mB.BracketNode.StageType != "KNOCKOUT")
            return Result.Failure("Vòng bảng đã có trận đấu nên không đổi chỗ được; chỉ đổi cặp ở vòng loại trực tiếp.");
        if (mA.BracketNode.StageNo != mB.BracketNode.StageNo || mA.BracketNode.RoundNo != mB.BracketNode.RoundNo)
            return Result.Failure("Chỉ đổi cặp giữa hai trận cùng một vòng (vd hai trận bán kết).");

        void Replace(Match m, int from, int to)
        {
            if (m.TeamAid == from) m.TeamAid = to; else if (m.TeamBid == from) m.TeamBid = to;
            _uow.Repository<Match>().Update(m);
        }
        Replace(mA, teamAId, teamBId);
        Replace(mB, teamBId, teamAId);
        await _uow.Repository<AuditLog>().AddAsync(new AuditLog
        {
            ActorAccountId = organizerAccountId, TournamentId = tournament.TournamentId, ActionType = "FORCE_UPDATE",
            ObjectType = "MATCH", ObjectId = mA.MatchId,
            BeforeValue = $"Match {mA.MatchId} có đội {teamAId}; Match {mB.MatchId} có đội {teamBId}",
            AfterValue = $"Match {mA.MatchId} có đội {teamBId}; Match {mB.MatchId} có đội {teamAId}",
            Reason = "Ban tổ chức điều chỉnh cặp đấu vòng loại trực tiếp.", CreatedAt = DateTime.UtcNow
        });
        // Báo đội trưởng các đội của hai trận: cặp đấu đã đổi.
        var teamIds = new[] { mA.TeamAid, mA.TeamBid, mB.TeamAid, mB.TeamBid }.Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
        var captains = await _uow.Repository<Team>().Query().Where(t => teamIds.Contains(t.TeamId)).Select(t => new { t.TeamId, t.CaptainAccountId }).ToListAsync();
        foreach (var c in captains)
        {
            var m = mA.TeamAid == c.TeamId || mA.TeamBid == c.TeamId ? mA : mB;
            await _uow.Repository<Notification>().AddAsync(new Notification
            {
                AccountId = c.CaptainAccountId, NotificationType = "SYSTEM", Channel = "IN_APP", IsRead = false, SentAt = DateTime.UtcNow,
                Title = "Cặp đấu của đội đã thay đổi",
                Body = $"Ban tổ chức giải {tournament.Name} đã điều chỉnh cặp đấu. Xem đối thủ mới ở trận #{m.MatchId}.",
                LinkUrl = "/match/detail.html?id=" + m.MatchId
            });
        }
        await _uow.SaveChangesAsync();
        return Result.Success($"Đã đổi cặp: {names.GetValueOrDefault(teamAId)} sang trận #{mB.MatchId}, {names.GetValueOrDefault(teamBId)} sang trận #{mA.MatchId}.");
    }

    // Cầu nối tạm PickWinner đã bỏ — kết quả giờ vào qua IResultService (RES-01/02/07), đúng LI-01.
    // AdvanceWinner sau khi có kết quả nằm trong ResultService.

    // BRK-07: chưa cấu hình thì trả về thứ tự mặc định (IsDefault = true), không tự lưu vào DB.
    public async Task<TieBreakerConfigDto?> GetTieBreakerConfigAsync(int tournamentId)
    {
        var tournament = await _uow.Repository<Tournament>().GetByIdAsync(tournamentId);
        if (tournament is null) return null;

        var isDefault = string.IsNullOrWhiteSpace(tournament.TieBreakerOrder);
        var order = isDefault
            ? TieBreakerCriteria.DefaultOrder.ToList()
            : GroupStandingCalculator.ParseOrder(tournament.TieBreakerOrder);   // đổi mã tiếng Anh cũ về tên tiếng Việt

        return new TieBreakerConfigDto { TournamentId = tournamentId, IsDefault = isDefault, Order = order };
    }

    public async Task<Result> SetTieBreakerConfigAsync(int tournamentId, List<string> order, int organizerAccountId)
    {
        var tournament = await _uow.Repository<Tournament>().GetByIdAsync(tournamentId);
        if (tournament is null) return Result.Failure("Không tìm thấy giải đấu.");
        if (tournament.OrganizerAccountId != organizerAccountId)
            return Result.Failure("Chỉ ban tổ chức của giải được cấu hình tiêu chí phân định.");

        var distinctValid = order.Distinct().ToList();
        if (distinctValid.Count != TieBreakerCriteria.DefaultOrder.Count
            || !TieBreakerCriteria.DefaultOrder.All(distinctValid.Contains))
            return Result.FieldFailure(nameof(order), "Phải chọn đủ 4 tiêu chí, mỗi tiêu chí đúng một lần.");

        tournament.TieBreakerOrder = string.Join(',', order);
        _uow.Repository<Tournament>().Update(tournament);
        await _uow.SaveChangesAsync();
        return Result.Success("Đã lưu thứ tự ưu tiên tiêu chí phân định.");
    }
}
