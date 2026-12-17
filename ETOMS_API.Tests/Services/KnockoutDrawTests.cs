using ETOMS_API.Services.Impl;
using static ETOMS_API.Services.Impl.KnockoutDraw;

namespace ETOMS_API.Tests.Services;

public class KnockoutDrawTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(5, 8)]
    [InlineData(8, 8)]
    [InlineData(9, 16)]
    public void NextPowerOfTwo_ReturnsCorrectValue(int input, int expected)
    {
        Assert.Equal(expected, KnockoutDraw.NextPowerOfTwo(input));
    }

    [Theory]
    [InlineData(2, new[] { 1, 2 })]
    [InlineData(4, new[] { 1, 4, 2, 3 })]
    [InlineData(8, new[] { 1, 8, 4, 5, 2, 7, 3, 6 })]
    public void StandardSeedOrder_ReturnsCorrectSequence(int size, int[] expected)
    {
        Assert.Equal(expected.ToList(), KnockoutDraw.StandardSeedOrder(size));
    }

    [Fact]
    public void Build_TwoGroups_TwoTeamsEach_SeedsFourSlots()
    {
        var groups = new List<IReadOnlyList<Qualifier>>
        {
            new List<Qualifier> { new(1, "A", 1), new(2, "A", 2) },
            new List<Qualifier> { new(3, "B", 1), new(4, "B", 2) }
        };

        var result = Build(groups);

        Assert.Equal(4, result.Count);
        Assert.DoesNotContain(null, result);
        var teams = result.Select(s => s!.Team.TeamId).ToHashSet();
        Assert.Equal(new HashSet<int> { 1, 2, 3, 4 }, teams);
    }

    [Fact]
    public void Build_TwoGroups_AvoidsSameGroupInRound1()
    {
        var groups = new List<IReadOnlyList<Qualifier>>
        {
            new List<Qualifier> { new(1, "A", 1), new(2, "A", 2) },
            new List<Qualifier> { new(3, "B", 1), new(4, "B", 2) }
        };

        var result = Build(groups);

        for (int i = 0; i < result.Count; i += 2)
        {
            if (result[i] is { } a && result[i + 1] is { } b)
                Assert.NotEqual(a.Team.GroupLabel, b.Team.GroupLabel);
        }
    }

    [Fact]
    public void Build_ThreeTeams_FillsToFourWithOneBye()
    {
        var groups = new List<IReadOnlyList<Qualifier>>
        {
            new List<Qualifier> { new(1, "A", 1) },
            new List<Qualifier> { new(2, "B", 1) },
            new List<Qualifier> { new(3, "C", 1) }
        };

        var result = Build(groups);

        Assert.Equal(4, result.Count);
        Assert.Single(result, s => s is null);
    }

    [Fact]
    public void Qualifier_Label_FirstPlace()
    {
        var q = new Qualifier(1, "A", 1);
        Assert.Equal("Nhất bảng A", q.Label);
    }

    [Fact]
    public void Qualifier_Label_SecondPlace()
    {
        var q = new Qualifier(2, "B", 2);
        Assert.Equal("Nhì bảng B", q.Label);
    }

    [Fact]
    public void Qualifier_Label_ThirdPlace()
    {
        var q = new Qualifier(3, "C", 3);
        Assert.Equal("Hạng 3 bảng C", q.Label);
    }
}
