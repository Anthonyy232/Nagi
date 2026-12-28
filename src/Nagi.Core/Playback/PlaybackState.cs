using System.Buffers;
using System.Buffers.Text;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nagi.Core.Playback;

public sealed record PlaybackPosition(Guid QueueId, Guid? PositionId, bool IsLoaded, TimeSpan Elapsed);

public class PlaybackState
{
    public Guid QueueId { get; init; }

    [JsonConverter(typeof(QueueIdsConverter))]
    public List<Guid> PlaybackQueueTrackIds { get; set; } = [];

    [JsonConverter(typeof(QueueIdsConverter))]
    public List<Guid> ShuffledQueueTrackIds { get; set; } = [];

    [JsonConverter(typeof(JsonStringEnumConverter<ShuffleMode>))]
    public ShuffleMode ShuffleMode { get; set; }

    public Guid? PositionId { get; set; }

    public bool IsLoaded { get; set; }

    public TimeSpan Elapsed { get; set; }
}

internal sealed class QueueIdsConverter : JsonConverter<List<Guid>>
{
    public override List<Guid> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String) throw new JsonException();

        var encoded = reader.HasValueSequence ? reader.ValueSequence.ToArray() : reader.ValueSpan;
        var count = Base64.GetMaxDecodedFromUtf8Length(encoded.Length) / 16;
        var ids = new List<Guid>(count);
        CollectionsMarshal.SetCount(ids, count);
        var bytes = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(ids));
        if (Base64.DecodeFromUtf8(encoded, bytes, out _, out var written) != OperationStatus.Done || written != bytes.Length)
            throw new JsonException("Invalid playback queue data.");
        return ids;
    }

    public override void Write(Utf8JsonWriter writer, List<Guid> value, JsonSerializerOptions options) =>
        writer.WriteBase64StringValue(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(value)));
}
