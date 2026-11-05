using System.Security.Cryptography;
using System.Text.Json;

namespace CoreBanking.Tests;

internal static class ProcessTestKey
{
    public static string For(object? body) => Convert.ToHexString(
        SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))));
}
