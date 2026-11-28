using NetSwitchTray.Services;
using Xunit;

namespace NetSwitchTray.Tests;

public sealed class DailyScheduleServiceTests
{
    [Fact]
    public void TriggersOnceAt1830_WhenRunningContinuously()
    {
        DateTime fakeNow = new(2026, 11, 27, 18, 29, 58);
        var svc = new DailyScheduleService(enabled: true, () => fakeNow);

        Assert.False(svc.CheckShouldTrigger(out bool skipped1));
        Assert.False(skipped1);

        fakeNow = new(2026, 11, 27, 18, 30, 0);
        Assert.True(svc.CheckShouldTrigger(out bool skipped2));
        Assert.False(skipped2);

        // 同一天不重复触发
        fakeNow = new(2026, 11, 27, 18, 30, 15);
        Assert.False(svc.CheckShouldTrigger(out bool skipped3));
        Assert.False(skipped3);
    }

    [Fact]
    public void LaunchedAfter1830_SkipsToday()
    {
        DateTime fakeNow = new(2026, 11, 27, 18, 30, 10);
        var svc = new DailyScheduleService(enabled: true, () => fakeNow);

        Assert.False(svc.CheckShouldTrigger(out _));

        fakeNow = new(2026, 11, 27, 19, 0, 0);
        Assert.False(svc.CheckShouldTrigger(out _));
    }

    [Fact]
    public void MissedAcrossSleepOrHibernate_SkipsToday()
    {
        DateTime fakeNow = new(2026, 11, 27, 18, 10, 0);
        var svc = new DailyScheduleService(enabled: true, () => fakeNow);

        Assert.False(svc.CheckShouldTrigger(out _));

        // 休眠跨越 18:30，在 19:05 唤醒
        fakeNow = new(2026, 11, 27, 19, 5, 0);
        Assert.False(svc.CheckShouldTrigger(out bool skipped));
        Assert.True(skipped);
    }

    [Fact]
    public void NextDay1830_TriggersNormallyAfterPreviousDaySkipped()
    {
        DateTime fakeNow = new(2026, 11, 27, 20, 0, 0);
        var svc = new DailyScheduleService(enabled: true, () => fakeNow);

        // 当天已过 18:30，跳过
        Assert.False(svc.CheckShouldTrigger(out _));

        // 次日 18:29:59 -> 18:30:00
        fakeNow = new(2026, 11, 28, 18, 29, 59);
        Assert.False(svc.CheckShouldTrigger(out _));

        fakeNow = new(2026, 11, 28, 18, 30, 0);
        Assert.True(svc.CheckShouldTrigger(out _));
    }

    [Fact]
    public void CustomTargetTime_TriggersAtNewConfiguredTime()
    {
        DateTime fakeNow = new(2026, 11, 27, 19, 10, 0);
        var svc = new DailyScheduleService(enabled: true, () => fakeNow, targetHour: 18, targetMinute: 30);

        // 原定 18:30 已错过
        Assert.False(svc.CheckShouldTrigger(out _));

        // 改为今天的未来时刻 20:15，当天应当重新待触发
        svc.SetTargetTime(20, 15);
        fakeNow = new(2026, 11, 27, 20, 14, 59);
        Assert.False(svc.CheckShouldTrigger(out _));

        fakeNow = new(2026, 11, 27, 20, 15, 0);
        Assert.True(svc.CheckShouldTrigger(out _));
    }
}
