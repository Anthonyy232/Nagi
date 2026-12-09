using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Nagi.Core.Tests.Utils;

public static class TestJson
{
    public static JsonSerializerOptions Reflection { get; } = new() { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    public static JsonSerializerOptions Web { get; } =
        new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
}
