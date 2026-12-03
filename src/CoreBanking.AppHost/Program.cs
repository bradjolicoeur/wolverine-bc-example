using CoreBanking.ServiceDefaults;
using Microsoft.Extensions.Hosting;
using System.Security.Cryptography;

var builder = DistributedApplication.CreateBuilder(args);
var tenants = new BankTenantRegistry(BankTenantRegistry.DevelopmentBanks);
BankRealmFixtures.Validate(Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "../../realms")), tenants);
var historicalFixtureEnabled = bool.TryParse(builder.Configuration["PortalHistory:Enabled"], out var historyEnabled) && historyEnabled;
if (historicalFixtureEnabled && !builder.Environment.IsDevelopment())
    throw new InvalidOperationException("PortalHistory is Development-only; it cannot be enabled in another environment.");
var demoActivityEnabled = bool.TryParse(builder.Configuration["DemoActivity:Enabled"], out var activityEnabled) && activityEnabled;
if (demoActivityEnabled && (!builder.Environment.IsDevelopment() || builder.ExecutionContext.IsPublishMode))
    throw new InvalidOperationException("DemoActivity is Development-only and local run-only.");
if (demoActivityEnabled && !historicalFixtureEnabled)
    throw new InvalidOperationException("DemoActivity requires PortalHistory:Enabled=true.");
var demoActivityInterval = 60;
if (demoActivityEnabled && builder.Configuration["DemoActivity:IntervalSeconds"] is { } interval &&
    (!int.TryParse(interval, out demoActivityInterval) || demoActivityInterval is < 10 or > 3600))
    throw new InvalidOperationException("DemoActivity:IntervalSeconds must be between 10 and 3600.");
var loadTestingEnabled = bool.TryParse(builder.Configuration["LoadTesting:Enabled"], out var loadTesting) && loadTesting;
if (loadTestingEnabled && !builder.Environment.IsDevelopment())
    throw new InvalidOperationException("LoadTesting is Development-only; it cannot be enabled in another environment.");
if (loadTestingEnabled && builder.ExecutionContext.IsPublishMode)
    throw new InvalidOperationException("LoadTesting preparation is local run-only; it cannot be published.");
var loadTestPreparation = loadTestingEnabled
    ? CoreBanking.AppHost.LoadTestingPreparationOptions.FromConfiguration(
        builder.Configuration, Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "../..")))
    : null;

var postgresPassword = builder.AddParameter("postgres-password", secret: true);
var rabbitPassword = builder.AddParameter("rabbitmq-password", secret: true);
var accountsClientSecret = builder.AddParameter("accounts-service-client-secret", secret: true);
var financeClientSecret = builder.AddParameter("finance-jobs-client-secret", secret: true);
var accountsRabbitPassword = builder.AddParameter("rabbitmq-accounts-password", secret: true);
var financeRabbitPassword = builder.AddParameter("rabbitmq-finance-password", secret: true);
var partyRabbitPassword = builder.AddParameter("rabbitmq-party-password", secret: true);
var productsRabbitPassword = builder.AddParameter("rabbitmq-products-password", secret: true);
var accrualsRabbitPassword = builder.AddParameter("rabbitmq-accruals-password", secret: true);
var consoleRabbitPassword = builder.AddParameter("rabbitmq-critterwatch-password", secret: true);
var adminUsername = builder.AddParameter("keycloak-admin-username");
var adminPassword = builder.AddParameter("keycloak-admin-password", secret: true);

var postgres = builder.AddPostgres("postgres", password: postgresPassword)
    .WithArgs("-c", "max_connections=300");
