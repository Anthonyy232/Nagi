using System.Text.Json.Serialization;

namespace Nagi.Core.Scrobbling;

internal sealed class ListenBrainzSubmitPayload
{
    [JsonPropertyName("listen_type")]
    public string ListenType { get; set; } = "single";

    [JsonPropertyName("payload")]
    public List<ListenBrainzListen> Payload { get; set; } = new();
}

internal sealed class ListenBrainzListen
{
    [JsonPropertyName("listened_at")]
    public long? ListenedAt { get; set; }

    [JsonPropertyName("track_metadata")]
    public ListenBrainzTrackMetadata TrackMetadata { get; set; } = new();
}

internal sealed class ListenBrainzTrackMetadata
{
    [JsonPropertyName("artist_name")]
    public string ArtistName { get; set; } = string.Empty;

    [JsonPropertyName("track_name")]
    public string TrackName { get; set; } = string.Empty;

    [JsonPropertyName("release_name")]
    public string? ReleaseName { get; set; }

    [JsonPropertyName("additional_info")]
    public ListenBrainzAdditionalInfo AdditionalInfo { get; set; } = new();
}

internal sealed class ListenBrainzAdditionalInfo
{
    [JsonPropertyName("recording_mbid")]
    public string? RecordingMbid { get; set; }

    [JsonPropertyName("release_mbid")]
    public string? ReleaseMbid { get; set; }

    [JsonPropertyName("release_group_mbid")]
    public string? ReleaseGroupMbid { get; set; }

    [JsonPropertyName("tracknumber")]
    public int? TrackNumber { get; set; }

    [JsonPropertyName("duration_ms")]
    public long? DurationMs { get; set; }

    [JsonPropertyName("media_player")]
    public string? MediaPlayer { get; set; }

    [JsonPropertyName("submission_client")]
    public string? SubmissionClient { get; set; }

    [JsonPropertyName("submission_client_version")]
    public string? SubmissionClientVersion { get; set; }
}

internal sealed class ListenBrainzValidateTokenResponse
{
    [JsonPropertyName("valid")]
    public bool Valid { get; set; }

    [JsonPropertyName("user_name")]
    public string? UserName { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }
}

public record ValidateTokenResult(bool IsValid, string? Username, string? Error);
