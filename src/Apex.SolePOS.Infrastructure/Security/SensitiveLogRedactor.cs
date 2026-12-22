using System.Text.RegularExpressions;
using Serilog.Core;
using Serilog.Events;

namespace Apex.SolePOS.Infrastructure.Security;

/// <summary>
/// Keeps secrets out of the log files: values of properties named like passwords, PINs, secrets, tokens or keys are
/// replaced, and password parts of connection strings and bearer tokens inside text are masked. Added to every logger
/// of the desktop app and the API. The code also never passes such values to the logger on purpose; this is the
/// safety net for a mistake.
/// </summary>
public sealed partial class SensitiveLogRedactor : ILogEventEnricher
{
    public const string Mask = "***";

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        foreach (var (name, value) in logEvent.Properties.ToList())
        {
            var clean = Clean(name, value);
            if (!ReferenceEquals(clean, value))
            {
                logEvent.AddOrUpdateProperty(new LogEventProperty(name, clean));
            }
        }
    }

    /// <summary>True for names such as Password, NewPin, ApiKey, ClientSecret, AccessToken or Credentials.</summary>
    public static bool IsSensitiveName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return SensitiveName().IsMatch(name);
    }

    /// <summary>Masks "Password=…" / "Pwd=…" parts of connection strings and "Bearer …" tokens in free text.</summary>
    public static string RedactText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = ConnectionPassword().Replace(text, m => $"{m.Groups[1].Value}={Mask}");
        return BearerToken().Replace(result, $"Bearer {Mask}");
    }

    private static LogEventPropertyValue Clean(string name, LogEventPropertyValue value)
    {
        if (IsSensitiveName(name))
        {
            return new ScalarValue(Mask);
        }

        switch (value)
        {
            case ScalarValue { Value: string text }:
                var redacted = RedactText(text);
                return redacted == text ? value : new ScalarValue(redacted);
            case StructureValue structure:
                var properties = structure.Properties.Select(p => new LogEventProperty(p.Name, Clean(p.Name, p.Value))).ToList();
                return properties.Zip(structure.Properties).All(p => ReferenceEquals(p.First.Value, p.Second.Value))
                    ? value
                    : new StructureValue(properties, structure.TypeTag);
            case SequenceValue sequence:
                var elements = sequence.Elements.Select(e => Clean(string.Empty, e)).ToList();
                return elements.Zip(sequence.Elements).All(p => ReferenceEquals(p.First, p.Second)) ? value : new SequenceValue(elements);
            case DictionaryValue dictionary:
                var entries = dictionary.Elements.Select(e => new KeyValuePair<ScalarValue, LogEventPropertyValue>(e.Key,
                    Clean(e.Key.Value?.ToString() ?? string.Empty, e.Value))).ToList();
                return entries.Zip(dictionary.Elements).All(p => ReferenceEquals(p.First.Value, p.Second.Value)) ? value : new DictionaryValue(entries);
            default:
                return value;
        }
    }

    // Whole words or word endings, so "IdempotencyKey" and "Pinned" stay readable but "ApiKey" and "NewPin" do not.
    [GeneratedRegex(@"(?i)(password|passwd|pwd|passphrase|secret|token|apikey|api_key|privatekey|private_key|credential|(^|[a-z_])pin$|pincode|^key$|signingkey|encryptionkey)",
        RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveName();

    [GeneratedRegex(@"(?i)\b(password|pwd)\s*=\s*(""[^""]*""|'[^']*'|[^;]*)", RegexOptions.CultureInvariant)]
    private static partial Regex ConnectionPassword();

    [GeneratedRegex(@"(?i)\bBearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.CultureInvariant)]
    private static partial Regex BearerToken();
}
