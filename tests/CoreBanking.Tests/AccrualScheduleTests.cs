using System.Reflection;
using CoreBanking.Accruals.Service.Features;
using Cronos;
using Wolverine;
using Xunit;

namespace CoreBanking.Tests;

public sealed class AccrualScheduleTests
{
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    [Theory]
    [InlineData("2024-03-09T22:00:00+00:00", "2024-03-09", "2024-03-10T21:00:00+00:00", "2024-03-10")]
    [InlineData("2024-11-02T21:00:00+00:00", "2024-11-02", "2024-11-03T22:00:00+00:00", "2024-11-03")]
    public async Task Daily_cron_tracks_new_york_cutoff_across_daylight_saving(
        string beforeUtc, string beforeDate, string afterUtc, string afterDate)
    {
        var cron = CronExpression.Parse(AccrualScheduleDefinitions.DailyCronExpression);
        var before = cron.GetNextOccurrence(DateTimeOffset.Parse(beforeUtc).AddMinutes(-1), NewYork);
        var after = cron.GetNextOccurrence(DateTimeOffset.Parse(afterUtc).AddMinutes(-1), NewYork);

        Assert.Equal(DateTimeOffset.Parse(beforeUtc), before);
        Assert.Equal(DateTimeOffset.Parse(afterUtc), after);
        Assert.Equal(DateOnly.Parse(beforeDate),
            ScheduledBankDay.For("demobank", before!.Value, NewYork, "Daily").BusinessDate);
        Assert.Equal(DateOnly.Parse(afterDate),
            ScheduledBankDay.For("demobank", after!.Value, NewYork, "Daily").BusinessDate);
        Assert.Equal($"demobank:{beforeDate}:Daily:calc-v1",
            ScheduledBankDay.For("demobank", before.Value, NewYork, "Daily").RunKey);
        Assert.Equal($"demobank:{afterDate}:Daily:calc-v1",
            ScheduledBankDay.For("demobank", after.Value, NewYork, "Daily").RunKey);
    }

    [Theory]
    [InlineData("2024-02-28", false)]
    [InlineData("2024-02-29", true)]
    [InlineData("2023-02-28", true)]
    [InlineData("2024-04-29", false)]
    [InlineData("2024-04-30", true)]
    [InlineData("2024-01-30", false)]
    [InlineData("2024-01-31", true)]
    public async Task Month_end_cron_dispatches_only_the_final_bank_date(string dateText, bool expectedDispatch)
    {
        var date = DateOnly.Parse(dateText);
        var cron = CronExpression.Parse(AccrualScheduleDefinitions.MonthEndCronExpression);
        var occurrence = cron.GetNextOccurrence(LocalOccurrence(date.AddDays(-1), 17, 5), NewYork);
        Assert.NotNull(occurrence);
        Assert.Equal(date, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(occurrence.Value, NewYork).DateTime));
        var scheduled = ScheduledBankDay.For("demobank", occurrence.Value, NewYork, "MonthEnd");
        var messages = CreateMessageContext();

        await ScheduledBankDayHandler.Handle(scheduled, messages.Context);

        var published = messages.Proxy.Published.OfType<RunPeriodCapitalization>().ToArray();
        if (expectedDispatch)
        {
            var command = Assert.Single(published);
            Assert.Equal(date, command.BusinessDate);
            Assert.Equal($"demobank:{date:yyyy-MM-dd}:MonthEnd:calc-v1", command.RunKey);
        }
        else
        {
            Assert.Empty(published);
        }
    }

    [Theory]
    [InlineData("2024-02-24")]
    [InlineData("2024-02-25")]
    public async Task Daily_cron_dispatches_weekends_without_holiday_adjustment(string dateText)
    {
        var date = DateOnly.Parse(dateText);
        var cron = CronExpression.Parse(AccrualScheduleDefinitions.DailyCronExpression);
        var occurrence = cron.GetNextOccurrence(LocalOccurrence(date.AddDays(-1), 17, 0), NewYork);
        Assert.NotNull(occurrence);
        Assert.Equal(date, ScheduledBankDay.For("demobank", occurrence.Value, NewYork, "Daily").BusinessDate);

        var messages = CreateMessageContext();
        await ScheduledBankDayHandler.Handle(
            ScheduledBankDay.For("demobank", occurrence.Value, NewYork, "Daily"), messages.Context);

        var command = Assert.Single(messages.Proxy.Published.OfType<StartDailyAccrual>());
        Assert.Equal(date, command.BusinessDate);
        Assert.Equal($"demobank:{date:yyyy-MM-dd}:Daily:calc-v1", command.RunKey);
    }

    [Fact]
    public async Task Delayed_handling_keeps_the_occurrence_business_date_and_run_key()
    {
        var occurrence = DateTimeOffset.Parse("2024-03-10T21:00:00+00:00");
        var scheduled = ScheduledBankDay.For("demobank", occurrence, NewYork, "Daily");
        var messages = CreateMessageContext();

        await ScheduledBankDayHandler.Handle(scheduled, messages.Context);

        var command = Assert.Single(messages.Proxy.Published.OfType<StartDailyAccrual>());
        Assert.Equal(new DateOnly(2024, 3, 10), command.BusinessDate);
        Assert.Equal("demobank:2024-03-10:Daily:calc-v1", command.RunKey);
    }

    private static DateTimeOffset LocalOccurrence(DateOnly date, int hour, int minute)
    {
        var local = date.ToDateTime(new TimeOnly(hour, minute), DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, NewYork), TimeSpan.Zero);
    }

    private static (IMessageContext Context, RecordingMessageContext Proxy) CreateMessageContext()
    {
        var context = DispatchProxy.Create<IMessageContext, RecordingMessageContext>();
        return (context, (RecordingMessageContext)(object)context);
    }

    public class RecordingMessageContext : DispatchProxy
    {
        public List<object> Published { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(IMessageContext.PublishAsync) || args is not { Length: > 0 })
                throw new NotSupportedException($"Unexpected message-context call: {targetMethod?.Name}");

            Published.Add(args[0]!);
            return targetMethod.ReturnType == typeof(ValueTask)
                ? ValueTask.CompletedTask
                : Task.CompletedTask;
        }
    }
}
