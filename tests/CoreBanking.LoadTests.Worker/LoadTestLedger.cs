using System.Text;
using System.Text.Json;

namespace CoreBanking.LoadTests.Worker;

public sealed record LoadTestLedgerRecord(
    string ExecutionId,
    string OperationId,
    string Workflow,
    string Tenant,
    string Stage,
    string IdempotencyKey,
    string? EntityId,
    string? AccountId,
    string? DetailCode,
    DateTimeOffset Timestamp);

public interface ILoadTestLedger
{
    Task WriteAsync(LoadTestLedgerRecord record);
}

public sealed class LoadTestLedger(LoadTestingOptions options) : ILoadTestLedger
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly string _path = Path.Combine(
        options.ArtifactDirectory, $"worker-slot-{options.WorkerSlot}.jsonl");

    public async Task WriteAsync(LoadTestLedgerRecord record)
    {
        var line = JsonSerializer.Serialize(record, JsonOptions) + Environment.NewLine;
        var bytes = Encoding.UTF8.GetBytes(line);

        await _writeLock.WaitAsync();
        try
        {
            Directory.CreateDirectory(options.ArtifactDirectory);
            await using var stream = new FileStream(
                _path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read,
                16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length + bytes.Length > LoadTestingOptions.MaximumLedgerBytes)
                throw new InvalidOperationException(
                    "The worker ledger reached its 64 MiB limit. Archive or remove the ignored ledger before another run.");
            stream.Seek(0, SeekOrigin.End);
            await stream.WriteAsync(bytes);
            await stream.FlushAsync();
        }
        finally
        {
            _writeLock.Release();
        }
    }
}
