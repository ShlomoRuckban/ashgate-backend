using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Ashgate.Backend.Json;

// Reads only the exact member names (case-sensitive, no numbers); JsonStringEnumConverter also accepts numbers and any case.
public sealed class ExactNameEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    private static readonly string[] Names = Enum.GetNames<T>();

    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var text = reader.GetString();
            foreach (var name in Names)
            {
                if (string.Equals(name, text, StringComparison.Ordinal))
                {
                    return Enum.Parse<T>(name);
                }
            }
        }
        throw new JsonException($"Expected one of: {string.Join(", ", Names)}.");
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

public static class EnumSchemas
{
    // The contract lists an enum's names as a string enum, since a custom converter carries no schema of its own.
    public static void AddEnumNameSchemas(this OpenApiOptions options) =>
        options.AddSchemaTransformer((schema, context, _) =>
        {
            var type = context.JsonTypeInfo.Type;
            if (type.IsEnum && schema is OpenApiSchema concrete)
            {
                concrete.Type = JsonSchemaType.String;
                concrete.Enum = Enum.GetNames(type).Select(n => (JsonNode)JsonValue.Create(n)).ToList();
            }
            return Task.CompletedTask;
        });
}
