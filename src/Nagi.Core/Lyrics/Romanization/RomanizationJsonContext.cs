using System.Text.Json.Serialization;

namespace Nagi.Core.Lyrics.Romanization;

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(RomanizationCatalogEnvelope))]
[JsonSerializable(typeof(RomanizationPackCatalog))]
[JsonSerializable(typeof(RomanizationPackManifest))]
[JsonSerializable(typeof(List<RomanizationGoldenCase>))]
[JsonSerializable(typeof(JapaneseRomanizationProvider.JapaneseRuleSet))]
[JsonSerializable(typeof(KoreanRomanizationProvider.HangulRuleSet))]
[JsonSerializable(typeof(DevanagariRomanizationProvider.DevanagariRuleSet))]
internal sealed partial class RomanizationJsonContext : JsonSerializerContext;