var accountsDatabases = tenants.All.Select(bank => postgres.AddDatabase(bank.AccountsConnectionName)).ToArray();
var accountsMaster = postgres.AddDatabase("accounts-master");
var financeDatabases = tenants.All.Select(bank => postgres.AddDatabase(bank.FinanceConnectionName)).ToArray();
var financeMaster = postgres.AddDatabase("finance-master");
var partyDatabases = tenants.All.Select(bank => postgres.AddDatabase(bank.PartyConnectionName)).ToArray();
var partyMaster = postgres.AddDatabase("party-master");
var productsDatabases = tenants.All.Select(bank => postgres.AddDatabase(bank.ProductsConnectionName)).ToArray();
var productsMaster = postgres.AddDatabase("products-master");
var accrualsDatabases = tenants.All.Select(bank => postgres.AddDatabase($"accruals-{bank.TenantId}")).ToArray();
var accrualsMaster = postgres.AddDatabase("accruals-master");
var consoleDb = postgres.AddDatabase("critterwatch");
var rabbit = builder.AddRabbitMQ("rabbitmq", password: rabbitPassword)
    .WithManagementPlugin()
    .WithServiceUsers(loadTestingEnabled, ("guest", rabbitPassword), ("accounts-service", accountsRabbitPassword),
        ("finance-service", financeRabbitPassword), ("party-service", partyRabbitPassword),
        ("products-service", productsRabbitPassword), ("accruals-service", accrualsRabbitPassword),
        ("critterwatch", consoleRabbitPassword));
if (loadTestingEnabled)
    rabbit.WithEndpoint(port: 15692, targetPort: 15692, scheme: "http", name: "prometheus", isProxied: false);
var accountsRabbit = BankBrokerFixtures.AddServiceConnection(builder, rabbit, "rabbitmq-accounts", "accounts-service", accountsRabbitPassword);
var financeRabbit = BankBrokerFixtures.AddServiceConnection(builder, rabbit, "rabbitmq-finance", "finance-service", financeRabbitPassword);
var partyRabbit = BankBrokerFixtures.AddServiceConnection(builder, rabbit, "rabbitmq-party", "party-service", partyRabbitPassword);
var productsRabbit = BankBrokerFixtures.AddServiceConnection(builder, rabbit, "rabbitmq-products", "products-service", productsRabbitPassword);
var accrualsRabbit = BankBrokerFixtures.AddServiceConnection(builder, rabbit, "rabbitmq-accruals", "accruals-service", accrualsRabbitPassword);
var consoleRabbit = BankBrokerFixtures.AddServiceConnection(builder, rabbit, "rabbitmq-critterwatch", "critterwatch", consoleRabbitPassword);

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
    .WithReference(consoleDb).WithReference(consoleRabbit, connectionName: "rabbitmq")
    .WithEnvironment("ServiceProvenance__BrokerUserId", "critterwatch")
    .WaitFor(consoleDb).WaitFor(rabbit);

var accounts = builder.AddProject<Projects.CoreBanking_Accounts_Service>("accounts-api")
    .WithHttpEndpoint(port: 18081, name: "http")
    .WithHttpHealthCheck("/health")
    .WithReference(accountsMaster).WithReference(accountsRabbit, connectionName: "rabbitmq")
    .WithEnvironment("ServiceProvenance__BrokerUserId", "accounts-service")
    .WithReference(keycloak)
    .WaitFor(accountsMaster).WaitFor(rabbit).WaitFor(keycloak)
    .WaitFor(console);

var finance = builder.AddProject<Projects.CoreBanking_Finance_Service>("finance-service")
    .WithHttpEndpoint(port: 18082, name: "http")
    .WithHttpHealthCheck("/health")
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", builder.Environment.EnvironmentName)
    .WithEnvironment("DOTNET_ENVIRONMENT", builder.Environment.EnvironmentName)
    .WithReference(financeMaster).WithReference(financeRabbit, connectionName: "rabbitmq")
    .WithEnvironment("ServiceProvenance__BrokerUserId", "finance-service")
    .WaitFor(financeMaster).WaitFor(rabbit).WaitFor(console);

var party = builder.AddProject<Projects.CoreBanking_Party_Service>("party-api")
    .WithHttpEndpoint(port: 18085, name: "http")
    .WithHttpHealthCheck("/health")
    .WithReference(partyMaster).WithReference(partyRabbit, connectionName: "rabbitmq")
    .WithEnvironment("ServiceProvenance__BrokerUserId", "party-service")
    .WithReference(keycloak)
    .WaitFor(partyMaster).WaitFor(rabbit).WaitFor(keycloak).WaitFor(console);

