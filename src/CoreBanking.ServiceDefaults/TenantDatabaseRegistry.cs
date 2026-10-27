using System.Data.Common;
using Microsoft.Extensions.Configuration;

namespace CoreBanking.ServiceDefaults;

public enum BankContext { Accounts, Finance, Party, Products, Accruals }
public sealed record TenantDatabase(string TenantId, string ConnectionName, string ConnectionString);

public sealed class TenantDatabaseRegistry
{
    public IReadOnlyList<TenantDatabase> All { get; }

    public TenantDatabaseRegistry(IConfiguration configuration, BankTenantRegistry tenants, BankContext context)
    {
        All = Array.AsReadOnly(tenants.All.Select(bank =>
        {
            var name = context switch
            {
                BankContext.Accounts => bank.AccountsConnectionName,
                BankContext.Finance => bank.FinanceConnectionName,
                BankContext.Party => bank.PartyConnectionName,
                BankContext.Products => bank.ProductsConnectionName,
                BankContext.Accruals => bank.AccrualsConnectionName,
                _ => throw new ArgumentOutOfRangeException(nameof(context))
            };
            return new TenantDatabase(bank.TenantId, name, RequireConnection(configuration, name));
        }).ToArray());
    }

    public static string RequireConnection(IConfiguration configuration, string name)
    {
        var connection = configuration.GetConnectionString(name)
            ?? throw new InvalidOperationException($"Missing provisioned database connection: {name}.");
        var properties = new DbConnectionStringBuilder { ConnectionString = connection };
        if (!properties.TryGetValue("Database", out var database) || database is not string value || value != name)
            throw new InvalidOperationException($"Connection {name} must select its explicitly provisioned database.");
        return connection;
    }
}
