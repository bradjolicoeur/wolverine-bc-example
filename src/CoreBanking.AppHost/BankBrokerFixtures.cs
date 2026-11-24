using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aspire.Hosting.ApplicationModel;

internal static class BankBrokerFixtures
{
    public static IResourceBuilder<ConnectionStringResource> AddServiceConnection(
        IDistributedApplicationBuilder builder, IResourceBuilder<RabbitMQServerResource> rabbit,
        string name, string user, IResourceBuilder<ParameterResource> password) =>
        builder.AddConnectionString(name, ReferenceExpression.Create(
            $"amqp://{user}:{password}@{rabbit.Resource.PrimaryEndpoint.Property(EndpointProperty.Host)}:{rabbit.Resource.PrimaryEndpoint.Property(EndpointProperty.Port)}"));

    public static IResourceBuilder<RabbitMQServerResource> WithServiceUsers(
        this IResourceBuilder<RabbitMQServerResource> rabbit,
        bool enablePrometheus,
        params (string User, IResourceBuilder<ParameterResource> Password)[] users) =>
        rabbit.WithContainerFiles("/etc/rabbitmq", async (_, cancellationToken) =>
        {
            var credentials = new List<object>();
            foreach (var (user, password) in users)
            {
                var secret = await password.Resource.GetValueAsync(cancellationToken)
                    ?? throw new InvalidOperationException($"Missing RabbitMQ password for {user}.");
                var salt = RandomNumberGenerator.GetBytes(4);
                var hash = SHA256.HashData(salt.Concat(Encoding.UTF8.GetBytes(secret)).ToArray());
                credentials.Add(new
                {
                    name = user,
                    password_hash = Convert.ToBase64String(salt.Concat(hash).ToArray()),
                    hashing_algorithm = "rabbit_password_hashing_sha256",
                    tags = user == "guest" ? new[] { "administrator" } : Array.Empty<string>()
                });
            }

            var definitions = JsonSerializer.Serialize(new
            {
                users = credentials,
                vhosts = new[] { new { name = "/" } },
                permissions = users.Select(user => new
                {
                    user = user.User, vhost = "/", configure = ".*", write = ".*", read = ".*"
                })
            });
            var files = new List<ContainerFileSystemItem>
            {
                new ContainerFile { Name = "bank-definitions.json", Contents = definitions },
                new ContainerFile
                {
                    Name = "rabbitmq.conf",
                    Contents = "management.load_definitions = /etc/rabbitmq/bank-definitions.json\n"
                }
            };
            if (enablePrometheus)
                files.Add(new ContainerFile { Name = "enabled_plugins", Contents = "[rabbitmq_management,rabbitmq_prometheus].\n" });
            return files.ToArray();
        });
}
