using CoreBanking.ServiceDefaults;

var builder = DistributedApplication.CreateBuilder(args);
var tenants = new BankTenantRegistry(BankTenantRegistry.DevelopmentBanks);
BankRealmFixtures.Validate(Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "../../realms")), tenants);

var postgresPassword = builder.AddParameter("postgres-password", secret: true);
var rabbitPassword = builder.AddParameter("rabbitmq-password", secret: true);
var adminUsername = builder.AddParameter("keycloak-admin-username");
var adminPassword = builder.AddParameter("keycloak-admin-password", secret: true);

var postgres = builder.AddPostgres("postgres", password: postgresPassword)
    .WithArgs("-c", "max_connections=300");
var accountsDatabases = tenants.All.Select(bank => postgres.AddDatabase(bank.AccountsConnectionName)).ToArray();
var accountsMaster = postgres.AddDatabase("accounts-master");
var financeDatabases = tenants.All.Select(bank => postgres.AddDatabase(bank.FinanceConnectionName)).ToArray();
var financeMaster = postgres.AddDatabase("finance-master");
var consoleDb = postgres.AddDatabase("critterwatch");
var rabbit = builder.AddRabbitMQ("rabbitmq", password: rabbitPassword)
    .WithManagementPlugin();

// Disposable realm imports are reapplied on every clean AppHost start.
#pragma warning disable ASPIRECERTIFICATES001 // Local-only HTTP issuer must match CLI clients.
var keycloak = builder.AddKeycloak("keycloak", port: 18080,
        adminUsername: adminUsername, adminPassword: adminPassword)
    .WithoutHttpsCertificate()
    .WithImageTag("26.6.4")
    .WithRealmImport("../../realms")
    .WithEnvironment("KC_HOSTNAME", "http://localhost:18080");
#pragma warning restore ASPIRECERTIFICATES001

var console = builder.AddProject<Projects.CoreBanking_CritterWatchConsole>("critterwatch-console")
    .WithHttpEndpoint(port: 18083, name: "http")
    .WithHttpHealthCheck("/health")
    .WithReference(consoleDb).WithReference(rabbit)
    .WaitFor(consoleDb).WaitFor(rabbit);

var accounts = builder.AddProject<Projects.CoreBanking_Accounts_Api>("accounts-api")
    .WithHttpEndpoint(port: 18081, name: "http")
    .WithHttpHealthCheck("/health")
    .WithReference(accountsMaster).WithReference(rabbit)
    .WithReference(keycloak)
    .WaitFor(accountsMaster).WaitFor(rabbit).WaitFor(keycloak)
    .WaitFor(console);

var finance = builder.AddProject<Projects.CoreBanking_Finance_Service>("finance-service")
    .WithHttpEndpoint(port: 18082, name: "http")
    .WithHttpHealthCheck("/health")
    .WithReference(financeMaster).WithReference(rabbit)
    .WaitFor(financeMaster).WaitFor(rabbit).WaitFor(console);

foreach (var database in accountsDatabases) accounts.WithReference(database).WaitFor(database);
foreach (var database in financeDatabases) finance.WithReference(database).WaitFor(database);
for (var index = 0; index < tenants.All.Count; index++)
{
    var bank = tenants.All[index];
    foreach (var service in new[] { accounts, finance })
    {
        service.WithEnvironment($"BankTenants__{index}__TenantId", bank.TenantId)
            .WithEnvironment($"BankTenants__{index}__Realm", bank.Realm)
            .WithEnvironment($"BankTenants__{index}__Issuer", bank.Issuer)
            .WithEnvironment($"BankTenants__{index}__AccountsConnectionName", bank.AccountsConnectionName)
            .WithEnvironment($"BankTenants__{index}__FinanceConnectionName", bank.FinanceConnectionName)
            .WithEnvironment($"BankTenants__{index}__ServiceClientId", bank.ServiceClientId);
    }
}

builder.Build().Run();
