using System.Text.RegularExpressions;
using CoreBanking.DemoFixtures;
using CoreBanking.LoadTests.Controller;
using DFrame;
using Microsoft.AspNetCore.DataProtection;

var builder = WebApplication.CreateBuilder(args);
if (!builder.Environment.IsDevelopment() ||
    !builder.Configuration.GetValue("LoadTesting:Enabled", false))
    throw new InvalidOperationException("The DFrame controller is available only in explicitly enabled Development runs.");

builder.AddServiceDefaults();

var tenant = builder.Configuration["LoadTesting:Tenant"] ?? "demobank";
LoadTestTokenFiles.RequireTenant(tenant);
var root = builder.Configuration["LoadTesting:RepositoryRoot"];
var seedSet = builder.Configuration["LoadTesting:SeedSet"];
var tokenFile = builder.Configuration["LoadTesting:TokenFilePath"];
var workerCount = builder.Configuration.GetValue("LoadTesting:WorkerCount", 1);
if (root is null || !Path.IsPathFullyQualified(root) || tokenFile is null ||
    seedSet is null || !Regex.IsMatch(seedSet, @"\A[a-z0-9][a-z0-9-]{0,31}\z") || workerCount is < 1 or > 4)
    throw new InvalidOperationException("Run the launcher through the opted-in local Aspire load-testing topology.");
LoadTestTokenFiles.ValidatePath(tokenFile, root);

builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
builder.Services.AddAntiforgery(options => options.Cookie.SameSite = SameSiteMode.Strict);
builder.Services.AddSingleton<IStartupFilter, LoadTestLaunchPage>();
builder.Services.AddSingleton(new LoadTestLaunchSettings(tenant, root, tokenFile, seedSet, workerCount));
builder.Services.AddSingleton<ILoadTestDispatch, DFrameDispatch>();
builder.Services.AddSingleton(_ => LoadTestTokenAcquisition.CreateClient());
builder.Services.AddSingleton(services => new LoadTestLauncher(
    services.GetRequiredService<LoadTestLaunchSettings>(), services.GetRequiredService<ILoadTestDispatch>(),
    services.GetRequiredService<HttpClient>(), Environment.GetEnvironmentVariable));

await builder.RunDFrameControllerAsync((_, options) =>
{
    options.Title = "Core Banking local load tests";
    options.CompleteElapsedBufferCount = 10_000;
    options.ServerLogBufferCount = 1_000;
    options.DisableRestApi = true;
});
