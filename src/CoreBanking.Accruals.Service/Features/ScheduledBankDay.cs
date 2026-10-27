using System.Security.Cryptography;
using System.Text;
using CoreBanking.Accruals.Service;
using Wolverine;

namespace CoreBanking.Accruals.Service.Features;

public sealed record ScheduledBankDay(
    string TenantId,
    Guid CorrelationId,
    DateOnly BusinessDate,
    string TimeZoneId,
    string RunType,
    string RunKey,
    int CalculationVersion)
{
    public static ScheduledBankDay For(
        string tenantId, DateTimeOffset occurrence, TimeZoneInfo timeZone, string runType)
    {
        var local = TimeZoneInfo.ConvertTime(occurrence, timeZone);
        var date = DateOnly.FromDateTime(local.DateTime);
        var key = $"{tenantId}:{date:yyyy-MM-dd}:{runType}:calc-v1";
        return new ScheduledBankDay(tenantId, AccrualKeys.StableGuid(key), date, timeZone.Id, runType, key, 1);
    }
}

public sealed record StartDailyAccrual(
    string TenantId,
    Guid CorrelationId,
    DateOnly BusinessDate,
    string TimeZoneId,
    string RunKey,
    int CalculationVersion);

public sealed record RunPeriodCapitalization(
    string TenantId,
    Guid CorrelationId,
    DateOnly BusinessDate,
    string TimeZoneId,
    string RunKey,
    int CalculationVersion);

public static class AccrualKeys
{
    public static Guid StableGuid(string key)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(key))[..16];
        bytes[7] = (byte)((bytes[7] & 0x0f) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
        return new Guid(bytes);
    }
}

public static class ScheduledBankDayHandler
{
    public static async Task Handle(ScheduledBankDay message, IMessageContext messages)
    {
        if (message.BusinessDate == default || message.RunKey !=
            $"{message.TenantId}:{message.BusinessDate:yyyy-MM-dd}:{message.RunType}:calc-v{message.CalculationVersion}" ||
            message.TimeZoneId != AccrualDemoPolicy.TimeZoneId || message.CalculationVersion != 1)
            throw new InvalidOperationException("Invalid durable accrual schedule payload.");
        if (message.RunType == "Daily")
        {
            await messages.PublishAsync(new StartDailyAccrual(
                message.TenantId, message.CorrelationId, message.BusinessDate, message.TimeZoneId,
                message.RunKey, message.CalculationVersion), Delivery(message.TenantId, message.RunKey));
        }
        else if (message.RunType == "MonthEnd" && message.BusinessDate.Day == DateTime.DaysInMonth(message.BusinessDate.Year, message.BusinessDate.Month))
        {
            await messages.PublishAsync(new RunPeriodCapitalization(
                message.TenantId, message.CorrelationId, message.BusinessDate, message.TimeZoneId,
                message.RunKey, message.CalculationVersion), Delivery(message.TenantId, message.RunKey));
        }
    }

    internal static DeliveryOptions Delivery(string tenantId, string runKey)
    {
        var correlation = AccrualKeys.StableGuid(runKey).ToString("D");
        return new DeliveryOptions
        {
            TenantId = tenantId,
            Headers =
            {
                ["actor_kind"] = "service",
                ["actor"] = "CoreBanking.Accruals.Service",
                ["actor_id"] = "accruals-service",
                ["issuer"] = "rabbitmq",
                ["tenant_id"] = tenantId,
                ["publisher"] = "CoreBanking.Accruals.Service",
                ["source_event_id"] = correlation
            }
        };
    }
}
