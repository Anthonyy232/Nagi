using System.Text.Json.Serialization;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Player;

namespace Nagi.Presentation;

[JsonSerializable(typeof(int[]))]
[JsonSerializable(typeof(List<NavigationItemSetting>))]
[JsonSerializable(typeof(List<PlayerButtonSetting>))]
[JsonSerializable(typeof(QueueDisplaySettings))]
internal sealed partial class PresentationJsonContext : JsonSerializerContext;
