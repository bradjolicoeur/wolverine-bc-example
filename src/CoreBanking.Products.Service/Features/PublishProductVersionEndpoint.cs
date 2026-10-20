using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Products.Service.Features;

public static class PublishProductVersionEndpoint
{
    [WolverinePost("/api/tenants/{tenantId}/products/{productId}/versions/{productVersion}/publish")]
    [Authorize(Policy = BankAuthentication.Policies.Operations)]
    public static async Task<IResult> Post(Guid productId, int productVersion, HttpContext http, IMessageContext messages) =>
        ProductCommandSupport.Result(await messages.InvokeAsync<ProductCommandResult>(new PublishProductVersion(productId, productVersion),
            ProductCommandSupport.Delivery(http, messages.TenantId!)), messages.TenantId!);
}
