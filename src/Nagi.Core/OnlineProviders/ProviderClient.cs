using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Nagi.Core.OnlineProviders.Pipelines;

namespace Nagi.Core.OnlineProviders;

/// <summary>What a provider reports in a response body, for providers that report failures there.</summary>
internal enum BodyStatus
{
    Ok,
    NotFound,
    Failed,
    KeyRejected
}

/// <summary>A read response, or a rejection of the API keys the request was sent with.</summary>
internal readonly record struct ProviderReply<TResult>(TResult Result, bool KeyRejected = false)
{
    public static implicit operator ProviderReply<TResult>(TResult result) => new(result);
}

/// <summary>
///     Sends the requests of one provider through its pipeline, with the provider's API keys if it has any. Rejected
///     keys are fetched again and the request retried once. The JSON and byte requests turn every outcome into a
///     <see cref="ServiceResult{T}" />: a 404 means not found; any other failure status, an open circuit, a transport
///     error or a timeout is a retryable error.
/// </summary>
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

    public Task<ServiceResult<T>> GetJsonAsync<TBody, T>(string url, Func<TBody, ServiceResult<T>> map, string operation,
        CancellationToken cancellationToken, Func<TBody, BodyStatus>? checkBody = null) where T : class =>
        SendJsonAsync(_ => new HttpRequestMessage(HttpMethod.Get, url), map, operation, cancellationToken, checkBody);

    /// <param name="url">Builds the URL around the provider's API key.</param>
    public Task<ServiceResult<T>> GetJsonAsync<TBody, T>(Func<string, string> url, Func<TBody, ServiceResult<T>> map,
        string operation, CancellationToken cancellationToken, Func<TBody, BodyStatus>? checkBody = null) where T : class =>
        SendJsonAsync(keys => new HttpRequestMessage(HttpMethod.Get, url(keys[0])), map, operation, cancellationToken, checkBody);

    /// <param name="checkBody">
    ///     For a provider that reports failures in the body: the body is then read whatever the status, and this
    ///     decides what it means.
    /// </param>
    public Task<ServiceResult<T>> SendJsonAsync<TBody, T>(Func<string[], HttpRequestMessage> request,
        Func<TBody, ServiceResult<T>> map, string operation, CancellationToken cancellationToken,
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

            var body = await response.Content.ReadFromJsonAsync<TBody>(ct).ConfigureAwait(false);
            if (body is null)
                return response.IsSuccessStatusCode
                    ? ServiceResult<T>.FromSuccessNotFound()
                    : Failed<T>(response.StatusCode, operation);

            switch (checkBody?.Invoke(body) ?? BodyStatus.Ok)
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

            return response.IsSuccessStatusCode ? map(body) : Failed<T>(response.StatusCode, operation);
        }, ServiceResult<T>.FromTemporaryError(), operation, cancellationToken);

    public Task<ServiceResult<byte[]>> GetBytesAsync(Uri url, string operation, CancellationToken cancellationToken) =>
        SendAsync(_ => new HttpRequestMessage(HttpMethod.Get, url), async (response, ct) =>
        {
            if (response.StatusCode == HttpStatusCode.NotFound) return ServiceResult<byte[]>.FromSuccessNotFound();
            if (!response.IsSuccessStatusCode) return Failed<byte[]>(response.StatusCode, operation);
            return ServiceResult<byte[]>.FromSuccess(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        }, ServiceResult<byte[]>.FromTemporaryError(), operation, cancellationToken);

    /// <param name="request">Builds the request around the API keys, in the order the provider names them.</param>
    /// <param name="fallback">The result when the keys are unavailable or the request fails before a reply.</param>
    public async Task<TResult> SendAsync<TResult>(Func<string[], HttpRequestMessage> request,
        Func<HttpResponseMessage, CancellationToken, Task<ProviderReply<TResult>>> read, TResult fallback,
        string operation, CancellationToken cancellationToken)
    {
        // Checked before the keys too, so a failing provider doesn't cost a key request.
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
                // A retry sends the request again, which needs a new message.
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
