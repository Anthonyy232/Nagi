using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace NagiAppFunctions;

file sealed class KeyResponse
{
    public string Value { get; set; } = string.Empty;
}

public class KeyProviderFunctions
{
    private readonly IConfiguration _config;
    private readonly ILogger<KeyProviderFunctions> _logger;

    public KeyProviderFunctions(IConfiguration config, ILogger<KeyProviderFunctions> logger)
    {
        _config = config;
        _logger = logger;
    }

    [Function("GetLastFmKey")]
    public IActionResult GetLastFmKey(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "lastfm-key")]
        HttpRequest req)
    {
        return CreateKeyResponse("LastFm:ApiKey", "Last.fm API Key");
    }

    [Function("GetLastFmSecretKey")]
    public IActionResult GetLastFmSecretKey(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "lastfm-secret-key")]
        HttpRequest req)
    {
        return CreateKeyResponse("LastFm:SharedSecret", "Last.fm Shared Secret");
    }

    [Function("GetFanartTvKey")]
    public IActionResult GetFanartTvKey(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "fanarttv-key")]
        HttpRequest req)
    {
        return CreateKeyResponse("FanartTv:ApiKey", "Fanart.tv API Key");
    }

    [Function("GetTheAudioDbKey")]
    public IActionResult GetTheAudioDbKey(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "theaudiodb-key")]
        HttpRequest req)
    {
        return CreateKeyResponse("TheAudioDb:ApiKey", "TheAudioDB API Key");
    }

    private IActionResult CreateKeyResponse(string configPath, string keyName)
    {
        var keyValue = _config[configPath];

        if (string.IsNullOrEmpty(keyValue))
        {
            _logger.LogError("{KeyName} is not configured on the server. Path: {ConfigPath}", keyName, configPath);
            return new ObjectResult($"{keyName} is not configured on the server.")
            {
                StatusCode = (int)HttpStatusCode.ServiceUnavailable
            };
        }

        return new OkObjectResult(new KeyResponse { Value = keyValue });
    }
}
