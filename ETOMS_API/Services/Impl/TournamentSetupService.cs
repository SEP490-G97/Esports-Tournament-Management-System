using ETOMS_API.DTOs.TournamentSetup;
using ETOMS_API.Exceptions;
using ETOMS_API.Models;
using ETOMS_API.Repositories;
using ETOMS_API.Services.Interface;
using ETOMS_API.Utils;
using Microsoft.EntityFrameworkCore;

namespace ETOMS_API.Services.Impl
{
    // LUỒNG CHÍNH 1 — Trình tạo giải 6 bước (trang /tournament-setup, controller TournamentSetupController).
    //   Bước 1  CreateStep1GeneralInfoAsync / UpdateStep1GeneralInfoAsync : tên, tựa game, thể thức, đơn vị tổ chức
    //   Bước 2  UpdateStep2TimelineAsync   : 4 mốc thời gian + số đội tối đa
    //   Bước 3  Get/UpdateStep3BoConfigAsync : số ván (Best of) từng vòng knockout
    //   Bước 4  UpdateStep4FinanceAsync    : lệ phí, tài khoản nhận phí, giải thưởng
    //   Bước 5  thể lệ — soạn ở TournamentRulebookService (không ở đây)
    //   Bước 6  SaveStep6RequirementsAsync : yêu cầu hồ sơ; giải vẫn là Bản nháp
    // Xuất bản làm riêng ở trang Quản lý giải (TournamentPublishService). Mọi lỗi nhập ném BadRequestException
    // (câu tiếng Việt hiện cho người dùng); controller bắt và trả 400.
    public class TournamentSetupService : ITournamentSetupService
    {
        private readonly EtomsDbContext _context;

        public TournamentSetupService(EtomsDbContext context)
        {
            _context = context;
        }

        private static readonly string[] Formats = { "SINGLE_ELIMINATION", "DOUBLE_ELIMINATION", "ROUND_ROBIN", "HYBRID" };

        private const int MinTeams = 4;
        private const int MaxTeamsLimit = 128;



        // =====================================================================
        // Bước 1 — thông tin chung + thể thức (TOUR-01, TOUR-03, TOUR-04)
        // =====================================================================

        // Tạo bản nháp. Bảng Tournament bắt buộc có số đội và các mốc thời gian (CHECK trong DB) nhưng wizard hỏi những
        // thứ này ở bước 2 — nên bước 1 ghi giá trị tạm hợp lệ, bước 2 ghi đè.
        public async Task<int> CreateStep1GeneralInfoAsync(int organizerAccountId, Step1GeneralInfoDto dto)
        {
            var v = await ValidateStep1Async(organizerAccountId, dto);

            // Tên giải duy nhất trong một tựa game (TournamentNameRule). Trước 23/12 lưu trùng tên trong 30 phút thì GHI ĐÈ
            // bản nháp cũ (kể cả đổi game của nó) để chống F5 — nay trang giữ mã bản nháp trên địa chỉ (?id=) nên F5 không mất.
            await TournamentNameRule.Gate.WaitAsync();
            try
            {
                if (await TournamentNameRule.IsTakenAsync(_context.Tournaments, v.Name, v.Game.GameId))
                    throw new ConflictException(TournamentNameRule.TakenMessage);
                return await AddDraftAsync(organizerAccountId, dto, v);
            }
            finally
            {
                TournamentNameRule.Gate.Release();
            }
        }

