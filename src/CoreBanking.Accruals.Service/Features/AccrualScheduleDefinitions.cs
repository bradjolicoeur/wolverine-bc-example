namespace CoreBanking.Accruals.Service.Features;

public static class AccrualScheduleDefinitions
{
    public const string DailyCronExpression = "0 17 * * *";
    public const string MonthEndCronExpression = "5 17 28-31 * *";
}
