using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Nagi.Core.OnlineProviders.Pipelines;

namespace Nagi.Core.OnlineProviders;

internal enum BodyStatus
{
    Ok,
    NotFound,
    Failed,
    KeyRejected
}

internal readonly record struct ProviderReply<TResult>(TResult Result, bool KeyRejected = false)
{
    public static implicit operator ProviderReply<TResult>(TResult result) => new(result);
}

internal sealed class ProviderClient
{
    private readonly ProviderPolicy _policy;
    private readonly HttpClient _httpClient;
    private readonly ProviderPipelineProvider _pipelines;
    private readonly ILogger _logger;
    private readonly IApiKeyService? _apiKeys;
    private readonly string[] _apiKeyNames;

    public ProviderClient(ProviderPolicy policy, HttpClient httpClient, ProviderPipelineProvider pipelines, ILogger logger,
        IApiKeyService? apiKeys = null, params string[] apiKeyNames)
    {
        _policy = policy;
        _httpClient = httpClient;
        _pipelines = pipelines;
        _logger = logger;
        _apiKeys = apiKeys;
        _apiKeyNames = apiKeyNames;
    }

    private string ProviderId => _policy.ProviderId;

    public HttpRequestHeaders DefaultRequestHeaders => _httpClient.DefaultRequestHeaders;

    public Task<ServiceResult<T>> GetJsonAsync<TBody, T>(string url, JsonTypeInfo<TBody> body,
        Func<TBody, ServiceResult<T>> map, string operation, CancellationToken cancellationToken,
        Func<TBody, BodyStatus>? checkBody = null) where T : class =>
        SendJsonAsync(_ => new HttpRequestMessage(HttpMethod.Get, url), body, map, operation, cancellationToken, checkBody);

    public Task<ServiceResult<T>> GetJsonAsync<TBody, T>(Func<string, string> url, JsonTypeInfo<TBody> body,
        Func<TBody, ServiceResult<T>> map, string operation, CancellationToken cancellationToken,
        Func<TBody, BodyStatus>? checkBody = null) where T : class =>
        SendJsonAsync(keys => new HttpRequestMessage(HttpMethod.Get, url(keys[0])), body, map, operation, cancellationToken,
            checkBody);

