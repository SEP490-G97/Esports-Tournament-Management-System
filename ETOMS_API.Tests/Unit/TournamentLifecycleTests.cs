using ETOMS_API.Utils;
using static ETOMS_API.Utils.TournamentLifecycle;

namespace ETOMS_API.Tests.Unit;

public class TournamentLifecycleTests
{
    private static readonly DateTime Open = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Close = Open.AddDays(2);

    // Nhóm chốt 23/11: tối thiểu = HƠN MỘT NỬA số suất, nhưng không dưới 2 đội (Loại kép 3).
    [Theory]
    [InlineData("SINGLE_ELIMINATION", 2, 2)]
    [InlineData("SINGLE_ELIMINATION", 3, 2)]
    [InlineData("SINGLE_ELIMINATION", 4, 3)]
    [InlineData("SINGLE_ELIMINATION", 8, 5)]
    [InlineData("SINGLE_ELIMINATION", 16, 9)]
    [InlineData("ROUND_ROBIN", 6, 4)]
    [InlineData("DOUBLE_ELIMINATION", 2, 3)]
    [InlineData("DOUBLE_ELIMINATION", 4, 3)]
    [InlineData("DOUBLE_ELIMINATION", 8, 5)]
    [InlineData(null, 2, 2)]
    public void MinTeams_MoreThanHalfOfSlots(string? format, int maxTeams, int expected)
        => Assert.Equal(expected, TournamentLifecycle.MinTeams(format, maxTeams));

    [Fact]
    public void IsRegistrationOpen_OnlyInsideWindowWhilePublishedAndUnlocked()
    {
        var mid = Open.AddDays(1);
        Assert.True(IsRegistrationOpen("PUBLISHED", false, Open, Close, mid));
        Assert.False(IsRegistrationOpen("PUBLISHED", false, Open, Close, Open.AddSeconds(-1)));
        Assert.False(IsRegistrationOpen("PUBLISHED", false, Open, Close, Close));
        Assert.False(IsRegistrationOpen("PUBLISHED", true, Open, Close, mid));
        Assert.False(IsRegistrationOpen("DRAFT", false, Open, Close, mid));
    }

    [Fact]
    public void IsShortOfTeams_AfterCloseWithTooFewApproved()
    {
        var after = Close.AddHours(1);
        Assert.True(IsShortOfTeams("PUBLISHED", false, Close, after, 1, "SINGLE_ELIMINATION", 2));
        Assert.False(IsShortOfTeams("PUBLISHED", false, Close, after, 2, "SINGLE_ELIMINATION", 2));
        Assert.True(IsShortOfTeams("PUBLISHED", false, Close, after, 2, "DOUBLE_ELIMINATION", 4));
        // 8 suất: 4 đội (đúng một nửa) vẫn thiếu, 5 đội thì đủ.
        Assert.True(IsShortOfTeams("PUBLISHED", false, Close, after, 4, "SINGLE_ELIMINATION", 8));
        Assert.False(IsShortOfTeams("PUBLISHED", false, Close, after, 5, "SINGLE_ELIMINATION", 8));
        Assert.False(IsShortOfTeams("PUBLISHED", false, Close, Close.AddHours(-1), 0, "SINGLE_ELIMINATION", 8));
    }

    [Fact]
    public void PublicLabel_ShowsRegistrationShortOfTeamsAndUpcoming()
    {
        Assert.Equal("Đang mở đăng ký", PublicLabel("PUBLISHED", false, Open, Close, Open.AddHours(1), 0, null, 8).Label);
        Assert.Equal(ShortOfTeamsLabel, PublicLabel("PUBLISHED", false, Open, Close, Close.AddHours(1), 1, null, 8).Label);
        Assert.Equal(ShortOfTeamsLabel, PublicLabel("PUBLISHED", false, Open, Close, Close.AddHours(1), 4, null, 8).Label);
        Assert.Equal("Sắp diễn ra", PublicLabel("PUBLISHED", true, Open, Close, Close.AddHours(1), 8, null, 8).Label);
        Assert.Equal("Đang diễn ra", PublicLabel("ONGOING", true, Open, Close, Close.AddHours(1), 8, null, 8).Label);
    }

    [Theory]
    [InlineData(1, "CHAMPION")]
    [InlineData(2, "RUNNER_UP")]
    [InlineData(3, "THIRD")]
    [InlineData(4, "PARTICIPANT")]
    public void Placement_MapsRank(int rank, string expected) => Assert.Equal(expected, Placement(rank));

