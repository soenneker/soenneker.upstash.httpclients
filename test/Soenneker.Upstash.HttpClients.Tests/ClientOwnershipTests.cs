using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Soenneker.Utils.HttpClientCache;

namespace Soenneker.Upstash.HttpClients.Tests;

public sealed class ClientOwnershipTests
{
    [Test]
    public async Task DisposingOneProviderPreservesAnotherProvidersClient(CancellationToken cancellationToken)
    {
        using var cache = new HttpClientCache();
        IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        config["Upstash:Email"] = "test@example.invalid";
        config["Upstash:ApiKey"] = "test-key";
        await using var surviving = new UpstashOpenApiHttpClient(cache, config);
        var client = await surviving.Get(cancellationToken);
        using (var other = new UpstashOpenApiHttpClient(cache, config))
            _ = await other.Get(cancellationToken);

        if (!ReferenceEquals(client, await surviving.Get(cancellationToken)))
            throw new InvalidOperationException("Disposing another provider evicted this client's cache entry.");
        client.CancelPendingRequests();
    }
}