        private async Task<int> AddDraftAsync(int organizerAccountId, Step1GeneralInfoDto dto, Step1Values v)
        {
            var today = DateTime.UtcNow.Date;
            var tournament = new Tournament
            {
                OrganizerAccountId = organizerAccountId,
                BannerUrl = UploadedBanner(dto.BannerUrl),
                Region = TrimOrNull(dto.Location),
                ContactInfo = TrimOrNull(dto.ContactInfo),
                MaxTeams = 16,
                // Mốc tạm (bước 2 đặt lại): mở đăng ký từ ngày mai 1 tuần, khai mạc sau đó 2 ngày.
                RegOpenAt = today.AddDays(1),
                RegCloseAt = today.AddDays(8),
                StartAt = today.AddDays(10),
                Status = "DRAFT",
                RulebookVersion = 1,
                CreatedAt = DateTime.UtcNow,
                // Lược đồ DEFAULT 1 cho 4 cột này nhưng EF luôn ghi giá trị thật (ValueGeneratedNever) — phải gán rõ,
                // không thì giải thành "thi đấu trực tiếp" không có địa điểm (lỗi 22/11). Bước 6 đặt lại 3 cột Require*.
                IsOnline = true,
                RequireInGameName = true,
                RequirePaymentProof = true,
                RequireIdentityDocument = true
            };
            ApplyStep1(tournament, v, gameChanged: true);
            _context.Tournaments.Add(tournament);
            await _context.SaveChangesAsync();
            return tournament.TournamentId;
        }

        // Quay lại bước 1 sửa bản nháp đã tạo (không sinh thêm giải mới).
        public async Task<bool> UpdateStep1GeneralInfoAsync(int tournamentId, int organizerAccountId, Step1GeneralInfoDto dto)
        {
            var tournament = await LoadDraftAsync(tournamentId, "Giải đấu không tồn tại hoặc đã công bố — sửa ở trang Sửa thông tin.");
            var v = await ValidateStep1Async(tournament.OrganizerAccountId, dto);

            await TournamentNameRule.Gate.WaitAsync();
            try
            {
                // Chỉ kiểm trùng khi đổi tên hoặc tựa game: bản nháp trùng có từ trước luật này vẫn sửa được phần khác.
                if (TournamentNameRule.Changes(tournament, v.Name, v.Game.GameId)
                    && await TournamentNameRule.IsTakenAsync(_context.Tournaments, v.Name, v.Game.GameId, tournamentId))
                    throw new ConflictException(TournamentNameRule.TakenMessage);

                var gameChanged = tournament.GameId != v.Game.GameId;
                ApplyStep1(tournament, v, gameChanged);
                // Bộ luật chọn ở bước 5 thuộc tựa game cũ — gỡ đi (cùng cách trang Sửa thông tin); xuất bản sẽ gắn bộ luật
                // mặc định của game mới nếu người dùng không chọn lại.
                if (gameChanged)
                    _context.TournamentRulesets.RemoveRange(_context.TournamentRulesets.Where(x => x.TournamentId == tournamentId));
                await _context.SaveChangesAsync();
                return true;
            }
            finally
            {
                TournamentNameRule.Gate.Release();
            }
        }

        // Mở lại bản nháp trong trình tạo giải (trang gọi GET api/TournamentSetup/{id} khi địa chỉ có ?id=).
        public async Task<SetupDraftDto> GetDraftAsync(int tournamentId)
        {
            var t = await _context.Tournaments.AsNoTracking().FirstOrDefaultAsync(x => x.TournamentId == tournamentId)
                ?? throw new NotFoundException("Không tìm thấy giải đấu.");
            if (t.Status != "DRAFT")
                throw new ConflictException("Giải đã công bố — sửa ở trang Sửa thông tin thay vì trình tạo giải.");
            return new SetupDraftDto
            {
                TournamentId = t.TournamentId, Name = t.Name, Description = t.Description, GameId = t.GameId,
                OrganizationId = t.OrganizationId, Format = t.Format, GroupCount = t.GroupCount, AdvancePerGroup = t.AdvancePerGroup,
                HasThirdPlaceMatch = t.HasThirdPlaceMatch, BannerUrl = t.BannerUrl,
                RegOpenAt = t.RegOpenAt, RegCloseAt = t.RegCloseAt, StartAt = t.StartAt, EndAt = t.EndAt, MaxTeams = t.MaxTeams,
                EntryFee = t.EntryFee, BankAccountInfo = t.BankAccountInfo, PrizeStructure = t.PrizeStructure,
                RequireIdentityDocument = t.RequireIdentityDocument, RequireInGameName = t.RequireInGameName
            };
        }

