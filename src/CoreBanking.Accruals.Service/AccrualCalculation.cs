namespace CoreBanking.Accruals.Service;

internal static class AccrualCalculation
{
    internal static decimal CalculateInterest(decimal basis, decimal annualRate, string dayCount, string rounding)
    {
        if (basis <= 0 || annualRate <= 0) return 0;
        var days = dayCount switch
        {
            "Actual365" => 365m,
            "Actual360" => 360m,
            _ => throw new InvalidOperationException("Unsupported day-count convention.")
        };
        return Round(basis * annualRate / days, rounding);
    }

    internal static decimal RoundFeeAmount(decimal amount, string rounding) => Round(amount, rounding);

    private static decimal Round(decimal amount, string policy) => decimal.Round(amount, 2, policy switch
    {
        "ToEven" => MidpointRounding.ToEven,
        "AwayFromZero" => MidpointRounding.AwayFromZero,
        _ => throw new InvalidOperationException("Unsupported rounding policy.")
    });
}
