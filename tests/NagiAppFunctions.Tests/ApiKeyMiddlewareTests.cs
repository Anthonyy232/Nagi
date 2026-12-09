using Microsoft.AspNetCore.Http;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NagiAppFunctions;
using NSubstitute;
using Xunit;

namespace NagiAppFunctions.Tests;

public class ApiKeyMiddlewareTests
{
    [Fact]
    public async Task Invoke_RejectsRequestsWithoutAValidKeyIncludingOpenApiPaths()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = "/api/swagger";
        var functionContext = CreateFunctionContext(httpContext);
        var middleware = CreateMiddleware("server-key");
        var nextCalled = false;

        await middleware.Invoke(functionContext, _ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        Assert.Equal(StatusCodes.Status401Unauthorized, httpContext.Response.StatusCode);
        Assert.False(nextCalled);
    }

    [Fact]
    public async Task Invoke_AllowsRequestsWithTheConfiguredKey()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = "/api/fanarttv-key";
        httpContext.Request.Headers["X-API-KEY"] = "server-key";
        var functionContext = CreateFunctionContext(httpContext);
        var middleware = CreateMiddleware("server-key");
        var nextCalled = false;

        await middleware.Invoke(functionContext, _ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        Assert.True(nextCalled);
    }

    [Fact]
    public async Task Invoke_ReturnsUnavailableWhenTheServerKeyIsMissing()
    {
        var httpContext = new DefaultHttpContext();
        var functionContext = CreateFunctionContext(httpContext);
        var middleware = CreateMiddleware(null);
        var nextCalled = false;

        await middleware.Invoke(functionContext, _ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, httpContext.Response.StatusCode);
        Assert.False(nextCalled);
    }

    private static FunctionContext CreateFunctionContext(HttpContext httpContext)
    {
        var context = Substitute.For<FunctionContext>();
        context.Items.Returns(new Dictionary<object, object>
        {
            ["HttpRequestContext"] = httpContext
        });
        return context;
    }

    private static ApiKeyMiddleware CreateMiddleware(string? apiKey)
    {
        var config = Substitute.For<IConfiguration>();
        config["ServerAuth:ApiKey"].Returns(apiKey);
        return new ApiKeyMiddleware(config, Substitute.For<ILogger<ApiKeyMiddleware>>());
    }
}