    public Task<ServiceResult<T>> SendJsonAsync<TBody, T>(Func<string[], HttpRequestMessage> request,
        JsonTypeInfo<TBody> body, Func<TBody, ServiceResult<T>> map, string operation, CancellationToken cancellationToken,
        Func<TBody, BodyStatus>? checkBody = null) where T : class =>
        SendAsync(request, async (response, ct) =>
        {
            if (checkBody is null)
            {
                if (response.StatusCode == HttpStatusCode.NotFound) return ServiceResult<T>.FromSuccessNotFound();
                if (_apiKeyNames.Length > 0 && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    return KeyRejected<T>();
                if (!response.IsSuccessStatusCode) return Failed<T>(response.StatusCode, operation);
            }

            var content = await response.Content.ReadFromJsonAsync(body, ct).ConfigureAwait(false);
            if (content is null)
                return response.IsSuccessStatusCode
                    ? ServiceResult<T>.FromSuccessNotFound()
                    : Failed<T>(response.StatusCode, operation);

            switch (checkBody?.Invoke(content) ?? BodyStatus.Ok)
            {
                case BodyStatus.NotFound:
                    return ServiceResult<T>.FromSuccessNotFound();
                case BodyStatus.KeyRejected:
                    return KeyRejected<T>();
                case BodyStatus.Failed:
                    _logger.LogWarning("{ProviderId} reported a failure ({StatusCode}) for {Operation}",
                        ProviderId, response.StatusCode, operation);
                    return ServiceResult<T>.FromTemporaryError();
            }

            return response.IsSuccessStatusCode ? map(content) : Failed<T>(response.StatusCode, operation);
        }, ServiceResult<T>.FromTemporaryError(), operation, cancellationToken);

    public Task<ServiceResult<byte[]>> GetBytesAsync(Uri url, string operation, CancellationToken cancellationToken) =>
        SendAsync(_ => new HttpRequestMessage(HttpMethod.Get, url), async (response, ct) =>
        {
            if (response.StatusCode == HttpStatusCode.NotFound) return ServiceResult<byte[]>.FromSuccessNotFound();
            if (!response.IsSuccessStatusCode) return Failed<byte[]>(response.StatusCode, operation);
            return ServiceResult<byte[]>.FromSuccess(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        }, ServiceResult<byte[]>.FromTemporaryError(), operation, cancellationToken);

    public async Task<TResult> SendAsync<TResult>(Func<string[], HttpRequestMessage> request,
        Func<HttpResponseMessage, CancellationToken, Task<ProviderReply<TResult>>> read, TResult fallback,
        string operation, CancellationToken cancellationToken)
    {
        if (_pipelines.IsCircuitOpen(ProviderId)) return fallback;

        var keys = await GetApiKeysAsync(refresh: false, cancellationToken).ConfigureAwait(false);
        if (keys is null)
        {
            _logger.LogWarning("{ProviderId} API keys are not available; skipping {Operation}.", ProviderId, operation);
            return fallback;
        }

        var reply = await SendOnceAsync(request, keys, read, fallback, operation, cancellationToken).ConfigureAwait(false);
        if (!reply.KeyRejected) return reply.Result;

        _logger.LogWarning("{ProviderId} rejected its API keys; fetching them again for {Operation}.", ProviderId, operation);
        keys = await GetApiKeysAsync(refresh: true, cancellationToken).ConfigureAwait(false);
        if (keys is null)
        {
            _logger.LogWarning("{ProviderId} API keys are not available after a refresh; giving up {Operation}.",
                ProviderId, operation);
            return fallback;
        }

        reply = await SendOnceAsync(request, keys, read, fallback, operation, cancellationToken).ConfigureAwait(false);
        if (reply.KeyRejected)
            _logger.LogWarning("{ProviderId} rejected its API keys again; giving up {Operation}.", ProviderId, operation);
        return reply.Result;
    }

    private async Task<string[]?> GetApiKeysAsync(bool refresh, CancellationToken cancellationToken)
    {
        var keys = await Task.WhenAll(_apiKeyNames.Select(name => refresh
            ? _apiKeys!.RefreshApiKeyAsync(name, cancellationToken)
            : _apiKeys!.GetApiKeyAsync(name, cancellationToken))).ConfigureAwait(false);
        return keys.Any(string.IsNullOrEmpty) ? null : Array.ConvertAll(keys, key => key!);
    }

    private async Task<ProviderReply<TResult>> SendOnceAsync<TResult>(Func<string[], HttpRequestMessage> request,
        string[] keys, Func<HttpResponseMessage, CancellationToken, Task<ProviderReply<TResult>>> read, TResult fallback,
        string operation, CancellationToken cancellationToken) =>
        await _pipelines.ExecuteWithFallbackAsync<ProviderReply<TResult>>(ProviderId,
            async ct =>
            {
                // HttpClient rejects a second send of the same request message.
                using var message = request(keys);
                _logger.LogDebug("Requesting {Operation} from {ProviderId}", operation, ProviderId);
                return await _httpClient.SendAsync(message, ct).ConfigureAwait(false);
            },
            (response, ct) => new ValueTask<ProviderReply<TResult>>(read(response, ct)),
            fallback, _logger, operation, cancellationToken).ConfigureAwait(false);

    private ServiceResult<T> Failed<T>(HttpStatusCode statusCode, string operation) where T : class
    {
        _logger.LogWarning("{ProviderId} returned {StatusCode} for {Operation}", ProviderId, statusCode, operation);
        return ServiceResult<T>.FromTemporaryError();
    }

    private static ProviderReply<ServiceResult<T>> KeyRejected<T>() where T : class =>
        new(ServiceResult<T>.FromTemporaryError(), KeyRejected: true);
}
