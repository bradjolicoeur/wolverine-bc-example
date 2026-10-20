namespace CoreBanking.Accounts.Contracts.V1;

public sealed record AccountProductTermsSnapshotV1(
    Guid ProductId,
    int ProductVersion,
    DateOnly EffectiveFrom,
    string Currency,
    decimal AnnualInterestRate,
    AccountProductFeeRuleV1[] FeeRules,
    string DayCountConvention,
    string RoundingPolicy);

public sealed record AccountProductFeeRuleV1(string Code, decimal Amount);
