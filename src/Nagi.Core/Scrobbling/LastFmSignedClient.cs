using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using Nagi.Core.OnlineProviders;
using Nagi.Core.OnlineProviders.Pipelines;

namespace Nagi.Core.Scrobbling;

/// <param name="ApiKey">The API key the call was signed with.</param>
internal readonly record struct LastFmReply(HttpResponseMessage Response, string Body, string ApiKey);

/// <summary>
///     Sends Last.fm's signed calls, the ones sign-in and scrobbling make, signed with the API key and secret. An error
///     code in the body that rejects the key or the signature counts as a rejected key.
/// </summary>
internal sealed class LastFmSignedClient
{
    private readonly ProviderClient _client;

    public LastFmSignedClient(HttpClient httpClient, ProviderPipelineProvider pipelines, IApiKeyService apiKeys,
        ILogger logger)
    {
        _client = new ProviderClient(ProviderCatalog.LastFm.Policy, httpClient, pipelines, logger, apiKeys,
            ApiKeyNames.LastFm, ApiKeyNames.LastFmSecret);
    }

    /// <param name="parameters">
    ///     The call's parameters, without the API key and signature. A "format" parameter isn't signed, as Last.fm
    ///     requires.
    /// </param>
    /// <param name="fallback">
    ///     The result when the circuit is open, the keys can't be fetched, the refreshed keys are rejected again or the
    ///     call fails before a reply.
    /// </param>
    public Task<T> SendAsync<T>(HttpMethod method, IReadOnlyDictionary<string, string> parameters,
        Func<LastFmReply, T> read, T fallback, CancellationToken cancellationToken = default)
    {
        // Set by the request builder before each read; the sign-in link needs the key the reply was signed with.
        var apiKey = "";
        return _client.SendAsync(keys =>
            {
                apiKey = keys[0];
                return CreateRequest(method, Sign(parameters, keys[0], keys[1]));
            },
            async (response, ct) =>
            {
                var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                return ErrorCode(body) is { } code && LastFmApiHelper.IsKeyError(code)
                    ? new ProviderReply<T>(fallback, KeyRejected: true)
                    : read(new LastFmReply(response, body, apiKey));
            },
            fallback, $"call to '{parameters["method"]}'", cancellationToken);
    }

    /// <summary>
    ///     The MD5 signature of a signed call: the parameters sorted by name and concatenated, followed by the secret.
    /// </summary>
    [SuppressMessage("Security", "CA5351", Justification = "Last.fm signs requests with MD5.")]
    private static string CreateSignature(IEnumerable<KeyValuePair<string, string>> parameters, string secret)
    {
        var text = string.Concat(parameters.Where(p => p.Key != "format").OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => p.Key + p.Value)) + secret;
        return Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static Dictionary<string, string> Sign(IReadOnlyDictionary<string, string> parameters, string apiKey,
        string apiSecret)
    {
        var signed = new Dictionary<string, string>(parameters) { ["api_key"] = apiKey };
        signed["api_sig"] = CreateSignature(signed, apiSecret);
        return signed;
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, Dictionary<string, string> parameters)
    {
        if (method == HttpMethod.Post)
            return new HttpRequestMessage(method, LastFmApiHelper.BaseUrl) { Content = new FormUrlEncodedContent(parameters) };

        var query = string.Join('&', parameters.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));
        return new HttpRequestMessage(method, $"{LastFmApiHelper.BaseUrl}?{query}");
    }

    // Last.fm answers in JSON or XML, as the call asked, and reports an error in the body whatever the status.
    private static int? ErrorCode(string body)
    {
        try
        {
            if (body.TrimStart().StartsWith('{'))
            {
                using var document = JsonDocument.Parse(body);
                return document.RootElement.TryGetProperty("error", out var error) && error.TryGetInt32(out var code)
                    ? code
                    : null;
            }

            return (int?)XElement.Parse(body).Element("error")?.Attribute("code");
        }
        catch (Exception ex) when (ex is JsonException or XmlException or FormatException)
        {
            return null;
        }
    }
}
