using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Web;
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
    private readonly ProviderClient _client = new(ProviderCatalog.LastFm, clients.CreateClient(HttpClientName),
        pipelines, logger, keys, ApiKeyNames.LastFm, ApiKeyNames.LastFmSecret);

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
            fields["timestamp"] = new DateTimeOffset(timestamp).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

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

    private Task<Reply> SendAsync(string method, Dictionary<string, string> fields,
        CancellationToken cancellationToken, Func<bool>? canSend = null)
    {
        string? apiKey = null;
        return _client.SendAsync<Reply>(Request, ReadAsync, default, method, cancellationToken);

        HttpRequestMessage Request(string[] credentials)
        {
            if (canSend?.Invoke() == false) throw new ProviderRequestSkippedException();
            apiKey = credentials[0];
            var signed = new Dictionary<string, string>(fields) { ["method"] = method, ["api_key"] = apiKey };
            signed["api_sig"] = Signature(signed, credentials[1]);
            if (!method.StartsWith("auth.", StringComparison.Ordinal))
                return new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = new FormUrlEncodedContent(signed) };

            var query = HttpUtility.ParseQueryString(string.Empty);
            foreach (var (name, value) in signed) query[name] = value;
            return new HttpRequestMessage(HttpMethod.Get, $"{Endpoint}?{query}");
        }

        async Task<ProviderReply<Reply>> ReadAsync(HttpResponseMessage response, CancellationToken ct)
        {
            if (HttpStatusClassification.IsTransient(response.StatusCode)) return default;
            var body = XElement.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (body.Name != "lfm") return default;
            var status = (string?)body.Attribute("status");
            if (response.IsSuccessStatusCode && status == "ok") return new Reply(body, null, apiKey);
            if (status != "failed") return default;
            var code = (string?)body.Element("error")?.Attribute("code");
            logger.LogWarning("Last.fm rejected {Method} with error {Code}.", method, code);
            return new ProviderReply<Reply>(new Reply(null, code, null), KeyRejected: code is "10" or "13" or "26");
        }
    }

    private static string Signature(Dictionary<string, string> fields, string secret)
    {
        var payload = string.Concat(fields.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + p.Value));
#pragma warning disable CA5351 // Last.fm requires MD5 for api_sig.
        return Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(payload + secret)));
#pragma warning restore CA5351
    }
}