        // Dữ liệu bước 1 đã kiểm xong, sẵn sàng ghi vào Tournament.
        private sealed record Step1Values(string Name, string Format, Game Game, int? GroupCount, int? AdvancePerGroup,
            string? Description, bool HasThirdPlace, string OrganizingUnit, int? OrganizationId);

        private static void ApplyStep1(Tournament t, Step1Values v, bool gameChanged)
        {
            var roundsBefore = KnockoutShape(t).Rounds;
            t.Name = v.Name;
            t.Description = v.Description;
            t.OrganizingUnit = v.OrganizingUnit;
            t.OrganizationId = v.OrganizationId;
            t.GameId = v.Game.GameId;
            t.Format = v.Format;
            t.HasThirdPlaceMatch = v.HasThirdPlace;
            t.GroupCount = v.GroupCount;
            t.AdvancePerGroup = v.AdvancePerGroup;
            if (gameChanged)
            {
                // Đội hình theo luật của tựa game mới.
                t.StarterCount = Math.Max(1, v.Game.MinStarters);
                t.MaxSubstitutes = Math.Max(0, v.Game.MaxSubstitutes);
            }
            // Đổi số bảng / số đội đi tiếp mà số đội tối đa không còn đủ thì nâng lên mức nhỏ nhất hợp lệ — người dùng
            // có thể bấm thẳng sang bước sau mà không lưu lại bước 2.
            if (v.Format == "HYBRID")
                t.MaxTeams = Math.Max(t.MaxTeams, MinHybridTeams(v.GroupCount!.Value, v.AdvancePerGroup!.Value));
            ForgetBestOfIfShapeChanged(t, roundsBefore);
        }

        private async Task<Step1Values> ValidateStep1Async(int organizerAccountId, Step1GeneralInfoDto dto)
        {
            var name = TournamentNameRule.Normalize(dto.Name);
            if (name.Length < 3 || name.Length > 200)
                throw new BadRequestException("Tên giải đấu phải từ 3 đến 200 ký tự.");

            var format = (dto.Format ?? "").Trim().ToUpperInvariant();
            if (!Formats.Contains(format))
                throw new BadRequestException("Thể thức giải đấu không hợp lệ.");

            var game = await _context.Games.FindAsync(dto.GameId);
            if (game == null || game.Status != "ACTIVE")
                throw new BadRequestException("Tựa game được chọn không tồn tại hoặc đã ngừng hoạt động.");

            var (groupCount, advancePerGroup) = ValidateGroups(format, dto.GroupCount, dto.AdvancingPerGroup);

            var org = await PickOrganizationAsync(organizerAccountId, dto.OrganizationId);

            var description = (dto.Description ?? "").Trim();
            if (description.Length > 4000) throw new BadRequestException("Mô tả giải tối đa 4000 ký tự.");
            // Cùng giới hạn với trang Sửa thông tin giải và cột Region VARCHAR(100), ContactInfo VARCHAR(300).
            if ((dto.Location ?? "").Trim().Length > 100) throw new BadRequestException("Khu vực tối đa 100 ký tự.");
            if ((dto.ContactInfo ?? "").Trim().Length > 300) throw new BadRequestException("Thông tin liên hệ tối đa 300 ký tự.");

            return new Step1Values(name, format, game, groupCount, advancePerGroup,
                description.Length == 0 ? null : description,
                // Tranh hạng Ba chỉ có ở loại trực tiếp và vòng bảng rồi loại trực tiếp (loại kép: hạng Ba là đội thua
                // chung kết nhánh thua; vòng tròn: xếp theo điểm).
                format is "SINGLE_ELIMINATION" or "HYBRID" && dto.HasThirdPlaceMatch,
                org.Name.Length > 200 ? org.Name[..200] : org.Name, org.OrganizationId);
        }

