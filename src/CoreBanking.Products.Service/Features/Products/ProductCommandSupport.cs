using CoreBanking.ServiceDefaults;
using Marten;
using Wolverine;

namespace CoreBanking.Products.Service.Features;

public sealed record ProductCommandResult(Guid ProductId, int ProductVersion = 0, string? Error = null, int Status = 200);

internal static class ProductCommandSupport
{
    internal static DeliveryOptions Delivery(HttpContext http, string tenantId) => new()
    {
        TenantId = tenantId,
        Headers =
        {
            ["actor_kind"] = "human", ["actor"] = http.User.Identity!.Name!,
            ["actor_id"] = http.User.FindFirst("sub")!.Value, ["issuer"] = http.User.FindFirst("iss")!.Value,
            ["tenant_id"] = tenantId, ["publisher"] = "CoreBanking.Products.Service"
        }
    };

    internal static void Audit(IDocumentSession session, IMessageContext messages)
    {
        session.LastModifiedBy = messages.Envelope?.UserName;
        session.CorrelationId = messages.CorrelationId;
        session.CausationId = messages.Envelope?.Id.ToString();
        foreach (var header in messages.Envelope?.Headers ?? [])
            if (header.Key is "actor_kind" or "actor" or "actor_id" or "issuer" or "tenant_id")
                session.SetHeader(header.Key, header.Value!);
        session.SetHeader("publisher", "CoreBanking.Products.Service");
    }

    internal static Guid Correlation(IMessageContext messages) =>
        Guid.TryParse(messages.CorrelationId, out var id) && id != Guid.Empty ? id : Guid.NewGuid();

    internal static IResult Result(ProductCommandResult outcome, string tenantId) => outcome.Status switch
    {
        201 => Results.Created($"/api/tenants/{tenantId}/products/{outcome.ProductId}", outcome),
        404 => Results.NotFound(new { error = outcome.Error }),
        409 => Results.Conflict(new { error = outcome.Error }),
        400 => Results.BadRequest(new { error = outcome.Error }),
        _ => Results.Ok(outcome)
    };
}
