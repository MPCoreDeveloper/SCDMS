using System.Text.Json;

namespace Scdms.Services;

/// <summary>
/// Parses the editor's JSON parameter payload into values accepted by SharpCoreDB commands.
/// </summary>
public static class SqlParameterParser
{
    public static IReadOnlyDictionary<string, object?> Parse(string? parametersJson)
    {
        if (string.IsNullOrWhiteSpace(parametersJson))
        {
            return new Dictionary<string, object?>();
        }

        try
        {
            using var document = JsonDocument.Parse(parametersJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException("Parameters JSON must be an object with key/value entries.");
            }

            var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                values[property.Name] = ConvertJsonElement(property.Value);
            }

            return values;
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"Invalid parameters JSON: {exception.Message}", exception);
        }
    }

    private static object? ConvertJsonElement(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => element.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when element.TryGetInt32(out int int32) => int32,
        JsonValueKind.Number when element.TryGetInt64(out long int64) => int64,
        JsonValueKind.Number when element.TryGetDecimal(out decimal decimalValue) => decimalValue,
        JsonValueKind.Number => element.GetDouble(),
        JsonValueKind.Array => element.EnumerateArray().Select(ConvertJsonElement).ToArray(),
        _ => element.GetRawText()
    };
}
