using Nagi.Core.Metadata;
using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nagi.Core.MusicServers;

public sealed class ServerSongMetadata : SongFileMetadata
{
    public required string RemoteId { get; init; }

    public string? FileExtension { get; init; }

    public string? CoverArtId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CoverArtTag { get; init; }

    internal (string Id, string CacheKey)? CoverArt => CoverArtId is { } id
        ? (id, CoverArtTag is null ? id : $"{Uri.EscapeDataString(id)}:{CoverArtTag}")
        : null;

    public bool IsFavorite { get; init; }

    public int PlayCount { get; init; }

    public DateTime? LastPlayedUtc { get; init; }

    public DateTime? AddedUtc { get; init; }

    internal sealed class Hasher : IDisposable
    {
        private readonly ArrayBufferWriter<byte> _buffer = new();
        private readonly Utf8JsonWriter _writer;

        public Hasher() => _writer = new Utf8JsonWriter(_buffer);

        public string Compute(ServerSongMetadata metadata)
        {
            Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
            Hash(metadata, hash);
            return Convert.ToHexString(hash);
        }

        public bool Matches(ServerSongMetadata metadata, ReadOnlySpan<char> previous)
        {
            if (previous.Length != SHA256.HashSizeInBytes * 2) return false;
            Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
            Hash(metadata, hash);
            Span<char> hex = stackalloc char[SHA256.HashSizeInBytes * 2];
            Convert.TryToHexString(hash, hex, out _);
            return hex.SequenceEqual(previous);
        }

        private void Hash(ServerSongMetadata metadata, Span<byte> hash)
        {
            _buffer.ResetWrittenCount();
            _writer.Reset();
            JsonSerializer.Serialize(_writer, metadata, CoreJsonContext.Default.ServerSongMetadata);
            SHA256.HashData(_buffer.WrittenSpan, hash);
        }

        public void Dispose() => _writer.Dispose();
    }
}
