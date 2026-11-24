using System.Text.Json;
using CoreBanking.ServiceDefaults;

namespace CoreBanking.LoadTests.Worker;

public interface ILoadTestTokenSource
{
    LoadTestTokens Read();
}

public sealed class LoadTestTokenSource(LoadTestingOptions options) : ILoadTestTokenSource
{
    public LoadTestTokens Read()
    {
        try
        {
            if (OperatingSystem.IsWindows())
                throw new InvalidOperationException("The local token-file workflow requires Unix file permissions.");
            var file = new FileInfo(options.TokenFilePath);
            var directory = file.Directory!;
            if (file.LinkTarget is not null || directory.LinkTarget is not null ||
                File.GetUnixFileMode(directory.FullName) != (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute) ||
                File.GetUnixFileMode(file.FullName) != (UnixFileMode.UserRead | UnixFileMode.UserWrite) ||
                file.Length > 40_000)
                throw new InvalidOperationException("Token source must be a regular user-only file (0600) in a private directory (0700), without symlinks.");
            using var input = File.OpenRead(file.FullName);
            return JsonSerializer.Deserialize<LoadTestTokens>(input)
                ?? throw new InvalidOperationException("The local token source is empty.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new InvalidOperationException("Cannot read local load-test tokens; refresh them after Keycloak is healthy.", exception is JsonException ? null : exception);
        }
    }
}

public sealed record LoadTestTokens(string Teller, string Operations)
{
    public override string ToString() => "LoadTestTokens (redacted)";

    public void Validate(string tenant)
    {
        ValidateToken(Teller, tenant, "Teller");
        ValidateToken(Operations, tenant, "Operations");
    }

    private static void ValidateToken(string token, string tenant, string purpose)
    {
        LoadTestingOptions.RequireToken(token, purpose);
        try
        {
            var parts = token.Split('.');
            if (parts.Length != 3 || parts.Any(string.IsNullOrEmpty))
                throw new FormatException();
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight((payload.Length + 3) / 4 * 4, '=');
            using var document = JsonDocument.Parse(Convert.FromBase64String(payload));
            var claims = document.RootElement;
            var issuer = claims.GetProperty("iss").GetString();
            var tokenTenant = claims.GetProperty("tenant_id").GetString();
            var bank = new BankTenantRegistry(BankTenantRegistry.DevelopmentBanks).FindByIssuer(issuer);
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (claims.EnumerateObject().Count(claim => claim.Name is "iss" or "tenant_id" or "exp") != 3 ||
                bank?.TenantId != tenant || tokenTenant != tenant ||
                claims.GetProperty("exp").GetInt64() <= now + 5 ||
                (claims.TryGetProperty("nbf", out var notBefore) && notBefore.GetInt64() > now))
                throw new FormatException();
        }
        catch (Exception exception) when (exception is FormatException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // This is a local sanity check, not signature validation. The APIs remain authoritative.
            throw new InvalidOperationException($"{purpose} token must have the selected local tenant/issuer and a current expiry; refresh local tokens.");
        }
    }
}
