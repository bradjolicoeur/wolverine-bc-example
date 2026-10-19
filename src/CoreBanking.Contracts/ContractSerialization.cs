using System.Text.Json;
using System.Text.Json.Serialization;

namespace CoreBanking.Contracts;

public static class ContractSerialization
{
    public static JsonSerializerOptions CreateJsonOptions() => new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip
    };
}