var products = builder.AddProject<Projects.CoreBanking_Products_Service>("products-service")
    .WithHttpEndpoint(port: 18086, name: "http")
    .WithHttpHealthCheck("/health")
    .WithReference(productsMaster).WithReference(productsRabbit, connectionName: "rabbitmq")
    .WithEnvironment("ServiceProvenance__BrokerUserId", "products-service")
    .WithEnvironment("ProductMetadataPublication__Enabled", "true")
    .WithReference(keycloak)
    .WaitFor(productsMaster).WaitFor(rabbit).WaitFor(keycloak).WaitFor(accounts).WaitFor(console);

var accruals = builder.AddProject<Projects.CoreBanking_Accruals_Service>("accruals-service")
    .WithHttpEndpoint(port: 18087, name: "http")
    .WithHttpHealthCheck("/health")
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", builder.Environment.EnvironmentName)
    .WithEnvironment("DOTNET_ENVIRONMENT", builder.Environment.EnvironmentName)
    .WithReference(accrualsMaster).WithReference(accrualsRabbit, connectionName: "rabbitmq")
    .WithEnvironment("ServiceProvenance__BrokerUserId", "accruals-service")
    .WithReference(keycloak)
    .WaitFor(accrualsMaster).WaitFor(rabbit).WaitFor(keycloak).WaitFor(console);

var portal = builder.AddProject<Projects.CoreBanking_Portal>("core-banking-portal")
    .WithHttpEndpoint(port: 18088, name: "http")
    .WithHttpHealthCheck("/health")
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", builder.Environment.EnvironmentName)
    .WithEnvironment("DOTNET_ENVIRONMENT", builder.Environment.EnvironmentName)
    .WithReference(keycloak).WithReference(party).WithReference(products)
    .WithReference(accounts).WithReference(finance).WithReference(accruals)
    .WaitFor(keycloak).WaitFor(party).WaitFor(products).WaitFor(accounts).WaitFor(finance).WaitFor(accruals);
if (builder.Environment.IsDevelopment())
{
    portal.WithEnvironment("Portal__UseDevelopmentHttp", "true");

    var eventCatalogRoot = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "../../eventcatalog"));
    builder.AddExecutable("eventcatalog", "npm", eventCatalogRoot,
            "run", "dev", "--", "--", "--port", "18089", "--host", "127.0.0.1")
        .WithHttpEndpoint(port: 18089, name: "http", isProxied: false);
}

var demoFaultsConfigured = bool.TryParse(builder.Configuration["DemoFaults:Enabled"], out var configured) && configured;
var demoFaultsEnabled = DevelopmentFaultSwitch.IsEnabled(
    builder.Environment.EnvironmentName, demoFaultsConfigured);
if (demoFaultsEnabled)
{
    finance.WithEnvironment("DemoFaults__Enabled", "true");
    accruals.WithEnvironment("DemoFaults__Enabled", "true");
    if (builder.Configuration["DemoFaults:FirstRetryDelayMilliseconds"] is { } retryDelay)
        finance.WithEnvironment("DemoFaults__FirstRetryDelayMilliseconds", retryDelay);
}

var licenseEnvironment = CoreBanking.AppHost.CritterWatchLicenseKeyPropagation.GetEnvironmentOverride(builder.Configuration);
if (licenseEnvironment is { } licenseOverride)
{
    foreach (var project in builder.Resources.OfType<Aspire.Hosting.ApplicationModel.ProjectResource>().ToList())
    {
        builder.CreateResourceBuilder(project).WithEnvironment(licenseOverride.Key, licenseOverride.Value);
    }
}

