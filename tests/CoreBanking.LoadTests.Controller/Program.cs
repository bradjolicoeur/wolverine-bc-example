using System.Text.RegularExpressions;
using CoreBanking.DemoFixtures;
using CoreBanking.LoadTests.Controller;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;

var builder = WebApplication.CreateBuilder(args);
if (!builder.Environment.IsDevelopment() ||
    !builder.Configuration.GetValue("LoadTesting:Enabled", false))
    throw new InvalidOperationException("The load-test launcher is available only in explicitly enabled Development runs.");

builder.AddServiceDefaults();

var tenant = builder.Configuration["LoadTesting:Tenant"] ?? "demobank";
LoadTestTokenFiles.RequireTenant(tenant);
var root = builder.Configuration["LoadTesting:RepositoryRoot"];
var seedSet = builder.Configuration["LoadTesting:SeedSet"];
var tokenFile = builder.Configuration["LoadTesting:TokenFilePath"];
var controlKey = builder.Configuration["LoadTesting:ControlKey"];
if (root is null || !Path.IsPathFullyQualified(root) || tokenFile is null ||
    seedSet is null || !Regex.IsMatch(seedSet, @"\A[a-z0-9][a-z0-9-]{0,31}\z") ||
    controlKey is null || !Regex.IsMatch(controlKey, @"\A[A-F0-9]{64}\z"))
    throw new InvalidOperationException("Run the launcher through the opted-in local Aspire load-testing topology.");
LoadTestTokenFiles.ValidatePath(tokenFile, root);

builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
builder.Services.AddAntiforgery(options => options.Cookie.SameSite = SameSiteMode.Strict);
builder.Services.AddSingleton<IStartupFilter, LoadTestLaunchPage>();
var settings = new LoadTestLaunchSettings(tenant, root, tokenFile, seedSet, controlKey);
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton<ILoadTestDispatch>(_ =>
    new K6Dispatch(() => LoadTestTokenFiles.Read(tokenFile, tenant, root)));
builder.Services.AddSingleton(_ => LoadTestTokenAcquisition.CreateClient());
builder.Services.AddSingleton(services => new LoadTestLauncher(
    services.GetRequiredService<LoadTestLaunchSettings>(), services.GetRequiredService<ILoadTestDispatch>(),
    services.GetRequiredService<HttpClient>(), Environment.GetEnvironmentVariable));

await builder.Build().RunAsync();
