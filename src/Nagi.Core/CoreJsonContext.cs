using System.Text.Json.Serialization;
using Nagi.Core.MusicServers;
using Nagi.Core.OnlineProviders;
using Nagi.Core.Playback;

namespace Nagi.Core;

[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(IReadOnlyDictionary<string, string>))]
[JsonSerializable(typeof(ServerSongMetadata))]
[JsonSerializable(typeof(PlaybackState))]
[JsonSerializable(typeof(EqualizerSettings))]
[JsonSerializable(typeof(List<ServiceProviderSetting>))]
internal sealed partial class CoreJsonContext : JsonSerializerContext;