foreach (var database in accountsDatabases) accounts.WithReference(database).WaitFor(database);
foreach (var database in financeDatabases) finance.WithReference(database).WaitFor(database);
foreach (var database in partyDatabases) party.WithReference(database).WaitFor(database);
foreach (var database in productsDatabases) products.WithReference(database).WaitFor(database);
foreach (var database in accrualsDatabases) accruals.WithReference(database).WaitFor(database);
for (var index = 0; index < tenants.All.Count; index++)
{
    var bank = tenants.All[index];
    foreach (var service in new[] { accounts, finance, party })
        service.WithEnvironment("ServiceProvenance__AccountsClientSecret", accountsClientSecret)
            .WithEnvironment("ServiceProvenance__FinanceClientSecret", financeClientSecret);

    portal.WithEnvironment($"BankTenants__{index}__TenantId", bank.TenantId)
        .WithEnvironment($"BankTenants__{index}__Realm", bank.Realm)
        .WithEnvironment($"BankTenants__{index}__Issuer", bank.Issuer)
        .WithEnvironment($"BankTenants__{index}__AccountsConnectionName", bank.AccountsConnectionName)
        .WithEnvironment($"BankTenants__{index}__FinanceConnectionName", bank.FinanceConnectionName);

    products.WithEnvironment($"BankTenants__{index}__TenantId", bank.TenantId)
        .WithEnvironment($"BankTenants__{index}__Realm", bank.Realm)
        .WithEnvironment($"BankTenants__{index}__Issuer", bank.Issuer)
        .WithEnvironment($"BankTenants__{index}__AccountsConnectionName", bank.AccountsConnectionName)
        .WithEnvironment($"BankTenants__{index}__FinanceConnectionName", bank.FinanceConnectionName)
        .WithEnvironment($"BankTenants__{index}__PartyConnectionName", bank.PartyConnectionName)
        .WithEnvironment($"BankTenants__{index}__ProductsConnectionName", bank.ProductsConnectionName)
        .WithEnvironment($"BankTenants__{index}__ServiceClientId", bank.ServiceClientId);

    accruals.WithEnvironment($"BankTenants__{index}__TenantId", bank.TenantId)
        .WithEnvironment($"BankTenants__{index}__Realm", bank.Realm)
        .WithEnvironment($"BankTenants__{index}__Issuer", bank.Issuer)
        .WithEnvironment($"BankTenants__{index}__AccountsConnectionName", bank.AccountsConnectionName)
        .WithEnvironment($"BankTenants__{index}__FinanceConnectionName", bank.FinanceConnectionName)
        .WithEnvironment($"BankTenants__{index}__PartyConnectionName", bank.PartyConnectionName)
        .WithEnvironment($"BankTenants__{index}__ProductsConnectionName", bank.ProductsConnectionName)
        .WithEnvironment($"BankTenants__{index}__ServiceClientId", bank.ServiceClientId);

    foreach (var service in new[] { accounts, finance, party })
        service.WithEnvironment($"BankTenants__{index}__TenantId", bank.TenantId)
            .WithEnvironment($"BankTenants__{index}__Realm", bank.Realm)
            .WithEnvironment($"BankTenants__{index}__Issuer", bank.Issuer)
            .WithEnvironment($"BankTenants__{index}__AccountsConnectionName", bank.AccountsConnectionName)
            .WithEnvironment($"BankTenants__{index}__FinanceConnectionName", bank.FinanceConnectionName)
            .WithEnvironment($"BankTenants__{index}__PartyConnectionName", bank.PartyConnectionName)
            .WithEnvironment($"BankTenants__{index}__ProductsConnectionName", bank.ProductsConnectionName)
            .WithEnvironment($"BankTenants__{index}__ServiceClientId", bank.ServiceClientId);
}

if (historicalFixtureEnabled)
{
    var root = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "../.."));
    // Disposable AppHost databases have one state file per topology lifetime. The displayed
    // executable arguments retain that path for exact recovery while the topology is running.
    var state = $"artifacts/portal-history-v1/{Guid.NewGuid():N}.json";
    var history = builder.AddExecutable("portal-history", "python3", root,
            "scripts/demo/portal_history.py", "--environment", "Development", "--state", state)
        .WaitFor(party).WaitFor(products).WaitFor(accounts).WaitFor(accruals).WaitFor(finance)
        .WaitFor(keycloak);
    portal.WaitForCompletion(history);
    if (demoActivityEnabled)
        builder.AddExecutable("demo-activity", "python3", root,
                "scripts/demo/transaction_drip.py", "--state", state,
                "--interval-seconds", demoActivityInterval.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .WaitForCompletion(history, exitCode: 0)
            .WaitFor(accounts).WaitFor(keycloak);
}

