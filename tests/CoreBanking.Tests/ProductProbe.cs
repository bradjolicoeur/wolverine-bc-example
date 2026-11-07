using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aspire.Hosting.Testing;
using Xunit;

namespace CoreBanking.Tests;

internal sealed class ProductProbe(AspireFixture fixture) : IAsyncDisposable
{
    private HttpClient? _management;
    private readonly Dictionary<string, Task<ProductSelection>> _defaults = new(StringComparer.Ordinal);
    private readonly string _queue = SyntheticTestData.NewUniqueResourceName("e3-products");
    private string QueueUrl => $"/api/queues/%2F/{_queue}";
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static DateOnly BusinessDate => SyntheticTestData.BusinessDate;

    public async Task<ProductSelection> EnsurePublishedAsync(string tenant, string currency = "USD")
    {
        var key = $"{tenant}:{currency}";
        if (!_defaults.TryGetValue(key, out var task))
        {
            task = CreateDefaultAsync(tenant, currency);
            _defaults.Add(key, task);
        }
        return await task;
    }

    public async Task<ProductSelection> CreatePublishedAsync(
        string tenant, string opsToken, DateOnly effectiveFrom, ProductTerms? terms = null)
    {
        var productId = await CreateDraftAsync(tenant, opsToken, SyntheticTestData.NewUniqueResourceName("savings"));
        var version = await DefineVersionAsync(tenant, opsToken, productId, effectiveFrom, terms ?? ProductTerms.Default);
        await PublishAsync(tenant, opsToken, productId, version);
        await WaitForCatalogContainsAsync(tenant, opsToken, effectiveFrom, productId, version);
        await WaitForAvailableAsync(tenant, productId, version);
        return new ProductSelection(productId, version, effectiveFrom);
    }

    public async Task<Guid> CreateDraftAsync(string tenant, string opsToken, string? name = null)
    {
        using var response = await SendAsync(HttpMethod.Post, Route(tenant), opsToken,
            new { name = name ?? SyntheticTestData.NewUniqueResourceName("savings"), productType = "Savings",
                friendlyCode = $"TEST-{Guid.NewGuid():N}"[..20].ToUpperInvariant() });
        await EnsureStatusAsync(HttpStatusCode.Created, response);
        using var result = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
        var productId = GetProperty(result.RootElement, "productId").GetGuid();
        await WaitForProjectionAsync(tenant, productId, _ => true);
        return productId;
    }

    public async Task<int> DefineVersionAsync(
        string tenant, string opsToken, Guid productId, DateOnly effectiveFrom, ProductTerms terms)
    {
        using var response = await SendAsync(HttpMethod.Post, $"{Route(tenant)}/{productId:D}/versions", opsToken,
            new
            {
                effectiveFrom,
                currency = terms.Currency,
                annualInterestRate = terms.AnnualInterestRate,
                feeRules = terms.FeeRules,
                dayCountConvention = terms.DayCountConvention,
                roundingPolicy = terms.RoundingPolicy
            });
        await EnsureStatusAsync(HttpStatusCode.Created, response);
        using var result = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
        var version = GetProperty(result.RootElement, "productVersion").GetInt32();
        await WaitForProjectionAsync(tenant, productId, product =>
            GetProperty(product, "versions").EnumerateArray().Any(item => GetProperty(item, "version").GetInt32() == version));
        return version;
    }

    public async Task PublishAsync(string tenant, string opsToken, Guid productId, int version)
    {
        using var response = await SendAsync(HttpMethod.Post,
            $"{Route(tenant)}/{productId:D}/versions/{version}/publish", opsToken);
        await EnsureStatusAsync(HttpStatusCode.OK, response);
        await WaitForProjectionAsync(tenant, productId, product =>
            GetProperty(product, "versions").EnumerateArray().Any(item =>
                GetProperty(item, "version").GetInt32() == version && GetProperty(item, "published").GetBoolean()));
    }

    public async Task RetireAsync(string tenant, string opsToken, Guid productId)
    {
        using var response = await SendAsync(HttpMethod.Post, $"{Route(tenant)}/{productId:D}/retire", opsToken);
        await EnsureStatusAsync(HttpStatusCode.OK, response);
        await WaitForProjectionAsync(tenant, productId, product => GetProperty(product, "retired").GetBoolean());
        await WaitForRetiredAsync(tenant, productId);
        await WaitForCatalogAbsentAsync(tenant, opsToken, DateOnly.MaxValue, productId);
    }

