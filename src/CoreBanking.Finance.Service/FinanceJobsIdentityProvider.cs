using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Json;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace CoreBanking.Finance.Service;

public sealed record FinanceServiceIdentity(string ClientId, string SubjectId, string Issuer, string TenantId);

public interface IFinanceJobsIdentityProvider
{
    Task<FinanceServiceIdentity> AcquireAsync(BankTenant bank, CancellationToken cancellationToken);
}

public sealed class FinanceJobsIdentityProvider(
    IHttpClientFactory httpClientFactory, IConfiguration configuration, IOptionsMonitor<JwtBearerOptions> jwtOptions) : IFinanceJobsIdentityProvider
{
    public async Task<FinanceServiceIdentity> AcquireAsync(BankTenant bank, CancellationToken cancellationToken)
    {
        var secret = configuration["ServiceProvenance:FinanceClientSecret"];
        if (string.IsNullOrWhiteSpace(secret))
            throw new InvalidOperationException("Missing Finance service-client credential configuration.");

        using var httpClient = httpClientFactory.CreateClient("finance-jobs-token");
        using var response = await httpClient.PostAsync(
            $"{bank.Issuer}/protocol/openid-connect/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = "finance-jobs",
                ["client_secret"] = secret,
                ["scope"] = "openid"
            }), cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        if (!document.RootElement.TryGetProperty("access_token", out var tokenElement))
            throw new InvalidOperationException("The finance-jobs token response is missing an access token.");
        var accessToken = tokenElement.GetString();
        if (string.IsNullOrWhiteSpace(accessToken))
            throw new InvalidOperationException("The finance-jobs token response is empty.");

        var options = jwtOptions.Get(bank.Realm);
        var metadata = options.ConfigurationManager is null
            ? throw new InvalidOperationException("Bank realm signing metadata is unavailable.")
            : await options.ConfigurationManager.GetConfigurationAsync(cancellationToken);
        var parameters = options.TokenValidationParameters.Clone();
        parameters.ValidIssuer = bank.Issuer;
        parameters.ValidateIssuer = true;
        parameters.ValidAudience = "core-banking-api";
        parameters.ValidateAudience = true;
        parameters.ValidateLifetime = true;
        parameters.ValidateIssuerSigningKey = true;
        parameters.IssuerSigningKeys = metadata.SigningKeys;
        parameters.ClockSkew = TimeSpan.Zero;
        var principal = new JwtSecurityTokenHandler { MapInboundClaims = false }.ValidateToken(accessToken, parameters, out _);
        var clientId = principal.FindFirst("azp")?.Value;
        var subjectId = principal.FindFirst("sub")?.Value;
        var issuer = principal.FindFirst("iss")?.Value;
        var tenantId = principal.FindFirst("tenant_id")?.Value;
        var roles = principal.FindAll("roles").Select(claim => claim.Value).ToArray();
        if (clientId != "finance-jobs" || string.IsNullOrWhiteSpace(subjectId) || issuer != bank.Issuer ||
            tenantId != bank.TenantId || !roles.Contains("finance-jobs", StringComparer.Ordinal))
            throw new UnauthorizedAccessException("The finance-jobs client is not authorized for this bank operation.");

        return new FinanceServiceIdentity(clientId, subjectId, issuer, tenantId);
    }
}
