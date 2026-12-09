namespace ETOMS_API.Services.Impl;

// Góp ý GVHD 30/11: "Giải quyết tranh chấp từng ván một chứ không phải chỉ kết quả cuối cùng (hệ thống xử lý thay vì tay)".
// Kết quả từng ván lưu ở MatchReport.PerGameScores (VARCHAR 200, có sẵn) dạng "G:A,B,A" — ván 1 đội A thắng, ván 2 đội B…
// (A/B là TeamA/TeamB của trận). Chuỗi không bắt đầu bằng "G:" là ghi chú tự do kiểu cũ, không so từng ván được.
// Tỉ số chung cuộc luôn do hệ thống đếm từ danh sách ván, không ai gõ tay.
internal static class PerGameResult
{
    public const string Prefix = "G:";

    public static int Need(int bestOf) => bestOf / 2 + 1;

    public static string ToStored(IReadOnlyList<char> winners) => Prefix + string.Join(",", winners);

    public static List<char>? ParseStored(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !value.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var parts = value[Prefix.Length..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || parts.Any(p => p is not ("A" or "B"))) return null;
        return parts.Select(p => p[0]).ToList();
    }

    /// <summary>Đọc danh sách ván dạng "A,B,A" (chữ A/B). Trả null nếu có ký tự lạ.</summary>
    public static List<char>? ParseLetters(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.ToUpperInvariant()).ToList();
        if (parts.Count == 0 || parts.Any(p => p is not ("A" or "B"))) return null;
        return parts.Select(p => p[0]).ToList();
    }

    /// <summary>Kiểm đúng luật BoN: đội thắng đạt đủ N/2+1 ván ở ván cuối cùng, trước đó chưa đội nào đủ. Trả lỗi hoặc null.</summary>
    public static string? Validate(IReadOnlyList<char> winners, int bestOf)
    {
        var need = Need(bestOf);
        if (winners.Count == 0) return "Chọn đội thắng của từng ván đã đánh.";
        if (winners.Count > bestOf) return $"Trận Bo{bestOf} có tối đa {bestOf} ván.";
        int a = 0, b = 0;
        for (var i = 0; i < winners.Count; i++)
        {
            if (a >= need || b >= need) return $"Sau ván {i} đã có đội thắng {need} ván — trận Bo{bestOf} kết thúc ở đó, không có ván {i + 1}.";
            if (winners[i] == 'A') a++; else b++;
        }
        if (a < need && b < need) return $"Trận Bo{bestOf} cần một đội thắng {need} ván — hãy nhập đủ các ván đã đánh.";
        return null;
    }

    public static (int A, int B) Count(IReadOnlyList<char> winners) => (winners.Count(w => w == 'A'), winners.Count(w => w == 'B'));
}
