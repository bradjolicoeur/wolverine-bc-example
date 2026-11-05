using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;

namespace CoreBanking.Portal;

public sealed class PortalCsrfSessionBinding : IAntiforgeryAdditionalDataProvider
{
    public const string SessionClaim = "core_banking_session_id";

    public string GetAdditionalData(HttpContext context) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new[]
        {
            context.User.FindFirst("core_banking_issuer")?.Value,
            context.User.FindFirst("tenant_id")?.Value,
            context.User.FindFirst("sub")?.Value,
            context.User.FindFirst(SessionClaim)?.Value
        })));

    public bool ValidateAdditionalData(HttpContext context, string additionalData) =>
        string.Equals(GetAdditionalData(context), additionalData, StringComparison.Ordinal);
}
