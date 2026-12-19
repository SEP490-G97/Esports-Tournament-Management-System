namespace ETOMS_API.Utils;

// Góp ý 19/12: nhánh đấu CHƯA KHÓA chỉ là bản nháp của Ban tổ chức.
// - Trận trong nhánh nháp chưa được điểm danh, nhập tỉ số, nộp báo cáo, xử thắng trắng (trọng tài chỉ gán được sau khi khóa).
// - Người ngoài (kể cả đội tham gia) chưa thấy sơ đồ / bảng xếp hạng / trang trận; chỉ BTC của giải thấy để sắp xếp.
// - Mở khóa lại thì nhánh trở về nháp: gỡ trọng tài, xóa điểm danh và phòng đấu (BracketService.UnlockBracketAsync).
public static class BracketGate
{
    public const string NotLockedMessage =
        "Nhánh đấu chưa khóa: Ban tổ chức cần khóa nhánh trước, sau đó mới gán trọng tài, điểm danh và nhập tỉ số.";

    public const string HiddenNotice =
        "Ban tổ chức đang sắp xếp nhánh đấu. Sơ đồ và các cặp đấu sẽ được công bố khi nhánh được khóa.";
}
