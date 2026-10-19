using CritterWatch.Services.Hosting;
using Wolverine.RabbitMQ;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
var connection = builder.Configuration.GetConnectionString("critterwatch")
    ?? throw new InvalidOperationException("Missing critterwatch connection string.");
var rabbit = builder.Configuration.GetConnectionString("rabbitmq")
    ?? throw new InvalidOperationException("Missing rabbitmq connection string.");

builder.AddCritterWatch(connection, configureWolverine: options =>
{
    options.UseRabbitMq(new Uri(rabbit)).DisableDeadLetterQueueing().AutoProvision();
    options.ListenToRabbitQueue("critterwatch")
        .ListenOnlyAtLeader().ProcessInParallelWithNativeAcks();
}, enableClusterPartitioning: false);

var app = builder.Build();
app.UseCritterWatch();
app.MapDefaultEndpoints();
app.Run();
