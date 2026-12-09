using System.Net;

namespace Nagi.Core.MusicServers;

internal static class MusicServerHttp
{
    public const int PageSize = 500;
    public const int CoverSize = 600;

    public static string ServerName(string? name, string baseUrl) => string.IsNullOrWhiteSpace(name) ? new Uri(baseUrl).Host : name;

    public static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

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

    public static async Task<HttpResponseMessage> SendAsync(HttpClient httpClient, HttpRequestMessage request,
        string baseUrl, CancellationToken cancellationToken)
    {
        try
        {
            return await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            var error = ex.HttpRequestError == HttpRequestError.SecureConnectionError
                ? MusicServerError.SecureConnectionFailed
                : MusicServerError.Unreachable;
            throw new MusicServerException(error, $"Couldn't reach {baseUrl}.", ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new MusicServerException(MusicServerError.Unreachable, $"{baseUrl} didn't answer in time.", ex);
        }
    }
}