        // Số bảng / số đội đi tiếp theo thể thức. Vòng tròn = một bảng; loại trực tiếp, loại kép = không có bảng.
        private static (int? Groups, int? Advance) ValidateGroups(string format, int? groups, int? advance)
        {
            if (format == "ROUND_ROBIN") return (1, null);
            if (format != "HYBRID") return (null, null);

            // Góp ý nhóm 18/11: số bảng là lũy thừa của 2 để cây knockout sau vòng bảng cân.
            if (groups is not (2 or 4 or 8 or 16))
                throw new BadRequestException("Số bảng đấu phải là lũy thừa của 2: 2, 4, 8 hoặc 16.");
            if (advance is not (>= 1 and <= 8))
                throw new BadRequestException("Số đội đi tiếp mỗi bảng phải từ 1 đến 8.");
            // Cùng luật với bước 2: số đội vào knockout tối đa một nửa số đội tham dự, mà số đội tối đa là 128.
            if (MinHybridTeams(groups.Value, advance.Value) > MaxTeamsLimit)
                throw new BadRequestException($"{groups} bảng × {advance} đội đi tiếp = {groups * advance} đội vào knockout, cần ít nhất {groups * advance * 2} đội tham dự — vượt mức tối đa 128 đội. Hãy giảm số bảng hoặc số đội đi tiếp mỗi bảng.");
            return (groups, advance);
        }

        // Hướng 1 (nhóm chốt 17/11): giải luôn đứng tên một đơn vị tổ chức đã duyệt mà tài khoản là Chủ nhiệm hoặc
        // Điều hành giải. Chỉ một đơn vị thì tự chọn; nhiều đơn vị thì người dùng phải chọn. Không gõ tay tên đơn vị.
        private async Task<OrganizerOrganizationOption> PickOrganizationAsync(int organizerAccountId, int? organizationId)
        {
            var mine = (await GetOrganizerIdentityAsync(organizerAccountId)).Organizations;
            if (mine.Count == 0)
                throw new BadRequestException("Bạn chưa thuộc đơn vị tổ chức nào đã được duyệt (với vai trò Chủ nhiệm hoặc Điều hành giải). Hãy lập đơn vị ở trang Tổ chức hoặc nhờ chủ nhiệm một đơn vị mời bạn.");
            if (organizationId is int id)
                return mine.FirstOrDefault(o => o.OrganizationId == id)
                    ?? throw new BadRequestException("Bạn chỉ chọn được đơn vị tổ chức đã duyệt mà bạn là chủ nhiệm hoặc người điều hành giải.");
            return mine.Count == 1 ? mine[0] : throw new BadRequestException("Hãy chọn đơn vị tổ chức đứng tên giải.");
        }



        // =====================================================================
        // Bước 2 — thời gian + số đội (TOUR-02)
        // =====================================================================

