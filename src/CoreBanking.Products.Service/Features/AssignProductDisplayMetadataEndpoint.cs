using CoreBanking.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Wolverine;
using Wolverine.Http;

namespace CoreBanking.Products.Service.Features;

public sealed record AssignProductDisplayMetadataRequest(string ProductType, string FriendlyCode);

public static class AssignProductDisplayMetadataEndpoint
{
    [WolverinePost("/api/tenants/{tenantId}/products/{productId:guid}/display-metadata")]
    [Authorize(Policy = BankAuthentication.Policies.Operations)]
    public static async Task<IResult> Post(Guid productId, AssignProductDisplayMetadataRequest request,
        HttpContext http, IMessageContext messages)
    {
        var result = await messages.InvokeAsync<ProductCommandResult>(
            new AssignProductDisplayMetadata(productId, request.ProductType, request.FriendlyCode),
            ProductCommandSupport.Delivery(http, messages.TenantId!));
        return ProductCommandSupport.Result(result, messages.TenantId!);
    }
}

public sealed record ProductMetadataBackfillItem(Guid ProductId, string ProductType, string FriendlyCode);
public sealed record ProductMetadataBackfillRequest(ProductMetadataBackfillItem[] Items);

public static class ProductMetadataBackfillEndpoint
{
    [WolverinePost("/api/tenants/{tenantId}/products/display-metadata/backfill")]
    [Authorize(Policy = BankAuthentication.Policies.Operations)]
    public static async Task<IResult> Post(ProductMetadataBackfillRequest request, HttpContext http, IMessageContext messages)
    {
        if (request.Items is null || request.Items.Length is < 1 or > 100 ||
            request.Items.Any(i => i is null || i.ProductId == Guid.Empty || !ProductDisplayMetadata.IsValid(i.ProductType, i.FriendlyCode)) ||
            request.Items.Select(i => i.ProductId).Distinct().Count() != request.Items.Length ||
            request.Items.Select(i => i.FriendlyCode).Distinct().Count() != request.Items.Length)
            return Results.BadRequest(new { error = "Supply 1–100 distinct products/codes with explicit metadata." });
        var outcomes = new List<ProductCommandResult>();
        foreach (var item in request.Items)
            outcomes.Add(await messages.InvokeAsync<ProductCommandResult>(
                new AssignProductDisplayMetadata(item.ProductId, item.ProductType, item.FriendlyCode),
                ProductCommandSupport.Delivery(http, messages.TenantId!)));
        // Each item commits independently, so a partial batch can be safely resumed.
        return Results.Ok(new { items = outcomes });
    }
}

public static class RepublishProductDisplayMetadataEndpoint
{
    [WolverinePost("/api/tenants/{tenantId}/products/{productId:guid}/display-metadata/publish")]
    [Authorize(Policy = BankAuthentication.Policies.Operations)]
    public static async Task<IResult> Post(Guid productId, HttpContext http, IMessageContext messages)
    {
        var result = await messages.InvokeAsync<ProductCommandResult>(new RepublishProductDisplayMetadata(productId),
            ProductCommandSupport.Delivery(http, messages.TenantId!));
        return ProductCommandSupport.Result(result, messages.TenantId!);
    }
}
