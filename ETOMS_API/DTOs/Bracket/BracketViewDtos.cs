namespace ETOMS_API.DTOs.Bracket;

// BRK-10, BRK-11: nhánh đấu công khai (sơ đồ cây và dạng danh sách dùng chung dữ liệu này).
public class BracketViewDto
{
    public int TournamentId { get; set; }
    public string TournamentName { get; set; } = string.Empty;
    public string FormatLabel { get; set; } = string.Empty;
    public string TournamentStatus { get; set; } = string.Empty;
    public bool IsLocked { get; set; }
    // Người xem là Ban tổ chức của giải: hiện nút khóa/mở khóa và chế độ đổi chỗ đội.
    public bool IsOrganizer { get; set; }
    // Mở khóa được (cùng điều kiện với API unlock): đã khóa, giải chưa kết thúc/hủy, chưa trận nào bắt đầu.
    public bool CanUnlock { get; set; }
    // false: nhánh chưa khóa và người xem không phải Ban tổ chức (UC-20 E1), chỉ xem danh sách đội.
    public bool CanViewBracket { get; set; }
    public string? Notice { get; set; }
    public List<string> Participants { get; set; } = new();
    // Cùng danh sách nhưng có logo / thẻ đội để trang vẽ thẻ đội (bấm vào xem hồ sơ đội).
    public List<ParticipantTeamDto> ParticipantTeams { get; set; } = new();
    public int MaxTeams { get; set; }
    public bool HasGroupStage { get; set; }
    // Loại kép: sơ đồ đặt Chung kết tổng bên phải, nối từ chung kết nhánh thắng và chung kết nhánh thua.
    public bool IsDoubleElimination { get; set; }
    // Giải đang diễn ra thì trang tự làm mới.
    public bool IsLive { get; set; }
    // Đổi khi có trận đổi đội, giờ, tỷ số hoặc trạng thái; trang so để biết có cần vẽ lại.
    public string Version { get; set; } = string.Empty;
    public List<BracketStageViewDto> Stages { get; set; } = new();
}

public class BracketStageViewDto
{
    public int StageNo { get; set; }
    public string Label { get; set; } = string.Empty;
    // Sơ đồ knockout dự kiến khi giải còn ở vòng bảng (chưa có node/trận thật, chỉ để xem).
    public bool IsProjected { get; set; }
    public List<BracketRoundViewDto> Rounds { get; set; } = new();
    public List<BracketNodeViewDto> Nodes { get; set; } = new();
}

public class BracketRoundViewDto
{
    public int RoundNo { get; set; }
    public string Label { get; set; } = string.Empty;
}

public class BracketNodeViewDto
{
    public int NodeId { get; set; }
    public int? ParentNodeId { get; set; }
    // Loại kép: trận nhánh thắng -> ô nhánh thua nhận đội thua (trang tô sáng ô đó khi rê chuột).
    public int? LoserToNodeId { get; set; }
    public int RoundNo { get; set; }
    public int Position { get; set; }
    public string Label { get; set; } = string.Empty;
    public bool IsBye { get; set; }
    public bool IsThirdPlace { get; set; }
    public int? MatchId { get; set; }
    public BracketSlotDto TeamA { get; set; } = new();
    public BracketSlotDto TeamB { get; set; } = new();
    public int? ScoreA { get; set; }
    public int? ScoreB { get; set; }
    public int? WinnerTeamId { get; set; }
    public string? Status { get; set; }
    public string? StatusLabel { get; set; }
    public string? StatusClass { get; set; }
    public DateTime? ScheduledAt { get; set; }
    public int BestOf { get; set; }
    public string? RefereeName { get; set; }
    public List<BracketGameDto> Games { get; set; } = new();
}

public class BracketSlotDto
{
    public int? TeamId { get; set; }
    // Tên đội, hoặc mô tả chỗ trống: "Thắng Bán kết · Trận 1", "Thua …", "Chưa xác định".
    public string Name { get; set; } = string.Empty;
}

public class BracketGameDto
{
    public int GameNo { get; set; }
    public int? ScoreA { get; set; }
    public int? ScoreB { get; set; }
}

public class ParticipantTeamDto
{
    public int TeamId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Tag { get; set; } = string.Empty;
    public string? LogoUrl { get; set; }
}
