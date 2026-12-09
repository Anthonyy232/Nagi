using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Nagi.Core.OnlineProviders.Pipelines;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Nagi.Core.OnlineProviders;

public partial class WikipediaService : IWikipediaService
{
    private const string WikidataApiUrl = "https://www.wikidata.org/w/api.php";
    private const string FallbackLanguage = "en";

    private readonly ProviderClient _client;

    public WikipediaService(
        IHttpClientFactory httpClientFactory,
        ProviderPipelineProvider pipelines,
        ILogger<WikipediaService> logger)
    {
        _client = new ProviderClient(ProviderCatalog.Wikipedia.Policy, httpClientFactory.CreateClient(), pipelines, logger);
    }

    public async Task<ServiceResult<string>> GetArtistBiographyAsync(
        string musicBrainzId, string? languageCode = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(musicBrainzId))
            return ServiceResult<string>.FromSuccessNotFound();

        var language = ToWikipediaLanguage(languageCode);

        var itemId = await GetAsync<WikidataSearchResponse, string>(
            $"{WikidataApiUrl}?action=query&list=search&srsearch=haswbstatement:P434={Uri.EscapeDataString(musicBrainzId)}&srlimit=1&format=json",
            WikipediaJson.Default.WikidataSearchResponse,
            response => response.Query?.Search?.FirstOrDefault()?.Title,
            $"Wikidata item for MBID {musicBrainzId}", cancellationToken).ConfigureAwait(false);
        if (itemId.Data is null) return itemId;

        var siteFilter = language == FallbackLanguage ? "enwiki" : $"{language}wiki|enwiki";
        var article = await GetAsync<WikidataEntitiesResponse, Article>(
            $"{WikidataApiUrl}?action=wbgetentities&ids={itemId.Data}&props=sitelinks&sitefilter={Uri.EscapeDataString(siteFilter)}&format=json",
            WikipediaJson.Default.WikidataEntitiesResponse,
            response => SelectArticle(response, itemId.Data, language),
            $"Wikipedia article for {itemId.Data}", cancellationToken).ConfigureAwait(false);
        if (article.Data is null)
            return article.IsConclusive ? ServiceResult<string>.FromSuccessNotFound() : ServiceResult<string>.FromTemporaryError();

        var (articleLanguage, title) = article.Data;
        return await GetAsync<WikipediaExtractResponse, string>(
            $"https://{articleLanguage}.wikipedia.org/w/api.php?action=query&prop=extracts&exintro=1&explaintext=1&redirects=1&format=json&formatversion=2&titles={Uri.EscapeDataString(title)}",
            WikipediaJson.Default.WikipediaExtractResponse,
            response => response.Query?.Pages?.FirstOrDefault()?.Extract is { } extract && !string.IsNullOrWhiteSpace(extract)
                ? extract.Trim()
                : null,
            $"Wikipedia extract for {title}", cancellationToken).ConfigureAwait(false);
    }

    // Wikipedia names a few editions differently from the ISO 639-1 codes .NET reports.
    private static string ToWikipediaLanguage(string? languageCode) =>
        languageCode?.ToLowerInvariant() switch
        {
            null or "" => FallbackLanguage,
            "nb" => "no",
            "fil" => "tl",
            var code => code
        };

    private static Article? SelectArticle(WikidataEntitiesResponse response, string itemId, string language)
    {
        if (response.Entities?.GetValueOrDefault(itemId)?.Sitelinks is not { } sitelinks) return null;
        if (sitelinks.GetValueOrDefault($"{language}wiki")?.Title is { } localTitle) return new Article(language, localTitle);
        return sitelinks.GetValueOrDefault("enwiki")?.Title is { } englishTitle ? new Article(FallbackLanguage, englishTitle) : null;
    }

    private Task<ServiceResult<TResult>> GetAsync<TResponse, TResult>(string url, JsonTypeInfo<TResponse> response,
        Func<TResponse, TResult?> select, string operation, CancellationToken cancellationToken)
        where TResult : class =>
        _client.GetJsonAsync<TResponse, TResult>(url, response,
            body => ServiceResult<TResult>.FromSuccessOrNotFound(select(body)), operation, cancellationToken);

    private sealed record Article(string Language, string Title);

    private sealed class WikidataSearchResponse
    {
        [JsonPropertyName("query")]
        public SearchQuery? Query { get; set; }

        public sealed class SearchQuery
        {
            [JsonPropertyName("search")]
            public List<SearchHit>? Search { get; set; }
        }

        public sealed class SearchHit
        {
            [JsonPropertyName("title")]
            public string? Title { get; set; }
        }
    }

    private sealed class WikidataEntitiesResponse
    {
        [JsonPropertyName("entities")]
        public Dictionary<string, Entity>? Entities { get; set; }

        public sealed class Entity
        {
            [JsonPropertyName("sitelinks")]
            public Dictionary<string, Sitelink>? Sitelinks { get; set; }
        }

        public sealed class Sitelink
        {
            [JsonPropertyName("title")]
            public string? Title { get; set; }
        }
    }

    private sealed class WikipediaExtractResponse
    {
        [JsonPropertyName("query")]
        public ExtractQuery? Query { get; set; }

        public sealed class ExtractQuery
        {
            [JsonPropertyName("pages")]
            public List<Page>? Pages { get; set; }
        }

        public sealed class Page
        {
            [JsonPropertyName("extract")]
            public string? Extract { get; set; }
        }
    }

    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
    [JsonSerializable(typeof(WikidataSearchResponse))]
    [JsonSerializable(typeof(WikidataEntitiesResponse))]
    [JsonSerializable(typeof(WikipediaExtractResponse))]
    private sealed partial class WikipediaJson : JsonSerializerContext;
}
