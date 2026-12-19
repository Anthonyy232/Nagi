using System.Net;
using System.Net.Http.Headers;
using System.Text;
using BenchmarkDotNet.Attributes;
using Nagi.Core.MusicServers;

namespace Nagi.Benchmarks.Benchmarks;

[MemoryDiagnoser]
public class ServerPlaylistBenchmarks : IDisposable
{
    private const int TrackCount = 10_000;
    private HttpClient _http = null!;
    private JellyfinClient _client = null!;

    [Params(false, true)]
    public bool SupportsRevalidation;

    [GlobalSetup]
    public async Task Setup()
    {
        var server = new PlaylistHandler(SupportsRevalidation);
        _http = new HttpClient(server);
        _client = new JellyfinClient(_http, "https://music.example.com", "user", string.Empty,
            new JellyfinClientIdentity("Nagi", "1", "Desktop", "device"));
        await Refresh();
        var playlist = (await Refresh()).Single();
        if (playlist.SongIds.Count != TrackCount || playlist.SongIds[^1] != $"song-{TrackCount}" ||
            server.Downloads != (SupportsRevalidation ? 1 : 2))
            throw new InvalidOperationException("Unexpected playlist contents or download count.");
    }

    [Benchmark]
    public Task<IReadOnlyList<ServerPlaylist>> Refresh() => _client.GetPlaylistsAsync(CancellationToken.None);

    [GlobalCleanup]
    public void Dispose() => _http?.Dispose();

    private sealed class PlaylistHandler(bool supportsRevalidation) : HttpMessageHandler
    {
        private static readonly EntityTagHeaderValue Version = new("\"revision-1\"");
        private static readonly byte[] Listing = """{"Items":[{"Id":"p1","Name":"Library"}]}"""u8.ToArray();
        private readonly byte[] _songs = Encoding.UTF8.GetBytes("{\"Items\":[" +
            string.Join(',', Enumerable.Range(1, TrackCount).Select(i =>
                $$"""{"Id":"song-{{i}}","Name":"Track {{i}}","Album":"Album {{i / 10}}","Artists":["Artist {{i / 50}}"]}""")) + "]}");

        public int Downloads { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == "/Items")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Listing) });
            if (supportsRevalidation && request.Headers.IfNoneMatch.Contains(Version))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));

            Downloads++;
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_songs) };
            if (supportsRevalidation) response.Headers.ETag = Version;
            return Task.FromResult(response);
        }
    }
}
