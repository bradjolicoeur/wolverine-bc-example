using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Products.Service.Features;

public static class RetireProductEndpoint
{
    [WolverinePost("/api/tenants/{tenantId}/products/{productId}/retire")]
    [Authorize(Policy = BankAuthentication.Policies.Operations)]
    public static async Task<IResult> Post(Guid productId, HttpContext http, IMessageContext messages) =>
        ProductCommandSupport.Result(await messages.InvokeAsync<ProductCommandResult>(new RetireProduct(productId),
            ProductCommandSupport.Delivery(http, messages.TenantId!)), messages.TenantId!);
}
