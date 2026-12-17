using ETOMS_API.Utils;

namespace ETOMS_API.Tests.Unit;

public class PasswordPolicyTests
{
    [Theory]
    [InlineData("Demo@1234", true)]
    [InlineData("Abcdefg1", true)]
    [InlineData("abcdefg1", false)]
    [InlineData("ABCDEFG1", false)]
    [InlineData("Abcdefgh", false)]
    [InlineData("Abc1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsStrong_AppliesLengthAndCharacterClasses(string? password, bool expected)
        => Assert.Equal(expected, PasswordPolicy.IsStrong(password));

    [Fact]
    public void IsStrong_RejectsPasswordLongerThanBcryptLimit()
    {
        Assert.True(PasswordPolicy.IsStrong("Aa1" + new string('x', 69)));
        Assert.False(PasswordPolicy.IsStrong("Aa1" + new string('x', 70)));
    }

    [Theory]
    [InlineData("player@demo.etoms", true)]
    [InlineData("  player@demo.etoms  ", true)]
    [InlineData("player@localhost", false)]
    [InlineData("not-an-email", false)]
    [InlineData("a@b@c.com", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidEmail_ChecksFormatAndDottedHost(string? email, bool expected)
        => Assert.Equal(expected, PasswordPolicy.IsValidEmail(email));

    [Fact]
    public void IsValidEmail_RejectsAddressOver256Chars()
        => Assert.False(PasswordPolicy.IsValidEmail(new string('a', 251) + "@x.com"));
}

public class PhoneNumberTests
{
    [Theory]
    [InlineData("0912 345 678", "0912345678")]
    [InlineData("0912.345.678", "0912345678")]
    [InlineData("0912-345-678", "0912345678")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Normalize_StripsSeparators(string? raw, string? expected)
        => Assert.Equal(expected, PhoneNumber.Normalize(raw));

    [Theory]
    [InlineData("0912345678", true)]
    [InlineData(null, true)]
    [InlineData("912345678", false)]
    [InlineData("09123456789", false)]
    [InlineData("1912345678", false)]
    [InlineData("09123a5678", false)]
    public void IsValid_RequiresTenDigitsStartingWithZero(string? normalized, bool expected)
        => Assert.Equal(expected, PhoneNumber.IsValid(normalized));
}

public class BankAccountTests
{
    [Fact]
    public void NormalizeHolder_RemovesDiacriticsAndUppercases()
        => Assert.Equal("NGUYEN VAN DUNG", BankAccount.NormalizeHolder("  Nguyễn   Văn Dũng "));

    [Fact]
    public void NormalizeHolder_MapsDToD()
        => Assert.Equal("DO DUC", BankAccount.NormalizeHolder("Đỗ Đức"));

    [Fact]
    public void FindBank_IsCaseInsensitive()
        => Assert.Equal("Vietcombank", BankAccount.FindBank("vietcombank")!.Code);

    [Fact]
    public void FindBank_UnknownReturnsNull()
        => Assert.Null(BankAccount.FindBank("NoSuchBank"));

    [Fact]
    public void TryCompose_FreeTournamentAllowsAllEmpty()
    {
        Assert.Null(BankAccount.TryCompose(0, null, null, null, out var stored));
        Assert.Null(stored);
    }

    [Fact]
    public void TryCompose_PaidTournamentRequiresAccount()
        => Assert.Equal("Giải có lệ phí phải nhập đủ ngân hàng, số tài khoản và chủ tài khoản nhận phí.", BankAccount.TryCompose(100000, null, null, null, out _));

    [Fact]
    public void TryCompose_PartialInputRejected()
        => Assert.Equal("Nhập đủ cả ngân hàng, số tài khoản và chủ tài khoản (hoặc để trống cả ba nếu giải miễn phí).", BankAccount.TryCompose(0, "BIDV", "", "NGUYEN VAN A", out _));

    [Fact]
    public void TryCompose_ValidInputBuildsStoredString()
    {
        Assert.Null(BankAccount.TryCompose(50000, "bidv", "1234 5678 90", "Nguyễn Văn A", out var stored));
        Assert.Equal("BIDV | STK: 1234567890 | ChuTK: NGUYEN VAN A", stored);
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("123456789012345678901")]
    [InlineData("12345abc")]
    public void TryCompose_RejectsBadAccountNumber(string number)
        => Assert.Equal("Số tài khoản chỉ gồm chữ số, dài 6–20 số.", BankAccount.TryCompose(50000, "BIDV", number, "NGUYEN VAN A", out _));

    [Fact]
    public void TryCompose_RejectsHolderWithDigits()
        => Assert.Equal("Tên chủ tài khoản chỉ gồm chữ cái và khoảng trắng (2–100 ký tự), ví dụ NGUYEN VAN A.", BankAccount.TryCompose(50000, "BIDV", "1234567890", "NGUYEN 2", out _));

    [Fact]
    public void Validate_RoundTripsStoredString()
    {
        Assert.Null(BankAccount.Validate(50000, "ACB | STK: 99887766 | ChuTK: TRAN THI B", out var normalized));
        Assert.Equal("ACB | STK: 99887766 | ChuTK: TRAN THI B", normalized);
    }

    [Fact]
    public void Validate_RejectsMalformedString()
        => Assert.Equal("Vui lòng chọn ngân hàng, nhập số tài khoản và chủ tài khoản.", BankAccount.Validate(50000, "ACB 99887766", out _));
}

public class TournamentTimelineTests
{
    private static readonly DateTime Open = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Check_ValidTimelineReturnsNull()
        => Assert.Null(TournamentTimeline.Check(Open, Open.AddDays(2), Open.AddDays(3), Open.AddDays(4)));

    [Fact]
    public void Check_CloseBeforeOpenRejected()
        => Assert.Equal(("RegCloseAt", "Thời gian đóng đăng ký phải sau thời gian mở đăng ký."), TournamentTimeline.Check(Open, Open.AddHours(-1), Open.AddDays(3), null)!.Value);

    [Fact]
    public void Check_RegistrationWindowUnder24HoursRejected()
        => Assert.Equal(("RegCloseAt", "Thời gian nhận đăng ký phải kéo dài ít nhất 1 ngày (đóng đăng ký sau mở đăng ký từ 24 giờ trở lên)."), TournamentTimeline.Check(Open, Open.AddHours(23), Open.AddDays(3), null)!.Value);

    [Fact]
    public void Check_StartBeforeCloseRejected()
        => Assert.Equal(("StartAt", "Ngày khai mạc phải sau thời gian đóng đăng ký."), TournamentTimeline.Check(Open, Open.AddDays(2), Open.AddDays(1), null)!.Value);

    [Fact]
    public void Check_StartLessThanOneHourAfterCloseRejected()
        => Assert.Equal(("StartAt", "Khai mạc phải sau đóng đăng ký ít nhất 1 giờ để Ban tổ chức duyệt đơn và sinh nhánh đấu."), TournamentTimeline.Check(Open, Open.AddDays(2), Open.AddDays(2).AddMinutes(30), null)!.Value);

    [Fact]
    public void Check_EndNotAfterStartRejected()
        => Assert.Equal(("EndAt", "Ngày kết thúc phải sau ngày khai mạc."), TournamentTimeline.Check(Open, Open.AddDays(2), Open.AddDays(3), Open.AddDays(3))!.Value);

    [Fact]
    public void Check_DurationUnderOneHourRejected()
        => Assert.Equal(("EndAt", "Giải phải kéo dài ít nhất 1 giờ tính từ khai mạc."), TournamentTimeline.Check(Open, Open.AddDays(2), Open.AddDays(3), Open.AddDays(3).AddMinutes(30))!.Value);

    [Fact]
    public void Check_ExactMinimumsAccepted()
        => Assert.Null(TournamentTimeline.Check(Open, Open.AddHours(24), Open.AddHours(25), Open.AddHours(26)));
}

public class ReportDeadlineTests
{
    private static readonly DateTime Start = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(1, 2)]
    [InlineData(3, 4)]
    [InlineData(5, 6)]
    [InlineData(7, 8)]
    [InlineData(0, 2)]
    public void For_AddsOneHourPerGamePlusGrace(int bestOf, int hours)
        => Assert.Equal(Start.AddHours(hours), ReportDeadline.For(Start, bestOf));

    [Fact]
    public void HasPassed_NullDeadlineNeverPasses()
        => Assert.False(ReportDeadline.HasPassed(null, Start));

    [Fact]
    public void HasPassed_TrueAtOrAfterDeadline()
    {
        Assert.True(ReportDeadline.HasPassed(Start, Start));
        Assert.False(ReportDeadline.HasPassed(Start.AddSeconds(1), Start));
    }
}
