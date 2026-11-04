using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Caching.Distributed;

namespace CoreBanking.Portal;

public sealed class DistributedCacheTicketStore(IDistributedCache cache) : ITicketStore
{
    private static readonly TimeSpan TicketLifetime = TimeSpan.FromHours(8);
    private const string Prefix = "portal-ticket:";

    public async Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        var key = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        await RenewAsync(key, ticket);
        return key;
    }

    public Task RenewAsync(string key, AuthenticationTicket ticket) =>
        cache.SetAsync(Prefix + key, TicketSerializer.Default.Serialize(ticket),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TicketLifetime });

    public async Task<AuthenticationTicket?> RetrieveAsync(string key)
    {
        var data = await cache.GetAsync(Prefix + key);
        return data is null ? null : TicketSerializer.Default.Deserialize(data);
    }

    public Task RemoveAsync(string key) => cache.RemoveAsync(Prefix + key);
}