        public async Task<bool> UpdateStep2TimelineAsync(int tournamentId, Step2TimelineDto dto)
        {
            var tournament = await LoadDraftAsync(tournamentId, "Giải đấu không tồn tại hoặc không ở trạng thái nháp.");

            var open = ToUtc(dto.RegistrationOpenDate);
            var close = ToUtc(dto.RegistrationCloseDate);
            var start = ToUtc(dto.TournamentStartDate);
            var end = ToUtc(dto.TournamentEndDate);

            // Góp ý nhóm 18/11: cả 4 mốc từ hiện tại trở đi (mở đăng ký cho lệch 5 phút vì người dùng chọn giờ rồi mới bấm lưu).
            var now = DateTime.UtcNow;
            if (open < now.AddMinutes(-5))
                throw new BadRequestException("Thời gian mở đăng ký phải từ hiện tại trở đi, không chọn ngày đã qua.");
            if (close <= now || start <= now || end <= now)
                throw new BadRequestException("Thời gian đóng đăng ký, khai mạc và kết thúc phải ở tương lai.");
            // Khoảng cách tối thiểu giữa các mốc (dùng chung với trang Sửa thông tin).
            if (TournamentTimeline.Check(open, close, start, end) is { } bad)
                throw new BadRequestException(bad.Message);

            if (dto.MaxTeams < MinTeams || dto.MaxTeams > MaxTeamsLimit || !IsPowerOfTwo(dto.MaxTeams))
                throw new BadRequestException("Số đội tối đa phải là lũy thừa của 2, từ 4 đến 128 (4, 8, 16, 32, 64, 128).");
            if (tournament.Format == "HYBRID" && tournament.GroupCount is int groups && tournament.AdvancePerGroup is int advance)
            {
                if (dto.MaxTeams < groups * 2)
                    throw new BadRequestException($"Với {groups} bảng, mỗi bảng cần ít nhất 2 đội — số đội tối đa phải từ {groups * 2} trở lên.");
                if (groups * advance > dto.MaxTeams / 2)
                    throw new BadRequestException($"{groups} bảng × {advance} đội đi tiếp = {groups * advance} đội vào knockout, quá nhiều so với {dto.MaxTeams} đội tham dự (tối đa một nửa, tức {dto.MaxTeams / 2} đội). Tăng số đội tối đa, hoặc quay lại bước 1 giảm số bảng / số đội đi tiếp mỗi bảng.");
            }

            var roundsBefore = KnockoutShape(tournament).Rounds;
            tournament.RegOpenAt = open;
            tournament.RegCloseAt = close;
            tournament.StartAt = start;
            tournament.EndAt = end;
            tournament.MaxTeams = dto.MaxTeams;
            ForgetBestOfIfShapeChanged(tournament, roundsBefore);
            await _context.SaveChangesAsync();
            return true;
        }

        // =====================================================================
        // Bước 3 — Best of theo vòng knockout (TOUR-05)
        // Lưu dạng "R1:1,R2:3,F:5" (F = chung kết, Rn = vòng n) — phần sinh nhánh đọc bằng StageTransitionService.BestOfFor.
        // =====================================================================

        public async Task<Step3BoBoardDto> GetStep3BoConfigAsync(int tournamentId)
        {
            var t = await _context.Tournaments.AsNoTracking().FirstOrDefaultAsync(x => x.TournamentId == tournamentId)
                ?? throw new NotFoundException("Không tìm thấy giải đấu.");
            var (teams, rounds) = KnockoutShape(t);
            var board = new Step3BoBoardDto { Format = t.Format, KnockoutTeams = teams };
            if (rounds == 0)
            {
                board.Note = "Thể thức vòng tròn không có cây loại trực tiếp nên không cấu hình BO theo vòng.";
                return board;
            }
            if (t.Format == "DOUBLE_ELIMINATION")
                board.Note = "Loại kép: cấu hình áp dụng theo vòng của nhánh thắng; trận chung kết tổng dùng BO của chung kết.";
            var configured = !string.IsNullOrWhiteSpace(t.BestOfPerRound);
            for (var r = 1; r <= rounds; r++)
                board.Rounds.Add(new Step3BoRoundDto
                {
                    RoundNo = r,
                    Label = BracketLabels.KnockoutRound(rounds, r) + (r < rounds - 2 ? $" ({1 << (rounds - r + 1)} đội)" : ""),
                    BestOf = configured ? StageTransitionService.BestOfFor(t.BestOfPerRound, r, rounds) : SuggestedBestOf(r, rounds)
                });
            return board;
        }