if (loadTestingEnabled)
{
    var infrastructure = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "../../infra/load-testing"));
    var otelCollector = builder.AddContainer(
            "loadtest-otel-collector", "otel/opentelemetry-collector-contrib", "0.140.0")
        .WithArgs("--config=/etc/otelcol-contrib/config.yaml")
        .WithBindMount(Path.Combine(infrastructure, "otel-collector.yaml"), "/etc/otelcol-contrib/config.yaml", isReadOnly: true)
        .WithEndpoint(port: 14317, targetPort: 4317, scheme: "http", name: "otlp-grpc", isProxied: false)
        .WithHttpEndpoint(port: 14318, targetPort: 4318, name: "otlp-http", isProxied: false)
        .WithHttpEndpoint(port: 13133, targetPort: 13133, name: "health", isProxied: false)
        .WithHttpHealthCheck("/health", endpointName: "health");

    var prometheus = builder.AddContainer("loadtest-prometheus", "prom/prometheus", "v3.10.0")
        .WithArgs("--config.file=/etc/prometheus/prometheus.yml",
            "--storage.tsdb.path=/prometheus", "--storage.tsdb.retention.time=7d")
        .WithBindMount(Path.Combine(infrastructure, "prometheus.yml"), "/etc/prometheus/prometheus.yml", isReadOnly: true)
        .WithHttpEndpoint(port: 19090, targetPort: 9090, name: "http", isProxied: false)
        .WithHttpHealthCheck("/-/healthy", endpointName: "http")
        .WaitFor(otelCollector);

    builder.AddContainer("loadtest-grafana", "grafana/grafana", "12.3.0")
        .WithEnvironment("GF_AUTH_ANONYMOUS_ENABLED", "true")
        .WithEnvironment("GF_AUTH_ANONYMOUS_ORG_ROLE", "Viewer")
        .WithEnvironment("GF_AUTH_DISABLE_LOGIN_FORM", "true")
        .WithEnvironment("GF_USERS_ALLOW_SIGN_UP", "false")
        .WithBindMount(Path.Combine(infrastructure, "grafana/provisioning"), "/etc/grafana/provisioning", isReadOnly: true)
        .WithBindMount(Path.Combine(infrastructure, "grafana/dashboards"), "/var/lib/grafana/dashboards", isReadOnly: true)
        .WithHttpEndpoint(port: 13000, targetPort: 3000, name: "http", isProxied: false)
        .WithHttpHealthCheck("/api/health", endpointName: "http")
        .WaitFor(prometheus);

    var controller = builder.AddProject<Projects.CoreBanking_LoadTests_Controller>("loadtest-controller", options =>
        {
            options.ExcludeKestrelEndpoints = true;
            options.ExcludeLaunchProfile = true;
        })
        .WithEndpoint(port: 7312, targetPort: 7312, scheme: "http", name: "http", isProxied: false)
        .WithEndpoint(port: 7313, targetPort: 7312, scheme: "http", name: "control")
        .WithUrlForEndpoint("http", url => { url.Url = "/launch"; url.DisplayText = "Launch load test"; })
        .WithEnvironment("DOTNET_ENVIRONMENT", "Development")
        .WithEnvironment("LoadTesting__Enabled", "true")
        .WithEnvironment("LoadTesting__OtlpEndpoint", "http://localhost:14317")
        .WithEnvironment("Kestrel__Endpoints__Http__Url", "http://localhost:7312")
        .WithEnvironment("Kestrel__Endpoints__Http__Protocols", "Http1")
        .WithEnvironment("OTEL_SERVICE_NAME", "loadtest-controller")
        .WithEnvironment("OTEL_RESOURCE_ATTRIBUTES", "service.namespace=corebanking,component_role=controller");

    var preparation = loadTestPreparation!;
    var root = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "../.."));
    var controlKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    var tellerPassword = builder.AddParameter("loadtest-teller-password",
        () => builder.Configuration["Parameters:loadtest-teller-password"] ??
              CoreBanking.AppHost.LoadTestingFixtureCredentials.ReadPassword(root, preparation.Tenant, "teller"),
        secret: true);
    var operationsPassword = builder.AddParameter("loadtest-operations-password",
        () => builder.Configuration["Parameters:loadtest-operations-password"] ??
              CoreBanking.AppHost.LoadTestingFixtureCredentials.ReadPassword(root, preparation.Tenant, "ops"),
        secret: true);
    var tokenRefresh = builder.AddExecutable("loadtest-tokens", "dotnet", root, preparation.RefreshArguments())
        .WithEnvironment("LOADTEST_TELLER_PASSWORD", tellerPassword)
        .WithEnvironment("LOADTEST_OPERATIONS_PASSWORD", operationsPassword)
        .WaitFor(keycloak).WaitFor(party).WaitFor(products).WaitFor(accounts).WaitFor(finance);
    var seed = builder.AddExecutable("loadtest-seed", "dotnet", root, preparation.SeedArguments())
        .WithEnvironment("DOTNET_ENVIRONMENT", "Development")
        .WaitForCompletion(tokenRefresh, exitCode: 0)
        .WaitFor(party).WaitFor(products).WaitFor(accounts).WaitFor(finance).WaitFor(keycloak);
    accounts.WithEnvironment("LoadTesting__Enabled", "true")
        .WithEnvironment("LoadTesting__OtlpEndpoint", "http://localhost:14317")
        .WithEnvironment("OTEL_RESOURCE_ATTRIBUTES", "service.namespace=corebanking,component_role=sut");
    finance.WithEnvironment("LoadTesting__Enabled", "true")
        .WithEnvironment("LoadTesting__OtlpEndpoint", "http://localhost:14317")
        .WithEnvironment("OTEL_RESOURCE_ATTRIBUTES", "service.namespace=corebanking,component_role=sut");

    controller
        .WithEnvironment("LoadTesting__RepositoryRoot", root)
        .WithEnvironment("LoadTesting__Tenant", preparation.Tenant)
        .WithEnvironment("LoadTesting__SeedSet", preparation.SeedSet)
        .WithEnvironment("LoadTesting__TokenFilePath", preparation.TokenFilePath)
        .WithEnvironment("LoadTesting__ControlKey", controlKey)
        .WithEnvironment("LOADTEST_TELLER_PASSWORD", tellerPassword)
        .WithEnvironment("LOADTEST_OPERATIONS_PASSWORD", operationsPassword)
        .WaitForCompletion(seed, exitCode: 0);

    var k6Scripts = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "../../tests/CoreBanking.LoadTests.K6"));
    var k6Reports = Path.Combine(root, "artifacts", "load-tests", "k6");
    Directory.CreateDirectory(k6Reports);
    builder.AddK6("loadtest-k6")
        .WithBindMount(k6Scripts, "/scripts", isReadOnly: true)
        .WithBindMount(k6Reports, "/reports")
        .WithScript("/scripts/load-test.js")
        .WithReference(controller.GetEndpoint("control"))
        .WithReference(accounts.GetEndpoint("http"))
        .WithReference(finance.GetEndpoint("http"))
        .WithReference(otelCollector.GetEndpoint("otlp-grpc"))
        .WithEnvironment("LOADTEST_CONTROL_URL", controller.GetEndpoint("control"))
        .WithEnvironment("LOADTEST_CONTROL_KEY", controlKey)
        .WithEnvironment("LOADTEST_ACCOUNTS_URL", accounts.GetEndpoint("http"))
        .WithEnvironment("LOADTEST_FINANCE_URL", finance.GetEndpoint("http"))
        .WithEnvironment("K6_WEB_DASHBOARD", "true")
        .WithEnvironment("K6_WEB_DASHBOARD_EXPORT", "/reports/k6-summary.html")
        .WithEnvironment("K6_OUT", "opentelemetry")
        .WithEnvironment("K6_OTEL_GRPC_EXPORTER_ENDPOINT", "loadtest-otel-collector:4317")
        .WithEnvironment("K6_OTEL_GRPC_EXPORTER_INSECURE", "true")
        .WithHttpEndpoint(port: 5665, targetPort: 5665, name: "dashboard", isProxied: false)
        .WithUrlForEndpoint("dashboard", url => url.DisplayText = "K6 dashboard")
        .WithK6OtlpEnvironment()
        .WaitFor(controller)
        .WaitFor(accounts)
        .WaitFor(finance)
        .WaitFor(otelCollector)
        .WaitForCompletion(seed, exitCode: 0);
}

builder.Build().Run();
