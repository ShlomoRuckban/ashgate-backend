using System.Reflection;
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
    // Enums read with ExactNameEnumConverter go in the contract as a string enum of their names, since the converter
    // carries no schema of its own. Other enums keep the schema their own converter gives.
    public static void AddEnumNameSchemas(this OpenApiOptions options) =>
        options.AddSchemaTransformer((schema, context, _) =>
        {
            var type = context.JsonTypeInfo.Type;
            if (UsesExactNames(type) && schema is OpenApiSchema concrete)
            {
                concrete.Type = JsonSchemaType.String;
                concrete.Enum = Enum.GetNames(type).Select(n => (JsonNode)JsonValue.Create(n)).ToList();
            }
            return Task.CompletedTask;
        });

    public static bool UsesExactNames(Type type) =>
        type.IsEnum
        && type.GetCustomAttribute<JsonConverterAttribute>()?.ConverterType is { IsGenericType: true } converter
        && converter.GetGenericTypeDefinition() == typeof(ExactNameEnumConverter<>);
}