        public async Task<bool> UpdateStep3BoConfigAsync(int tournamentId, Step3BoConfigDto dto)
        {
            var tournament = await LoadDraftAsync(tournamentId, "Giải đấu không ở trạng thái hợp lệ để chỉnh sửa.");
            if (dto?.RoundConfigs == null || dto.RoundConfigs.Any(r => r is null))
                throw new BadRequestException("Thiếu cấu hình Best of.");
            if (dto.RoundConfigs.Any(r => r.BestOf is not (1 or 3 or 5 or 7)))
                throw new BadRequestException("Số ván mỗi trận (Best of) chỉ được là 1, 3, 5 hoặc 7.");

            var (_, rounds) = KnockoutShape(tournament);
            tournament.BestOfPerRound = rounds == 0
                ? null                                              // vòng tròn: không có cây knockout
                : FormatBestOfPerRound(ParseRoundConfigs(dto.RoundConfigs, rounds), rounds);
            await _context.SaveChangesAsync();
            return true;
        }

        // Số vòng → Best of. Bản cũ của giao diện gửi tên vòng ("Chung kết", "Bán kết", "Tứ kết") thay cho số vòng.
        private static Dictionary<int, int> ParseRoundConfigs(List<RoundBoConfigDto> configs, int rounds)
        {
            var byRound = new Dictionary<int, int>();
            foreach (var r in configs)
            {
                var round = r.RoundNo ?? RoundFromLabel(r.RoundName, rounds);
                if (round is null) continue;
                if (round < 1 || round > rounds)
                    throw new BadRequestException($"Vòng {round} không có trong nhánh của giải (giải có {rounds} vòng knockout).");
                if (!byRound.TryAdd(round.Value, r.BestOf))
                    throw new BadRequestException($"Vòng {BracketLabels.KnockoutRound(rounds, round)} bị khai báo hai lần.");
            }
            if (configs.Any(r => r.RoundNo.HasValue) && byRound.Count != rounds)
                throw new BadRequestException("Hãy chọn Best of cho đủ tất cả các vòng.");
            return byRound;
        }

        private static int? RoundFromLabel(string? label, int rounds) => (label ?? "").Trim().ToLowerInvariant() switch
        {
            "chung kết" => rounds,
            "bán kết" when rounds >= 2 => rounds - 1,
            "tứ kết" when rounds >= 3 => rounds - 2,
            _ => null
        };

        private static string? FormatBestOfPerRound(Dictionary<int, int> byRound, int rounds)
        {
            if (byRound.Count == 0) return null;
            var value = string.Join(",", byRound.OrderBy(kv => kv.Key).Select(kv => (kv.Key == rounds ? "F" : "R" + kv.Key) + ":" + kv.Value));
            if (value.Length > 100) throw new BadRequestException("Cấu hình Best of quá dài.");
            return value;
        }

        // Số đội vào cây knockout và số vòng của cây (vòng cuối = chung kết). Vòng tròn: 0 vòng.
        private static (int Teams, int Rounds) KnockoutShape(Tournament t)
        {
            if (t.Format == "ROUND_ROBIN") return (0, 0);
            var teams = t.Format == "HYBRID" && t.GroupCount is int g && t.AdvancePerGroup is int a ? g * a : t.MaxTeams;
            return (teams, (int)Math.Ceiling(Math.Log2(Math.Max(2, teams))));
        }

        // Chưa cấu hình thì gợi ý chuẩn phổ biến: các vòng đầu BO1, bán kết BO3, chung kết BO5.
        private static int SuggestedBestOf(int round, int rounds) =>
            round == rounds ? 5 : round == rounds - 1 ? 3 : 1;

        // Số ván lưu theo SỐ THỨ TỰ vòng ("R1:3,F:5"). Sửa bước 1–2 làm cây knockout đổi số vòng thì "R1" của cây cũ
        // (bán kết) sẽ thành tứ kết của cây mới — nên xóa cấu hình cũ để bước 3 gợi ý lại (lỗi bấm thử 22/12).
        private static void ForgetBestOfIfShapeChanged(Tournament t, int roundsBefore)
        {
            if (KnockoutShape(t).Rounds != roundsBefore) t.BestOfPerRound = null;
        }

        // =====================================================================
        // Bước 4 — lệ phí + giải thưởng (TOUR-06). LI-02: chỉ lưu thông tin tài khoản nhận phí, không thanh toán.
        // =====================================================================

