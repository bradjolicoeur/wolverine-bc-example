using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Products.Service.Features;

public sealed record DraftProductRequest(string Name, string? ProductType = null, string? FriendlyCode = null);

public static class DraftProductEndpoint
{
    [WolverinePost("/api/tenants/{tenantId}/products")]
    [Authorize(Policy = BankAuthentication.Policies.Operations)]
    public static async Task<IResult> Post(DraftProductRequest request, HttpContext http, IMessageContext messages)
    {
        var keys = http.Request.Headers["Idempotency-Key"];
        var key = keys.Count == 0 ? null : keys[0];
        if (keys.Count > 1 || key is not null && (key.Length is < 1 or > 128 || key.Any(c => c is < '!' or > '~')))
            return Results.BadRequest(new { error = "Idempotency-Key must contain 1–128 printable ASCII characters." });
        var id = key is null ? Guid.NewGuid() : new Guid(Convert.FromHexString(DraftProductHandler.Digest($"{messages.TenantId}\n{key}"))[..16]);
        var outcome = await messages.InvokeAsync<ProductCommandResult>(
            new DraftProduct(id, request.Name, key is null ? null : DraftProductHandler.Digest(key), request.ProductType, request.FriendlyCode),
            ProductCommandSupport.Delivery(http, messages.TenantId!));
        return ProductCommandSupport.Result(outcome, messages.TenantId!);
    }
}
