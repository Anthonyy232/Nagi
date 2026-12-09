using Nagi.Core.Metadata;
using System.Security.Cryptography;
using System.Text.Json;

namespace Nagi.Core.MusicServers;

public sealed class ServerSongMetadata : SongFileMetadata
{
    public required string RemoteId { get; init; }

    public string? FileExtension { get; init; }

    public string? CoverArtId { get; init; }

    public bool IsFavorite { get; init; }

    public int PlayCount { get; init; }

    public DateTime? LastPlayedUtc { get; init; }

    public DateTime? AddedUtc { get; init; }

    public string ComputeHash() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this, CoreJsonContext.Default.ServerSongMetadata)));
}
