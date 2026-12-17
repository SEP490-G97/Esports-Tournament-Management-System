using ETOMS_API.Services.Impl;

namespace ETOMS_API.Tests.Services;

// Unit test của PerGameResult: kết quả từng ván của trận BoN (lưu dạng "G:A,B,A"), dùng khi báo cáo và phân xử từng ván.
public class PerGameResultTests
{
    private static List<char> W(string s) => s.Select(c => c).ToList();

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 2)]
    [InlineData(5, 3)]
    [InlineData(7, 4)]
    public void Need_IsHalfPlusOne(int bestOf, int need) => Assert.Equal(need, PerGameResult.Need(bestOf));

    [Fact]
    public void ToStored_WritesPrefixAndLetters() => Assert.Equal("G:A,B,A", PerGameResult.ToStored(W("ABA")));

    [Theory]
    [InlineData("G:A,B,A", "ABA")]
    [InlineData("G: A , B ", "AB")]
    public void ParseStored_ValidValue(string stored, string expected) => Assert.Equal(W(expected), PerGameResult.ParseStored(stored));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Đội A thắng 2-1")]   // ghi chú tự do kiểu cũ
    [InlineData("G:")]
    [InlineData("G:A,C")]
    public void ParseStored_NotPerGameValue_ReturnsNull(string? stored) => Assert.Null(PerGameResult.ParseStored(stored));

    [Fact]
    public void ParseLetters_LowerCaseAndSpaces_Accepted() => Assert.Equal(W("ABA"), PerGameResult.ParseLetters("a, b ,A"));

    [Theory]
    [InlineData("A,X")]
    [InlineData("")]
    [InlineData(null)]
    public void ParseLetters_BadValue_ReturnsNull(string? value) => Assert.Null(PerGameResult.ParseLetters(value));

    [Theory]
    [InlineData("AA", 3)]
    [InlineData("ABA", 3)]
    [InlineData("B", 1)]
    [InlineData("ABABB", 5)]
    public void Validate_CorrectSeries_ReturnsNull(string winners, int bestOf) => Assert.Null(PerGameResult.Validate(W(winners), bestOf));

    [Theory]
    [InlineData("", 3, "Chọn đội thắng của từng ván đã đánh.")]
    [InlineData("ABAB", 3, "Trận Bo3 có tối đa 3 ván.")]
    [InlineData("AAB", 3, "Sau ván 2 đã có đội thắng 2 ván — trận Bo3 kết thúc ở đó, không có ván 3.")]
    [InlineData("AAAAA", 5, "Sau ván 3 đã có đội thắng 3 ván — trận Bo5 kết thúc ở đó, không có ván 4.")]
    [InlineData("AB", 3, "Trận Bo3 cần một đội thắng 2 ván — hãy nhập đủ các ván đã đánh.")]
    public void Validate_WrongSeries_ReturnsMessage(string winners, int bestOf, string message)
        => Assert.Equal(message, PerGameResult.Validate(W(winners), bestOf));

    [Fact]
    public void Count_CountsGamesOfEachTeam() => Assert.Equal((2, 1), PerGameResult.Count(W("ABA")));
}
