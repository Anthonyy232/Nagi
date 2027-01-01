using System.Net;
using System.Net.Http.Headers;

namespace Nagi.Core.MusicServers;

internal static class MusicServerHttp
{
    public const int PageSize = 500;
    public const int CoverSize = 600;

    public static string ServerName(string? name, string baseUrl) => string.IsNullOrWhiteSpace(name) ? new Uri(baseUrl).Host : name;

    public static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    public static MusicServerException IncompleteListing(string baseUrl, string endpoint) =>
        new(MusicServerError.ServerError, $"{baseUrl} returned an incomplete listing for {endpoint}.");

    public static EntityTagHeaderValue? CacheTag(HttpResponseMessage response, EntityTagHeaderValue? previous)
    {
        var tag = response.Headers.ETag;
        if (response.StatusCode == HttpStatusCode.NotModified) tag ??= previous;
        return tag is null || tag.Tag == "*" || response.Headers.CacheControl?.NoStore == true ||
               response.Headers.Vary.Contains("*") ? null : tag;
    }

    public static string NormalizeAddress(string address)
    {
        var trimmed = address.Trim();
        if (!trimmed.Contains("://", StringComparison.Ordinal)) trimmed = $"https://{trimmed}";

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
            uri.Host.Length == 0 || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            throw new MusicServerException(MusicServerError.InvalidAddress, "The address is not a server URL.");

        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    public static bool IsServerDown(HttpStatusCode status) =>
        status is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    public static async Task<T> SendAsync<T>(HttpClient httpClient, HttpRequestMessage request, string baseUrl,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(httpClient.Timeout);
        try
        {
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            return await read(response, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            var error = ex is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }
                ? MusicServerError.SecureConnectionFailed
                : MusicServerError.Unreachable;
            throw new MusicServerException(error, $"Couldn't reach {baseUrl}.", ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new MusicServerException(MusicServerError.Unreachable, $"{baseUrl} didn't answer in time.", ex);
        }
    }
}
