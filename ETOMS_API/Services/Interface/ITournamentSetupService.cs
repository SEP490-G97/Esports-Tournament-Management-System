// Services/Interface/ITournamentSetupService.cs
using ETOMS_API.DTOs.TournamentSetup;

namespace ETOMS_API.Services.Interface
{
    public interface ITournamentSetupService
    {
        Task<int> CreateStep1GeneralInfoAsync(int organizerAccountId, Step1GeneralInfoDto dto);
        Task<bool> UpdateStep1GeneralInfoAsync(int tournamentId, int organizerAccountId, Step1GeneralInfoDto dto);
        // Mở lại trình tạo giải cho bản nháp (F5 không mất); giải đã công bố thì sửa ở trang Sửa thông tin.
        Task<SetupDraftDto> GetDraftAsync(int tournamentId);
        Task<bool> UpdateStep2TimelineAsync(int tournamentId, Step2TimelineDto dto);
        Task<OrganizerIdentityDto> GetOrganizerIdentityAsync(int accountId);
        Task<Step3BoBoardDto> GetStep3BoConfigAsync(int tournamentId);
        Task<bool> UpdateStep3BoConfigAsync(int tournamentId, Step3BoConfigDto dto);
        Task<bool> UpdateStep4FinanceAsync(int tournamentId, Step4FinanceDto dto);
        Task<bool> FinalizeStep5PublishAsync(int tournamentId, Step5RequirementDto dto);
        // Bước 6: lưu yêu cầu hồ sơ, giải vẫn là Bản nháp (công bố cần người tạo xác nhận ở trang Quản lý giải).
        Task<bool> SaveStep6RequirementsAsync(int tournamentId, Step5RequirementDto dto);

        // Quyền tạo giải: chỉ ORGANIZER/ADMIN. STUB TẠM thay module TOUR (Nguyễn Quang Anh) —
        // commit trước chưa kiểm quyền nên Player vẫn tạo được giải, bổ sung lại cho đúng.
        Task<bool> IsOrganizerOrAdminAsync(int accountId);
        Task<bool> SetBannerAsync(int tournamentId, string bannerUrl);

        // Quyền sửa/công bố 1 giải đã có: ADMIN, hoặc đúng người đã tạo giải đó.
        Task<bool?> CanManageAsync(int tournamentId, int accountId);
    }
}