using System;
using System.Buffers;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Soenneker.Dtos.HttpClientOptions;
using Soenneker.Extensions.Configuration;
using Soenneker.Upstash.HttpClients.Abstract;
using Soenneker.Utils.HttpClientCache.Abstract;

namespace Soenneker.Upstash.HttpClients;

public sealed class UpstashOpenApiHttpClient : IUpstashOpenApiHttpClient
{
    private string? _httpClientCacheKey;

    private readonly IHttpClientCache _httpClientCache;
    private readonly IConfiguration _config;

    private static readonly Uri _prodBaseAddress = new("https://api.upstash.com/v2/");

    public UpstashOpenApiHttpClient(IHttpClientCache httpClientCache, IConfiguration config)
    {
        _httpClientCache = httpClientCache;
        _config = config;
    }

    public ValueTask<HttpClient> Get(CancellationToken cancellationToken = default)
    {
        return _httpClientCache.Get(Volatile.Read(ref _httpClientCacheKey) ?? InitializeCacheKey(), _config, static config =>
        {
            string? baseUrl = config["Upstash:ClientBaseUrl"];
            if (baseUrl is not null && (!baseUrl.EndsWith('/') || baseUrl.EndsWith("//", StringComparison.Ordinal)))
                baseUrl = string.Concat(baseUrl.AsSpan().TrimEnd('/'), "/");

            var email = config.GetStringStrict("Upstash:Email");
            var apiKey = config.GetStringStrict("Upstash:ApiKey");
            if (string.IsNullOrWhiteSpace(email) || email.Contains(':') || string.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException("Upstash:Email and Upstash:ApiKey must be nonempty; the email cannot contain a colon.");

            Uri baseUri = baseUrl is null ? _prodBaseAddress : new Uri(baseUrl, UriKind.Absolute);
            if (baseUri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(baseUri.UserInfo) ||
                !string.IsNullOrEmpty(baseUri.Query) || !string.IsNullOrEmpty(baseUri.Fragment))
                throw new InvalidOperationException("Upstash:ClientBaseUrl must be an HTTPS URL without credentials, query, or fragment.");

            return new HttpClientOptions
            {
                BaseAddress = baseUri,
                DefaultRequestHeaders = new Dictionary<string, string>
                {
                    {"Authorization", CreateBasicHeader(email, apiKey)},
                    {"Accept", "application/json"},
                }
            };
        }, cancellationToken);
    }

    private static string CreateBasicHeader(string user, string password)
    {
        const string prefix = "Basic ";
        int count = checked(Encoding.UTF8.GetByteCount(user) + 1 + Encoding.UTF8.GetByteCount(password));
        int length = checked(prefix.Length + (count + 2) / 3 * 4);
        return string.Create(length, (user, password, count), static (destination, state) =>
        {
            prefix.AsSpan().CopyTo(destination);
            byte[]? rented = null;
            Span<byte> bytes = state.count <= 256
                ? stackalloc byte[state.count]
                : (rented = ArrayPool<byte>.Shared.Rent(state.count)).AsSpan(0, state.count);
            try
            {
                int offset = Encoding.UTF8.GetBytes(state.user, bytes);
                bytes[offset++] = (byte)':';
                Encoding.UTF8.GetBytes(state.password, bytes[offset..]);
                Convert.TryToBase64Chars(bytes, destination[prefix.Length..], out _);
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);
                if (rented is not null)
                    ArrayPool<byte>.Shared.Return(rented);
            }
        });
    }

    private string InitializeCacheKey()
    {
        Span<byte> bytes = stackalloc byte[16];
        Guid.NewGuid().TryWriteBytes(bytes);
        string key = System.Buffers.Text.Base64Url.EncodeToString(bytes);
        return Interlocked.CompareExchange(ref _httpClientCacheKey, key, null) ?? key;
    }

    public void Dispose()
    {
        if (Volatile.Read(ref _httpClientCacheKey) is { } key)
            _httpClientCache.RemoveSync(key);
    }

    public ValueTask DisposeAsync()
    {
        return Volatile.Read(ref _httpClientCacheKey) is { } key ? _httpClientCache.Remove(key) : default;
    }
}