        public async Task<bool> UpdateStep4FinanceAsync(int tournamentId, Step4FinanceDto dto)
        {
            var tournament = await LoadDraftAsync(tournamentId, "Giải đấu không ở trạng thái hợp lệ.");

            if (dto.EntryFee < 0 || dto.EntryFee > 100_000_000)
                throw new BadRequestException("Lệ phí tham gia phải từ 0 đến 100.000.000 VNĐ.");
            // Ngân hàng trong danh sách, số tài khoản 6–20 chữ số, chủ tài khoản IN HOA không dấu.
            if (BankAccount.TryCompose(dto.EntryFee, dto.BankName, dto.AccountNumber, dto.AccountName, out var bankInfo) is { } error)
                throw new BadRequestException(error);
            // BR-TOUR-08: cơ cấu giải thưởng tối đa 20.000 ký tự, như trang Sửa thông tin giải.
            if ((dto.PrizePoolDescription ?? "").Trim().Length > 20000)
                throw new BadRequestException("Cơ cấu giải thưởng tối đa 20000 ký tự.");

            tournament.EntryFee = dto.EntryFee;
            tournament.RequirePaymentProof = dto.EntryFee > 0;   // 19/12: có lệ phí thì bắt buộc biên lai
            tournament.BankAccountInfo = bankInfo;
            tournament.PrizeStructure = TrimOrNull(dto.PrizePoolDescription);
            await _context.SaveChangesAsync();
            return true;
        }

        // =====================================================================
        // Bước 6 — yêu cầu hồ sơ. Góp ý 25/11: tạo xong vẫn là Bản nháp; công bố ở trang Quản lý giải
        // (TournamentPublishService kiểm đủ điều kiện + hộp xác nhận).
        // =====================================================================

        public async Task<bool> SaveStep6RequirementsAsync(int tournamentId, Step5RequirementDto dto)
        {
            var tournament = await LoadDraftAsync(tournamentId, "Giải đấu không tồn tại hoặc đã được công bố.", conflict: true);
            ApplyRequirements(tournament, dto);
            await _context.SaveChangesAsync();
            return true;
        }

        // TOUR-07 (bản cũ): lưu yêu cầu hồ sơ và công bố ngay. Giao diện không còn gọi; giữ cho kịch bản kiểm thử tự động
        // tạo nhanh giải đã công bố.
        public async Task<bool> FinalizeStep5PublishAsync(int tournamentId, Step5RequirementDto dto)
        {
            var tournament = await LoadDraftAsync(tournamentId, "Giải đấu không tồn tại hoặc đã được công bố.", conflict: true);
            if (await TournamentNameRule.IsTakenAsync(_context.Tournaments, tournament.Name, tournament.GameId, tournamentId))
                throw new ConflictException(TournamentNameRule.TakenMessage);
            ApplyRequirements(tournament, dto);
            tournament.Status = "PUBLISHED";
            // Chưa chọn bộ luật thì gắn bộ luật mặc định của game (để đội xếp được vị trí trong đội hình).
            if (!await _context.TournamentRulesets.AnyAsync(tr => tr.TournamentId == tournamentId))
            {
                var pick = DefaultRuleset.Pick(await _context.GameRulesets.Where(r => r.GameId == tournament.GameId).ToListAsync(), tournament);
                if (pick is not null)
                    _context.TournamentRulesets.Add(new TournamentRuleset { TournamentId = tournamentId, GameRulesetId = pick.GameRulesetId, CreatedAt = DateTime.UtcNow });
            }
            await _context.SaveChangesAsync();
            return true;
        }

        private static void ApplyRequirements(Tournament t, Step5RequirementDto dto)
        {
            t.RequireIdentityDocument = dto.RequireStudentCard;
            t.RequireInGameName = dto.RequireIgnVerify;
            t.RequirePaymentProof = t.EntryFee > 0;   // 19/12: cố định theo lệ phí, không theo ô người dùng gửi
        }

