var builder = DistributedApplication.CreateBuilder(args);

var postgresPassword = builder.AddParameter("postgres-password", secret: true);
var rabbitPassword = builder.AddParameter("rabbitmq-password", secret: true);
var adminUsername = builder.AddParameter("keycloak-admin-username");
var adminPassword = builder.AddParameter("keycloak-admin-password", secret: true);

var postgres = builder.AddPostgres("postgres", password: postgresPassword)
    .WithArgs("-c", "max_connections=300");
var accountsDb = postgres.AddDatabase("accounts-demobank");
var accountsMaster = postgres.AddDatabase("accounts-master");
var financeDb = postgres.AddDatabase("finance-demobank");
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

builder.AddProject<Projects.CoreBanking_Accounts_Api>("accounts-api")
    .WithHttpEndpoint(port: 18081, name: "http")
    .WithHttpHealthCheck("/health")
    .WithReference(accountsDb).WithReference(accountsMaster).WithReference(rabbit)
    .WithReference(keycloak)
    .WithEnvironment("Identity__Authority", "http://localhost:18080/realms/demobank")
    .WaitFor(accountsDb).WaitFor(accountsMaster).WaitFor(rabbit).WaitFor(keycloak)
    .WaitFor(console);

builder.AddProject<Projects.CoreBanking_Finance_Service>("finance-service")
    .WithHttpEndpoint(port: 18082, name: "http")
    .WithHttpHealthCheck("/health")
    .WithReference(financeDb).WithReference(financeMaster).WithReference(rabbit)
    .WaitFor(financeDb).WaitFor(financeMaster).WaitFor(rabbit).WaitFor(console);

builder.Build().Run();
