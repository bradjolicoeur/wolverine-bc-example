namespace CoreBanking.Accounts.Api;

public sealed record EligibleParty(Guid Id, bool IsEligible, DateTimeOffset DecisionAt);
