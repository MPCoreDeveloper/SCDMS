using System.Globalization;
using System.Text.Json;

namespace Scdms.Services;

/// <summary>
/// Formats database values for CSV and streaming JSON without depending on the browser or DOM.
/// </summary>
public static class ExportValueFormatter
{
    public static string ToCsv(object? value)
    {
        string raw = FormatInvariant(value);
        return raw.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? string.Concat("\"", raw.Replace("\"", "\"\"", StringComparison.Ordinal), "\"")
            : raw;
    }

    public static void WriteJsonProperty(Utf8JsonWriter writer, string propertyName, object? value)
    {
        writer.WritePropertyName(propertyName);
        WriteJsonValue(writer, value);
    }

    public static void WriteJsonValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null or DBNull:
                writer.WriteNullValue();
                return;
            case string text:
                writer.WriteStringValue(text);
                return;
            case bool boolean:
                writer.WriteBooleanValue(boolean);
                return;
            case byte[] bytes:
                writer.WriteBase64StringValue(bytes);
                return;
            case sbyte signedByte:
                writer.WriteNumberValue(signedByte);
                return;
            case byte unsignedByte:
                writer.WriteNumberValue(unsignedByte);
                return;
            case short signedShort:
                writer.WriteNumberValue(signedShort);
                return;
            case ushort unsignedShort:
                writer.WriteNumberValue(unsignedShort);
                return;
            case int signedInt:
                writer.WriteNumberValue(signedInt);
                return;
            case uint unsignedInt:
                writer.WriteNumberValue(unsignedInt);
                return;
            case long signedLong:
                writer.WriteNumberValue(signedLong);
                return;
            case ulong unsignedLong:
                writer.WriteNumberValue(unsignedLong);
                return;
            case decimal decimalValue:
                writer.WriteNumberValue(decimalValue);
                return;
            case float single when float.IsFinite(single):
                writer.WriteNumberValue(single);
                return;
            case double number when double.IsFinite(number):
                writer.WriteNumberValue(number);
                return;
            case float or double:
                writer.WriteStringValue(FormatInvariant(value));
                return;
            case DateTime dateTime:
                writer.WriteStringValue(dateTime.ToString("O", CultureInfo.InvariantCulture));
                return;
            case DateTimeOffset dateTimeOffset:
                writer.WriteStringValue(dateTimeOffset.ToString("O", CultureInfo.InvariantCulture));
                return;
            case DateOnly date:
                writer.WriteStringValue(date.ToString("O", CultureInfo.InvariantCulture));
                return;
            case TimeOnly time:
                writer.WriteStringValue(time.ToString("O", CultureInfo.InvariantCulture));
                return;
            case Guid guid:
                writer.WriteStringValue(guid.ToString("D"));
                return;
            case JsonElement element:
                element.WriteTo(writer);
                return;
            default:
                writer.WriteStringValue(FormatInvariant(value));
                return;
        }
    }

    private static string FormatInvariant(object? value) => value switch
    {
        null or DBNull => string.Empty,
        byte[] bytes => Convert.ToBase64String(bytes),
        DateTime dateTime => dateTime.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("O", CultureInfo.InvariantCulture),
        DateOnly date => date.ToString("O", CultureInfo.InvariantCulture),
        TimeOnly time => time.ToString("O", CultureInfo.InvariantCulture),
        JsonElement element => element.GetRawText(),
        bool boolean => boolean ? "true" : "false",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };
}
