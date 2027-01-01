using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using Nagi.Core.OnlineProviders;
using Nagi.Core.OnlineProviders.Pipelines;

namespace Nagi.Core.Scrobbling;

internal sealed class LastFmClient(
    IHttpClientFactory clients,
    ProviderPipelineProvider pipelines,
    IApiKeyService keys,
    ILogger<LastFmClient> logger)
{
    internal const string HttpClientName = "Last.fm";
    private const string Endpoint = "https://ws.audioscrobbler.com/2.0/";
    private readonly HttpClient _http = clients.CreateClient(HttpClientName);

    internal async Task<(string Token, Uri Page)?> BeginAsync(CancellationToken cancellationToken)
    {
        var reply = await SendAsync("auth.getToken", [], cancellationToken).ConfigureAwait(false);
        if (reply.Key is null || reply.Body?.Element("token")?.Value is not { Length: > 0 } token) return null;
        return (token, new Uri($"https://www.last.fm/api/auth/?api_key={Uri.EscapeDataString(reply.Key)}&token={Uri.EscapeDataString(token)}"));
    }

    internal async Task<(string Name, string Key)?> FinishAsync(string token, CancellationToken cancellationToken)
    {
        var reply = await SendAsync("auth.getSession", new() { ["token"] = token }, cancellationToken)
            .ConfigureAwait(false);
        var session = reply.Body?.Element("session");
        if (session?.Element("name")?.Value is not { Length: > 0 } name ||
            session.Element("key")?.Value is not { Length: > 0 } key) return null;
        return (name, key);
    }

    internal async Task<SubmissionOutcome> SubmitAsync(Dictionary<string, string> fields, DateTime? playedAt,
        Func<bool> canSend, Action sessionExpired, CancellationToken cancellationToken)
    {
        if (playedAt is { } timestamp)
        {
            var utc = DateTime.SpecifyKind(timestamp, DateTimeKind.Utc);
            fields["timestamp"] = new DateTimeOffset(utc).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        }

        var nowPlaying = playedAt is null;
        var method = nowPlaying ? "track.updateNowPlaying" : "track.scrobble";
        var reply = await SendAsync(method, fields, cancellationToken, canSend).ConfigureAwait(false);
        if (reply.Error == "9") sessionExpired();
        if (reply.Error is "6" or "7") return SubmissionOutcome.PermanentFailure;

        var result = nowPlaying ? reply.Body?.Element("nowplaying") : reply.Body?.Element("scrobbles")?.Element("scrobble");
        return (string?)result?.Element("ignoredMessage")?.Attribute("code") switch
        {
            "0" => SubmissionOutcome.Success,
            "1" or "2" or "3" => SubmissionOutcome.PermanentFailure,
            _ => SubmissionOutcome.TransientFailure
        };
    }

    private readonly record struct Reply(XElement? Body, string? Error, string? Key);

    private async Task<Reply> SendAsync(string method, Dictionary<string, string> fields,
        CancellationToken cancellationToken, Func<bool>? canSend = null)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            Task<string?> Get(string name) => attempt == 0
                ? keys.GetApiKeyAsync(name, cancellationToken)
                : keys.RefreshApiKeyAsync(name, cancellationToken);

            var key = await Get(ApiKeyNames.LastFm).ConfigureAwait(false);
            if (string.IsNullOrEmpty(key) ||
                await Get(ApiKeyNames.LastFmSecret).ConfigureAwait(false) is not { Length: > 0 } secret) return default;

            if (canSend != null && !canSend()) return default;
            var signed = new Dictionary<string, string>(fields) { ["method"] = method, ["api_key"] = key };
            signed["api_sig"] = Signature(signed, secret);
            var reply = await pipelines.ExecuteWithFallbackAsync<Reply>(
                ProviderCatalog.LastFm.ProviderId,
                async ct =>
                {
                    using var content = new FormUrlEncodedContent(signed);
                    if (method.StartsWith("auth.", StringComparison.Ordinal))
                    {
                        var query = await content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        return await _http.GetAsync(Endpoint + "?" + query, ct).ConfigureAwait(false);
                    }

                    return await _http.PostAsync(Endpoint, content, ct).ConfigureAwait(false);
                },
                async (response, ct) =>
                {
                    if (HttpStatusClassification.IsTransient(response.StatusCode)) return default;
                    var body = XElement.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    if (response.IsSuccessStatusCode && body.Name == "lfm" && (string?)body.Attribute("status") == "ok")
                        return new Reply(body, null, key);
                    if (body.Name != "lfm" || (string?)body.Attribute("status") != "failed") return default;
                    var code = (string?)body.Element("error")?.Attribute("code");
                    logger.LogWarning("Last.fm rejected {Method} with error {Code}.", method, code);
                    return new Reply(null, code, null);
                }, default, logger, method, cancellationToken).ConfigureAwait(false);

            if (reply.Error is not ("10" or "13" or "26")) return reply;
        }

        return default;
    }

    private static string Signature(Dictionary<string, string> fields, string secret)
    {
        var payload = string.Concat(fields.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + p.Value));
#pragma warning disable CA5351 // Last.fm requires MD5 for api_sig.
        return Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(payload + secret)));
#pragma warning restore CA5351
    }
}
