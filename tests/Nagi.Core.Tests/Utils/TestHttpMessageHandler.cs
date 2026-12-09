using System.Net;
using System.Text;
using System.Text.Json;
using NSubstitute;

namespace Nagi.Core.Tests.Utils;

public class TestHttpMessageHandler : HttpMessageHandler
{
    private readonly Queue<(HttpStatusCode Status, string Body)> _sequence = new();
    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? SendAsyncFunc { get; set; }
    public List<HttpRequestMessage> Requests { get; } = new();

    public void RespondSequence(params (HttpStatusCode Status, string Body)[] responses)
    {
        foreach (var r in responses) _sequence.Enqueue(r);
    }

    public void Respond(HttpStatusCode status, object body)
    {
        var text = body as string ?? JsonSerializer.Serialize(body, TestJson.Reflection);
        SendAsyncFunc = (_, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(text, Encoding.UTF8, "application/json")
        });
    }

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
