using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Nagi.Core.MusicServers;

internal sealed class ServerSongPageCache
{
    private const int MaxPages = 512;
    private const int MaxCompressedBytes = 2 * 1024 * 1024;

    private readonly Dictionary<(string Library, int Offset), Entry> _pages = [];
    private int _remaining = MaxCompressedBytes;

    internal sealed record Entry(EntityTagHeaderValue Tag, byte[] Data);

    public Entry? Find((string Library, int Offset) key) => _pages.GetValueOrDefault(key);

    public async Task<T> ReadAsync<T>((string Library, int Offset) key, HttpResponseMessage response, Entry? previous,
        JsonTypeInfo<T> json, Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken token) where T : class
    {
        var tag = _pages.Count < MaxPages ? MusicServerHttp.CacheTag(response, previous?.Tag) : null;
        if (response.StatusCode == HttpStatusCode.NotModified && previous is not null)
        {
            Remember(previous.Data);
            using var input = new MemoryStream(previous.Data, writable: false);
            using var decoder = new DeflateStream(input, CompressionMode.Decompress);
            return (await JsonSerializer.DeserializeAsync(decoder, json, token).ConfigureAwait(false))!;
        }

        var page = await read(response, token).ConfigureAwait(false);
        if (tag is null || _remaining == 0) return page;

        using var output = new MemoryStream(16 * 1024);
        using (var encoder = new DeflateStream(output, CompressionLevel.Fastest, leaveOpen: true))
            await JsonSerializer.SerializeAsync(encoder, page, json, token).ConfigureAwait(false);
        if (output.Length > _remaining) _remaining = 0;
        else Remember(output.ToArray());
        return page;

        void Remember(byte[] data)
        {
            if (tag is null || data.Length > _remaining) return;
            if (_pages.TryAdd(key, new Entry(tag, data))) _remaining -= data.Length;
        }
    }
}
