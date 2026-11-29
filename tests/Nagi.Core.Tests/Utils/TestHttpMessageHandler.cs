using System.Net;
using System.Text;
using System.Text.Json;
using NSubstitute;

namespace Nagi.Core.Tests.Utils;

/// <summary>
///     Provides a test-specific HttpMessageHandler that intercepts outgoing HTTP requests,
///     records them, and returns a configurable mock response.
/// </summary>
public class TestHttpMessageHandler : HttpMessageHandler
{
    private readonly Queue<(HttpStatusCode Status, string Body)> _sequence = new();
    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? SendAsyncFunc { get; set; }
    public List<HttpRequestMessage> Requests { get; } = new();

    /// <summary>
    ///     Queues a sequence of canned responses. SendAsync returns them in FIFO order, once each.
    ///     After the sequence is exhausted, requests fall through to <see cref="SendAsyncFunc" /> or
    ///     default 200 OK.
    /// </summary>
    public void RespondSequence(params (HttpStatusCode Status, string Body)[] responses)
    {
        foreach (var r in responses) _sequence.Enqueue(r);
    }

    /// <summary>
    ///     Answers every later request with this response. A string body is sent as is, anything else as JSON.
    /// </summary>
    public void Respond(HttpStatusCode status, object body)
    {
        var text = body as string ?? JsonSerializer.Serialize(body);
        SendAsyncFunc = (_, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(text, Encoding.UTF8, "application/json")
        });
    }

    /// <summary>
    ///     A factory whose every client sends through this handler, so services may dispose the clients they create.
    /// </summary>
    public IHttpClientFactory CreateFactory()
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(this, disposeHandler: false));
        return factory;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Requests.Add(request);

        if (_sequence.TryDequeue(out var response))
        {
            var (status, body) = response;
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }

        return SendAsyncFunc != null
            ? SendAsyncFunc(request, cancellationToken)
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }
}
