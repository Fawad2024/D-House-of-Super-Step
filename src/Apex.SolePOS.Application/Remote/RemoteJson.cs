using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Apex.SolePOS.Application.Remote;

/// <summary>The JSON settings both ends of a network call use, so every value comes back exactly as it was sent.</summary>
public static class RemoteJson
{
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.General)
        {
            IncludeFields = true, // value tuples
            PropertyNameCaseInsensitive = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            MaxDepth = 64,
        };
        options.Converters.Add(new TypedValueConverter());
        options.Converters.Add(new ReadOnlySetConverterFactory());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    /// <summary>Read-only sets (a user's permissions) are read back as a <see cref="HashSet{T}"/>.</summary>
    private sealed class ReadOnlySetConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) =>
            typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(IReadOnlySet<>);

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(ReadOnlySetConverter<>).MakeGenericType(typeToConvert.GetGenericArguments()[0]))!;
    }

    private sealed class ReadOnlySetConverter<T> : JsonConverter<IReadOnlySet<T>>
    {
        public override IReadOnlySet<T>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            JsonSerializer.Deserialize<List<T>>(ref reader, options) is { } items ? new HashSet<T>(items) : null;

        public override void Write(Utf8JsonWriter writer, IReadOnlySet<T> value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.ToList(), options);
    }

    /// <summary>
    /// Values typed as <see cref="object"/> (report cells) are written with their type, so a decimal stays a decimal and a
    /// date stays a date: {"t":"decimal","v":12.50}.
    /// </summary>
    private sealed class TypedValueConverter : JsonConverter<object>
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(object);

        public override object? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
            {
                return null;
            }

            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("t", out var kind) || !root.TryGetProperty("v", out var value))
            {
                throw new JsonException("A typed value was expected.");
            }

            return kind.GetString() switch
            {
                "string" => value.GetString(),
                "decimal" => value.GetDecimal(),
                "int" => value.GetInt32(),
                "long" => value.GetInt64(),
                "double" => value.GetDouble(),
                "bool" => value.GetBoolean(),
                "guid" => value.GetGuid(),
                "datetime" => DateTime.Parse(value.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                "date" => DateOnly.ParseExact(value.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                "time" => TimeOnly.ParseExact(value.GetString()!, "HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
                var other => throw new JsonException($"Unknown value type '{other}'."),
            };
        }

        public override void Write(Utf8JsonWriter writer, object value, JsonSerializerOptions options)
        {
            var (kind, write) = value switch
            {
                string s => ("string", (Action)(() => writer.WriteStringValue(s))),
                decimal d => ("decimal", () => writer.WriteNumberValue(d)),
                int i => ("int", () => writer.WriteNumberValue(i)),
                long l => ("long", () => writer.WriteNumberValue(l)),
                double f => ("double", () => writer.WriteNumberValue(f)),
                bool b => ("bool", () => writer.WriteBooleanValue(b)),
                Guid g => ("guid", () => writer.WriteStringValue(g)),
                DateTime t => ("datetime", () => writer.WriteStringValue(t.ToString("O", CultureInfo.InvariantCulture))),
                DateOnly d => ("date", () => writer.WriteStringValue(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))),
                TimeOnly t => ("time", () => writer.WriteStringValue(t.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture))),
                short or byte => ("int", () => writer.WriteNumberValue(Convert.ToInt32(value, CultureInfo.InvariantCulture))),
                // Anything else is shown as text, which is how the screens and exports use it.
                _ => ("string", () => writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture))),
            };
            writer.WriteStartObject();
            writer.WriteString("t", kind);
            writer.WritePropertyName("v");
            write();
            writer.WriteEndObject();
        }
    }
}