    private async Task WaitForProjectionAsync(string tenant, Guid productId, Func<JsonElement, bool> predicate) =>
        await DurabilityProbe.UntilAsync(async () =>
        {
            var row = await ScalarAsync($"products-{tenant}",
                "select data::text from mt_doc_depositproduct where id = @id", productId) as string;
            if (row is null) return false;
            using var projection = JsonDocument.Parse(row);
            return predicate(projection.RootElement);
        }, $"Products async aggregate projection for {productId}");

    public async Task WaitForCatalogContainsAsync(
        string tenant, string token, DateOnly asOf, Guid productId, int version) =>
        await DurabilityProbe.UntilAsync(async () =>
        {
            using var catalog = await CatalogAsync(tenant, token, asOf);
            return catalog.RootElement.EnumerateArray().Any(row =>
                GetProperty(row, "productId").GetGuid() == productId &&
                GetProperty(row, "productVersion").GetInt32() == version);
        }, $"Products catalog version {productId}/{version} effective on {asOf:yyyy-MM-dd}");

    public async Task WaitForCatalogAbsentAsync(
        string tenant, string token, DateOnly asOf, Guid productId) =>
        await DurabilityProbe.UntilAsync(async () =>
        {
            using var catalog = await CatalogAsync(tenant, token, asOf);
            return !catalog.RootElement.EnumerateArray().Any(row => GetProperty(row, "productId").GetGuid() == productId);
        }, $"Products catalog excludes product {productId} as of {asOf:yyyy-MM-dd}");

    public async Task WaitForAvailableAsync(string tenant, Guid productId, int version) =>
        await DurabilityProbe.UntilAsync(async () =>
        {
            using var document = await ReadAvailableProductAsync(tenant, productId);
            if (document is null || GetProperty(document.RootElement, "retired").GetBoolean()) return false;
            var versions = GetProperty(document.RootElement, "versions");
            return versions.EnumerateArray().Any(item =>
            {
                var versionProperty = item.EnumerateObject().FirstOrDefault(property =>
                    property.Name.Equals("version", StringComparison.OrdinalIgnoreCase) ||
                    property.Name.Equals("productVersion", StringComparison.OrdinalIgnoreCase));
                return versionProperty.Value.ValueKind == JsonValueKind.Number && versionProperty.Value.GetInt32() == version;
            });
        }, $"Accounts catalog projection for product {productId} version {version}");

    public async Task WaitForRetiredAsync(string tenant, Guid productId) =>
        await DurabilityProbe.UntilAsync(async () =>
        {
            using var document = await ReadAvailableProductAsync(tenant, productId);
            return document is not null && GetProperty(document.RootElement, "retired").GetBoolean();
        }, $"Accounts retirement projection for product {productId}");

    private async Task<JsonDocument?> ReadAvailableProductAsync(string tenant, Guid productId)
    {
        var connection = await fixture.GetConnectionStringAsync($"accounts-{tenant}")
            ?? throw new InvalidOperationException($"Missing Accounts connection for {tenant}.");
        await using var database = new Npgsql.NpgsqlConnection(connection);
        await database.OpenAsync(Cancellation);
        await using var command = new Npgsql.NpgsqlCommand(
            "select data::text from mt_doc_availableproduct where id = @id", database);
        command.Parameters.AddWithValue("id", productId);
        var row = await command.ExecuteScalarAsync(Cancellation) as string;
        return row is null ? null : JsonDocument.Parse(row);
    }

