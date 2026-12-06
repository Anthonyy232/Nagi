using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NagiAppFunctions;
using NSubstitute;
using Xunit;

namespace NagiAppFunctions.Tests;

public class KeyProviderFunctionsTests
{
    [Fact]
    public void GetLastFmKey_ReturnsTheConfiguredKey()
    {
        var config = Substitute.For<IConfiguration>();
        config["LastFm:ApiKey"].Returns("provider-key");
        var functions = new KeyProviderFunctions(config, Substitute.For<ILogger<KeyProviderFunctions>>());

        var result = Assert.IsType<OkObjectResult>(functions.GetLastFmKey(new DefaultHttpContext().Request));
        var key = JsonSerializer.SerializeToElement(result.Value).GetProperty("Value").GetString();

        Assert.Equal("provider-key", key);
    }

    [Fact]
    public void GetLastFmKey_ReturnsUnavailableWhenTheKeyIsMissing()
    {
        var config = Substitute.For<IConfiguration>();
        var functions = new KeyProviderFunctions(config, Substitute.For<ILogger<KeyProviderFunctions>>());

        var result = Assert.IsType<ObjectResult>(functions.GetLastFmKey(new DefaultHttpContext().Request));

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, result.StatusCode);
    }
}
