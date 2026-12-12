using System.Text.Json;
using Microsoft.OpenApi;

namespace Ashgate.Backend;

// Request bodies read inside the handler, so every bad body gets the handler's own 400 problem instead of the framework's.
public static class JsonBody
{
    // Null for a non-JSON content type, malformed JSON, a body that doesn't fit T, or an unknown charset.
    public static async Task<T?> ReadAsync<T>(HttpRequest http, CancellationToken ct) where T : class
    {
        if (!http.HasJsonContentType())
        {
            return null;
        }
        try
        {
            return await http.ReadFromJsonAsync<T>(ct);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException e) when (e.InnerException is ArgumentException)
        {
            // An unknown charset in the Content-Type.
            return null;
        }
    }

    // Puts T in the contract as the required JSON body. Accepts<T>() would make routing answer 415 before the handler runs.
    public static RouteHandlerBuilder WithJsonBody<T>(this RouteHandlerBuilder builder) =>
        builder.AddOpenApiOperationTransformer(async (operation, context, ct) =>
        {
            context.Document!.AddComponent(typeof(T).Name, await context.GetOrCreateSchemaAsync(typeof(T), null, ct));
            operation.RequestBody = new OpenApiRequestBody
            {
                Required = true,
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    ["application/json"] = new() { Schema = new OpenApiSchemaReference(typeof(T).Name, context.Document) },
                },
            };
        });
}
