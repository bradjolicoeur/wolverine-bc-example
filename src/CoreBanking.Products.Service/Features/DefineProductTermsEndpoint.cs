using CoreBanking.Products.Service.Domain;
using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Products.Service.Features;

public static class DefineProductTermsEndpoint
{
    public static IResult Before(ProductTerms request) => request.IsValid()
        ? WolverineContinue.Result() : Results.BadRequest(new { error = "Invalid product terms." });

    [WolverinePost("/api/tenants/{tenantId}/products/{productId}/versions")]
    [Authorize(Policy = BankAuthentication.Policies.Operations)]
    public static async Task<IResult> Post(Guid productId, ProductTerms request, HttpContext http, IMessageContext messages) =>
        ProductCommandSupport.Result(await messages.InvokeAsync<ProductCommandResult>(new DefineProductTerms(productId, request),
            ProductCommandSupport.Delivery(http, messages.TenantId!)), messages.TenantId!);
}
