using System.Text;
using System.Text.Json.Nodes;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace CoreBanking.Tests;

internal static class BrokerPublisher
{
    public static async Task<Guid> PublishAsync(AspireFixture fixture, JsonObject captured,
        string connectionResource = "rabbitmq-accounts", string? userId = "accounts-service",
        string routingKey = "finance.account-opened", string? messageType = null, string? payload = null)
    {
        var connectionString = await fixture.GetConnectionStringAsync(connectionResource)
            ?? throw new InvalidOperationException($"Missing broker test resource {connectionResource}.");
        var factory = new ConnectionFactory { Uri = new Uri(connectionString), RequestedConnectionTimeout = TimeSpan.FromSeconds(15) };
        await using var connection = await factory.CreateConnectionAsync(TestCancellation);
        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), TestCancellation);
        var id = Guid.NewGuid();
        var source = captured["properties"]!.AsObject();
        var properties = new BasicProperties
        {
            MessageId = id.ToString(),
            CorrelationId = source["correlation_id"]?.GetValue<string>(),
            Type = messageType ?? source["type"]?.GetValue<string>(),
            ContentType = source["content_type"]?.GetValue<string>(),
            ContentEncoding = source["content_encoding"]?.GetValue<string>(),
            AppId = source["app_id"]?.GetValue<string>(),
            ReplyTo = source["reply_to"]?.GetValue<string>(),
            Expiration = source["expiration"]?.GetValue<string>(),
            Priority = source["priority"]?.GetValue<byte>() ?? 0,
            Timestamp = new AmqpTimestamp(source["timestamp"]?.GetValue<long>() ?? 0),
            UserId = userId,
            Persistent = true,
            Headers = source["headers"]!.AsObject().ToDictionary(pair => pair.Key, pair => HeaderValue(pair.Value))
        };
        await channel.BasicPublishAsync(exchange: "", routingKey: routingKey, mandatory: true,
            basicProperties: properties, body: Encoding.UTF8.GetBytes(payload ?? captured["payload"]!.GetValue<string>()),
            cancellationToken: TestCancellation);
        return id;
    }

    public static async Task<ushort> RejectImpersonationAsync(AspireFixture fixture)
    {
        var factory = new ConnectionFactory
        {
            Uri = new Uri(await fixture.GetConnectionStringAsync("rabbitmq-accounts")
                ?? throw new InvalidOperationException("Missing trusted broker resource.")),
            RequestedConnectionTimeout = TimeSpan.FromSeconds(15)
        };
        await using var connection = await factory.CreateConnectionAsync(TestCancellation);
        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), TestCancellation);
        var closed = new TaskCompletionSource<ushort>(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.ChannelShutdownAsync += (_, reason) =>
        {
            closed.TrySetResult(reason.ReplyCode);
            return Task.CompletedTask;
        };
        try
        {
            await channel.BasicPublishAsync(exchange: "", routingKey: "finance.account-opened", mandatory: true,
                basicProperties: new BasicProperties { UserId = "finance-service", Persistent = true },
                body: Encoding.UTF8.GetBytes("{}"), cancellationToken: TestCancellation);
        }
        catch (Exception exception) when (exception is OperationInterruptedException or PublishException)
        {
            // Confirm the broker's precise channel-close code below, not any transport failure.
        }
        return await closed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCancellation);
    }

    private static CancellationToken TestCancellation => Xunit.TestContext.Current.CancellationToken;

    private static object? HeaderValue(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonObject table) return table.ToDictionary(pair => pair.Key, pair => HeaderValue(pair.Value));
        if (node is JsonArray array) return array.Select(HeaderValue).ToList();
        var value = node.AsValue();
        if (value.TryGetValue<string>(out var text)) return text;
        if (value.TryGetValue<bool>(out var boolean)) return boolean;
        if (value.TryGetValue<long>(out var integer)) return integer;
        return value.GetValue<double>();
    }
}
