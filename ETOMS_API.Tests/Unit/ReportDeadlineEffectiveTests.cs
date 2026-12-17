using ETOMS_API.Utils;

namespace ETOMS_API.Tests.Unit;

// ReportDeadline.Effective: hạn báo cáo thực tế. Trận xong (trọng tài nhập ván quyết định hoặc một đội đã nộp) thì
// đội còn lại chỉ còn 15 phút; hạn chỉ rút ngắn, không bao giờ kéo dài quá hạn theo lịch.
public class ReportDeadlineEffectiveTests
{
    private static readonly DateTime Start = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Effective_NoScheduleNoFinish_Null() => Assert.Null(ReportDeadline.Effective(null, 3, null));

    [Fact]
    public void Effective_NotFinished_PlanDeadline() => Assert.Equal(Start.AddHours(4), ReportDeadline.Effective(Start, 3, null));

    [Fact]
    public void Effective_FinishedEarly_15MinutesAfterFinish()
        => Assert.Equal(Start.AddHours(1).AddMinutes(15), ReportDeadline.Effective(Start, 3, Start.AddHours(1)));

    [Fact]
    public void Effective_FinishedLate_NeverLaterThanPlan()
        => Assert.Equal(Start.AddHours(2), ReportDeadline.Effective(Start, 1, Start.AddHours(1).AddMinutes(50)));

    [Fact]
    public void Effective_FinishExactly15MinutesBeforePlan_SameTime()
        => Assert.Equal(Start.AddHours(2), ReportDeadline.Effective(Start, 1, Start.AddHours(1).AddMinutes(45)));

    [Fact]
    public void Effective_NoScheduleButFinished_15MinutesAfterFinish()
        => Assert.Equal(Start.AddMinutes(15), ReportDeadline.Effective(null, 3, Start));
}
