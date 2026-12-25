using Newtonsoft.Json;

namespace SampleApp.Core;

/// <summary>
/// Direct, statically-resolvable usage of Newtonsoft.Json: JsonConvert calls plus a custom converter.
/// This is the "easy" case the analyzer should find with high confidence.
/// </summary>
public static class JsonHelper
{
    public static string Serialize<T>(T value)
    {
        var settings = new JsonSerializerSettings
        {
            Converters = { new UpperCaseStringConverter() }
        };
        return JsonConvert.SerializeObject(value, settings);
    }

    public static T? Deserialize<T>(string json)
    {
        return JsonConvert.DeserializeObject<T>(json);
    }
}

public sealed class UpperCaseStringConverter : JsonConverter<string>
{
    public override void WriteJson(JsonWriter writer, string? value, JsonSerializer serializer)
        => writer.WriteValue(value?.ToUpperInvariant());

    public override string? ReadJson(JsonReader reader, Type objectType, string? existingValue, bool hasExistingValue, JsonSerializer serializer)
        => (string?)reader.Value;
}
