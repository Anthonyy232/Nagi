namespace Nagi.Core.OnlineProviders;

internal static class ApiKeyNames
{
    public const string LastFm = "lastfm";
    public const string LastFmSecret = "lastfm-secret";

    public const string TheAudioDb = "theaudiodb";

    public const string FanartTv = "fanarttv";
}

public interface IApiKeyService
{
    Task<string?> GetApiKeyAsync(string keyName, CancellationToken cancellationToken = default);

    Task<string?> RefreshApiKeyAsync(string keyName, CancellationToken cancellationToken = default);
}
