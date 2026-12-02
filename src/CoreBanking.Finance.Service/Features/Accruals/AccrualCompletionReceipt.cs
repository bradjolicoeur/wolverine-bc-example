using CoreBanking.Accruals.Contracts.V1;

namespace CoreBanking.Finance.Service;

public sealed class DailyAccrualCompletionReceipt
{
    public Guid Id { get; set; }
    public Guid AccrualRunId { get; set; }
    public Guid CorrelationId { get; set; }
    public string RunKey { get; set; } = string.Empty;
    public int CalculationVersion { get; set; }
    public Guid ProductId { get; set; }
    public int ProductVersion { get; set; }
    public DateOnly BusinessDate { get; set; }
    public int AccountsProcessed { get; set; }
    public decimal TotalInterest { get; set; }
    public decimal TotalFees { get; set; }
    public string Currency { get; set; } = string.Empty;

    public static DailyAccrualCompletionReceipt From(DailyAccrualCompletedV1 message) => new()
    {
        Id = ReceiptIdentity.For($"{message.AccrualRunId:D}:{message.Currency}"),
        AccrualRunId = message.AccrualRunId,
        CorrelationId = message.CorrelationId,
        RunKey = message.RunKey,
        CalculationVersion = message.CalculationVersion,
        ProductId = message.ProductId,
        ProductVersion = message.ProductVersion,
        BusinessDate = message.BusinessDate,
        AccountsProcessed = message.AccountsProcessed,
        TotalInterest = message.TotalInterest,
        TotalFees = message.TotalFees,
        Currency = message.Currency
    };

    public bool Matches(DailyAccrualCompletionReceipt other) =>
        AccrualRunId == other.AccrualRunId && CorrelationId == other.CorrelationId &&
        RunKey == other.RunKey && CalculationVersion == other.CalculationVersion && ProductId == other.ProductId &&
        ProductVersion == other.ProductVersion && BusinessDate == other.BusinessDate &&
        AccountsProcessed == other.AccountsProcessed && TotalInterest == other.TotalInterest &&
        TotalFees == other.TotalFees && Currency == other.Currency;
}

public sealed class PeriodCapitalizationCompletionReceipt
{
    public Guid Id { get; set; }
    public Guid PeriodId { get; set; }
    public Guid CorrelationId { get; set; }
    public string RunKey { get; set; } = string.Empty;
    public int CalculationVersion { get; set; }
    public DateOnly BusinessDate { get; set; }
    public int AccountsCapitalized { get; set; }
    public decimal TotalCapitalized { get; set; }
    public string Currency { get; set; } = string.Empty;

    public static PeriodCapitalizationCompletionReceipt From(PeriodCapitalizationCompletedV1 message) => new()
    {
        Id = ReceiptIdentity.For($"{message.PeriodId:D}:{message.Currency}"),
        PeriodId = message.PeriodId,
        CorrelationId = message.CorrelationId,
        RunKey = message.RunKey,
        CalculationVersion = message.CalculationVersion,
        BusinessDate = message.BusinessDate,
        AccountsCapitalized = message.AccountsCapitalized,
        TotalCapitalized = message.TotalCapitalized,
        Currency = message.Currency
    };

    public bool Matches(PeriodCapitalizationCompletionReceipt other) =>
        PeriodId == other.PeriodId && CorrelationId == other.CorrelationId &&
        RunKey == other.RunKey && CalculationVersion == other.CalculationVersion && BusinessDate == other.BusinessDate &&
        AccountsCapitalized == other.AccountsCapitalized && TotalCapitalized == other.TotalCapitalized &&
        Currency == other.Currency;
}

public static class ReceiptIdentity
{
    public static Guid For(string value) =>
        new(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value))[..16]);
}
