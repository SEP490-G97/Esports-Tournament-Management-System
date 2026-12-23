using System.Text.RegularExpressions;

namespace ETOMS_API.Utils;

// 23/12 (bộ quét dữ liệu nhập bừa): thuộc tính kiểm dữ liệu không ghi ErrorMessage ([StringLength(150)], [EmailAddress],
// [Url], [Range]...) trả câu tiếng Anh của .NET ("The field Name must be a string with a maximum length of 150.") thẳng ra
// giao diện. Đổi sang tiếng Việt ở một chỗ, có tên ô nhập để người dùng biết sửa ô nào.
public static partial class ValidationText
{
    private static readonly Dictionary<string, string> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Name"] = "Tên", ["Title"] = "Tiêu đề", ["Description"] = "Mô tả", ["Content"] = "Nội dung", ["Body"] = "Nội dung",
        ["Reason"] = "Lý do", ["Note"] = "Ghi chú", ["Label"] = "Nhãn liên kết", ["Status"] = "Trạng thái", ["Decision"] = "Quyết định",
        ["Email"] = "Email", ["ContactEmail"] = "Email liên hệ", ["ContactPhone"] = "Số điện thoại liên hệ", ["Phone"] = "Số điện thoại",
        ["PhoneNumber"] = "Số điện thoại", ["WebsiteUrl"] = "Trang web", ["LogoUrl"] = "Logo", ["ImageUrl"] = "Ảnh", ["LinkUrl"] = "Liên kết",
        ["ParentOrganization"] = "Đơn vị chủ quản", ["GameWinners"] = "Đội thắng từng ván", ["AccountId"] = "Tài khoản",
        ["NewChairAccountId"] = "Chủ nhiệm mới", ["FullName"] = "Họ tên", ["InGameName"] = "Tên trong game", ["Password"] = "Mật khẩu",
        ["NewPassword"] = "Mật khẩu mới", ["RoomCode"] = "Mã phòng", ["RoomPassword"] = "Mật khẩu phòng", ["Tag"] = "Tên viết tắt",
        ["StreamUrl"] = "Đường dẫn phát trực tiếp", ["Platform"] = "Nền tảng", ["Category"] = "Loại", ["Threshold"] = "Ngưỡng",
    };

    [GeneratedRegex(@"^The field (?<f>\S+) must be a string(?: or array type)? with a minimum length of (?<min>\d+) and a maximum length of (?<max>\d+)\.$")]
    private static partial Regex MinMax();
    [GeneratedRegex(@"^The field (?<f>\S+) must be a string(?: or array type)? with a maximum length of (?<max>\d+)\.$")]
    private static partial Regex Max();
    [GeneratedRegex(@"^The field (?<f>\S+) must be a string or array type with a minimum length of '?(?<min>\d+)'?\.$")]
    private static partial Regex Min();
    [GeneratedRegex(@"^The field (?<f>\S+) must be between (?<a>-?[\d.,]+) and (?<b>-?[\d.,]+)\.$")]
    private static partial Regex Between();
    [GeneratedRegex(@"^The (?<f>\S+) field is not a valid e-mail address\.$")]
    private static partial Regex EmailRx();
    [GeneratedRegex(@"^The (?<f>\S+) field is not a valid fully-qualified http, https, or ftp URL\.$")]
    private static partial Regex UrlRx();
    [GeneratedRegex(@"^The (?<f>\S+) field is not a valid phone number\.$")]
    private static partial Regex PhoneRx();
    [GeneratedRegex(@"^The field (?<f>\S+) must match the regular expression")]
    private static partial Regex Pattern();
    [GeneratedRegex("[àáạảãâầấậẩẫăằắặẳẵèéẹẻẽêềếệểễìíịỉĩòóọỏõôồốộổỗơờớợởỡùúụủũưừứựửữỳýỵỷỹđ]", RegexOptions.IgnoreCase)]
    private static partial Regex VietnameseLetter();

    public static string Label(string field) => Labels.TryGetValue(field, out var l) ? l : "Ô nhập";

    // Câu tiếng Việt (do code của mình viết trong ErrorMessage) giữ nguyên; câu mặc định tiếng Anh thì dịch.
    public static string ToVietnamese(string field, string raw)
    {
        if (VietnameseLetter().IsMatch(raw)) return raw;
        Match m;
        if ((m = MinMax().Match(raw)).Success)
            return m.Groups["min"].Value == "0" || m.Groups["min"].Value == "1"
                ? $"{Label(m.Groups["f"].Value)} không được để trống và tối đa {m.Groups["max"].Value} ký tự."
                : $"{Label(m.Groups["f"].Value)} phải từ {m.Groups["min"].Value} đến {m.Groups["max"].Value} ký tự.";
        if ((m = Max().Match(raw)).Success) return $"{Label(m.Groups["f"].Value)} tối đa {m.Groups["max"].Value} ký tự.";
        if ((m = Min().Match(raw)).Success) return $"{Label(m.Groups["f"].Value)} phải có ít nhất {m.Groups["min"].Value} ký tự.";
        if ((m = Between().Match(raw)).Success)
            return m.Groups["b"].Value.StartsWith("2147483647") || m.Groups["b"].Value.StartsWith("1.79")
                ? $"{Label(m.Groups["f"].Value)} không hợp lệ (phải từ {m.Groups["a"].Value} trở lên)."
                : $"{Label(m.Groups["f"].Value)} phải trong khoảng {m.Groups["a"].Value} – {m.Groups["b"].Value}.";
        if ((m = EmailRx().Match(raw)).Success) return $"{Label(m.Groups["f"].Value)} không đúng định dạng email (ví dụ: ten@gmail.com).";
        if ((m = UrlRx().Match(raw)).Success) return $"{Label(m.Groups["f"].Value)} phải là đường dẫn đầy đủ, bắt đầu bằng http:// hoặc https://.";
        if ((m = PhoneRx().Match(raw)).Success) return $"{Label(m.Groups["f"].Value)} không đúng định dạng số điện thoại.";
        if ((m = Pattern().Match(raw)).Success) return $"{Label(m.Groups["f"].Value)} không đúng định dạng.";
        if (raw.Contains("is required")) return "Trường này là bắt buộc.";
        return $"{Label(field)} không hợp lệ. Vui lòng kiểm tra lại.";
    }
}