        // =====================================================================
        // Đơn vị tổ chức, ảnh bìa, quyền
        // =====================================================================

        // Tên tài khoản + các đơn vị đã duyệt (ACTIVE) mà tài khoản là Chủ nhiệm (CHAIR) hoặc Điều hành giải (TOURNAMENT_OPERATOR).
        public async Task<OrganizerIdentityDto> GetOrganizerIdentityAsync(int accountId)
        {
            var name = await _context.Accounts.Where(a => a.AccountId == accountId).Select(a => a.FullName).FirstOrDefaultAsync() ?? string.Empty;
            var orgs = await _context.OrganizationMembers
                .Where(m => m.AccountId == accountId && m.Status == "ACTIVE"
                    && (m.Role == "CHAIR" || m.Role == "TOURNAMENT_OPERATOR")
                    && m.Organization.Status == "ACTIVE")
                .OrderBy(m => m.Organization.Name)
                .Select(m => new OrganizerOrganizationOption { OrganizationId = m.OrganizationId, Name = m.Organization.Name })
                .ToListAsync();
            return new OrganizerIdentityDto { AccountName = name.Trim(), Organizations = orgs };
        }

        public async Task<bool> SetBannerAsync(int tournamentId, string bannerUrl)
        {
            var t = await _context.Tournaments.FindAsync(tournamentId);
            if (t is null || t.Status is "COMPLETED" or "CANCELLED") return false;
            t.BannerUrl = bannerUrl;
            await _context.SaveChangesAsync();
            return true;
        }

        public async Task<bool> IsOrganizerOrAdminAsync(int accountId)
        {
            var account = await _context.Accounts.FindAsync(accountId);
            return account is not null && (account.Role == "ORGANIZER" || account.Role == "ADMIN");
        }

        // null = không có giải; true = người tạo giải hoặc Admin.
        public async Task<bool?> CanManageAsync(int tournamentId, int accountId)
        {
            var tournament = await _context.Tournaments.FindAsync(tournamentId);
            if (tournament is null) return null;
            if (tournament.OrganizerAccountId == accountId) return true;
            var account = await _context.Accounts.FindAsync(accountId);
            return account is not null && account.Role == "ADMIN";
        }

        // =====================================================================
        // Hàm phụ
        // =====================================================================

        // Các bước 1–6 chỉ sửa được giải đang là Bản nháp.
        private async Task<Tournament> LoadDraftAsync(int tournamentId, string notDraftMessage, bool conflict = false)
        {
            var tournament = await _context.Tournaments.FindAsync(tournamentId);
            if (tournament != null && tournament.Status == "DRAFT") return tournament;
            throw conflict ? new ConflictException(notDraftMessage) : new BadRequestException(notDraftMessage);
        }

        // Ảnh bìa chỉ nhận tệp đã lưu trong hệ thống (/uploads/...); link ngoài phải qua nút Ảnh bìa (tải về rồi lưu).
        private static string? UploadedBanner(string? url) =>
            url?.Trim() is { } u && u.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase) ? u : null;

        private static string? TrimOrNull(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        private static DateTime ToUtc(DateTime d) => DateTime.SpecifyKind(d.ToUniversalTime(), DateTimeKind.Utc);

        private static bool IsPowerOfTwo(int n) => n > 0 && (n & (n - 1)) == 0;

        private static int NextPowerOfTwo(int n)
        {
            var p = 1;
            while (p < n) p <<= 1;
            return p;
        }

        // Vòng bảng rồi loại trực tiếp: số đội tối đa nhỏ nhất hợp lệ — mỗi bảng ít nhất 2 đội, số đội vào knockout
        // (bảng × đi tiếp) tối đa một nửa số đội tham dự, là lũy thừa của 2 và ít nhất 4.
        private static int MinHybridTeams(int groups, int advance) =>
            NextPowerOfTwo(Math.Max(MinTeams, Math.Max(groups * 2, groups * advance * 2)));
    }
}