    [Fact]
    public void Evaluate_NoBracketIsBlocked()
        => Assert.Equal("Giải chưa có nhánh đấu.", Evaluate("SINGLE_ELIMINATION", false, new[] { 1, 2 }, [], [], [], null).Blocked);

    [Fact]
    public void Evaluate_UnfinishedMatchesBlock()
    {
        var nodes = new[] { new Node(1, "KNOCKOUT", 1, 1, 1, null, false) };
        var matches = new[] { new MatchRow(1, 1, 2, null, "READY") };
        Assert.Equal("Còn 1 trận chưa có kết quả.", Evaluate("SINGLE_ELIMINATION", false, new[] { 1, 2 }, nodes, matches, [], null).Blocked);
    }

    [Fact]
    public void Evaluate_FourTeamKnockoutRanksChampionRunnerUpAndSemifinalists()
    {
        var nodes = new[]
        {
            new Node(10, "KNOCKOUT", 1, 2, 1, null, false),
            new Node(11, "KNOCKOUT", 1, 1, 1, 10, false),
            new Node(12, "KNOCKOUT", 1, 1, 2, 10, false)
        };
        var matches = new[]
        {
            new MatchRow(11, 1, 4, 1, "VERIFIED"),
            new MatchRow(12, 2, 3, 3, "VERIFIED"),
            new MatchRow(10, 1, 3, 3, "VERIFIED")
        };
        var outcome = Evaluate("SINGLE_ELIMINATION", false, new[] { 1, 2, 3, 4 }, nodes, matches, [], null);
        Assert.Null(outcome.Blocked);
        Assert.Equal(1, outcome.Ranks[3]);
        Assert.Equal(2, outcome.Ranks[1]);
        Assert.Equal(3, outcome.Ranks[2]);
        Assert.Equal(3, outcome.Ranks[4]);
    }

    [Fact]
    public void Evaluate_ThirdPlaceRequiredButMissingIsBlocked()
    {
        var nodes = new[]
        {
            new Node(10, "KNOCKOUT", 1, 2, 1, null, false),
            new Node(11, "KNOCKOUT", 1, 1, 1, 10, false),
            new Node(12, "KNOCKOUT", 1, 1, 2, 10, false)
        };
        var matches = new[]
        {
            new MatchRow(11, 1, 4, 1, "VERIFIED"),
            new MatchRow(12, 2, 3, 3, "VERIFIED"),
            new MatchRow(10, 1, 3, 3, "VERIFIED")
        };
        Assert.Equal("Chưa có trận tranh hạng Ba.", Evaluate("SINGLE_ELIMINATION", true, new[] { 1, 2, 3, 4 }, nodes, matches, [], null).Blocked);
    }

    [Fact]
    public void Evaluate_RoundRobinTieAtTopNeedsOrganizerOrder()
    {
        var nodes = new[] { new Node(1, "GROUP", 1, 1, 1, null, false) };
        var matches = new[] { new MatchRow(1, 1, 2, 1, "VERIFIED") };
        var rows = new[] { new GroupRow("A", 1, 1, 3, 0, 1), new GroupRow("A", 2, 1, 3, 0, 1) };
        var blocked = Evaluate("ROUND_ROBIN", false, new[] { 1, 2 }, nodes, matches, rows, null);
        Assert.NotNull(blocked.Blocked);
        Assert.Equal(new[] { 1, 2 }, blocked.TiedTop);

        var decided = Evaluate("ROUND_ROBIN", false, new[] { 1, 2 }, nodes, matches, rows, new[] { 2, 1 });
        Assert.Null(decided.Blocked);
        Assert.Equal(1, decided.Ranks[2]);
        Assert.Equal(2, decided.Ranks[1]);
    }

    [Fact]
    public void Evaluate_TeamWithoutMatchesRanksLast()
    {
        var nodes = new[] { new Node(1, "KNOCKOUT", 1, 1, 1, null, false) };
        var matches = new[] { new MatchRow(1, 1, 2, 2, "VERIFIED") };
        var outcome = Evaluate("SINGLE_ELIMINATION", false, new[] { 1, 2, 9 }, nodes, matches, [], null);
        Assert.Equal(1, outcome.Ranks[2]);
        Assert.Equal(2, outcome.Ranks[1]);
        Assert.Equal(3, outcome.Ranks[9]);
    }
}
