using System.Text.Json.Serialization;

namespace Nagi.Core.Playback;

public class PlaybackState
{
    public List<Guid> PlaybackQueueTrackIds { get; set; } = [];

    public List<Guid> ShuffledQueueTrackIds { get; set; } = [];

    [JsonConverter(typeof(JsonStringEnumConverter<ShuffleMode>))]
    public ShuffleMode ShuffleMode { get; set; }

    public Guid? PositionId { get; set; }

    public bool IsLoaded { get; set; }
}
