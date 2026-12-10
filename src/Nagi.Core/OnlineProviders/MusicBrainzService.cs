using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Nagi.Core.OnlineProviders.Pipelines;
using System.Text.Json;

namespace Nagi.Core.OnlineProviders;

public partial class MusicBrainzService : IMusicBrainzService
{
    private const string BaseUrl = "https://musicbrainz.org/ws/2";

    private readonly ProviderClient _client;
    private readonly ILogger<MusicBrainzService> _logger;

    public MusicBrainzService(
        IHttpClientFactory httpClientFactory,
        ProviderPipelineProvider pipelines,
        ILogger<MusicBrainzService> logger)
    {
        _client = new ProviderClient(ProviderCatalog.MusicBrainz.Policy, httpClientFactory.CreateClient(), pipelines, logger);
        _client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        _logger = logger;
    }

    public Task<ServiceResult<string>> SearchArtistAsync(string artistName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(artistName))
            return Task.FromResult(ServiceResult<string>.FromSuccessNotFound());

        return SearchAsync($"artist?query=artist:{UrlEncodedLuceneQuotedPhrase(artistName)}", result => result.Artists,
            minimumScore: 80, $"artist: {artistName}", cancellationToken);
    }

    public Task<ServiceResult<string>> SearchReleaseGroupAsync(string albumTitle, string artistName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(albumTitle) || string.IsNullOrWhiteSpace(artistName))
            return Task.FromResult(ServiceResult<string>.FromSuccessNotFound());

        return SearchAsync(
            $"release-group?query=releasegroup:{UrlEncodedLuceneQuotedPhrase(albumTitle)}%20AND%20artist:{UrlEncodedLuceneQuotedPhrase(artistName)}",
            result => result.ReleaseGroups, minimumScore: 90, $"album: {albumTitle} by {artistName}", cancellationToken);
    }

    private static string UrlEncodedLuceneQuotedPhrase(string value) =>
        Uri.EscapeDataString($"\"{value.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"");

    private Task<ServiceResult<string>> SearchAsync(string pathAndQuery,
        Func<MusicBrainzSearchResult, List<MusicBrainzMatch>?> selectMatches, int minimumScore, string subject,
        CancellationToken cancellationToken) =>
        _client.GetJsonAsync<MusicBrainzSearchResult, string>($"{BaseUrl}/{pathAndQuery}&limit=1&fmt=json",
            MusicBrainzJson.Default.MusicBrainzSearchResult,
            result =>
            {
                var match = selectMatches(result)?.FirstOrDefault();
                if (match is null)
                {
                    _logger.LogDebug("No MusicBrainz match found for {Subject}", subject);
                    return ServiceResult<string>.FromSuccessNotFound();
                }

                if (match.Score < minimumScore)
                {
                    _logger.LogDebug("MusicBrainz match score too low ({Score}) for {Subject}", match.Score, subject);
                    return ServiceResult<string>.FromSuccessNotFound();
                }

                _logger.LogInformation("Found MusicBrainz ID {MBID} for {Subject}", match.Id, subject);
                return ServiceResult<string>.FromSuccess(match.Id);
            },
            $"MusicBrainz search for {subject}", cancellationToken);

    private sealed class MusicBrainzSearchResult
    {
        [JsonPropertyName("artists")]
        public List<MusicBrainzMatch>? Artists { get; set; }

        [JsonPropertyName("release-groups")]
        public List<MusicBrainzMatch>? ReleaseGroups { get; set; }
    }

    private sealed class MusicBrainzMatch
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("score")]
        public int Score { get; set; }
    }

    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
    [JsonSerializable(typeof(MusicBrainzSearchResult))]
    private sealed partial class MusicBrainzJson : JsonSerializerContext;
}