    public async Task<JsonDocument> CatalogAsync(string tenant, string token, DateOnly asOf)
    {
        using var response = await SendAsync(HttpMethod.Get,
            $"{Route(tenant)}?asOf={asOf:yyyy-MM-dd}", token);
        await EnsureStatusAsync(HttpStatusCode.OK, response);
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Cancellation), cancellationToken: Cancellation);
    }

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token = null,
        object? body = null, string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (!string.IsNullOrWhiteSpace(token))
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        if (idempotencyKey is not null) request.Headers.Add("Idempotency-Key", idempotencyKey);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await fixture.Products.SendAsync(request, Cancellation);
    }

    public static JsonObject AddSelection(object body, ProductSelection selection, DateOnly? asOf = null)
    {
        var json = JsonNode.Parse(JsonSerializer.Serialize(body))?.AsObject()
            ?? throw new InvalidOperationException("Account request must serialize as a JSON object.");
        json["productId"] = selection.ProductId;
        json["productVersion"] = selection.ProductVersion;
        json["asOf"] = (asOf ?? selection.EffectiveFrom).ToString("yyyy-MM-dd");
        return json;
    }

    public async Task StartCaptureAsync()
    {
        _management = fixture.Application.CreateHttpClient("rabbitmq", "management");
        var rabbit = new Uri(await fixture.GetConnectionStringAsync("rabbitmq")
            ?? throw new InvalidOperationException("Missing RabbitMQ connection."));
        _management.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.UnescapeDataString(rabbit.UserInfo))));
        using var declared = await _management.PutAsJsonAsync(QueueUrl,
            new { durable = true, auto_delete = false, arguments = new { } }, Cancellation);
        declared.EnsureSuccessStatusCode();
        using var bound = await _management.PostAsJsonAsync($"/api/bindings/%2F/e/products.events/q/{_queue}",
            new { routing_key = "#", arguments = new { } }, Cancellation);
        bound.EnsureSuccessStatusCode();
    }

    public async Task WaitForProductEventHandledAsync(JsonObject captured)
    {
        var id = Guid.Parse(captured["properties"]!["message_id"]!.GetValue<string>());
        using var payload = JsonDocument.Parse(captured["payload"]!.GetValue<string>());
        var tenant = GetProperty(payload.RootElement, "tenantId").GetString()
            ?? throw new InvalidOperationException("Product event has no tenant id.");
        await DurabilityProbe.UntilAsync(async () =>
            await ScalarAsync($"accounts-{tenant}",
                "select count(*) from wolverine_incoming_envelopes where id = @id and status = 'Handled'", id) is long count && count == 1,
            "Committed Accounts inbox acknowledgement for the Product event");
    }

    public async Task WaitForRejectedCommandAsync(Guid messageId) =>
        await DurabilityProbe.UntilAsync(async () =>
            await ScalarAsync("products-master",
                "select count(*) from wolverine_dead_letters where id = @id", messageId) is long count && count == 1,
            "Exact broker-injected Product command in durable poison storage");

    private async Task<object?> ScalarAsync(string resource, string sql, Guid id)
    {
        await using var connection = new Npgsql.NpgsqlConnection(await fixture.GetConnectionStringAsync(resource));
        await connection.OpenAsync(Cancellation);
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteScalarAsync(Cancellation);
    }

    public async Task<JsonObject> CaptureAsync()
    {
        JsonObject? captured = null;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var response = await _management!.PostAsJsonAsync($"{QueueUrl}/get",
                new { count = 1, ackmode = "ack_requeue_false", encoding = "auto", truncate = 100000 }, Cancellation);
            response.EnsureSuccessStatusCode();
            var items = await response.Content.ReadFromJsonAsync<JsonArray>(Cancellation);
            captured = items is null || items.Count == 0 ? null : items[0]!.AsObject();
            if (captured is not null) return captured;
            await Task.Delay(TimeSpan.FromMilliseconds(100), Cancellation);
        }
        throw new TimeoutException("No Product event reached the capture queue.");
    }

    public async ValueTask DisposeAsync()
    {
        if (_management is null) return;
        try
        {
            using var deleted = await _management.DeleteAsync(QueueUrl, Cancellation);
        }
        finally
        {
            _management.Dispose();
        }
    }

    public static JsonElement GetProperty(JsonElement element, string propertyName) =>
        element.EnumerateObject().First(property => property.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase)).Value;

    private async Task<ProductSelection> CreateDefaultAsync(string tenant, string currency)
    {
        var identity = new IdentityProbe(fixture);
        var opsToken = await identity.TokenAsync(tenant, "ops");
        var effectiveFrom = BusinessDate;
        return await CreatePublishedAsync(tenant, opsToken, effectiveFrom, ProductTerms.Default with { Currency = currency });
    }

    private static string Route(string tenant) => $"/api/tenants/{tenant}/products";

    private static async Task EnsureStatusAsync(HttpStatusCode expected, HttpResponseMessage response)
    {
        if (response.StatusCode == expected) return;
        var content = await response.Content.ReadAsStringAsync(Cancellation);
        Assert.Fail($"Expected product API HTTP {(int)expected}; received {(int)response.StatusCode}: {content}");
    }
}

internal sealed record ProductSelection(Guid ProductId, int ProductVersion, DateOnly EffectiveFrom);

internal sealed record ProductFeeRule(string Code, decimal Amount);

internal sealed record ProductTerms(
    string Currency,
    decimal AnnualInterestRate,
    IReadOnlyList<ProductFeeRule> FeeRules,
    string DayCountConvention,
    string RoundingPolicy)
{
    public static ProductTerms Default { get; } = new("USD", 0.025m,
        [new ProductFeeRule("monthly-maintenance", 1.25m)], "Actual365", "ToEven");
}
